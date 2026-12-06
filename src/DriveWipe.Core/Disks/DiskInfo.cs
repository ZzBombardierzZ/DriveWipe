namespace DriveWipe.Core.Disks;

/// <summary>Windows STORAGE_BUS_TYPE values we care about.</summary>
public enum BusType
{
    Unknown = 0, Scsi = 1, Atapi = 2, Ata = 3, Ieee1394 = 4, Ssa = 5, Fibre = 6, Usb = 7, RAID = 8,
    iScsi = 9, Sas = 10, Sata = 11, Sd = 12, Mmc = 13, Virtual = 14, FileBackedVirtual = 15,
    Spaces = 16, Nvme = 17, SCM = 18, Ufs = 19,
}

public sealed class DiskInfo
{
    public int Number { get; init; }
    public string Vendor { get; init; } = "";
    public string Product { get; init; } = "";
    public string Revision { get; init; } = "";
    /// <summary>Serial as Windows reports it. Through a USB bridge this is often the bridge's serial, not the drive's.</summary>
    public string WindowsSerial { get; init; } = "";
    public BusType Bus { get; init; }
    public bool Removable { get; init; }
    public long SizeBytes { get; init; }
    public int BytesPerSector { get; init; } = 512;
    /// <summary>null = Windows didn't say.</summary>
    public bool? Rotational { get; init; }
    public bool? TrimEnabled { get; init; }
    public bool IsOffline { get; init; }
    public List<string> MountPoints { get; init; } = new();
    public List<string> VolumeGuids { get; init; } = new();

    /// <summary>Non-empty = this disk must never be wiped (holds Windows, boot files, page file, or this program).</summary>
    public List<string> ProtectionReasons { get; init; } = new();
    public bool IsProtected => ProtectionReasons.Count > 0;

    public string Model => string.IsNullOrWhiteSpace(Vendor) || Product.StartsWith(Vendor, StringComparison.OrdinalIgnoreCase)
        ? Product
        : $"{Vendor} {Product}".Trim();

    public bool IsBridged => Bus is BusType.Usb or BusType.Scsi or BusType.Ieee1394;
    public bool IsVirtual => Bus is BusType.Virtual or BusType.FileBackedVirtual;

    public string DevicePath => Native.Win32.PhysicalDrivePath(Number);

    public string BusLabel => Bus switch
    {
        BusType.Nvme => "NVMe (internal)",
        BusType.Sata => "SATA (internal)",
        BusType.Ata => "ATA (internal)",
        BusType.Usb => "USB",
        BusType.Scsi => "SCSI/UAS",
        BusType.Sas => "SAS",
        BusType.Virtual or BusType.FileBackedVirtual => "Virtual disk",
        BusType.Sd => "SD card",
        BusType.Mmc => "MMC",
        _ => Bus.ToString(),
    };

    public override string ToString() => $"Disk {Number}: {Model} ({Format.Bytes(SizeBytes)}, {BusLabel})";
}
