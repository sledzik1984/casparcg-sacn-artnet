using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace CasparBridge.Dmx.Sacn;

[Flags]
public enum SacnOptions : byte
{
    None = 0,
    ForceSynchronization = 0x20,
    StreamTerminated = 0x40,
    PreviewData = 0x80,
}

/// <summary>An E1.31 (sACN) data packet.</summary>
/// <param name="Data">Slot values after the start code (1–512 bytes).</param>
public sealed record SacnDataPacket(
    Guid Cid,
    string SourceName,
    byte Priority,
    ushort SyncAddress,
    byte Sequence,
    SacnOptions Options,
    ushort Universe,
    byte StartCode,
    byte[] Data);

/// <summary>Reads and writes E1.31 data packets (ANSI E1.31-2018, section 4–7).</summary>
public static class SacnPacket
{
    public const int Port = 5568;
    public const int MaxPriority = 200;
    public const int DefaultPriority = 100;
    public const ushort MinUniverse = 1;
    public const ushort MaxUniverse = 63999;

    private const int HeaderLength = 126; // up to and including the start code
    private const uint VectorRootE131Data = 0x00000004;
    private const uint VectorE131DataPacket = 0x00000002;
    private const byte VectorDmpSetProperty = 0x02;

    private static ReadOnlySpan<byte> AcnPacketIdentifier =>
        [0x41, 0x53, 0x43, 0x2D, 0x45, 0x31, 0x2E, 0x31, 0x37, 0x00, 0x00, 0x00];

    /// <summary>Multicast group for a universe: 239.255.{hi}.{lo}.</summary>
    public static IPAddress MulticastGroup(ushort universe) =>
        new([239, 255, (byte)(universe >> 8), (byte)universe]);

    public static bool TryParse(ReadOnlySpan<byte> buf, out SacnDataPacket packet)
    {
        packet = null!;
        if (buf.Length < HeaderLength)
            return false;

        // Root layer
        if (BinaryPrimitives.ReadUInt16BigEndian(buf) != 0x0010 ||
            BinaryPrimitives.ReadUInt16BigEndian(buf[2..]) != 0x0000 ||
            !buf.Slice(4, 12).SequenceEqual(AcnPacketIdentifier) ||
            BinaryPrimitives.ReadUInt32BigEndian(buf[18..]) != VectorRootE131Data)
        {
            return false;
        }

        // Framing layer
        if (BinaryPrimitives.ReadUInt32BigEndian(buf[40..]) != VectorE131DataPacket)
            return false;

        var priority = buf[108];
        var universe = BinaryPrimitives.ReadUInt16BigEndian(buf[113..]);
        if (priority > MaxPriority || universe is < MinUniverse or > MaxUniverse)
            return false;

        // DMP layer
        if (buf[117] != VectorDmpSetProperty || buf[118] != 0xA1 ||
            BinaryPrimitives.ReadUInt16BigEndian(buf[119..]) != 0x0000 ||
            BinaryPrimitives.ReadUInt16BigEndian(buf[121..]) != 0x0001)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(buf[123..]); // start code + slots
        if (count is < 1 or > DmxUniverse.Size + 1 || 125 + count > buf.Length)
            return false;

        var nameBytes = buf.Slice(44, 64);
        var nul = nameBytes.IndexOf((byte)0);
        if (nul >= 0)
            nameBytes = nameBytes[..nul];

        packet = new SacnDataPacket(
            Cid: new Guid(buf.Slice(22, 16), bigEndian: true),
            SourceName: Encoding.UTF8.GetString(nameBytes),
            Priority: priority,
            SyncAddress: BinaryPrimitives.ReadUInt16BigEndian(buf[109..]),
            Sequence: buf[111],
            Options: (SacnOptions)buf[112],
            Universe: universe,
            StartCode: buf[125],
            Data: buf.Slice(HeaderLength, count - 1).ToArray());
        return true;
    }

    /// <summary>Builds a data packet. Used by the test sender and the tests.</summary>
    public static byte[] Write(SacnDataPacket p)
    {
        if (p.Data.Length > DmxUniverse.Size)
            throw new ArgumentException("Too many slots.", nameof(p));

        var length = HeaderLength + p.Data.Length;
        var buf = new byte[length];
        var s = buf.AsSpan();

        BinaryPrimitives.WriteUInt16BigEndian(s, 0x0010);
        AcnPacketIdentifier.CopyTo(s[4..]);
        BinaryPrimitives.WriteUInt16BigEndian(s[16..], FlagsAndLength(length - 16));
        BinaryPrimitives.WriteUInt32BigEndian(s[18..], VectorRootE131Data);
        p.Cid.TryWriteBytes(s.Slice(22, 16), bigEndian: true, out _);

        BinaryPrimitives.WriteUInt16BigEndian(s[38..], FlagsAndLength(length - 38));
        BinaryPrimitives.WriteUInt32BigEndian(s[40..], VectorE131DataPacket);
        var name = Encoding.UTF8.GetBytes(p.SourceName);
        name.AsSpan(0, Math.Min(name.Length, 63)).CopyTo(s[44..]);
        s[108] = p.Priority;
        BinaryPrimitives.WriteUInt16BigEndian(s[109..], p.SyncAddress);
        s[111] = p.Sequence;
        s[112] = (byte)p.Options;
        BinaryPrimitives.WriteUInt16BigEndian(s[113..], p.Universe);

        BinaryPrimitives.WriteUInt16BigEndian(s[115..], FlagsAndLength(length - 115));
        s[117] = VectorDmpSetProperty;
        s[118] = 0xA1;
        BinaryPrimitives.WriteUInt16BigEndian(s[119..], 0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(s[121..], 0x0001);
        BinaryPrimitives.WriteUInt16BigEndian(s[123..], (ushort)(p.Data.Length + 1));
        s[125] = p.StartCode;
        p.Data.CopyTo(s[HeaderLength..]);
        return buf;
    }

    private static ushort FlagsAndLength(int pduLength) => (ushort)(0x7000 | (pduLength & 0x0FFF));
}
