namespace DriveWipe.Core.Wipe;

public enum WipeMethod
{
    /// <summary>Pick the strongest method the drive and connection support, falling back to overwrite.</summary>
    Auto,
    /// <summary>NVMe Sanitize via Windows' stornvme driver. Internal NVMe only.</summary>
    NvmeSanitize,
    /// <summary>ATA SECURITY ERASE UNIT. SATA drives, internal or in a USB-SATA enclosure.</summary>
    AtaSecureErase,
    /// <summary>Write every sector. Works through any enclosure.</summary>
    Overwrite,
}

public enum OverwritePattern { Zeros, Random, RandomThenZeros }

public enum VerifyMode { None, Sample, Full }

public sealed class WipeOptions
{
    public WipeMethod Method { get; set; } = WipeMethod.Auto;
    public OverwritePattern Pattern { get; set; } = OverwritePattern.Random;
    public VerifyMode Verify { get; set; } = VerifyMode.Sample;
    /// <summary>After an overwrite, tell the SSD every block is free (helps it clear spare/over-provisioned area).</summary>
    public bool TrimAfterOverwrite { get; set; } = true;
    /// <summary>If the chosen secure-erase command fails or isn't available, overwrite instead of stopping.</summary>
    public bool FallbackToOverwrite { get; set; } = true;
    /// <summary>After wiping, create a GPT partition table and one exFAT volume so the drive is ready to use.</summary>
    public bool InitializeAfter { get; set; }
    public string VolumeLabel { get; set; } = "Wiped";
}

public sealed class WipeProgress
{
    public string Phase { get; init; } = "";
    /// <summary>0..1 for this phase, or null when the drive gives no progress (secure erase).</summary>
    public double? Fraction { get; init; }
    public long BytesDone { get; init; }
    public long BytesTotal { get; init; }
    public double BytesPerSecond { get; init; }
    public TimeSpan? Eta { get; init; }
    public TimeSpan Elapsed { get; init; }
}

public sealed class WipeStep
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Text { get; init; } = "";
    public bool IsError { get; init; }
    public override string ToString() => $"{Time:HH:mm:ss}  {(IsError ? "ERROR: " : "")}{Text}";
}

public sealed class WipeResult
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public string MethodUsed { get; set; } = "";
    /// <summary>NIST SP 800-88 terms: "Purge" (drive's own erase) or "Clear" (overwrite).</summary>
    public string SanitizationLevel { get; set; } = "";
    public string? Error { get; set; }
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public TimeSpan Duration => Finished - Started;
    public List<WipeStep> Steps { get; } = new();

    public string? VerifySummary { get; set; }
    public bool? VerifyPassed { get; set; }
    public string? TrimSummary { get; set; }
    public string? ChangeCheckSummary { get; set; }
    public bool? ChangeCheckPassed { get; set; }
    public ulong? RandomSeed { get; set; }
}
