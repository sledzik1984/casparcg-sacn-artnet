using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CasparBridge.Dmx;

/// <summary>
/// Common UDP receive loop for DMX-over-IP protocols: parses packets, merges sources per universe,
/// expires silent sources and raises <see cref="UniverseChanged"/> on every change.
/// </summary>
public abstract class UdpDmxReceiver : IDmxInput
{
    private readonly int _port;
    private readonly DmxMerger _merger;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();
    private Socket? _socket;

    protected UdpDmxReceiver(string protocol, int port, int sourceTimeoutMs, ILogger? log)
    {
        Protocol = protocol;
        _port = port;
        Log = log ?? NullLogger.Instance;
        _merger = new DmxMerger { SourceTimeoutMs = sourceTimeoutMs };
    }

    protected string Protocol { get; }
    protected ILogger Log { get; }
    protected IReadOnlySet<ushort> Universes { get; private set; } = new HashSet<ushort>();

    public event Action<DmxUniverseUpdate>? UniverseChanged;

    public int LocalPort => (_socket?.LocalEndPoint as IPEndPoint)?.Port ?? 0;

    /// <summary>Parses a datagram. Return false to ignore it.</summary>
    protected abstract bool TryParse(ReadOnlySpan<byte> datagram, IPEndPoint sender, out DmxPacket packet);

    /// <summary>Extra socket setup after bind (multicast membership, broadcast).</summary>
    protected virtual void Configure(Socket socket) { }

    public void Start(IEnumerable<ushort> universes)
    {
        if (_socket is not null)
            throw new InvalidOperationException("Already started.");

        Universes = universes.ToHashSet();

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        if (OperatingSystem.IsWindows())
        {
            // Ignore ICMP "port unreachable" resets, which would otherwise fail ReceiveFrom.
            const int SIO_UDP_CONNRESET = -1744830452;
            socket.IOControl(SIO_UDP_CONNRESET, [0], null);
        }
        socket.ReceiveBufferSize = 1 << 20;
        socket.Bind(new IPEndPoint(IPAddress.Any, _port));
        _socket = socket;
        Configure(socket);

        Log.LogInformation("{Protocol}: listening on port {Port}, universe {Universes}",
            Protocol, LocalPort, string.Join(", ", Universes.Order()));

        _ = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token));
        _ = Task.Run(() => ExpireLoopAsync(_cts.Token));
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[1500];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                Log.LogWarning("{Protocol}: receive error: {Error}", Protocol, ex.Message);
                continue;
            }

            if (!TryParse(buffer.AsSpan(0, result.ReceivedBytes), (IPEndPoint)result.RemoteEndPoint, out var packet)
                || !Universes.Contains(packet.Universe))
            {
                continue;
            }

            // Events are raised under the lock so receive and expiry updates cannot be reordered.
            lock (_sync)
            {
                var hadSignal = _merger.HasSignal(packet.Universe);
                if (!_merger.Process(packet, Environment.TickCount64))
                    continue;

                var hasSignal = _merger.HasSignal(packet.Universe);
                if (!hadSignal && hasSignal)
                    Log.LogInformation("{Protocol}: signal on universe {Universe} from \"{Source}\" (priority {Priority})",
                        Protocol, packet.Universe, packet.SourceName, packet.Priority);
                else if (hadSignal && !hasSignal)
                    Log.LogWarning("{Protocol}: signal lost on universe {Universe} (\"{Source}\" terminated the stream)",
                        Protocol, packet.Universe, packet.SourceName);
                Raise(Snapshot(packet.Universe));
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
                            Log.LogWarning("{Protocol}: signal lost on universe {Universe}", Protocol, u.Universe);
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
            Log.LogError(ex, "{Protocol}: error handling universe {Universe}", Protocol, update.Universe);
        }
    }

    public IReadOnlyList<DmxSourceInfo> GetSources(ushort universe)
    {
        lock (_sync)
            return _merger.GetSources(universe);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _socket?.Dispose();
        _cts.Dispose();
        GC.SuppressFinalize(this);
    }
}
