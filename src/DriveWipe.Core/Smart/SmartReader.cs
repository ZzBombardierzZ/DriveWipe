using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DriveWipe.Core.Disks;

namespace DriveWipe.Core.Smart;

/// <summary>Reads SMART/health data by running smartctl (smartmontools) with JSON output.</summary>
public static class SmartReader
{
    static readonly ConcurrentDictionary<string, string> WorkingTypeCache = new();

    /// <summary>Passthrough types to probe, in order, for drives behind a USB bridge.</summary>
    static readonly string[] BridgeTypes = { "", "sntrealtek", "sntjmicron", "sntasmedia", "sat", "sat,12" };

    public static string? FindSmartctl()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "smartctl.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "smartmontools", "bin", "smartctl.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "smartmontools", "bin", "smartctl.exe"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim(), "smartctl.exe")); } catch { }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<SmartData> ReadAsync(DiskInfo disk, CancellationToken ct = default)
    {
        var exe = FindSmartctl();
        if (exe == null)
            return new SmartData { Error = "smartctl not found. Install smartmontools (winget install smartmontools.smartmontools)." };

        string dev = $"/dev/pd{disk.Number}";
        string cacheKey = $"{disk.Number}|{disk.WindowsSerial}|{disk.SizeBytes}";

        IEnumerable<string> types = disk.IsBridged ? BridgeTypes : new[] { "" };
        if (WorkingTypeCache.TryGetValue(cacheKey, out var known))
            types = new[] { known }.Concat(types.Where(t => t != known));

        SmartData? best = null;
        foreach (var t in types)
        {
            var data = await RunOnceAsync(exe, dev, t, ct);
            if (data.Available && HasHealthData(data))
            {
                WorkingTypeCache[cacheKey] = t;
                return data;
            }
            // Keep the most informative partial result for the error message.
            if (best == null || (data.Available && !best.Available)) best = data;
        }
        best ??= new SmartData();
        if (!best.Available || !HasHealthData(best))
        {
            best.Error ??= disk.IsBridged
                ? "The USB enclosure did not pass SMART data through (unsupported bridge chip)."
                : "No SMART data returned.";
        }
        return best;
    }

    static bool HasHealthData(SmartData d) => d.Passed != null || d.PercentageUsed != null || d.Attributes.Count > 0;

    static async Task<SmartData> RunOnceAsync(string exe, string dev, string type, CancellationToken ct)
    {
        var args = new List<string> { "-a", "-j" };
        if (type.Length > 0) { args.Add("-d"); args.Add(type); }
        args.Add(dev);

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        string json;
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return new SmartData { Error = $"smartctl timed out ({(type == "" ? "auto" : type)})." };
            }
            json = await stdout;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SmartData { Error = $"Could not run smartctl: {ex.Message}" };
        }

        try { return Parse(json, type); }
        catch (Exception ex) { return new SmartData { Error = $"Could not parse smartctl output: {ex.Message}", RawJson = json }; }
    }

    public static SmartData Parse(string json, string requestedType = "")
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("not an object");
        var d = new SmartData { RawJson = json };

        int exit = root["smartctl"]?["exit_status"]?.GetValue<int>() ?? 0;
        var messages = root["smartctl"]?["messages"] as JsonArray;
        string? firstError = messages?.Select(m => m?["string"]?.GetValue<string>()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

        d.DeviceType = root["device"]?["type"]?.GetValue<string>() ?? requestedType;
        d.Protocol = root["device"]?["protocol"]?.GetValue<string>() ?? "";
        d.Model = (root["model_name"] ?? root["scsi_model_name"])?.GetValue<string>() ?? "";
        d.Serial = root["serial_number"]?.GetValue<string>() ?? "";
        d.Firmware = root["firmware_version"]?.GetValue<string>() ?? "";
        d.CapacityBytes = Long(root["user_capacity"]?["bytes"]) ?? 0;

        // exit bits 0/1 = command line / open failure: nothing useful came back.
        if ((exit & 0x3) != 0 || (d.Model == "" && d.Serial == ""))
        {
            d.Available = false;
            d.Error = firstError ?? $"smartctl exit status {exit}";
            return d;
        }

        d.Available = true;
        d.Passed = root["smart_status"]?["passed"]?.GetValue<bool>();
        d.TemperatureC = Int(root["temperature"]?["current"]);
        d.PowerOnHours = Long(root["power_on_time"]?["hours"]);
        d.PowerCycles = Long(root["power_cycle_count"]);
        d.RotationRate = Int(root["rotation_rate"]);

        int? enduranceUsed = Int(root["endurance_used"]?["current_percent"]);

        if (root["nvme_smart_health_information_log"] is JsonObject n)
        {
            d.CriticalWarning = Int(n["critical_warning"]);
            d.TemperatureC ??= Int(n["temperature"]);
            d.AvailableSpare = Int(n["available_spare"]);
            d.AvailableSpareThreshold = Int(n["available_spare_threshold"]);
            d.PercentageUsed = Int(n["percentage_used"]);
            d.MediaErrors = Long(n["media_errors"]);
            d.UnsafeShutdowns = Long(n["unsafe_shutdowns"]);
            d.ErrorLogEntries = Long(n["num_err_log_entries"]);
            d.PowerOnHours ??= Long(n["power_on_hours"]);
            d.PowerCycles ??= Long(n["power_cycles"]);
            // NVMe data units are 1000 x 512 bytes
            if (Long(n["data_units_written"]) is long w) d.BytesWritten = w * 512_000;
            if (Long(n["data_units_read"]) is long r) d.BytesRead = r * 512_000;
            enduranceUsed ??= d.PercentageUsed;
        }
        if (root["nvme_optional_admin_commands"] is JsonObject oacs)
        {
            d.NvmeFormatSupported = oacs["format_nvm"]?.GetValue<bool>();
            d.NvmeSecuritySendReceive = oacs["security_send_receive"]?.GetValue<bool>();
        }

        if (root["ata_smart_attributes"]?["table"] is JsonArray table)
        {
            foreach (var a in table.OfType<JsonObject>())
            {
                d.Attributes.Add(new AtaAttribute
                {
                    Id = Int(a["id"]) ?? 0,
                    Name = a["name"]?.GetValue<string>() ?? "",
                    Value = Int(a["value"]) ?? 0,
                    Worst = Int(a["worst"]) ?? 0,
                    Threshold = Int(a["thresh"]) ?? 0,
                    Raw = Long(a["raw"]?["value"]) ?? 0,
                    RawString = a["raw"]?["string"]?.GetValue<string>() ?? "",
                    WhenFailed = a["when_failed"]?.GetValue<string>() ?? "",
                });
            }
            long? Raw(int id) => d.Attributes.FirstOrDefault(x => x.Id == id)?.Raw;
            d.Reallocated = Raw(5);
            d.PendingSectors = Raw(197);
            d.Uncorrectable = Raw(198);
            d.PowerOnHours ??= Raw(9);
            d.TemperatureC ??= (int?)(Raw(194) & 0xFF);

            if (enduranceUsed == null)
            {
                // Normalized "life left" attributes used by the common SSD vendors.
                foreach (var id in new[] { 231, 233, 202, 169, 177 })
                {
                    var attr = d.Attributes.FirstOrDefault(x => x.Id == id);
                    if (attr != null && attr.Value is > 0 and <= 100) { d.LifeRemainingPercent = attr.Value; break; }
                }
            }
            var lbas = d.Attributes.FirstOrDefault(x => x.Id == 241 && x.Name.Contains("LBA", StringComparison.OrdinalIgnoreCase));
            if (lbas != null) d.BytesWritten = lbas.Raw * 512;
        }

        if (root["ata_security"] is JsonObject sec)
        {
            d.AtaSecuritySupported = true;
            d.AtaSecurityEnabled = sec["enabled"]?.GetValue<bool>();
            d.AtaSecurityFrozen = sec["frozen"]?.GetValue<bool>();
            d.AtaSecurityText = sec["string"]?.GetValue<string>();
        }

        if (enduranceUsed != null) d.LifeRemainingPercent = Math.Clamp(100 - enduranceUsed.Value, 0, 100);

        Assess(d);
        return d;
    }

    static void Assess(SmartData d)
    {
        var v = HealthVerdict.Good;
        void Flag(HealthVerdict level, string text)
        {
            d.Findings.Add(text);
            if (level > v) v = level;
        }

        if (d.Passed == false) Flag(HealthVerdict.Bad, "Drive reports overall SMART health check FAILED.");

        if (d.IsNvme)
        {
            if (d.CriticalWarning is int cw && cw != 0)
            {
                var bits = new List<string>();
                if ((cw & 0x01) != 0) bits.Add("spare space below threshold");
                if ((cw & 0x02) != 0) bits.Add("temperature out of range");
                if ((cw & 0x04) != 0) bits.Add("reliability degraded");
                if ((cw & 0x08) != 0) bits.Add("media is read-only");
                if ((cw & 0x10) != 0) bits.Add("volatile backup failed");
                Flag(HealthVerdict.Bad, $"NVMe critical warning 0x{cw:X2}: {string.Join(", ", bits)}.");
            }
            if (d.AvailableSpare is int s && d.AvailableSpareThreshold is int t && s < t)
                Flag(HealthVerdict.Bad, $"Spare blocks {s}% are below the {t}% threshold.");
            if (d.MediaErrors is long me && me > 0)
                Flag(HealthVerdict.Caution, $"{me:N0} media/data-integrity errors recorded.");
            if (d.PercentageUsed is int pu && pu >= 100)
                Flag(HealthVerdict.Caution, $"Rated write endurance used up ({pu}%). The drive may keep working, but it's past its rated life.");
            else if (d.PercentageUsed is int pu2 && pu2 >= 90)
                Flag(HealthVerdict.Caution, $"{pu2}% of rated write endurance used.");
        }

        if (d.Attributes.Count > 0)
        {
            foreach (var a in d.Attributes.Where(a => a.WhenFailed == "now"))
                Flag(HealthVerdict.Bad, $"Attribute {a.Id} {a.Name} is FAILING now (value {a.Value} <= threshold {a.Threshold}).");
            foreach (var a in d.Attributes.Where(a => a.WhenFailed == "past"))
                Flag(HealthVerdict.Caution, $"Attribute {a.Id} {a.Name} failed in the past.");

            void Count(long? n, string what)
            {
                if (n is not long c || c <= 0) return;
                Flag(c > 100 ? HealthVerdict.Bad : HealthVerdict.Caution, $"{c:N0} {what}.");
            }
            Count(d.Reallocated, "reallocated sectors");
            Count(d.PendingSectors, "pending (unstable) sectors");
            Count(d.Uncorrectable, "offline uncorrectable sectors");
        }

        if (d.LifeRemainingPercent is int life && life <= 10 && !d.IsNvme)
            Flag(HealthVerdict.Caution, $"Only {life}% estimated life remaining.");
        if (d.TemperatureC is int temp && temp >= 70)
            Flag(HealthVerdict.Caution, $"Running hot: {temp} °C.");

        if (d.Passed == null && d.Attributes.Count == 0 && d.PercentageUsed == null)
            v = HealthVerdict.Unknown;
        d.Verdict = v;
    }

    static int? Int(JsonNode? n)
    {
        if (n is not JsonValue jv) return null;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<long>(out var l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
        return null;
    }

    static long? Long(JsonNode? n)
    {
        if (n is not JsonValue jv) return null;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<double>(out var d)) return (long)d;
        return null;
    }
}
