using System.Buffers.Binary;

namespace CasparBridge.Dmx.ArtNet;

/// <param name="PortAddress">15-bit Art-Net universe: Net (7 bit) · Sub-Net (4 bit) · Universe (4 bit).</param>
/// <param name="Sequence">1–255, or 0 when the sender does not sequence.</param>
public sealed record ArtDmxPacket(ushort PortAddress, byte Sequence, byte Physical, byte[] Data)
{
    public int Net => PortAddress >> 8;
    public int SubNet => (PortAddress >> 4) & 0x0F;
    public int Universe => PortAddress & 0x0F;
}

/// <summary>Reads and writes ArtDmx (OpDmx, 0x5000) packets, Art-Net 4.</summary>
public static class ArtNetPacket
{
    public const int Port = 6454;
    public const ushort MaxPortAddress = 0x7FFF;
    public const ushort OpDmx = 0x5000;
    public const ushort ProtocolVersion = 14;

    private const int HeaderLength = 18;

    private static ReadOnlySpan<byte> Id => "Art-Net\0"u8;

    public static ushort ToPortAddress(int net, int subNet, int universe) =>
        (ushort)(((net & 0x7F) << 8) | ((subNet & 0x0F) << 4) | (universe & 0x0F));

    public static bool TryParse(ReadOnlySpan<byte> buf, out ArtDmxPacket packet)
    {
        packet = null!;
        if (buf.Length < HeaderLength + 2 || !buf[..8].SequenceEqual(Id))
            return false;
        if (BinaryPrimitives.ReadUInt16LittleEndian(buf[8..]) != OpDmx)
            return false;

        var length = BinaryPrimitives.ReadUInt16BigEndian(buf[16..]);
        if (length is < 2 or > DmxUniverse.Size || HeaderLength + length > buf.Length)
            return false;

        var portAddress = (ushort)(((buf[15] & 0x7F) << 8) | buf[14]);
        packet = new ArtDmxPacket(portAddress, buf[12], buf[13], buf.Slice(HeaderLength, length).ToArray());
        return true;
    }

    /// <summary>Builds an ArtDmx packet. Used by the test sender and the tests.</summary>
    public static byte[] Write(ArtDmxPacket p)
    {
        if (p.Data.Length is < 2 or > DmxUniverse.Size)
            throw new ArgumentException("ArtDmx carries 2–512 slots.", nameof(p));

        // Length must be even.
        var length = p.Data.Length + (p.Data.Length & 1);
        var buf = new byte[HeaderLength + length];
        var s = buf.AsSpan();
        Id.CopyTo(s);
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], OpDmx);
        BinaryPrimitives.WriteUInt16BigEndian(s[10..], ProtocolVersion);
        s[12] = p.Sequence;
        s[13] = p.Physical;
        s[14] = (byte)p.PortAddress;          // SubUni
        s[15] = (byte)(p.PortAddress >> 8);   // Net
        BinaryPrimitives.WriteUInt16BigEndian(s[16..], (ushort)length);
        p.Data.CopyTo(s[HeaderLength..]);
        return buf;
    }
}
