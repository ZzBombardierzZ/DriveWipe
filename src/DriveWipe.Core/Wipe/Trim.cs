using System.Buffers.Binary;
using DriveWipe.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Wipe;

/// <summary>Whole-disk TRIM / UNMAP / NVMe Deallocate via IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES.</summary>
public static class Trim
{
    const int HeaderSize = 28;        // DEVICE_MANAGE_DATA_SET_ATTRIBUTES
    const int RangesOffset = 32;      // ranges must be 8-byte aligned
    const int DeviceDsmActionTrim = 1;
    const int EntireDataSetRange = 1; // DEVICE_DSM_FLAG_ENTIRE_DATA_SET_RANGE

    public static (bool Ok, string Summary) WholeDisk(SafeFileHandle disk, long size, CancellationToken ct)
    {
        var whole = new byte[HeaderSize];
        WriteHeader(whole, EntireDataSetRange, 0, 0);
        if (Win32.TryIoctl(disk, Win32.IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES, whole, default, out _, out int err1))
            return (true, "Whole-disk TRIM accepted by the drive.");

        // Some stacks reject the "entire range" flag; send explicit ranges instead.
        const long rangeLen = 256L * 1024 * 1024;
        const int rangesPerCall = 256;
        long offset = 0;
        int calls = 0;
        while (offset < size)
        {
            ct.ThrowIfCancellationRequested();
            var ranges = new List<(long, long)>();
            while (offset < size && ranges.Count < rangesPerCall)
            {
                long len = Math.Min(rangeLen, size - offset);
                ranges.Add((offset, len));
                offset += len;
            }
            var buf = new byte[RangesOffset + ranges.Count * 16];
            WriteHeader(buf, 0, RangesOffset, ranges.Count * 16);
            for (int i = 0; i < ranges.Count; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(RangesOffset + i * 16), ranges[i].Item1);
                BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(RangesOffset + i * 16 + 8), ranges[i].Item2);
            }
            if (!Win32.TryIoctl(disk, Win32.IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES, buf, default, out _, out int err2))
            {
                return calls == 0
                    ? (false, $"TRIM not supported on this connection (errors {err1}/{err2}). Common with USB enclosures; the overwrite still covers every visible sector.")
                    : (false, $"TRIM stopped part-way at byte {offset:N0} (error {err2}).");
            }
            calls++;
        }
        return (true, $"TRIM accepted for the full disk ({calls} request(s)).");
    }

    static void WriteHeader(byte[] buf, int flags, int rangesOffset, int rangesLength)
    {
        var s = buf.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], DeviceDsmActionTrim);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], flags);
        BinaryPrimitives.WriteInt32LittleEndian(s[12..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], rangesOffset);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], rangesLength);
    }
}
