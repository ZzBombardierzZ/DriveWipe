using DriveWipe.Core;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Reports;
using DriveWipe.Core.Smart;
using DriveWipe.Core.Wipe;
using DriveWipe.Core.Wipe.Ata;

const string Usage = """
drivewipe-cli - list drives, read SMART health, securely wipe drives (incl. USB-C NVMe enclosures)

  drivewipe-cli list                        List drives with health summary
  drivewipe-cli smart <disk#> [--save]      Full SMART/health details (--save writes a report)
  drivewipe-cli plan <disk#> [options]      Show what a wipe would do, without doing it
  drivewipe-cli wipe <disk#> --confirm <SERIAL> [options]
  drivewipe-cli ata-recover <disk#> --confirm <SERIAL>
                                        Remove the temporary ATA password an interrupted erase left behind

Wipe options:
  --method auto|sanitize|ata|overwrite  (default auto)
  --pattern zeros|random|random+zeros   (default random)
  --verify none|sample|full             (default sample)
  --no-trim                             Don't TRIM after overwriting
  --no-fallback                         Fail instead of overwriting when secure erase isn't possible
  --init [label]                        Afterwards create GPT + one exFAT volume

<SERIAL> is the serial number shown by 'list' (case and separators ignored).
Disks holding Windows, boot files, page files or this program are always refused.
""";

if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return 0; }

try
{
    return args[0].ToLowerInvariant() switch
    {
        "list" => await List(),
        "smart" => await Smart(args),
        "plan" => await PlanCmd(args),
        "wipe" => await Wipe(args),
        "ata-recover" => await AtaRecover(args),
        _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
    };
}
catch (Exception ex)
{
    return Fail(ex.Message);
}

static int Fail(string msg)
{
    Console.Error.WriteLine(msg);
    return 1;
}

static async Task<int> List()
{
    var disks = DiskEnumerator.GetDisks();
    var smart = await Task.WhenAll(disks.Select(d => SmartReader.ReadAsync(d)));
    Console.WriteLine($"{"#",-3} {"Model",-32} {"Serial",-22} {"Size",-9} {"Connection",-34} {"Health",-8} {"Life",-5} {"Temp",-5} Notes");
    for (int i = 0; i < disks.Count; i++)
    {
        var d = disks[i];
        var s = smart[i];
        string conn = d.BusLabel + (d.IsBridged && s.Available ? $" ({s.BridgeDescription})" : "");
        Console.WriteLine($"{d.Number,-3} {Trunc(s.Available ? s.Model : d.Model, 32),-32} {Trunc(SerialOf(d, s), 22),-22} {Format.Bytes(d.SizeBytes),-9} {Trunc(conn, 34),-34} " +
                          $"{(s.Available ? s.Verdict.ToString() : "n/a"),-8} {(s.LifeRemainingPercent is int l ? l + "%" : "-"),-5} {(s.TemperatureC is int t ? t + "C" : "-"),-5} " +
                          $"{(d.IsProtected ? "PROTECTED: " + string.Join("; ", d.ProtectionReasons) : string.Join(" ", d.MountPoints))}");
        if (!s.Available && s.Error != null) Console.WriteLine($"    SMART: {s.Error}");
    }
    return 0;
}

static async Task<int> Smart(string[] args)
{
    var (d, s) = await Load(args);
    Console.WriteLine(ReportWriter.HealthText(d, s));
    if (args.Contains("--save")) Console.WriteLine($"Saved: {ReportWriter.SaveHealthReport(d, s)}");
    return 0;
}

static async Task<int> PlanCmd(string[] args)
{
    var (d, s) = await Load(args);
    var opt = ParseOptions(args);
    var plan = WipePlanner.Plan(d, s, opt);
    Console.WriteLine(d);
    if (plan.Blocked != null) { Console.WriteLine($"BLOCKED: {plan.Blocked}"); return 1; }
    Console.WriteLine($"Would run: {plan.Summary}");
    foreach (var n in plan.Notes) Console.WriteLine($"  note: {n}");
    return 0;
}

static async Task<int> Wipe(string[] args)
{
    var (d, s) = await Load(args);
    var opt = ParseOptions(args);
    RequireConfirm(args, d, s);

    var plan = WipePlanner.Plan(d, s, opt);
    if (plan.Blocked != null) return Fail($"BLOCKED: {plan.Blocked}");

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.WriteLine("\nCancelling..."); };

    string lastPhase = "";
    var progress = new SyncProgress<WipeProgress>(p =>
    {
        if (p.Phase != lastPhase && lastPhase != "") Console.WriteLine();
        lastPhase = p.Phase;
        string line = p.Fraction is double f
            ? $"\r{p.Phase}: {f * 100,5:0.0}%  {Format.Bytes(p.BytesDone)}/{Format.Bytes(p.BytesTotal)}  {Format.Rate(p.BytesPerSecond)}  ETA {(p.Eta is TimeSpan e ? Format.Duration(e) : "-")}   "
            : $"\r{p.Phase}: {Format.Duration(p.Elapsed)} elapsed   ";
        Console.Write(line);
    });

    var result = await Task.Run(() => WipeEngine.Run(d, s, opt, progress, msg => { Console.WriteLine(); Console.WriteLine(msg); }, cts.Token));
    Console.WriteLine();

    var after = s.Available ? await SmartReader.ReadAsync(d) : null;
    var report = ReportWriter.SaveWipeReport(d, s, after, opt, result);
    Console.WriteLine($"Report: {report}");
    return result.Success ? 0 : 2;
}

static async Task<int> AtaRecover(string[] args)
{
    var (d, s) = await Load(args);
    RequireConfirm(args, d, s);
    if (d.IsProtected) return Fail($"Disk is protected: {string.Join("; ", d.ProtectionReasons)}");
    using var t = AtaTransport.ForDisk(d.Number, d.IsBridged);
    var (ok, detail) = AtaSecurity.Recover(t);
    Console.WriteLine(detail);
    return ok ? 0 : 2;
}

static async Task<(DiskInfo, SmartData)> Load(string[] args)
{
    if (args.Length < 2 || !int.TryParse(args[1], out int n)) throw new ArgumentException("Give a disk number (see 'drivewipe-cli list').");
    var d = DiskEnumerator.GetDisk(n) ?? throw new ArgumentException($"Disk {n} not found.");
    var s = await SmartReader.ReadAsync(d);
    return (d, s);
}

static void RequireConfirm(string[] args, DiskInfo d, SmartData s)
{
    string expected = SerialOf(d, s);
    string? given = Opt(args, "--confirm");
    if (given == null) throw new ArgumentException($"Add --confirm {expected} to confirm you mean {d}.");
    if (Format.NormalizeSerial(given) != Format.NormalizeSerial(expected))
        throw new ArgumentException($"--confirm '{given}' doesn't match disk {d.Number}'s serial '{expected}'. Nothing was done.");
}

static string SerialOf(DiskInfo d, SmartData s)
{
    var serial = s.Available && s.Serial.Length > 0 ? s.Serial : d.WindowsSerial;
    return serial.Length > 0 ? serial : $"DISK{d.Number}";
}

static WipeOptions ParseOptions(string[] args)
{
    var o = new WipeOptions();
    switch (Opt(args, "--method")?.ToLowerInvariant())
    {
        case null or "auto": break;
        case "sanitize": o.Method = WipeMethod.NvmeSanitize; break;
        case "ata": o.Method = WipeMethod.AtaSecureErase; break;
        case "overwrite": o.Method = WipeMethod.Overwrite; break;
        case var m: throw new ArgumentException($"Unknown --method '{m}'.");
    }
    switch (Opt(args, "--pattern")?.ToLowerInvariant())
    {
        case null or "random": break;
        case "zeros": o.Pattern = OverwritePattern.Zeros; break;
        case "random+zeros": o.Pattern = OverwritePattern.RandomThenZeros; break;
        case var p: throw new ArgumentException($"Unknown --pattern '{p}'.");
    }
    switch (Opt(args, "--verify")?.ToLowerInvariant())
    {
        case null or "sample": break;
        case "none": o.Verify = VerifyMode.None; break;
        case "full": o.Verify = VerifyMode.Full; break;
        case var v: throw new ArgumentException($"Unknown --verify '{v}'.");
    }
    if (args.Contains("--no-trim")) o.TrimAfterOverwrite = false;
    if (args.Contains("--no-fallback")) o.FallbackToOverwrite = false;
    int init = Array.IndexOf(args, "--init");
    if (init >= 0)
    {
        o.InitializeAfter = true;
        if (init + 1 < args.Length && !args[init + 1].StartsWith("--")) o.VolumeLabel = args[init + 1];
    }
    return o;
}

static string? Opt(string[] args, string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

/// <summary>IProgress that runs inline (Progress&lt;T&gt; would post to the thread pool and reorder console output).</summary>
sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    readonly object _gate = new();
    public void Report(T value) { lock (_gate) handler(value); }
}
