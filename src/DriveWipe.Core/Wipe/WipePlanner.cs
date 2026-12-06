using DriveWipe.Core.Disks;
using DriveWipe.Core.Smart;

namespace DriveWipe.Core.Wipe;

public sealed class WipePlan
{
    public WipeMethod Method { get; init; }
    /// <summary>null when the plan can run; otherwise why it can't.</summary>
    public string? Blocked { get; init; }
    public string Summary { get; init; } = "";
    public List<string> Notes { get; init; } = new();
}

public static class WipePlanner
{
    public static bool IsAtaDrive(DiskInfo d, SmartData? s) =>
        s?.IsAta == true || d.Bus is BusType.Sata or BusType.Ata;

    public static bool IsNvmeDrive(DiskInfo d, SmartData? s) =>
        s?.IsNvme == true || d.Bus == BusType.Nvme;

    public static bool IsSsd(DiskInfo d, SmartData? s) =>
        d.Rotational == false || (d.Rotational == null && (s == null || s.IsSsd));

    public static WipePlan Plan(DiskInfo d, SmartData? s, WipeOptions o)
    {
        if (d.IsProtected)
            return new WipePlan { Blocked = $"This disk is protected: {string.Join("; ", d.ProtectionReasons)}." };

        var notes = new List<string>();
        WipeMethod method = o.Method;
        bool ssd = IsSsd(d, s);

        if (method == WipeMethod.Auto)
        {
            if (d.Bus == BusType.Nvme)
            {
                method = WipeMethod.NvmeSanitize;
            }
            else if (IsAtaDrive(d, s) && ssd)
            {
                if (s?.AtaSecurityFrozen == true)
                {
                    method = WipeMethod.Overwrite;
                    notes.Add("ATA security is frozen, so Secure Erase can't be used; overwriting instead. (Hot-plugging the drive or using a USB-SATA adapter usually unfreezes it.)");
                }
                else method = WipeMethod.AtaSecureErase;
            }
            else
            {
                method = WipeMethod.Overwrite;
                if (IsNvmeDrive(d, s) && d.IsBridged)
                    notes.Add("NVMe drive in a USB enclosure: the bridge doesn't pass NVMe Sanitize/Format through Windows, so this is an overwrite. For a Purge-level erase, put the drive in an internal M.2 slot.");
                if (!ssd)
                    notes.Add("Hard drive: a full overwrite is the standard method.");
            }
        }
        else if (method == WipeMethod.NvmeSanitize && d.Bus != BusType.Nvme)
        {
            return new WipePlan
            {
                Method = method,
                Blocked = d.IsBridged
                    ? "NVMe Sanitize only works for drives in an internal M.2/PCIe slot; this one is behind a USB bridge."
                    : "NVMe Sanitize only applies to NVMe drives.",
            };
        }
        else if (method == WipeMethod.AtaSecureErase && !IsAtaDrive(d, s))
        {
            return new WipePlan { Method = method, Blocked = "ATA Secure Erase only applies to SATA/ATA drives." };
        }

        string patternText = o.Pattern switch
        {
            OverwritePattern.Zeros => "1 pass of zeros",
            OverwritePattern.Random => "1 pass of random data",
            _ => "random pass, then zeros pass",
        };
        string overwriteText = $"overwrite every sector ({patternText})"
                               + (o.Verify != VerifyMode.None ? $", {o.Verify.ToString().ToLowerInvariant()} verify" : "")
                               + (o.TrimAfterOverwrite && ssd ? ", then TRIM the whole drive" : "");

        string summary = method switch
        {
            WipeMethod.NvmeSanitize => "NVMe Sanitize (crypto erase, else block erase): the drive erases all cells itself, including spare area. NIST 800-88 Purge."
                                       + (o.FallbackToOverwrite ? $" If refused: {overwriteText}." : ""),
            WipeMethod.AtaSecureErase => "ATA Secure Erase (enhanced if supported): the drive erases itself, including spare area. NIST 800-88 Purge."
                                         + (o.FallbackToOverwrite ? $" If unavailable: {overwriteText}." : ""),
            _ => $"{char.ToUpper(overwriteText[0])}{overwriteText[1..]}. NIST 800-88 Clear.",
        };

        if (o.InitializeAfter) notes.Add($"Afterwards: GPT partition table + one exFAT volume labelled \"{o.VolumeLabel}\".");
        return new WipePlan { Method = method, Summary = summary, Notes = notes };
    }
}
