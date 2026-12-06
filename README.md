# DriveWipe

A free Windows tool to **check drive health (SMART)** and **securely wipe drives**. It's built for NVMe SSDs in
USB-C enclosures, and also handles SATA SSDs, hard drives and internal NVMe drives.

- One window lists every drive with health, life remaining, temperature and how it's connected, including
  which USB bridge chip the enclosure uses.
- One **Wipe** button picks the strongest method each drive and connection supports.
- Every wipe is checked: the written data is read back, and regions sampled before the wipe are confirmed changed.
  A report is saved to `Documents\DriveWipe Reports`.
- Your Windows disk can't be wiped. Any disk holding Windows, the boot (EFI) partition, a page file, your
  profile, the temp folder or DriveWipe itself is locked out, and the tool explains why.

## Requirements

- Windows 10 (1903+) or 11, x64. Run as administrator: the app asks for elevation itself.
- [smartmontools](https://www.smartmontools.org/) for SMART health: `winget install smartmontools.smartmontools`
  (the app offers to install it if it's missing). Wiping works without it, but USB drives then fall back to plain overwrite.

## Build / run

```powershell
# run from source
dotnet run --project src/DriveWipe.App

# standalone single-file exes in .\dist (no .NET needed on the target PC)
./publish.ps1
```

## How the wipe method is chosen ("Auto")

| Drive and connection | Method | NIST SP 800-88 |
|---|---|---|
| NVMe in an internal M.2/PCIe slot | **NVMe Sanitize** (crypto erase, else block erase) through Windows' NVMe driver | Purge |
| SATA SSD, internal or in a USB-SATA adapter | **ATA Secure Erase** (enhanced if supported) | Purge |
| NVMe in a USB enclosure | **Overwrite** every sector, verify, then **TRIM** the whole drive | Clear |
| Hard drive (any connection) | **Overwrite** + verify | Clear |
| Anything else / secure erase refused | **Overwrite** fallback (can be turned off) | Clear |

**About USB NVMe enclosures:** USB bridge chips (Realtek RTL9210, JMicron JMS583, ASMedia ASM236x) relay SMART data,
but Windows can't send them NVMe Sanitize or Format commands. In an enclosure the drive therefore gets a full overwrite
followed by a whole-drive TRIM, so the controller marks every block as free, spare area included. That's fine for
reselling or reusing a drive. If you need a Purge-level erase (the drive's own cryptographic or block erase), put the drive in an internal
M.2 slot for the wipe.

**SATA "frozen" security:** many PCs freeze ATA security at boot, which blocks Secure Erase on internal SATA ports.
A USB-SATA adapter or hot-plugging the drive usually avoids this. When the drive is frozen, Auto uses an overwrite instead.

**Interrupted ATA Secure Erase:** the erase sets a temporary user password, `DriveWipe`, which the drive clears itself when
the erase finishes. If an erase is interrupted (for example by unplugging), the drive may stay locked. Select it and use
**Recover ATA password…**, or run `drivewipe-cli ata-recover <disk#> --confirm <serial>`.

## Overwrite options

- **Pattern:** random (default; each 8 MiB chunk comes from a seeded generator so it can be verified), zeros, or random then zeros.
- **Verify:** sample (default: start and end of the disk plus about 256 regions, around 2 GB), full read-back (doubles the time), or none.
- **TRIM after overwrite:** on by default for SSDs. Some enclosures don't pass TRIM through; the report says so when that happens.
- **Format afterwards:** optionally create GPT + one exFAT volume so the drive is ready to reuse.

Disk handling during a wipe: every volume is locked and dismounted, and the disk is taken offline (not persistently),
written with unbuffered write-through I/O, then brought back online.

## Command line

```
drivewipe-cli list
drivewipe-cli smart 3 --save
drivewipe-cli plan 3
drivewipe-cli wipe 3 --confirm <SERIAL> [--method auto|sanitize|ata|overwrite]
                 [--pattern zeros|random|random+zeros] [--verify none|sample|full]
                 [--no-trim] [--no-fallback] [--init [label]]
drivewipe-cli ata-recover 3 --confirm <SERIAL>
```

Every destructive command needs the drive's serial number (shown by `list`) as confirmation.

## Project layout

```
src/DriveWipe.Core   disk enumeration, SMART (smartctl JSON), wipe engine, ATA/SCSI passthrough, reports
src/DriveWipe.App    WinForms GUI
src/DriveWipe.Cli    command-line tool
```

## Status

Tested on Windows 11 with internal NVMe drives (enumeration, SMART, protection checks) and end to end on a
virtual test disk (overwrite, verify, TRIM, before/after check, exFAT format, report).
**Not yet tested on real hardware:** USB-NVMe bridge detection, NVMe Sanitize and ATA Secure Erase.
Try those on a drive you don't need first.

## Disclaimer

Wiping destroys data permanently. The tool confirms the serial number, re-checks the disk right before writing and
refuses system disks, but it's still your responsibility to pick the right drive. No warranty.
