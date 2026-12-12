using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace CasparBridge.Dmx.Sacn;

public sealed class SacnReceiverOptions
{
    /// <summary>Local IPv4 address of the NIC to join multicast on. Null = every active IPv4 NIC.</summary>
    public IPAddress? InterfaceAddress { get; init; }

    /// <summary>UDP port. 0 picks a free port (tests, unicast only).</summary>
    public int Port { get; init; } = SacnPacket.Port;

    /// <summary>E1.31 "network data loss" timeout is 2.5 s.</summary>
    public int SourceTimeoutMs { get; init; } = 2500;

    /// <summary>Join the multicast groups. Unicast sACN to this host is received either way.</summary>
    public bool JoinMulticast { get; init; } = true;
}

/// <summary>Receives sACN (multicast and unicast).</summary>
public sealed class SacnReceiver(SacnReceiverOptions options, ILogger<SacnReceiver>? log = null)
    : UdpDmxReceiver("sACN", options.Port, options.SourceTimeoutMs, log)
{
    /// <summary>Converts an sACN packet to a merger input. Null for packets that carry no live DMX.</summary>
    public static DmxPacket? ToDmxPacket(SacnDataPacket p)
    {
        // Preview data is for visualizers; other start codes (e.g. 0xDD per-address priority) are not DMX levels.
        if (p.Options.HasFlag(SacnOptions.PreviewData) || p.StartCode != 0x00)
            return null;
        return new DmxPacket(p.Cid.ToString(), p.SourceName, p.Universe, p.Priority, p.Sequence,
            p.Options.HasFlag(SacnOptions.StreamTerminated), p.Data);
    }

    protected override bool TryParse(ReadOnlySpan<byte> datagram, IPEndPoint sender, out DmxPacket packet)
    {
        packet = null!;
        if (!SacnPacket.TryParse(datagram, out var sacn) || ToDmxPacket(sacn) is not { } p)
            return false;
        packet = p;
        return true;
    }

    protected override void Configure(Socket socket)
    {
        if (!options.JoinMulticast)
            return;

        var interfaces = options.InterfaceAddress is { } ip ? [ip] : ActiveIPv4Addresses();
        foreach (var universe in Universes)
        {
            var group = SacnPacket.MulticastGroup(universe);
            foreach (var local in interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(group, local));
                    Log.LogDebug("sACN: dołączono do {Group} na {Interface}", group, local);
                }
                catch (SocketException ex)
                {
                    Log.LogWarning("sACN: nie można dołączyć do {Group} na {Interface}: {Error}", group, local, ex.Message);
                }
            }
        }
    }

    private static List<IPAddress> ActiveIPv4Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.SupportsMulticast
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address)
            .ToList();
}
