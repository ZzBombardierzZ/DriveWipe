# DriveWipe

**Free Windows tool to check drive health (SMART) and securely wipe drives, including NVMe SSDs in USB-C enclosures.**

Most free tools either read SMART *or* wipe drives, and many can't see through USB enclosures at all.
DriveWipe does both in one window: plug in a drive, check its health, and erase it with the strongest
method that drive and connection support. Afterwards you get a report showing what was done and that it worked.

![DriveWipe main window: a USB NVMe drive on a Realtek bridge selected, with its health details and the wipe plan](docs/screenshots/main-usb-nvme.png)

<sub>Screenshots use the built-in demo mode (`DriveWipe.exe --demo`), so the drives and serial numbers are sample data.</sub>

## Features

- **SMART health for every drive:** internal NVMe and SATA, USB-C NVMe enclosures (Realtek RTL9210/9220,
  JMicron JMS583/586, ASMedia ASM236x bridges) and USB-SATA adapters. Shows a Good / Caution / Bad verdict, life remaining,
  temperature, power-on hours, data written, spare blocks, reallocated/pending sectors and the full attribute table.
- **One Wipe button:** picks NVMe Sanitize, ATA Secure Erase or a verified overwrite, depending on what the drive supports.
- **Proof it worked:** reads the data back to verify, checks that regions sampled before the wipe now hold different data,
  and saves a plain-text report with the SMART data before and after.
- **Hard to wipe the wrong drive:** disks holding Windows, the boot partition, a page file, your profile or DriveWipe itself
  are locked out. You must type the drive's serial number to confirm, and the tool re-checks the drive's identity right before writing.
- **Optional:** after the wipe, format the drive as exFAT so it's ready to reuse or sell.
- **Command-line version** for scripting, plus single-file `.exe` builds that don't need .NET installed.

| | |
|---|---|
| ![SATA SSD in a USB adapter: ATA Secure Erase plan and attribute table](docs/screenshots/sata-ssd.png) | ![Failing hard drive flagged BAD with reallocated and pending sectors](docs/screenshots/failing-hdd.png) |
| SATA SSD in a USB adapter: ATA Secure Erase is available | A failing hard drive is flagged **BAD** |
| ![Confirmation dialog asking for the drive's serial number](docs/screenshots/confirm.png) | ![Wipe in progress with speed and time remaining](docs/screenshots/wipe-progress.png) |
| Type the serial number to confirm | Live progress, speed and time remaining |

## How the wipe method is chosen

| Drive and connection | Method used by **Auto** | NIST SP 800-88 level |
|---|---|---|
| NVMe in an internal M.2/PCIe slot | **NVMe Sanitize** (crypto erase, else block erase) through Windows' NVMe driver | Purge |
| SATA SSD, internal or in a USB-SATA adapter | **ATA Secure Erase** (enhanced if supported) | Purge |
| NVMe in a USB enclosure | **Overwrite** every sector, verify, then **TRIM** the whole drive | Clear |
| Hard drive (any connection) | **Overwrite** + verify | Clear |
| Secure erase refused or unavailable | Falls back to **overwrite** (can be turned off) | Clear |

**USB NVMe enclosures:** USB bridge chips relay SMART data but don't let Windows send NVMe Sanitize/Format commands.
So in an enclosure the drive is fully overwritten and then TRIMmed, which marks every block free, spare area included.
That's fine for reuse or resale. Some bridges don't pass TRIM through (the ASMedia one we tested doesn't); the overwrite
still covers every sector Windows can see, and the report says whether TRIM worked. For a Purge-level erase,
put the drive in an internal M.2 slot for the wipe.

**Expect a full overwrite to take a while:** budget drives slow down sharply once their fast write cache fills.
A 512 GB drive in a USB enclosure took about 47 minutes (around 185 MB/s).

**SATA "frozen" security:** many PCs freeze ATA security at boot, which blocks Secure Erase on internal SATA ports.
A USB-SATA adapter or hot-plugging the drive usually avoids this. When the drive is frozen, Auto overwrites instead.

**Interrupted ATA Secure Erase:** the erase uses a temporary drive password, `DriveWipe`, which the drive clears itself
when the erase finishes. If an erase is interrupted (for example by unplugging), select the drive and use
**Recover ATA password…**, or run `drivewipe-cli ata-recover <disk#> --confirm <serial>`.

## Getting started

**Requirements:** Windows 10 (1903+) or 11, x64, and administrator rights (the app asks for elevation itself).

For SMART health, install the free [smartmontools](https://www.smartmontools.org/) (the app offers to do this if it's missing):

```powershell
winget install smartmontools.smartmontools
```

**Build and run** (needs the [.NET 10 SDK](https://dotnet.microsoft.com/download)):

```powershell
git clone https://github.com/ZzBombardierzZ/DriveWipe.git
cd DriveWipe
dotnet run --project src/DriveWipe.App            # add -- --demo to try it with sample drives
```

**Download:** ready-to-run `DriveWipe.exe` (app) and `drivewipe-cli.exe` (command line) are on the
[Releases page](https://github.com/ZzBombardierzZ/DriveWipe/releases). They need no install and no .NET runtime.

**Or build the standalone .exe files yourself:**

```powershell
./publish.ps1      # writes dist\DriveWipe.exe (app) and dist\drivewipe-cli.exe (command line)
```

## Overwrite options

| Option | Choices |
|---|---|
| Pattern | **Random** (default; seeded per 8 MiB chunk so it can be verified), zeros, or random then zeros |
| Verify | **Sample** (default: start and end of the disk plus about 256 regions, around 2 GB), full read-back (doubles the time), or none |
| TRIM after overwrite | On by default for SSDs. Some USB enclosures don't pass TRIM through; the report says so when that happens |
| Format afterwards | GPT + one exFAT volume with a label you choose |

During a wipe every volume on the drive is locked and dismounted, the disk is taken offline (not persistently),
written with unbuffered write-through I/O, then brought back online.

## Command line

```
drivewipe-cli list                         drives, health, connection, protection status
drivewipe-cli smart 3 [--save]             full SMART details (and save a report)
drivewipe-cli plan 3 [options]             show what a wipe would do, without doing it
drivewipe-cli wipe 3 --confirm <SERIAL> [--method auto|sanitize|ata|overwrite]
                 [--pattern zeros|random|random+zeros] [--verify none|sample|full]
                 [--no-trim] [--no-fallback] [--init [label]]
drivewipe-cli ata-recover 3 --confirm <SERIAL>
```

Every destructive command needs the drive's serial number, as shown by `list`.

## Reports

Every wipe writes a report to `Documents\DriveWipe Reports`, for example:

```
DriveWipe sanitization report
======================================================================
Result:            SUCCESS
Method:            Overwrite (random)
NIST 800-88 level: Clear
Verification:      PASSED: 256 sampled regions (2.1 GB, incl. start and end of disk), every byte matched the written pattern.
Before/after:      PASSED: all 57 sampled regions that held data before the wipe are now different.
TRIM:              Whole-disk TRIM accepted by the drive.
...
```

followed by the drive's SMART details before and after, and a timestamped log of every step.

## Project layout

```
src/DriveWipe.Core   disk enumeration, SMART (smartctl JSON), wipe engine, ATA/SCSI passthrough, reports
src/DriveWipe.App    WinForms GUI (+ --demo and --screenshots modes)
src/DriveWipe.Cli    command-line tool
docs/screenshots     README images, regenerated with: DriveWipe.exe --screenshots docs/screenshots
```

## Status

| Tested | Not tested yet on real hardware |
|---|---|
| Drive listing, SMART and system-disk protection on internal NVMe drives | JMicron USB-NVMe bridges |
| SMART through a Realtek RTL9210 USB-NVMe reader | |
| SMART and a full wipe through a real USB-C NVMe enclosure (512 GB NVMe, ASMedia bridge, ASUS ROG ESD-S1C): overwrite, verify and before/after check passed in 47 minutes. This bridge doesn't pass TRIM through | NVMe Sanitize on an internal drive |
| ATA Enhanced Secure Erase through a USB adapter (256 GB M.2 SATA SSD in a Sabrent enclosure): erased in 9 seconds, before/after check passed | ATA Secure Erase on an internal SATA port |
| Full wipes (overwrite, verify, TRIM, before/after check, exFAT format, report) on a virtual disk, from both the GUI and the command line | |

Please try the untested paths on a drive you don't need first. Issues and pull requests are welcome.

## Disclaimer

Wiping destroys data permanently. DriveWipe confirms the serial number, re-checks the disk right before writing and
refuses system disks, but choosing the right drive is still your responsibility. Provided as-is with no warranty
(see [LICENSE](LICENSE)).
