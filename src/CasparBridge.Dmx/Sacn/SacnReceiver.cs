using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CasparBridge.Dmx.Sacn;

public sealed class SacnReceiverOptions
{
    /// <summary>Local IPv4 address of the NIC to join multicast on. Null = every active IPv4 NIC.</summary>
    public IPAddress? InterfaceAddress { get; init; }

    /// <summary>UDP port. 0 picks a free port (tests, unicast only).</summary>
    public int Port { get; init; } = SacnPacket.Port;

    public int SourceTimeoutMs { get; init; } = 2500;

    /// <summary>Join the multicast groups. Unicast sACN to this host is received either way.</summary>
    public bool JoinMulticast { get; init; } = true;
}

/// <summary>Receives sACN (multicast and unicast) for a set of universes and merges sources.</summary>
public sealed class SacnReceiver : IDmxInput
{
    private readonly SacnReceiverOptions _options;
    private readonly ILogger _log;
    private readonly SacnMerger _merger;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();
    private HashSet<ushort> _universes = [];
    private Socket? _socket;

    public SacnReceiver(SacnReceiverOptions options, ILogger<SacnReceiver>? log = null)
    {
        _options = options;
        _log = (ILogger?)log ?? NullLogger.Instance;
        _merger = new SacnMerger { SourceTimeoutMs = options.SourceTimeoutMs };
    }

    public event Action<DmxUniverseUpdate>? UniverseChanged;

    public int LocalPort => (_socket?.LocalEndPoint as IPEndPoint)?.Port ?? 0;

    public void Start(IEnumerable<ushort> universes)
    {
        if (_socket is not null)
            throw new InvalidOperationException("Already started.");

        _universes = universes.ToHashSet();

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        if (OperatingSystem.IsWindows())
        {
            // Ignore ICMP "port unreachable" resets, which would otherwise fail ReceiveFrom.
            const int SIO_UDP_CONNRESET = -1744830452;
            socket.IOControl(SIO_UDP_CONNRESET, [0], null);
        }
        socket.ReceiveBufferSize = 1 << 20;
        socket.Bind(new IPEndPoint(IPAddress.Any, _options.Port));
        _socket = socket;

        if (_options.JoinMulticast)
            JoinGroups(socket);

        _log.LogInformation("sACN: nasłuch na porcie {Port}, universe {Universes}",
            LocalPort, string.Join(", ", _universes.Order()));

        _ = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token));
        _ = Task.Run(() => ExpireLoopAsync(_cts.Token));
    }

    private void JoinGroups(Socket socket)
    {
        var interfaces = _options.InterfaceAddress is { } ip ? [ip] : ActiveIPv4Addresses();
        foreach (var universe in _universes)
        {
            var group = SacnPacket.MulticastGroup(universe);
            foreach (var local in interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(group, local));
                    _log.LogDebug("sACN: dołączono do {Group} na {Interface}", group, local);
                }
                catch (SocketException ex)
                {
                    _log.LogWarning("sACN: nie można dołączyć do {Group} na {Interface}: {Error}", group, local, ex.Message);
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

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[1500];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            int length;
            try
            {
                var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, ct).ConfigureAwait(false);
                length = result.ReceivedBytes;
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                _log.LogWarning("sACN: błąd odbioru: {Error}", ex.Message);
                continue;
            }

            if (!SacnPacket.TryParse(buffer.AsSpan(0, length), out var packet) || !_universes.Contains(packet.Universe))
                continue;

            // Events are raised under the lock so receive and expiry updates cannot be reordered.
            lock (_sync)
            {
                var hadSignal = _merger.HasSignal(packet.Universe);
                if (_merger.Process(packet, Environment.TickCount64))
                {
                    var hasSignal = _merger.HasSignal(packet.Universe);
                    if (!hadSignal && hasSignal)
                        _log.LogInformation("sACN: sygnał na universe {Universe} od \"{Source}\" (priorytet {Priority})",
                            packet.Universe, packet.SourceName, packet.Priority);
                    else if (hadSignal && !hasSignal)
                        _log.LogWarning("sACN: brak sygnału na universe {Universe} (\"{Source}\" zakończył strumień)",
                            packet.Universe, packet.SourceName);
                    Raise(Snapshot(packet.Universe));
                }
            }
        }
    }

    private async Task ExpireLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                lock (_sync)
                {
                    foreach (var universe in _merger.Expire(Environment.TickCount64))
                    {
                        var u = Snapshot(universe);
                        if (!u.HasSignal)
                            _log.LogWarning("sACN: brak sygnału na universe {Universe}", u.Universe);
                        Raise(u);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private DmxUniverseUpdate Snapshot(ushort universe) =>
        new(universe, _merger.GetOutput(universe).ToArray(), _merger.HasSignal(universe));

    private void Raise(DmxUniverseUpdate update)
    {
        try
        {
            UniverseChanged?.Invoke(update);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "sACN: błąd w obsłudze universe {Universe}", update.Universe);
        }
    }

    public IReadOnlyList<SacnSourceInfo> GetSources(ushort universe)
    {
        lock (_sync)
            return _merger.GetSources(universe);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _socket?.Dispose();
        _cts.Dispose();
    }
}
