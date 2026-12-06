using System.Diagnostics;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Smart;
using DriveWipe.Core.Wipe.Ata;

namespace DriveWipe.Core.Wipe;

public static class WipeEngine
{
    /// <summary>
    /// Wipes one disk. Blocking; run it on a background thread. Never throws: problems end up in the result.
    /// </summary>
    public static WipeResult Run(DiskInfo disk, SmartData? smart, WipeOptions opt,
        IProgress<WipeProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        var result = new WipeResult { Started = DateTime.Now };
        void Log(string s, bool err = false)
        {
            var step = new WipeStep { Text = s, IsError = err };
            lock (result.Steps) result.Steps.Add(step);
            log?.Invoke(step.ToString());
        }

        try
        {
            // 1. Make sure the disk number still points at the same drive and it isn't protected.
            var fresh = DiskEnumerator.GetDisk(disk.Number)
                        ?? throw new InvalidOperationException($"Disk {disk.Number} is no longer present.");
            if (fresh.WindowsSerial != disk.WindowsSerial || fresh.SizeBytes != disk.SizeBytes || fresh.Product != disk.Product)
                throw new InvalidOperationException($"Disk {disk.Number} is now a different drive ({fresh.Model}). Refresh the list and try again.");
            if (fresh.IsProtected)
                throw new InvalidOperationException($"Refusing to wipe disk {fresh.Number}: {string.Join("; ", fresh.ProtectionReasons)}.");

            var plan = WipePlanner.Plan(fresh, smart, opt);
            if (plan.Blocked != null) throw new InvalidOperationException(plan.Blocked);
            string serial = smart?.Serial is { Length: > 0 } ss0 ? ss0 : fresh.WindowsSerial is { Length: > 0 } ws ? ws : "(none reported)";
            // Behind a USB bridge Windows reports the enclosure's name; SMART reports the drive's own model.
            string name = smart?.Model is { Length: > 0 } sm && !sm.Equals(fresh.Model, StringComparison.OrdinalIgnoreCase)
                ? $"{sm} in {fresh.Model}" : fresh.Model;
            Log($"Target: Disk {fresh.Number}: {name} ({Format.Bytes(fresh.SizeBytes)}, {fresh.BusLabel}), serial {serial}.");
            Log($"Plan: {plan.Summary}");
            foreach (var n in plan.Notes) Log(n);

            // 2. Take the disk away from Windows.
            using var diskLock = DiskLockSession.Acquire(fresh, s => Log(s));
            bool done = false;

            using (var raw = RawDisk.Open(fresh.Number, fresh.SizeBytes, fresh.BytesPerSector, write: true))
            {
                Log($"Opened {fresh.DevicePath}: {raw.Size:N0} bytes, {raw.SectorSize}-byte sectors.");
                var fingerprints = Overwriter.TakeFingerprints(raw, ct);
                Log($"Fingerprinted {fingerprints.Count} regions ({fingerprints.Count(f => !f.Blank)} held data) for the before/after check.");

                // 3. Drive-level secure erase first, if planned.
                if (plan.Method == WipeMethod.NvmeSanitize)
                {
                    done = RunIndeterminate(progress, "NVMe Sanitize", ct, () =>
                    {
                        foreach (var m in new[] { NvmeSanitize.Method.CryptoErase, NvmeSanitize.Method.BlockErase })
                        {
                            var (ok, detail) = NvmeSanitize.Run(raw.Handle, m, 3 * 3600);
                            Log(detail, !ok);
                            if (ok)
                            {
                                result.MethodUsed = m == NvmeSanitize.Method.CryptoErase ? "NVMe Sanitize (crypto erase)" : "NVMe Sanitize (block erase)";
                                result.SanitizationLevel = "Purge";
                                return true;
                            }
                        }
                        return false;
                    });
                }
                else if (plan.Method == WipeMethod.AtaSecureErase)
                {
                    done = RunIndeterminate(progress, "ATA Secure Erase", ct, () =>
                    {
                        using var t = AtaTransport.ForDisk(fresh.Number, fresh.IsBridged);
                        Log($"Using {t.Name}.");
                        AtaIdentity id;
                        try { id = AtaSecurity.Identify(t); }
                        catch (Exception ex) { Log(ex.Message, true); return false; }
                        Log($"Drive: {id.Model}, serial {id.Serial}. Security: {id.SecurityText}.");
                        if (smart?.Serial is { Length: > 0 } ss && Format.NormalizeSerial(ss) != Format.NormalizeSerial(id.Serial))
                        {
                            Log($"IDENTIFY serial {id.Serial} doesn't match the SMART serial {ss}; not sending erase commands.", true);
                            return false;
                        }
                        var (ok, detail) = AtaSecurity.Erase(t, id, preferEnhanced: true, s => Log(s), ct);
                        Log(detail, !ok);
                        if (ok)
                        {
                            result.MethodUsed = detail.Contains("Enhanced") ? "ATA Enhanced Secure Erase" : "ATA Secure Erase";
                            result.SanitizationLevel = "Purge";
                        }
                        return ok;
                    });
                }

                if (!done && plan.Method != WipeMethod.Overwrite && !opt.FallbackToOverwrite)
                    throw new InvalidOperationException("Secure erase failed and fallback to overwrite is turned off.");

                // 4. Overwrite (planned, or as fallback).
                if (!done)
                {
                    if (plan.Method != WipeMethod.Overwrite) Log("Falling back to overwrite.");
                    ulong seed = PatternGenerator.NewSeed();
                    result.RandomSeed = opt.Pattern == OverwritePattern.Zeros ? null : seed;
                    var passes = opt.Pattern switch
                    {
                        OverwritePattern.Zeros => new[] { false },
                        OverwritePattern.Random => new[] { true },
                        _ => new[] { true, false },
                    };
                    for (int p = 0; p < passes.Length; p++)
                    {
                        string phase = $"Pass {p + 1}/{passes.Length}: writing {(passes[p] ? "random data" : "zeros")}";
                        Log(phase + "...");
                        var sw = Stopwatch.StartNew();
                        Overwriter.WritePass(raw, passes[p], seed, phase, progress, ct);
                        Log($"Pass {p + 1} complete: {Format.Bytes(raw.Size)} in {Format.Duration(sw.Elapsed)} ({Format.Rate(raw.Size / Math.Max(sw.Elapsed.TotalSeconds, 0.001))}).");
                    }
                    result.MethodUsed = $"Overwrite ({string.Join(" + ", passes.Select(r => r ? "random" : "zeros"))})";
                    result.SanitizationLevel = "Clear";

                    if (opt.Verify != VerifyMode.None)
                    {
                        Log($"Verifying ({opt.Verify.ToString().ToLowerInvariant()})...");
                        var (passed, summary) = Overwriter.Verify(raw, passes[^1], seed, opt.Verify, progress, ct);
                        result.VerifyPassed = passed;
                        result.VerifySummary = summary;
                        Log(summary, !passed);
                    }

                    if (opt.TrimAfterOverwrite && WipePlanner.IsSsd(fresh, smart))
                    {
                        progress?.Report(new WipeProgress { Phase = "TRIM", Fraction = null });
                        var (ok, summary) = Trim.WholeDisk(raw.Handle, raw.Size, ct);
                        result.TrimSummary = summary;
                        Log(summary);
                    }
                    done = true;
                }

                // 5. Before/after check.
                var (changed, changeSummary) = Overwriter.CompareFingerprints(raw, fingerprints, ct);
                result.ChangeCheckPassed = changed;
                result.ChangeCheckSummary = changeSummary;
                Log($"Before/after check: {changeSummary}", changed == false);
            }

            result.Success = done && result.VerifyPassed != false && result.ChangeCheckPassed != false;
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            result.Error = "Cancelled by user. The drive is only PARTLY wiped.";
            Log(result.Error, true);
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            Log(ex.Message, true);
        }

        // 6. Optional: make it usable again (the lock session above has already brought the disk back online).
        if (result.Success && opt.InitializeAfter)
        {
            try
            {
                progress?.Report(new WipeProgress { Phase = "Creating partition", Fraction = null });
                var again = DiskEnumerator.GetDisk(disk.Number);
                if (again == null || again.WindowsSerial != disk.WindowsSerial || again.IsProtected)
                    Log("Skipped creating a partition: the disk changed after the wipe.", true);
                else
                    Log(Initializer.InitializeExFat(disk.Number, opt.VolumeLabel));
            }
            catch (Exception ex) { Log($"Creating the partition failed: {ex.Message} (the wipe itself succeeded).", true); }
        }

        result.Finished = DateTime.Now;
        Log(result.Success
            ? $"DONE: {result.MethodUsed} succeeded in {Format.Duration(result.Duration)}."
            : $"NOT COMPLETED: {result.Error ?? "verification failed"}", !result.Success);
        return result;
    }

    /// <summary>Runs a blocking call that has no progress of its own, ticking the elapsed time.</summary>
    static bool RunIndeterminate(IProgress<WipeProgress>? progress, string phase, CancellationToken ct, Func<bool> work)
    {
        ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        using var timer = new Timer(_ => progress?.Report(new WipeProgress { Phase = $"{phase} (drive is working, can't be cancelled)", Fraction = null, Elapsed = sw.Elapsed }),
            null, 0, 1000);
        return work();
    }
}
