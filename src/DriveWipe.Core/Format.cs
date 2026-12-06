namespace DriveWipe.Core;

public static class Format
{
    /// <summary>Decimal units, like drive makers use (2 TB drive shows as 2.0 TB).</summary>
    public static string Bytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB", "PB" };
        double v = bytes;
        int u = 0;
        while (v >= 1000 && u < units.Length - 1) { v /= 1000; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.0} {units[u]}";
    }

    public static string Rate(double bytesPerSecond) => bytesPerSecond <= 0 ? "-" : $"{Bytes((long)bytesPerSecond)}/s";

    public static string Duration(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return $"{t.Seconds}s";
    }

    /// <summary>Uppercase, no whitespace/separators: used to compare typed serial numbers.</summary>
    public static string NormalizeSerial(string? s) =>
        new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
