using System.Diagnostics;
using System.Security.Cryptography;
using DriveWipe.Core.Native;

namespace DriveWipe.Core.Wipe;

public static unsafe class Overwriter
{
    /// <summary>Writes every byte of the disk with zeros or the seeded random stream.</summary>
    public static void WritePass(RawDisk disk, bool random, ulong seed, string phase,
        IProgress<WipeProgress>? progress, CancellationToken ct)
    {
        using var buf = new AlignedBuffer(RawDisk.ChunkSize);
        if (!random) buf.Span.Clear();
        var sw = Stopwatch.StartNew();
        long lastReport = 0;
        for (long i = 0; i < disk.ChunkCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            int len = disk.ChunkLength(i);
            if (random) PatternGenerator.Fill(buf.Span[..len], true, seed, i);
            Win32.WriteAt(disk.Handle, buf.Pointer, len, i * RawDisk.ChunkSize);

            if (sw.ElapsedMilliseconds - lastReport >= 250 || i == disk.ChunkCount - 1)
            {
                lastReport = sw.ElapsedMilliseconds;
                Report(progress, phase, i * (long)RawDisk.ChunkSize + len, disk.Size, sw.Elapsed);
            }
        }
    }

    /// <summary>Reads back and compares against the expected pattern. Returns (passed, summary).</summary>
    public static (bool Passed, string Summary) Verify(RawDisk disk, bool random, ulong seed, VerifyMode mode,
        IProgress<WipeProgress>? progress, CancellationToken ct)
    {
        var chunks = mode == VerifyMode.Full
            ? Enumerable.Range(0, (int)disk.ChunkCount).Select(i => (long)i).ToList()
            : SampleChunks(disk.ChunkCount, seed);

        using var read = new AlignedBuffer(RawDisk.ChunkSize);
        using var expected = new AlignedBuffer(RawDisk.ChunkSize);
        if (!random) expected.Span.Clear();

        long total = chunks.Sum(c => (long)disk.ChunkLength(c));
        long done = 0, lastReport = 0;
        int mismatched = 0;
        long firstBad = -1;
        var sw = Stopwatch.StartNew();
        foreach (var c in chunks)
        {
            ct.ThrowIfCancellationRequested();
            int len = disk.ChunkLength(c);
            Win32.ReadAt(disk.Handle, read.Pointer, len, c * RawDisk.ChunkSize);
            if (random) PatternGenerator.Fill(expected.Span[..len], true, seed, c);
            if (!read.Span[..len].SequenceEqual(expected.Span[..len]))
            {
                mismatched++;
                if (firstBad < 0) firstBad = c * RawDisk.ChunkSize;
            }
            done += len;
            if (sw.ElapsedMilliseconds - lastReport >= 250)
            {
                lastReport = sw.ElapsedMilliseconds;
                Report(progress, "Verifying", done, total, sw.Elapsed);
            }
        }
        Report(progress, "Verifying", total, total, sw.Elapsed);

        string scope = mode == VerifyMode.Full
            ? $"full read-back of {Format.Bytes(total)}"
            : $"{chunks.Count} sampled regions ({Format.Bytes(total)}, incl. start and end of disk)";
        return mismatched == 0
            ? (true, $"PASSED: {scope}, every byte matched the written pattern.")
            : (false, $"FAILED: {mismatched} of {chunks.Count} regions did not match (first at byte {firstBad:N0}). {scope}.");
    }

    static List<long> SampleChunks(long count, ulong seed)
    {
        var set = new SortedSet<long>();
        for (long i = 0; i < Math.Min(8, count); i++) { set.Add(i); set.Add(count - 1 - i); }
        var rng = new Random(unchecked((int)seed));
        int target = (int)Math.Min(count, 256);
        while (set.Count < target) set.Add(rng.NextInt64(count));
        return set.ToList();
    }

    // ---- before/after change check (works for every method) ----

    public sealed record Fingerprint(long Offset, byte[] Hash, bool Blank);

    const int FingerprintSize = 1024 * 1024;

    /// <summary>Hashes 64 x 1 MiB regions spread over the disk, so we can prove they changed after the wipe.</summary>
    public static List<Fingerprint> TakeFingerprints(RawDisk disk, CancellationToken ct)
    {
        var offsets = new SortedSet<long> { 0, disk.Size - FingerprintSize };
        var rng = new Random(12345);
        long slots = disk.Size / FingerprintSize;
        while (offsets.Count < Math.Min(64, slots)) offsets.Add(rng.NextInt64(slots) * FingerprintSize);

        using var buf = new AlignedBuffer(FingerprintSize);
        var list = new List<Fingerprint>();
        foreach (var off in offsets)
        {
            ct.ThrowIfCancellationRequested();
            Win32.ReadAt(disk.Handle, buf.Pointer, FingerprintSize, off);
            var span = buf.Span;
            bool blank = !span.ContainsAnyExcept((byte)0) || !span.ContainsAnyExcept((byte)0xFF);
            list.Add(new Fingerprint(off, SHA256.HashData(span), blank));
        }
        return list;
    }

    public static (bool? Passed, string Summary) CompareFingerprints(RawDisk disk, List<Fingerprint> before, CancellationToken ct)
    {
        using var buf = new AlignedBuffer(FingerprintSize);
        int informative = 0, changed = 0, unchanged = 0;
        foreach (var fp in before)
        {
            ct.ThrowIfCancellationRequested();
            if (fp.Blank) continue;
            informative++;
            Win32.ReadAt(disk.Handle, buf.Pointer, FingerprintSize, fp.Offset);
            if (SHA256.HashData(buf.Span).AsSpan().SequenceEqual(fp.Hash)) unchanged++; else changed++;
        }
        if (informative == 0)
            return (null, $"Not informative: all {before.Count} sampled regions were already blank before the wipe.");
        return unchanged == 0
            ? (true, $"PASSED: all {informative} sampled regions that held data before the wipe are now different.")
            : (false, $"FAILED: {unchanged} of {informative} sampled regions still hold their old data!");
    }

    static void Report(IProgress<WipeProgress>? progress, string phase, long done, long total, TimeSpan elapsed)
    {
        if (progress == null) return;
        double rate = elapsed.TotalSeconds > 0 ? done / elapsed.TotalSeconds : 0;
        progress.Report(new WipeProgress
        {
            Phase = phase,
            Fraction = total > 0 ? (double)done / total : 1,
            BytesDone = done,
            BytesTotal = total,
            BytesPerSecond = rate,
            Eta = rate > 0 ? TimeSpan.FromSeconds((total - done) / rate) : null,
            Elapsed = elapsed,
        });
    }
}
