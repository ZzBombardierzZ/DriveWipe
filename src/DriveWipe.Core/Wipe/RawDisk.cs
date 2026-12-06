using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DriveWipe.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Wipe;

/// <summary>Unbuffered, write-through raw access to \\.\PhysicalDriveN.</summary>
public sealed unsafe class RawDisk : IDisposable
{
    public const int ChunkSize = 8 * 1024 * 1024;

    public SafeFileHandle Handle { get; }
    public long Size { get; }
    public int SectorSize { get; }
    public long ChunkCount => (Size + ChunkSize - 1) / ChunkSize;

    RawDisk(SafeFileHandle h, long size, int sector) { Handle = h; Size = size; SectorSize = sector; }

    public static RawDisk Open(int diskNumber, long size, int sectorSize, bool write)
    {
        uint access = Win32.GENERIC_READ | (write ? Win32.GENERIC_WRITE : 0);
        var h = Win32.OpenDevice(Win32.PhysicalDrivePath(diskNumber), access,
            Win32.FILE_FLAG_NO_BUFFERING | Win32.FILE_FLAG_WRITE_THROUGH);
        size -= size % sectorSize;
        return new RawDisk(h, size, sectorSize);
    }

    public int ChunkLength(long chunkIndex) => (int)Math.Min(ChunkSize, Size - chunkIndex * ChunkSize);

    public void Dispose() => Handle.Dispose();
}

/// <summary>Sector-aligned native buffer (unbuffered I/O requires aligned memory).</summary>
public sealed unsafe class AlignedBuffer : IDisposable
{
    public byte* Pointer { get; private set; }
    public int Length { get; }
    public AlignedBuffer(int length)
    {
        Length = length;
        Pointer = (byte*)NativeMemory.AlignedAlloc((nuint)length, 4096);
    }
    public Span<byte> Span => new(Pointer, Length);
    public void Dispose()
    {
        if (Pointer != null) { NativeMemory.AlignedFree(Pointer); Pointer = null; }
    }
}

/// <summary>
/// Deterministic per-chunk pattern: chunk i of a random pass is always the same bytes for a given seed,
/// so verification can regenerate any chunk without storing anything.
/// </summary>
public static class PatternGenerator
{
    public static void Fill(Span<byte> buffer, bool random, ulong seed, long chunkIndex)
    {
        if (!random) { buffer.Clear(); return; }
        ulong sm = seed ^ (0x9E3779B97F4A7C15UL * (ulong)(chunkIndex + 1));
        ulong s0 = SplitMix(ref sm), s1 = SplitMix(ref sm), s2 = SplitMix(ref sm), s3 = SplitMix(ref sm);
        var words = MemoryMarshal.Cast<byte, ulong>(buffer);
        for (int i = 0; i < words.Length; i++)
        {
            // xoshiro256**
            ulong result = BitRotl(s1 * 5, 7) * 9;
            ulong t = s1 << 17;
            s2 ^= s0; s3 ^= s1; s1 ^= s2; s0 ^= s3; s2 ^= t; s3 = BitRotl(s3, 45);
            words[i] = result;
        }
    }

    static ulong BitRotl(ulong x, int k) => (x << k) | (x >> (64 - k));

    static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public static ulong NewSeed() => BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
}
