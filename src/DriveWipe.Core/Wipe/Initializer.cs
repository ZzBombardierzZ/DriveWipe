using System.Diagnostics;

namespace DriveWipe.Core.Wipe;

/// <summary>Creates a GPT table and one exFAT volume using Windows' Storage cmdlets.</summary>
public static class Initializer
{
    public static string InitializeExFat(int diskNumber, string label)
    {
        label = new string(label.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray());
        if (label.Length == 0) label = "Wiped";
        if (label.Length > 15) label = label[..15];

        string script = $@"
$ErrorActionPreference = 'Stop'
$n = {diskNumber}
$d = Get-Disk -Number $n
if ($d.IsOffline) {{ Set-Disk -Number $n -IsOffline $false }}
if ($d.IsReadOnly) {{ Set-Disk -Number $n -IsReadOnly $false }}
$d = Get-Disk -Number $n
if ($d.PartitionStyle -ne 'RAW') {{ Clear-Disk -Number $n -RemoveData -RemoveOEM -Confirm:$false }}
Initialize-Disk -Number $n -PartitionStyle GPT
$p = New-Partition -DiskNumber $n -UseMaximumSize -AssignDriveLetter
$v = Format-Volume -Partition $p -FileSystem exFAT -NewFileSystemLabel '{label}' -Confirm:$false
'Created GPT + exFAT volume ' + $v.DriveLetter + ': ""{label}""'
";
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(180_000)) { try { p.Kill(true); } catch { } throw new TimeoutException("Partitioning took too long."); }
        if (p.ExitCode != 0) throw new IOException(stderr.Result.Trim());
        return stdout.Result.Trim();
    }
}
