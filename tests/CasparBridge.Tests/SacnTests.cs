using System.Net;
using System.Net.Sockets;
using CasparBridge.Dmx;
using CasparBridge.Dmx.Sacn;

namespace CasparBridge.Tests;

internal static class Sacn
{
    public static SacnDataPacket Packet(Guid cid, byte seq, byte[] data, byte priority = 100, ushort universe = 1,
        SacnOptions options = SacnOptions.None, byte startCode = 0) =>
        new(cid, "test", priority, 0, seq, options, universe, startCode, data);

    public static byte[] Dmx(params byte[] firstSlots)
    {
        var d = new byte[DmxUniverse.Size];
        firstSlots.CopyTo(d, 0);
        return d;
    }
}

public class SacnPacketTests
{
    [Fact]
    public void Roundtrip()
    {
        var cid = Guid.NewGuid();
        var original = new SacnDataPacket(cid, "grandMA3 Ünicode", 150, 7, 42,
            SacnOptions.PreviewData, 1234, 0, Sacn.Dmx(1, 2, 20));

        Assert.True(SacnPacket.TryParse(SacnPacket.Write(original), out var parsed));

        Assert.Equal(cid, parsed.Cid);
        Assert.Equal("grandMA3 Ünicode", parsed.SourceName);
        Assert.Equal(150, parsed.Priority);
        Assert.Equal(7, parsed.SyncAddress);
        Assert.Equal(42, parsed.Sequence);
        Assert.Equal(SacnOptions.PreviewData, parsed.Options);
        Assert.Equal(1234, parsed.Universe);
        Assert.Equal(original.Data, parsed.Data);
    }

    [Fact]
    public void Full_packet_is_638_bytes_with_correct_pdu_lengths()
    {
        var bytes = SacnPacket.Write(Sacn.Packet(Guid.NewGuid(), 0, Sacn.Dmx()));
        Assert.Equal(638, bytes.Length);
        Assert.Equal([0x72, 0x6E], bytes[16..18]); // root: 0x7000 | 622
        Assert.Equal([0x72, 0x58], bytes[38..40]); // framing: 0x7000 | 600
        Assert.Equal([0x72, 0x0B], bytes[115..117]); // DMP: 0x7000 | 523
    }

    [Fact]
    public void Short_data_is_accepted()
    {
        Assert.True(SacnPacket.TryParse(SacnPacket.Write(Sacn.Packet(Guid.NewGuid(), 0, [9, 8, 7])), out var p));
        Assert.Equal([9, 8, 7], p.Data);
    }

    [Fact]
    public void Rejects_garbage()
    {
        var good = SacnPacket.Write(Sacn.Packet(Guid.NewGuid(), 0, Sacn.Dmx()));

        Assert.False(SacnPacket.TryParse(good.AsSpan(0, 100), out _));

        var badId = (byte[])good.Clone();
        badId[4] = (byte)'X';
        Assert.False(SacnPacket.TryParse(badId, out _));

        var badPriority = (byte[])good.Clone();
        badPriority[108] = 201;
        Assert.False(SacnPacket.TryParse(badPriority, out _));

        var extendedVector = (byte[])good.Clone();
        extendedVector[21] = 0x08; // VECTOR_ROOT_E131_EXTENDED (sync / discovery)
        Assert.False(SacnPacket.TryParse(extendedVector, out _));

        var truncatedCount = (byte[])good.Clone();
        truncatedCount[124] = 0xFF; // claims more slots than present
        Assert.False(SacnPacket.TryParse(truncatedCount, out _));
    }

    [Fact]
    public void Multicast_group()
    {
        Assert.Equal(IPAddress.Parse("239.255.0.1"), SacnPacket.MulticastGroup(1));
        Assert.Equal(IPAddress.Parse("239.255.1.2"), SacnPacket.MulticastGroup(258));
    }
}

public class SacnMergerTests
{
    private readonly DmxMerger _merger = new() { SourceTimeoutMs = 2500 };
    private readonly Guid _a = Guid.NewGuid();
    private readonly Guid _b = Guid.NewGuid();

    private byte Slot1 => _merger.GetOutput(1).Span[0];

    /// <summary>Feeds an sACN packet through the same conversion the receiver uses.</summary>
    private bool Process(SacnDataPacket p, long nowMs) =>
        SacnReceiver.ToDmxPacket(p) is { } packet && _merger.Process(packet, nowMs);

    [Fact]
    public void Single_source_and_change_detection()
    {
        Assert.True(Process(Sacn.Packet(_a, 0, Sacn.Dmx(10)), 0));
        Assert.Equal(10, Slot1);
        Assert.True(_merger.HasSignal(1));

        Assert.False(Process(Sacn.Packet(_a, 1, Sacn.Dmx(10)), 25)); // same data
        Assert.True(Process(Sacn.Packet(_a, 2, Sacn.Dmx(11)), 50));
        Assert.Equal(11, Slot1);
    }

    [Fact]
    public void Highest_priority_wins_and_lower_takes_over_after_timeout()
    {
        Process(Sacn.Packet(_a, 0, Sacn.Dmx(10), priority: 100), 0);
        Process(Sacn.Packet(_b, 0, Sacn.Dmx(200), priority: 150), 0);
        Assert.Equal(200, Slot1);

        // Low-priority source keeps sending; high-priority goes silent.
        Process(Sacn.Packet(_a, 1, Sacn.Dmx(10), priority: 100), 2000);
        Assert.Empty(_merger.Expire(2400));
        Assert.Equal([1], _merger.Expire(2600));
        Assert.Equal(10, Slot1);
        Assert.True(_merger.HasSignal(1));
    }

    [Fact]
    public void Equal_priority_merges_htp()
    {
        Process(Sacn.Packet(_a, 0, Sacn.Dmx(10, 50)), 0);
        Process(Sacn.Packet(_b, 0, Sacn.Dmx(30, 5)), 0);
        Assert.Equal([30, 50], _merger.GetOutput(1).Span[..2].ToArray());
    }

    [Fact]
    public void Lower_priority_is_ignored()
    {
        Process(Sacn.Packet(_a, 0, Sacn.Dmx(10), priority: 120), 0);
        Assert.False(Process(Sacn.Packet(_b, 0, Sacn.Dmx(250), priority: 100), 0));
        Assert.Equal(10, Slot1);
    }

    [Fact]
    public void Timeout_of_last_source_loses_signal_but_keeps_values()
    {
        Process(Sacn.Packet(_a, 0, Sacn.Dmx(10)), 0);
        Assert.Equal([1], _merger.Expire(3000));
        Assert.False(_merger.HasSignal(1));
        Assert.Equal(10, Slot1);
        Assert.Empty(_merger.Expire(6000));
    }

    [Fact]
    public void Stream_terminated_removes_source_immediately()
    {
        Process(Sacn.Packet(_a, 0, Sacn.Dmx(10)), 0);
        Assert.True(Process(Sacn.Packet(_a, 1, Sacn.Dmx(10), options: SacnOptions.StreamTerminated), 10));
        Assert.False(_merger.HasSignal(1));
    }

    [Fact]
    public void Out_of_order_and_duplicate_packets_are_dropped()
    {
        Process(Sacn.Packet(_a, 10, Sacn.Dmx(10)), 0);
        Assert.False(Process(Sacn.Packet(_a, 10, Sacn.Dmx(99)), 1)); // duplicate
        Assert.False(Process(Sacn.Packet(_a, 5, Sacn.Dmx(99)), 2));  // late
        Assert.Equal(10, Slot1);

        // A jump back of 20 or more is treated as a source restart.
        Assert.True(Process(Sacn.Packet(_a, 246, Sacn.Dmx(99)), 3));
        // Wrap-around 255 → 0 is in order.
        Process(Sacn.Packet(_a, 255, Sacn.Dmx(1)), 4);
        Assert.True(Process(Sacn.Packet(_a, 0, Sacn.Dmx(2)), 5));
    }

    [Fact]
    public void Preview_and_non_dmx_start_codes_are_ignored()
    {
        Assert.False(Process(Sacn.Packet(_a, 0, Sacn.Dmx(10), options: SacnOptions.PreviewData), 0));
        Assert.False(Process(Sacn.Packet(_a, 1, Sacn.Dmx(10), startCode: 0xDD), 0));
        Assert.False(_merger.HasSignal(1));
    }
}

public class SacnReceiverTests
{
    [Fact]
    public async Task Receives_unicast_on_loopback()
    {
        using var receiver = new SacnReceiver(new SacnReceiverOptions { Port = 0, JoinMulticast = false });
        var updates = new List<DmxUniverseUpdate>();
        var got = new TaskCompletionSource();
        receiver.UniverseChanged += u => { lock (updates) updates.Add(u); got.TrySetResult(); };
        receiver.Start([5]);

        using var udp = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, receiver.LocalPort);
        var cid = Guid.NewGuid();
        await udp.SendAsync(SacnPacket.Write(Sacn.Packet(cid, 0, Sacn.Dmx(1, 2, 3), universe: 6)), target); // not subscribed
        await udp.SendAsync(SacnPacket.Write(Sacn.Packet(cid, 0, Sacn.Dmx(1, 2, 3), universe: 5)), target);

        Assert.Same(got.Task, await Task.WhenAny(got.Task, Task.Delay(2000)));
        lock (updates)
        {
            var u = Assert.Single(updates);
            Assert.Equal(5, u.Universe);
            Assert.True(u.HasSignal);
            Assert.Equal([1, 2, 3], u.Data.Span[..3].ToArray());
        }
    }
}
