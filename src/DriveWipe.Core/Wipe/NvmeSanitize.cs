using System.Buffers.Binary;
using DriveWipe.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Wipe;

/// <summary>
/// NVMe Sanitize through Windows' in-box NVMe driver (IOCTL_STORAGE_REINITIALIZE_MEDIA, Windows 10 1903+).
/// Only works for drives on the native stornvme driver, i.e. in an M.2/PCIe slot, not behind a USB bridge.
/// </summary>
public static class NvmeSanitize
{
    public enum Method { CryptoErase = 2, BlockErase = 1 }

    public static (bool Ok, string Detail) Run(SafeFileHandle disk, Method method, int timeoutSeconds)
    {
        // STORAGE_REINITIALIZE_MEDIA { DWORD Version; DWORD Size; DWORD TimeoutInSeconds; DWORD SanitizeOption bits }
        var buf = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 16);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), timeoutSeconds);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12), (int)method & 0xF); // SanitizeMethod:4, DisallowUnrestrictedSanitizeExit:1 = 0
        if (Win32.TryIoctl(disk, Win32.IOCTL_STORAGE_REINITIALIZE_MEDIA, buf, default, out _, out int err))
            return (true, $"NVMe Sanitize ({(method == Method.CryptoErase ? "crypto erase" : "block erase")}) completed.");
        return (false, $"NVMe Sanitize ({method}) refused: {new System.ComponentModel.Win32Exception(err).Message} (error {err}).");
    }
}
