namespace DriveWipe.Core.Smart;

public enum HealthVerdict { Unknown, Good, Caution, Bad }

public sealed class AtaAttribute
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int Value { get; init; }
    public int Worst { get; init; }
    public int Threshold { get; init; }
    public long Raw { get; init; }
    public string RawString { get; init; } = "";
    public string WhenFailed { get; init; } = "";
}

public sealed class SmartData
{
    public bool Available { get; set; }
    public string? Error { get; set; }

    /// <summary>The smartctl -d type that worked (nvme, sat, sntrealtek, sntjmicron, sntasmedia...).</summary>
    public string DeviceType { get; set; } = "";
    /// <summary>"NVMe", "ATA" or "SCSI".</summary>
    public string Protocol { get; set; } = "";

    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public long CapacityBytes { get; set; }

    public bool? Passed { get; set; }
    public int? TemperatureC { get; set; }
    public long? PowerOnHours { get; set; }
    public long? PowerCycles { get; set; }
    /// <summary>Estimated life remaining, 0-100.</summary>
    public int? LifeRemainingPercent { get; set; }
    public long? BytesWritten { get; set; }
    public long? BytesRead { get; set; }

    // NVMe
    public int? CriticalWarning { get; set; }
    public int? AvailableSpare { get; set; }
    public int? AvailableSpareThreshold { get; set; }
    public int? PercentageUsed { get; set; }
    public long? MediaErrors { get; set; }
    public long? UnsafeShutdowns { get; set; }
    public long? ErrorLogEntries { get; set; }
    public bool? NvmeFormatSupported { get; set; }
    public bool? NvmeSecuritySendReceive { get; set; }

    // ATA
    public List<AtaAttribute> Attributes { get; } = new();
    public long? Reallocated { get; set; }
    public long? PendingSectors { get; set; }
    public long? Uncorrectable { get; set; }
    public bool? AtaSecuritySupported { get; set; }
    public bool? AtaSecurityEnabled { get; set; }
    public bool? AtaSecurityFrozen { get; set; }
    public string? AtaSecurityText { get; set; }
    public int? RotationRate { get; set; }

    public HealthVerdict Verdict { get; set; } = HealthVerdict.Unknown;
    public List<string> Findings { get; } = new();

    public string RawJson { get; set; } = "";

    public bool IsNvme => Protocol.Equals("NVMe", StringComparison.OrdinalIgnoreCase);
    public bool IsAta => Protocol.Equals("ATA", StringComparison.OrdinalIgnoreCase);
    public bool IsSsd => IsNvme || RotationRate is null or 0;

    /// <summary>Human description of the USB bridge chip, derived from which smartctl passthrough worked.</summary>
    public string BridgeDescription => DeviceType switch
    {
        "sntrealtek" => "Realtek RTL9210/9220 USB-NVMe bridge",
        "sntjmicron" => "JMicron JMS583/586 USB-NVMe bridge",
        "sntasmedia" => "ASMedia ASM236x USB-NVMe bridge",
        "sat" or "sat,12" or "sat,16" => "USB-SATA bridge (SAT passthrough)",
        "nvme" => "Direct NVMe",
        "ata" => "Direct ATA/SATA",
        _ => DeviceType,
    };
}
