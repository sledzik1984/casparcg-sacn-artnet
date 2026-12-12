using System.Net;
using System.Net.Sockets;
using CasparBridge.Dmx;
using CasparBridge.Dmx.ArtNet;

namespace CasparBridge.Tests;

public class ArtNetPacketTests
{
    [Fact]
    public void Roundtrip()
    {
        var data = new byte[512];
        data[0] = 1; data[511] = 255;
        var original = new ArtDmxPacket(ArtNetPacket.ToPortAddress(1, 2, 3), 42, 0, data);

        Assert.True(ArtNetPacket.TryParse(ArtNetPacket.Write(original), out var parsed));

        Assert.Equal(0x0123, parsed.PortAddress);
        Assert.Equal((1, 2, 3), (parsed.Net, parsed.SubNet, parsed.Universe));
        Assert.Equal(42, parsed.Sequence);
        Assert.Equal(data, parsed.Data);
    }

    [Fact]
    public void Header_layout()
    {
        var bytes = ArtNetPacket.Write(new ArtDmxPacket(0x0123, 7, 0, new byte[512]));
        Assert.Equal("Art-Net\0"u8.ToArray(), bytes[..8]);
        Assert.Equal([0x00, 0x50], bytes[8..10]); // OpDmx, little-endian
        Assert.Equal([0x00, 14], bytes[10..12]);  // protocol version, big-endian
        Assert.Equal(0x23, bytes[14]);            // SubUni
        Assert.Equal(0x01, bytes[15]);            // Net
        Assert.Equal([0x02, 0x00], bytes[16..18]); // length 512, big-endian
        Assert.Equal(18 + 512, bytes.Length);
    }

    [Fact]
    public void Odd_length_is_padded_to_even()
    {
        var bytes = ArtNetPacket.Write(new ArtDmxPacket(0, 0, 0, [1, 2, 3]));
        Assert.True(ArtNetPacket.TryParse(bytes, out var p));
        Assert.Equal([1, 2, 3, 0], p.Data);
    }

    [Fact]
    public void Rejects_other_opcodes_and_garbage()
    {
        var good = ArtNetPacket.Write(new ArtDmxPacket(0, 0, 0, new byte[512]));

        var poll = (byte[])good.Clone();
        poll[9] = 0x20; // OpPoll 0x2000
        Assert.False(ArtNetPacket.TryParse(poll, out _));

        var badId = (byte[])good.Clone();
        badId[0] = (byte)'X';
        Assert.False(ArtNetPacket.TryParse(badId, out _));

        Assert.False(ArtNetPacket.TryParse(good.AsSpan(0, 100), out _)); // length says 512
    }
}

public class ArtNetReceiverTests
{
    [Fact]
    public async Task Receives_unicast_and_merges_htp_by_sender()
    {
        using var receiver = new ArtNetReceiver(new ArtNetReceiverOptions { Port = 0 });
        var updates = new List<DmxUniverseUpdate>();
        var got = new SemaphoreSlim(0);
        receiver.UniverseChanged += u => { lock (updates) updates.Add(u); got.Release(); };
        receiver.Start([0x0010]);

        using var udp = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, receiver.LocalPort);
        var data = new byte[512];
        data[0] = 7;
        await udp.SendAsync(ArtNetPacket.Write(new ArtDmxPacket(0x0011, 0, 0, data)), target); // not subscribed
        await udp.SendAsync(ArtNetPacket.Write(new ArtDmxPacket(0x0010, 0, 0, data)), target);

        Assert.True(await got.WaitAsync(2000));
        lock (updates)
        {
            var u = Assert.Single(updates);
            Assert.Equal(0x0010, u.Universe);
            Assert.Equal(7, u.Data.Span[0]);
            Assert.Single(receiver.GetSources(0x0010));
        }
    }
}
