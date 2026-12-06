using System.Text;

namespace DriveWipe.Core.Wipe.Ata;

public sealed class AtaIdentity
{
    public string Model { get; init; } = "";
    public string Serial { get; init; } = "";
    public bool SecuritySupported { get; init; }
    public bool SecurityEnabled { get; init; }
    public bool Locked { get; init; }
    public bool Frozen { get; init; }
    public bool CountExpired { get; init; }
    public bool EnhancedEraseSupported { get; init; }
    /// <summary>Drive's own estimate, minutes (0 = not reported).</summary>
    public int NormalEraseMinutes { get; init; }
    public int EnhancedEraseMinutes { get; init; }
    public bool IsSsd { get; init; }

    public string SecurityText =>
        !SecuritySupported ? "not supported" :
        $"{(SecurityEnabled ? "password SET" : "no password")}, {(Locked ? "LOCKED" : "unlocked")}, {(Frozen ? "FROZEN" : "not frozen")}" +
        $"{(EnhancedEraseSupported ? ", enhanced erase supported" : "")}";
}

/// <summary>
/// ATA Security feature set: SECURITY ERASE UNIT. Sets a temporary user password, then erases (the drive
/// clears the password itself on success). If anything fails after the password is set, we try to remove it,
/// and <see cref="Recover"/> can remove it later.
/// </summary>
public static class AtaSecurity
{
    /// <summary>The temporary password. Documented in the README so a half-finished erase can always be undone.</summary>
    public const string TempPassword = "DriveWipe";

    const byte IDENTIFY = 0xEC, SET_PASSWORD = 0xF1, UNLOCK = 0xF2, ERASE_PREPARE = 0xF3, ERASE_UNIT = 0xF4, DISABLE_PASSWORD = 0xF6;

    public static AtaIdentity Identify(AtaTransport t)
    {
        var data = new byte[512];
        var r = t.Send(new AtaCommand(IDENTIFY), AtaDataDir.In, data, 15);
        if (!r.Ok) throw new IOException($"IDENTIFY DEVICE failed: {r.Detail}");
        ushort W(int i) => (ushort)(data[i * 2] | (data[i * 2 + 1] << 8));
        if (W(0) == 0 && W(1) == 0 && W(10) == 0) throw new IOException("IDENTIFY DEVICE returned no data (bridge doesn't pass ATA commands).");

        string Str(int first, int count)
        {
            var sb = new StringBuilder();
            for (int i = first; i < first + count; i++) { var w = W(i); sb.Append((char)(w >> 8)).Append((char)(w & 0xFF)); }
            return sb.ToString().Trim('\0', ' ');
        }

        ushort sec = W(128);
        bool supported = (W(82) & 0x0002) != 0 && (sec & 0x0001) != 0;
        int EraseTime(ushort w) => (w & 0x8000) != 0 ? (w & 0x7FFF) * 2 : (w & 0xFF) * 2;
        return new AtaIdentity
        {
            Model = Str(27, 20),
            Serial = Str(10, 10),
            SecuritySupported = supported,
            SecurityEnabled = (sec & 0x0002) != 0,
            Locked = (sec & 0x0004) != 0,
            Frozen = (sec & 0x0008) != 0,
            CountExpired = (sec & 0x0010) != 0,
            EnhancedEraseSupported = (sec & 0x0020) != 0,
            NormalEraseMinutes = EraseTime(W(89)),
            EnhancedEraseMinutes = EraseTime(W(90)),
            IsSsd = W(217) == 1,
        };
    }

    /// <summary>Word 0 = control (bit0 0 = user password, bit1 = enhanced erase, bit8 0 = "high" security level); words 1-16 = password.</summary>
    static byte[] PasswordBlock(bool enhanced = false)
    {
        var b = new byte[512];
        b[0] = (byte)(enhanced ? 0x02 : 0x00);
        Encoding.ASCII.GetBytes(TempPassword).CopyTo(b, 2);
        return b;
    }

    /// <summary>Why ATA secure erase can't run right now, or null if it can.</summary>
    public static string? WhyNot(AtaIdentity id)
    {
        if (!id.SecuritySupported) return "the drive doesn't support the ATA Security feature set";
        if (id.Frozen) return "the drive's security is FROZEN (the PC firmware locks it at boot; a USB-SATA adapter or hot-plugging the drive usually avoids this)";
        if (id.Locked) return "the drive is LOCKED with a password";
        if (id.SecurityEnabled) return "the drive already has a security password set (by someone else, or an earlier interrupted erase: try Recover)";
        if (id.CountExpired) return "the password attempt counter has expired (power-cycle the drive)";
        return null;
    }

    public static (bool Ok, string Detail) Erase(AtaTransport t, AtaIdentity id, bool preferEnhanced, Action<string> log, CancellationToken ct)
    {
        var why = WhyNot(id);
        if (why != null) return (false, $"ATA Secure Erase unavailable: {why}.");
        ct.ThrowIfCancellationRequested();

        bool enhanced = preferEnhanced && id.EnhancedEraseSupported;
        int estMin = enhanced ? id.EnhancedEraseMinutes : id.NormalEraseMinutes;
        // Generous timeout: twice the drive's estimate, at least 10 minutes, at most 24 hours.
        int timeout = Math.Clamp(Math.Max(estMin * 2, 10) * 60, 600, 24 * 3600);

        var r = t.Send(new AtaCommand(SET_PASSWORD), AtaDataDir.Out, PasswordBlock(), 30);
        if (!r.Ok) return (false, $"SECURITY SET PASSWORD failed: {r.Detail}");
        log($"Temporary ATA user password set (\"{TempPassword}\").");

        try
        {
            var after = Identify(t);
            if (!after.SecurityEnabled)
                return (false, "The drive accepted SET PASSWORD but security isn't enabled; the bridge probably dropped the data block. Nothing was erased.");

            r = t.Send(new AtaCommand(ERASE_PREPARE), AtaDataDir.None, null, 30);
            if (!r.Ok) { TryDisable(t, log); return (false, $"SECURITY ERASE PREPARE failed: {r.Detail}"); }

            log($"Sending SECURITY ERASE UNIT ({(enhanced ? "enhanced" : "normal")}); drive estimate {(estMin > 0 ? $"{estMin} min" : "not given")}. Don't unplug the drive.");
            r = t.Send(new AtaCommand(ERASE_UNIT), AtaDataDir.Out, PasswordBlock(enhanced), timeout);
            if (!r.Ok) { TryDisable(t, log); return (false, $"SECURITY ERASE UNIT failed: {r.Detail}"); }

            var done = Identify(t);
            if (done.SecurityEnabled)
            {
                log("Password still set after erase; removing it.");
                TryDisable(t, log);
            }
            return (true, $"ATA {(enhanced ? "Enhanced " : "")}Secure Erase completed.");
        }
        catch (Exception ex)
        {
            TryDisable(t, log);
            return (false, $"ATA Secure Erase error: {ex.Message}");
        }
    }

    static void TryDisable(AtaTransport t, Action<string> log)
    {
        var r = t.Send(new AtaCommand(DISABLE_PASSWORD), AtaDataDir.Out, PasswordBlock(), 30);
        log(r.Ok
            ? "Temporary password removed."
            : $"WARNING: could not remove the temporary password ({r.Detail}). Use 'Recover ATA password' with this drive before power-cycling it.");
    }

    /// <summary>Unlocks and removes the DriveWipe temporary password left by an interrupted erase.</summary>
    public static (bool Ok, string Detail) Recover(AtaTransport t)
    {
        var id = Identify(t);
        if (!id.SecurityEnabled) return (true, "No password is set on this drive; nothing to recover.");
        if (id.Locked)
        {
            var u = t.Send(new AtaCommand(UNLOCK), AtaDataDir.Out, PasswordBlock(), 30);
            if (!u.Ok) return (false, $"UNLOCK with the DriveWipe password failed ({u.Detail}). The password was set by something else.");
        }
        var r = t.Send(new AtaCommand(DISABLE_PASSWORD), AtaDataDir.Out, PasswordBlock(), 30);
        return r.Ok ? (true, "Password removed; the drive is unlocked.") : (false, $"DISABLE PASSWORD failed: {r.Detail}");
    }
}
