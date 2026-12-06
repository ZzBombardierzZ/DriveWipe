using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Native;

/// <summary>Raw Win32 / DeviceIoControl plumbing. x64 only (struct offsets below assume 8-byte pointers).</summary>
internal static unsafe class Win32
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 1;
    public const uint FILE_SHARE_WRITE = 2;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
    public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

    // CTL_CODE(DeviceType, Function, Method, Access) = (DeviceType << 16) | (Access << 14) | (Function << 2) | Method
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES = 0x002D9404;
    public const uint IOCTL_STORAGE_REINITIALIZE_MEDIA = 0x002D9640;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
    public const uint IOCTL_DISK_SET_DISK_ATTRIBUTES = 0x0007C0F4;
    public const uint IOCTL_DISK_GET_DISK_ATTRIBUTES = 0x000700F0;
    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    public const uint IOCTL_SCSI_PASS_THROUGH = 0x0004D004;
    public const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
    public const uint FSCTL_LOCK_VOLUME = 0x00090018;
    public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;

    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_NO_MORE_FILES = 18;
    public const int ERROR_MORE_DATA = 234;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint code, void* inBuf, uint inSize,
        void* outBuf, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WriteFile(SafeFileHandle file, byte* buffer, uint count, out uint written, NativeOverlapped* overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReadFile(SafeFileHandle file, byte* buffer, uint count, out uint read, NativeOverlapped* overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "FindFirstVolumeW")]
    public static extern IntPtr FindFirstVolume(char* name, uint length);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "FindNextVolumeW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindNextVolume(IntPtr handle, char* name, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindVolumeClose(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumePathNamesForVolumeNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumePathNamesForVolumeName(string volumeName, char* buffer, uint length, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeNameForVolumeMountPointW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, char* buffer, uint length);

    public static string PhysicalDrivePath(int number) => $@"\\.\PhysicalDrive{number}";

    /// <summary>Opens a device. access = 0 gives a query-only handle that never blocks on locked volumes.</summary>
    public static SafeFileHandle OpenDevice(string path, uint access, uint flags = 0)
    {
        var h = CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new Win32Exception(err, $"Cannot open {path}: {new Win32Exception(err).Message}");
        }
        return h;
    }

    /// <summary>DeviceIoControl with managed buffers. Throws Win32Exception on failure.</summary>
    public static int Ioctl(SafeFileHandle h, uint code, ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* pin = input)
        fixed (byte* pout = output)
        {
            if (!DeviceIoControl(h, code, input.IsEmpty ? null : pin, (uint)input.Length,
                    output.IsEmpty ? null : pout, (uint)output.Length, out uint ret, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"IOCTL 0x{code:X8} failed: {new Win32Exception(err).Message} (error {err})");
            }
            return (int)ret;
        }
    }

    public static bool TryIoctl(SafeFileHandle h, uint code, ReadOnlySpan<byte> input, Span<byte> output, out int returned, out int error)
    {
        fixed (byte* pin = input)
        fixed (byte* pout = output)
        {
            bool ok = DeviceIoControl(h, code, input.IsEmpty ? null : pin, (uint)input.Length,
                output.IsEmpty ? null : pout, (uint)output.Length, out uint ret, IntPtr.Zero);
            error = ok ? 0 : Marshal.GetLastWin32Error();
            returned = (int)ret;
            return ok;
        }
    }

    /// <summary>Positional write on a synchronous handle.</summary>
    public static void WriteAt(SafeFileHandle h, byte* buffer, int count, long offset)
    {
        NativeOverlapped ov = default;
        ov.OffsetLow = unchecked((int)(uint)offset);
        ov.OffsetHigh = unchecked((int)(offset >> 32));
        if (!WriteFile(h, buffer, (uint)count, out uint written, &ov))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"Write failed at offset {offset:N0}: {new Win32Exception(err).Message} (error {err})");
        }
        if (written != count)
            throw new IOException($"Short write at offset {offset:N0}: {written} of {count} bytes");
    }

    /// <summary>Positional read on a synchronous handle.</summary>
    public static void ReadAt(SafeFileHandle h, byte* buffer, int count, long offset)
    {
        NativeOverlapped ov = default;
        ov.OffsetLow = unchecked((int)(uint)offset);
        ov.OffsetHigh = unchecked((int)(offset >> 32));
        if (!ReadFile(h, buffer, (uint)count, out uint read, &ov))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"Read failed at offset {offset:N0}: {new Win32Exception(err).Message} (error {err})");
        }
        if (read != count)
            throw new IOException($"Short read at offset {offset:N0}: {read} of {count} bytes");
    }

    public static List<string> EnumerateVolumes()
    {
        var result = new List<string>();
        char* buf = stackalloc char[1024];
        IntPtr fh = FindFirstVolume(buf, 1024);
        if (fh == new IntPtr(-1)) return result;
        try
        {
            do { result.Add(new string(buf)); }
            while (FindNextVolume(fh, buf, 1024));
        }
        finally { FindVolumeClose(fh); }
        return result;
    }

    /// <summary>Mount points (e.g. "E:\") for a volume GUID path ("\\?\Volume{...}\").</summary>
    public static List<string> GetMountPoints(string volumeGuidPath)
    {
        var list = new List<string>();
        char* buf = stackalloc char[4096];
        if (!GetVolumePathNamesForVolumeName(volumeGuidPath, buf, 4096, out _)) return list;
        var p = buf;
        while (*p != '\0')
        {
            var s = new string(p);
            list.Add(s);
            p += s.Length + 1;
        }
        return list;
    }

    public static string? VolumeForMountPoint(string mountPoint)
    {
        if (!mountPoint.EndsWith('\\')) mountPoint += "\\";
        char* buf = stackalloc char[260];
        return GetVolumeNameForVolumeMountPoint(mountPoint, buf, 260) ? new string(buf) : null;
    }

    /// <summary>Disk numbers a volume lives on (spanned volumes can be on several).</summary>
    public static List<int> GetVolumeDiskNumbers(string volumeGuidPath)
    {
        var disks = new List<int>();
        try
        {
            using var h = OpenDevice(volumeGuidPath.TrimEnd('\\'), 0);
            var outBuf = new byte[8 + 24 * 32];
            if (!TryIoctl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, default, outBuf, out _, out _)) return disks;
            int n = BitConverter.ToInt32(outBuf, 0);
            for (int i = 0; i < n && i < 32; i++)
                disks.Add(BitConverter.ToInt32(outBuf, 8 + i * 24));
        }
        catch (Win32Exception) { }
        return disks;
    }

    public static string ReadAnsiZ(ReadOnlySpan<byte> buf, int offset)
    {
        if (offset <= 0 || offset >= buf.Length) return "";
        int end = buf[offset..].IndexOf((byte)0);
        var s = Encoding.ASCII.GetString(end < 0 ? buf[offset..] : buf.Slice(offset, end));
        return s.Trim();
    }
}
