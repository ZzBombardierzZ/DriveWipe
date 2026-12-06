using System.Buffers.Binary;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Wipe;

/// <summary>
/// Takes a disk away from Windows for the duration of a wipe: locks and dismounts every volume on it,
/// then marks the disk offline (non-persistent). Dispose brings it back online.
/// </summary>
public sealed class DiskLockSession : IDisposable
{
    readonly int _disk;
    readonly Action<string> _log;
    readonly List<SafeFileHandle> _volumeHandles = new();
    bool _wentOffline;

    DiskLockSession(int disk, Action<string> log) { _disk = disk; _log = log; }

    public static DiskLockSession Acquire(DiskInfo disk, Action<string> log)
    {
        var s = new DiskLockSession(disk.Number, log);
        try { s.LockVolumes(disk); s.SetOffline(true); }
        catch { s.Dispose(); throw; }
        return s;
    }

    void LockVolumes(DiskInfo disk)
    {
        foreach (var vol in disk.VolumeGuids)
        {
            var path = vol.TrimEnd('\\');
            var label = disk.MountPoints.Count > 0 ? string.Join(", ", Win32.GetMountPoints(vol)) : path;
            if (string.IsNullOrEmpty(label)) label = path;
            try
            {
                var h = Win32.OpenDevice(path, Win32.GENERIC_READ | Win32.GENERIC_WRITE);
                bool locked = Win32.TryIoctl(h, Win32.FSCTL_LOCK_VOLUME, default, default, out _, out int lockErr);
                // Dismount even if the lock failed (files open in Explorer etc.): forced dismount invalidates open handles.
                bool dismounted = Win32.TryIoctl(h, Win32.FSCTL_DISMOUNT_VOLUME, default, default, out _, out int dmErr);
                _volumeHandles.Add(h);
                _log(locked
                    ? $"Locked and dismounted volume {label}."
                    : dismounted
                        ? $"Volume {label} was in use (error {lockErr}); forced dismount."
                        : $"Could not lock or dismount volume {label} (errors {lockErr}/{dmErr}); continuing, the disk will be taken offline.");
            }
            catch (Exception ex)
            {
                _log($"Could not open volume {label}: {ex.Message}");
            }
        }
    }

    void SetOffline(bool offline)
    {
        using var h = Win32.OpenDevice(Win32.PhysicalDrivePath(_disk), Win32.GENERIC_READ | Win32.GENERIC_WRITE);
        // SET_DISK_ATTRIBUTES: Version(4) Persist(1)+pad(3) Attributes(8) AttributesMask(8) Reserved(16) = 40 bytes
        var buf = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 40);
        buf[4] = 0; // not persistent: a reboot or replug brings it back online regardless
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(8), offline ? 1 : 0); // DISK_ATTRIBUTE_OFFLINE
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(16), 1);
        if (Win32.TryIoctl(h, Win32.IOCTL_DISK_SET_DISK_ATTRIBUTES, buf, default, out _, out int err))
        {
            if (offline) _wentOffline = true;
            _log(offline ? "Disk taken offline (Windows can't use it during the wipe)." : "Disk brought back online.");
        }
        else
        {
            _log(offline
                ? $"Could not take the disk offline (error {err}); relying on dismounted volumes."
                : $"Could not bring the disk back online (error {err}). Replug it, or use Disk Management.");
        }
        Win32.TryIoctl(h, Win32.IOCTL_DISK_UPDATE_PROPERTIES, default, default, out _, out _);
    }

    public void Dispose()
    {
        foreach (var h in _volumeHandles) h.Dispose();
        _volumeHandles.Clear();
        if (_wentOffline)
        {
            _wentOffline = false;
            try { SetOffline(false); } catch (Exception ex) { _log($"Bringing the disk online failed: {ex.Message}"); }
        }
    }
}
