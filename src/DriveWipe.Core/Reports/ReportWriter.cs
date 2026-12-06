using System.Text;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Smart;
using DriveWipe.Core.Wipe;

namespace DriveWipe.Core.Reports;

public static class ReportWriter
{
    public static string ReportsFolder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DriveWipe Reports");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string HealthText(DiskInfo d, SmartData? s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Disk {d.Number}: {(s?.Model is { Length: > 0 } m ? m : d.Model)}");
        sb.AppendLine($"  Serial:        {(s?.Serial is { Length: > 0 } ser ? ser : d.WindowsSerial)}");
        if (s?.Firmware is { Length: > 0 } fw) sb.AppendLine($"  Firmware:      {fw}");
        sb.AppendLine($"  Capacity:      {Format.Bytes(d.SizeBytes)} ({d.SizeBytes:N0} bytes)");
        sb.AppendLine($"  Connection:    {d.BusLabel}{(s is { Available: true } && d.IsBridged ? $" via {s.BridgeDescription}" : "")}");
        sb.AppendLine($"  Type:          {DriveType(d, s)}");
        if (d.MountPoints.Count > 0) sb.AppendLine($"  Volumes:       {string.Join(", ", d.MountPoints)}");
        if (d.IsProtected) sb.AppendLine($"  PROTECTED:     {string.Join("; ", d.ProtectionReasons)}");
        sb.AppendLine();

        if (s == null) { sb.AppendLine("SMART: not read yet."); return sb.ToString(); }
        if (!s.Available) { sb.AppendLine($"SMART: unavailable. {s.Error}"); return sb.ToString(); }

        sb.AppendLine($"HEALTH: {VerdictText(s.Verdict)}");
        foreach (var f in s.Findings) sb.AppendLine($"  ! {f}");
        if (s.Findings.Count == 0 && s.Verdict == HealthVerdict.Good) sb.AppendLine("  No problems reported.");
        sb.AppendLine();
        if (s.Passed != null) sb.AppendLine($"  SMART self-assessment:  {(s.Passed.Value ? "PASSED" : "FAILED")}");
        if (s.LifeRemainingPercent != null) sb.AppendLine($"  Life remaining:         {s.LifeRemainingPercent}%");
        if (s.TemperatureC != null) sb.AppendLine($"  Temperature:            {s.TemperatureC} °C");
        if (s.PowerOnHours != null) sb.AppendLine($"  Power-on time:          {s.PowerOnHours:N0} h ({s.PowerOnHours / 24.0:N0} days)");
        if (s.PowerCycles != null) sb.AppendLine($"  Power cycles:           {s.PowerCycles:N0}");
        if (s.BytesWritten != null) sb.AppendLine($"  Data written:           {Format.Bytes(s.BytesWritten.Value)}");
        if (s.BytesRead != null) sb.AppendLine($"  Data read:              {Format.Bytes(s.BytesRead.Value)}");
        if (s.IsNvme)
        {
            if (s.AvailableSpare != null) sb.AppendLine($"  Spare blocks:           {s.AvailableSpare}% (threshold {s.AvailableSpareThreshold}%)");
            if (s.PercentageUsed != null) sb.AppendLine($"  Endurance used:         {s.PercentageUsed}%");
            if (s.MediaErrors != null) sb.AppendLine($"  Media errors:           {s.MediaErrors:N0}");
            if (s.CriticalWarning != null) sb.AppendLine($"  Critical warning:       0x{s.CriticalWarning:X2}");
            if (s.UnsafeShutdowns != null) sb.AppendLine($"  Unsafe shutdowns:       {s.UnsafeShutdowns:N0}");
            if (s.ErrorLogEntries != null) sb.AppendLine($"  Error log entries:      {s.ErrorLogEntries:N0} (usually harmless host/driver events)");
        }
        if (s.IsAta)
        {
            if (s.Reallocated != null) sb.AppendLine($"  Reallocated sectors:    {s.Reallocated:N0}");
            if (s.PendingSectors != null) sb.AppendLine($"  Pending sectors:        {s.PendingSectors:N0}");
            if (s.Uncorrectable != null) sb.AppendLine($"  Uncorrectable sectors:  {s.Uncorrectable:N0}");
            if (s.AtaSecurityText != null) sb.AppendLine($"  ATA security:           {s.AtaSecurityText}");
        }
        if (s.Attributes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("  ID  Attribute                       Value Worst Thresh  Raw");
            foreach (var a in s.Attributes)
                sb.AppendLine($"  {a.Id,3} {Trunc(a.Name, 30),-30} {a.Value,5} {a.Worst,5} {a.Threshold,6}  {a.RawString}{(a.WhenFailed.Length > 0 ? $"  [FAILED {a.WhenFailed}]" : "")}");
        }
        return sb.ToString();
    }

    public static string DriveType(DiskInfo d, SmartData? s)
    {
        if (s is { Available: true })
        {
            if (s.IsNvme) return "NVMe SSD";
            if (s.IsAta) return s.RotationRate is > 0 ? $"SATA hard drive ({s.RotationRate} rpm)" : "SATA SSD";
        }
        if (d.Bus == BusType.Nvme) return "NVMe SSD";
        if (d.IsVirtual) return "Virtual disk";
        return d.Rotational switch { true => "Hard drive", false => "SSD", _ => "Unknown" };
    }

    public static string VerdictText(HealthVerdict v) => v switch
    {
        HealthVerdict.Good => "GOOD",
        HealthVerdict.Caution => "CAUTION",
        HealthVerdict.Bad => "BAD - replace / don't reuse for important data",
        _ => "UNKNOWN",
    };

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];

    static string FileStem(DiskInfo d, SmartData? s, string kind)
    {
        string model = s?.Model is { Length: > 0 } m ? m : d.Model;
        string serial = s?.Serial is { Length: > 0 } ser ? ser : d.WindowsSerial is { Length: > 0 } ws ? ws : $"disk{d.Number}";
        string stem = $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{kind}_{model}_{serial}";
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return stem.Replace(' ', '_');
    }

    public static string SaveHealthReport(DiskInfo d, SmartData? s)
    {
        var path = Path.Combine(ReportsFolder, FileStem(d, s, "health") + ".txt");
        var sb = new StringBuilder();
        sb.AppendLine("DriveWipe health report");
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}  on {Environment.MachineName}");
        sb.AppendLine(new string('=', 70));
        sb.Append(HealthText(d, s));
        File.WriteAllText(path, sb.ToString());
        if (s?.RawJson is { Length: > 0 } json) File.WriteAllText(Path.ChangeExtension(path, ".smartctl.json"), json);
        return path;
    }

    public static string SaveWipeReport(DiskInfo d, SmartData? before, SmartData? after, WipeOptions opt, WipeResult r)
    {
        var path = Path.Combine(ReportsFolder, FileStem(d, after ?? before, "wipe") + ".txt");
        var sb = new StringBuilder();
        sb.AppendLine("DriveWipe sanitization report");
        sb.AppendLine(new string('=', 70));
        sb.AppendLine($"Result:            {(r.Success ? "SUCCESS" : r.Cancelled ? "CANCELLED (drive partly wiped)" : "FAILED")}");
        sb.AppendLine($"Method:            {r.MethodUsed}");
        sb.AppendLine($"NIST 800-88 level: {r.SanitizationLevel}");
        sb.AppendLine($"Started:           {r.Started:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Finished:          {r.Finished:yyyy-MM-dd HH:mm:ss} ({Format.Duration(r.Duration)})");
        sb.AppendLine($"Computer:          {Environment.MachineName}  (user {Environment.UserName})");
        if (r.Error != null) sb.AppendLine($"Error:             {r.Error}");
        if (r.VerifySummary != null) sb.AppendLine($"Verification:      {r.VerifySummary}");
        if (r.ChangeCheckSummary != null) sb.AppendLine($"Before/after:      {r.ChangeCheckSummary}");
        if (r.TrimSummary != null) sb.AppendLine($"TRIM:              {r.TrimSummary}");
        sb.AppendLine($"Options:           method={opt.Method}, pattern={opt.Pattern}, verify={opt.Verify}, trim={opt.TrimAfterOverwrite}, fallback={opt.FallbackToOverwrite}, initialize={opt.InitializeAfter}");
        sb.AppendLine();
        sb.AppendLine("DRIVE (before wipe)");
        sb.AppendLine(new string('-', 70));
        sb.Append(HealthText(d, before));
        if (after != null)
        {
            sb.AppendLine();
            sb.AppendLine("DRIVE (after wipe)");
            sb.AppendLine(new string('-', 70));
            sb.Append(HealthText(d, after));
        }
        sb.AppendLine();
        sb.AppendLine("LOG");
        sb.AppendLine(new string('-', 70));
        lock (r.Steps) foreach (var s in r.Steps) sb.AppendLine(s.ToString());
        File.WriteAllText(path, sb.ToString());
        return path;
    }
}
