using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace CasparBridge.Dmx.ArtNet;

public sealed class ArtNetReceiverOptions
{
    /// <summary>UDP port. 0 picks a free port (tests).</summary>
    public int Port { get; init; } = ArtNetPacket.Port;

    /// <summary>
    /// Art-Net senders repeat unchanged data only every ~4 s, so the timeout must be longer than that.
    /// Art-Net 4 uses 10 s for merge sources.
    /// </summary>
    public int SourceTimeoutMs { get; init; } = 10000;
}

/// <summary>
/// Receives ArtDmx (broadcast and unicast). Sources are identified by IP address and merged HTP.
/// Universe numbers are 15-bit port-addresses (0–32767).
/// Not implemented yet: ArtPollReply (discovery), so desks that send only to discovered nodes need unicast/broadcast set manually.
/// </summary>
public sealed class ArtNetReceiver(ArtNetReceiverOptions options, ILogger<ArtNetReceiver>? log = null)
    : UdpDmxReceiver("Art-Net", options.Port, options.SourceTimeoutMs, log)
{
    public const byte Priority = 100;

    protected override bool TryParse(ReadOnlySpan<byte> datagram, IPEndPoint sender, out DmxPacket packet)
    {
        packet = null!;
        if (!ArtNetPacket.TryParse(datagram, out var dmx))
            return false;

        var source = sender.Address.ToString();
        packet = new DmxPacket(source, source, dmx.PortAddress, Priority,
            dmx.Sequence == 0 ? null : dmx.Sequence, Terminated: false, dmx.Data);
        return true;
    }

    protected override void Configure(Socket socket) => socket.EnableBroadcast = true;
}
