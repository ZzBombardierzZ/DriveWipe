using System.Buffers.Binary;
using System.Diagnostics;
using DriveWipe.Core.Native;
using Microsoft.Win32;

namespace DriveWipe.Core.Disks;

public static class DiskEnumerator
{
    const int MaxDisks = 128;

    public static List<DiskInfo> GetDisks()
    {
        var volumeMap = MapVolumesToDisks();
        var protectedDisks = FindProtectedDisks(volumeMap);
        var disks = new List<DiskInfo>();
        for (int n = 0; n < MaxDisks; n++)
        {
            var d = TryQueryDisk(n, volumeMap, protectedDisks);
            if (d != null) disks.Add(d);
        }
        return disks;
    }

    /// <summary>Fresh look at one disk number. Used right before a wipe to make sure the number still means the same drive.</summary>
    public static DiskInfo? GetDisk(int number)
    {
        var volumeMap = MapVolumesToDisks();
        return TryQueryDisk(number, volumeMap, FindProtectedDisks(volumeMap));
    }

    sealed record VolumeEntry(string Guid, List<string> MountPoints, List<int> Disks);

    static List<VolumeEntry> MapVolumesToDisks() =>
        Win32.EnumerateVolumes()
            .Select(v => new VolumeEntry(v, Win32.GetMountPoints(v), Win32.GetVolumeDiskNumbers(v)))
            .ToList();

    static DiskInfo? TryQueryDisk(int n, List<VolumeEntry> volumes, Dictionary<int, List<string>> protectedDisks)
    {
        Microsoft.Win32.SafeHandles.SafeFileHandle h;
        try { h = Win32.OpenDevice(Win32.PhysicalDrivePath(n), 0); }
        catch (System.ComponentModel.Win32Exception) { return null; }

        using (h)
        {
            // STORAGE_DEVICE_DESCRIPTOR
            var desc = new byte[1024];
            if (!Win32.TryIoctl(h, Win32.IOCTL_STORAGE_QUERY_PROPERTY, PropertyQuery(0), desc, out _, out _))
                return null;
            string vendor = Win32.ReadAnsiZ(desc, BinaryPrimitives.ReadInt32LittleEndian(desc.AsSpan(12)));
            string product = Win32.ReadAnsiZ(desc, BinaryPrimitives.ReadInt32LittleEndian(desc.AsSpan(16)));
            string rev = Win32.ReadAnsiZ(desc, BinaryPrimitives.ReadInt32LittleEndian(desc.AsSpan(20)));
            string serial = Win32.ReadAnsiZ(desc, BinaryPrimitives.ReadInt32LittleEndian(desc.AsSpan(24)));
            var bus = (BusType)BinaryPrimitives.ReadInt32LittleEndian(desc.AsSpan(28));
            bool removable = desc[10] != 0;

            // DISK_GEOMETRY_EX: BytesPerSector @20, DiskSize @24
            long size = 0;
            int bps = 512;
            var geo = new byte[256];
            if (Win32.TryIoctl(h, Win32.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, default, geo, out _, out _))
            {
                bps = BinaryPrimitives.ReadInt32LittleEndian(geo.AsSpan(20));
                size = BinaryPrimitives.ReadInt64LittleEndian(geo.AsSpan(24));
            }
            if (size <= 0) return null; // card reader with no card, etc.

            bool? rotational = QueryBoolProperty(h, 7);   // StorageDeviceSeekPenaltyProperty
            bool? trim = QueryBoolProperty(h, 8);         // StorageDeviceTrimProperty

            bool offline = false;
            var attrs = new byte[16];
            if (Win32.TryIoctl(h, Win32.IOCTL_DISK_GET_DISK_ATTRIBUTES, default, attrs, out _, out _))
                offline = (BinaryPrimitives.ReadInt64LittleEndian(attrs.AsSpan(8)) & 1) != 0;

            var mine = volumes.Where(v => v.Disks.Contains(n)).ToList();
            return new DiskInfo
            {
                Number = n,
                Vendor = vendor,
                Product = product,
                Revision = rev,
                WindowsSerial = serial.Trim().TrimEnd('.'),
                Bus = bus,
                Removable = removable,
                SizeBytes = size,
                BytesPerSector = bps > 0 ? bps : 512,
                Rotational = rotational,
                TrimEnabled = trim,
                IsOffline = offline,
                VolumeGuids = mine.Select(v => v.Guid).ToList(),
                MountPoints = mine.SelectMany(v => v.MountPoints).OrderBy(s => s).ToList(),
                ProtectionReasons = protectedDisks.TryGetValue(n, out var r) ? r : new List<string>(),
            };
        }
    }

    static byte[] PropertyQuery(int propertyId)
    {
        var q = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(q, propertyId); // QueryType 0 = PropertyStandardQuery
        return q;
    }

    /// <summary>Seek-penalty / TRIM descriptors: {DWORD Version, DWORD Size, BOOLEAN value}.</summary>
    static bool? QueryBoolProperty(Microsoft.Win32.SafeHandles.SafeFileHandle h, int propertyId)
    {
        var buf = new byte[12];
        return Win32.TryIoctl(h, Win32.IOCTL_STORAGE_QUERY_PROPERTY, PropertyQuery(propertyId), buf, out int ret, out _) && ret >= 9
            ? buf[8] != 0
            : null;
    }

    /// <summary>disk number -> why it must never be wiped.</summary>
    static Dictionary<int, List<string>> FindProtectedDisks(List<VolumeEntry> volumes)
    {
        var result = new Dictionary<int, List<string>>();
        void Mark(IEnumerable<int> disks, string reason)
        {
            foreach (var d in disks)
            {
                if (!result.TryGetValue(d, out var list)) result[d] = list = new List<string>();
                if (!list.Contains(reason)) list.Add(reason);
            }
        }

        List<int> DisksForPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return new();
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return new();
            var vol = Win32.VolumeForMountPoint(root);
            return vol == null ? new() : volumes.FirstOrDefault(v => string.Equals(v.Guid, vol, StringComparison.OrdinalIgnoreCase))?.Disks
                                         ?? Win32.GetVolumeDiskNumbers(vol);
        }

        Mark(DisksForPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "Windows is installed on it");
        Mark(DisksForPath(AppContext.BaseDirectory), "DriveWipe is running from it");
        Mark(DisksForPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "your user profile is on it");
        Mark(DisksForPath(Path.GetTempPath()), "the Windows temp folder is on it");

        // Boot (EFI system) partition, as recorded by Windows setup: e.g. \Device\HarddiskVolume1
        try
        {
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\Setup", "SystemPartition", null) is string sp && sp.Length > 0)
                Mark(Win32.GetVolumeDiskNumbers(@"\\?\GLOBALROOT" + sp), "it holds the boot (EFI) partition");
        }
        catch { /* best effort */ }

        // Page files
        try
        {
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management",
                    "ExistingPageFiles", null) is string[] pfs)
            {
                foreach (var pf in pfs)
                {
                    var p = pf.Replace(@"\??\", "");
                    Mark(DisksForPath(p), "it holds a Windows page file");
                }
            }
        }
        catch { /* best effort */ }

        // Windows' own boot/system flags (same as Get-Disk IsBoot / IsSystem)
        foreach (var (disk, reason) in QueryStorageBootFlags())
            Mark(new[] { disk }, reason);

        return result;
    }

    static IEnumerable<(int, string)> QueryStorageBootFlags()
    {
        var list = new List<(int, string)>();
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"Get-Disk | ForEach-Object { '{0}|{1}|{2}' -f $_.Number,$_.IsBoot,$_.IsSystem }\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return list; }
            foreach (var line in output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('|');
                if (parts.Length != 3 || !int.TryParse(parts[0], out int n)) continue;
                if (parts[1].Equals("True", StringComparison.OrdinalIgnoreCase)) list.Add((n, "Windows reports it as the boot disk"));
                if (parts[2].Equals("True", StringComparison.OrdinalIgnoreCase)) list.Add((n, "Windows reports it as the system disk"));
            }
        }
        catch { /* best effort; the volume checks above still apply */ }
        return list;
    }
}
