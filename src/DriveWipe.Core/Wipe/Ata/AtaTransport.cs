using System.Buffers.Binary;
using DriveWipe.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DriveWipe.Core.Wipe.Ata;

public enum AtaDataDir { None, In, Out }

public sealed record AtaCommand(byte Command, byte Features = 0, byte Count = 0, byte LbaLow = 0, byte LbaMid = 0, byte LbaHigh = 0, byte Device = 0xA0);

public sealed record AtaResult(bool Ok, byte Status, byte Error, string Detail);

/// <summary>Sends 28-bit ATA commands with at most one 512-byte PIO data block.</summary>
public abstract class AtaTransport : IDisposable
{
    protected readonly SafeFileHandle Handle;
    protected AtaTransport(SafeFileHandle h) => Handle = h;
    public abstract string Name { get; }
    public abstract AtaResult Send(AtaCommand cmd, AtaDataDir dir, byte[]? data, int timeoutSeconds);
    public void Dispose() => Handle.Dispose();

    protected static AtaResult FromStatus(byte status, byte error, string how)
    {
        bool err = (status & 0x01) != 0 || (status & 0x20) != 0; // ERR or DF
        return new AtaResult(!err, status, error, err ? $"{how}: ATA status 0x{status:X2}, error 0x{error:X2}" : how);
    }

    /// <summary>Internal SATA/ATA: IOCTL_ATA_PASS_THROUGH.</summary>
    public static AtaTransport ForDisk(int diskNumber, bool bridged)
    {
        var h = Win32.OpenDevice(Win32.PhysicalDrivePath(diskNumber), Win32.GENERIC_READ | Win32.GENERIC_WRITE);
        return bridged ? new SatTransport(h) : new AtaPassThroughTransport(h);
    }
}

/// <summary>IOCTL_ATA_PASS_THROUGH with ATA_PASS_THROUGH_EX (x64 layout, 48 bytes) and the data block appended.</summary>
public sealed class AtaPassThroughTransport : AtaTransport
{
    public AtaPassThroughTransport(SafeFileHandle h) : base(h) { }
    public override string Name => "ATA pass-through (internal)";

    const int StructSize = 48;
    const ushort ATA_FLAGS_DRDY_REQUIRED = 1, ATA_FLAGS_DATA_IN = 2, ATA_FLAGS_DATA_OUT = 4;

    public override AtaResult Send(AtaCommand cmd, AtaDataDir dir, byte[]? data, int timeoutSeconds)
    {
        int dataLen = dir == AtaDataDir.None ? 0 : 512;
        var buf = new byte[StructSize + dataLen];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s, StructSize);
        ushort flags = ATA_FLAGS_DRDY_REQUIRED;
        if (dir == AtaDataDir.In) flags |= ATA_FLAGS_DATA_IN;
        if (dir == AtaDataDir.Out) flags |= ATA_FLAGS_DATA_OUT;
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], (uint)dataLen);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], (uint)timeoutSeconds);
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], dataLen > 0 ? StructSize : 0UL);
        var tf = s.Slice(40, 8); // CurrentTaskFile
        tf[0] = cmd.Features; tf[1] = cmd.Count; tf[2] = cmd.LbaLow; tf[3] = cmd.LbaMid; tf[4] = cmd.LbaHigh;
        tf[5] = cmd.Device; tf[6] = cmd.Command;
        if (dir == AtaDataDir.Out && data != null) data.AsSpan(0, Math.Min(512, data.Length)).CopyTo(s[StructSize..]);

        if (!Win32.TryIoctl(Handle, Win32.IOCTL_ATA_PASS_THROUGH, buf, buf, out _, out int err))
            return new AtaResult(false, 0, 0, $"IOCTL_ATA_PASS_THROUGH failed (Windows error {err})");

        if (dir == AtaDataDir.In && data != null) s.Slice(StructSize, 512).CopyTo(data);
        return FromStatus(buf[40 + 6], buf[40 + 0], Name);
    }
}

/// <summary>SCSI/ATA Translation: ATA PASS-THROUGH(16) CDB through IOCTL_SCSI_PASS_THROUGH. Used for USB-SATA bridges.</summary>
public sealed class SatTransport : AtaTransport
{
    public SatTransport(SafeFileHandle h) : base(h) { }
    public override string Name => "SAT ATA PASS-THROUGH(16) (USB bridge)";

    // SCSI_PASS_THROUGH x64 layout: Length@0 ScsiStatus@2 PathId@3 TargetId@4 Lun@5 CdbLength@6 SenseInfoLength@7
    // DataIn@8 DataTransferLength@12 TimeOutValue@16 DataBufferOffset@24 SenseInfoOffset@32 Cdb[16]@36, sizeof = 56
    const int StructSize = 56, SenseOffset = 56, SenseLen = 32, DataOffset = 88;

    public override AtaResult Send(AtaCommand cmd, AtaDataDir dir, byte[]? data, int timeoutSeconds)
    {
        int dataLen = dir == AtaDataDir.None ? 0 : 512;
        var buf = new byte[DataOffset + dataLen];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s, StructSize);
        s[6] = 16;             // CdbLength
        s[7] = SenseLen;
        s[8] = dir switch { AtaDataDir.In => 1, AtaDataDir.Out => 0, _ => 2 }; // SCSI_IOCTL_DATA_IN/OUT/UNSPECIFIED
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], (uint)dataLen);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], (uint)timeoutSeconds);
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], (ulong)DataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(s[32..], SenseOffset);

        var cdb = s.Slice(36, 16);
        cdb[0] = 0x85; // ATA PASS-THROUGH(16)
        // byte1: PROTOCOL<<1 (3 = non-data, 4 = PIO data-in, 5 = PIO data-out)
        // byte2: CK_COND(5) T_DIR(3) BYT_BLOK(2) T_LENGTH(1:0); T_LENGTH=2 -> length in sector count field
        switch (dir)
        {
            case AtaDataDir.None: cdb[1] = 3 << 1; cdb[2] = 0x20; break;  // CK_COND: return task file
            case AtaDataDir.In: cdb[1] = 4 << 1; cdb[2] = 0x0E; break;
            case AtaDataDir.Out: cdb[1] = 5 << 1; cdb[2] = 0x06; break;
        }
        cdb[4] = cmd.Features;
        cdb[6] = dir == AtaDataDir.None ? cmd.Count : (byte)Math.Max((int)cmd.Count, 1);
        cdb[8] = cmd.LbaLow;
        cdb[10] = cmd.LbaMid;
        cdb[12] = cmd.LbaHigh;
        cdb[13] = (byte)(cmd.Device & 0x40); // SAT: only the LBA bit is meaningful
        cdb[14] = cmd.Command;

        if (dir == AtaDataDir.Out && data != null) data.AsSpan(0, Math.Min(512, data.Length)).CopyTo(s[DataOffset..]);

        if (!Win32.TryIoctl(Handle, Win32.IOCTL_SCSI_PASS_THROUGH, buf, buf, out _, out int err))
            return new AtaResult(false, 0, 0, $"IOCTL_SCSI_PASS_THROUGH failed (Windows error {err})");

        byte scsiStatus = s[2];
        if (dir == AtaDataDir.In && data != null) s.Slice(DataOffset, 512).CopyTo(data);

        if (scsiStatus == 0) return new AtaResult(true, 0x50, 0, Name);

        // CHECK CONDITION: look for the ATA Status Return descriptor (descriptor-format sense 0x72, code 0x09).
        var sense = s.Slice(SenseOffset, SenseLen);
        if ((sense[0] & 0x7F) == 0x72)
        {
            int addLen = sense[7];
            int p = 8;
            while (p + 1 < 8 + addLen && p + 1 < SenseLen)
            {
                if (sense[p] == 0x09 && p + 13 < SenseLen)
                    return FromStatus(sense[p + 13], sense[p + 3], Name);
                p += 2 + sense[p + 1];
            }
        }
        byte key = (byte)(((sense[0] & 0x7F) == 0x72 ? sense[1] : sense[2]) & 0x0F);
        // Sense key 1 (RECOVERED ERROR) with CK_COND is the normal "here are your registers" reply.
        if (key == 0x01) return new AtaResult(true, 0x50, 0, Name);
        return new AtaResult(false, 0, 0, $"{Name}: SCSI status 0x{scsiStatus:X2}, sense key 0x{key:X}, ASC 0x{((sense[0] & 0x7F) == 0x72 ? sense[2] : sense[12]):X2}. The bridge may not support ATA passthrough.");
    }
}
