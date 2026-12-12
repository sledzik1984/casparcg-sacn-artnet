using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using CasparBridge.Amcp;
using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Dmx;

namespace CasparBridge.Tests;

/// <summary>Scripted AMCP server: answers CLS with <see cref="Media"/>, everything else with 202.</summary>
internal sealed class FakeCaspar : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public FakeCaspar()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public volatile string[] Media = [];
    public Channel<string> Commands { get; } = Channel.CreateUnbounded<string>();

    public async Task<string> NextCommandAsync(int timeoutMs = 3000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        return await Commands.Reader.ReadAsync(cts.Token);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                try
                {
                    await ServeAsync(client);
                }
                catch (IOException) { } // client went away
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
        catch (InvalidOperationException) { } // listener stopped
    }

    private async Task ServeAsync(TcpClient client)
    {
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(_cts.Token) is { } line)
        {
            Commands.Writer.TryWrite(line);
            var reply = line == "CLS"
                ? "200 CLS OK\r\n" + string.Concat(Media.Select(m => $"\"{m}\"  MOVIE  1 20261212185206 100 1/25\r\n")) + "\r\n"
                : $"202 {line.Split(' ')[0]} OK\r\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), _cts.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        await _loop;
    }
}

internal sealed class FakeDmxInput : IDmxInput
{
    public event Action<DmxUniverseUpdate>? UniverseChanged;
    public ushort[] Universes { get; private set; } = [];

    public void Start(IEnumerable<ushort> universes) => Universes = universes.ToArray();

    public void Send(ushort universe, int address, params byte[] values)
    {
        var data = new byte[DmxUniverse.Size];
        values.CopyTo(data, address - 1);
        UniverseChanged?.Invoke(new DmxUniverseUpdate(universe, data, true));
    }

    public void Lose(ushort universe) =>
        UniverseChanged?.Invoke(new DmxUniverseUpdate(universe, new byte[DmxUniverse.Size], false));

    public void Dispose() { }
}

public sealed class BridgeEngineTests : IAsyncLifetime
{
    private readonly FakeCaspar _caspar = new();
    private readonly FakeDmxInput _dmx = new();
    private BridgeEngine _engine = null!;

    public async Task InitializeAsync()
    {
        _caspar.Media = ["001_TEST/001_FIRST", "001_TEST/002_SECOND"];
        var config = new BridgeConfig
        {
            Caspar = { Host = "127.0.0.1", Port = _caspar.Port },
            Layers =
            [
                new LayerConfig { Name = "A", Universe = 2, StartAddress = 1, CasparChannel = 1, CasparLayer = 10, DebounceMs = 30 },
                new LayerConfig { Name = "B", Universe = 2, StartAddress = 4, CasparChannel = 1, CasparLayer = 20, DebounceMs = 30,
                    OnSignalLoss = SignalLossBehavior.Clear },
            ],
        };
        _engine = new BridgeEngine(config, new AmcpClient(), _dmx) { ReconnectInterval = TimeSpan.FromMilliseconds(100) };
        _engine.Start();
        Assert.Equal("CLS", await _caspar.NextCommandAsync()); // initial index load on connect
    }

    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        await _caspar.DisposeAsync();
    }

    [Fact]
    public async Task Subscribes_configured_universes()
    {
        await Task.Yield();
        Assert.Equal([2], _dmx.Universes);
    }

    [Fact]
    public async Task Dmx_change_plays_clip_on_the_right_layer()
    {
        _dmx.Send(2, 1, 1, 2, 20, 1, 1, 20);

        var commands = new[] { await _caspar.NextCommandAsync(), await _caspar.NextCommandAsync() };
        Assert.Contains("PLAY 1-10 \"001_TEST/002_SECOND\"", commands);
        Assert.Contains("PLAY 1-20 \"001_TEST/001_FIRST\"", commands);
    }

    [Fact]
    public async Task Missing_clip_triggers_cls_and_plays_after_it_appears()
    {
        _caspar.Media = ["001_TEST/001_FIRST", "001_TEST/002_SECOND", "002_NEW/001_JUST_COPIED"];

        _dmx.Send(2, 1, 2, 1, 20);

        Assert.Equal("CLS", await _caspar.NextCommandAsync());
        Assert.Equal("PLAY 1-10 \"002_NEW/001_JUST_COPIED\"", await _caspar.NextCommandAsync());
    }

    [Fact]
    public async Task Signal_loss_clears_only_layers_configured_to_clear()
    {
        _dmx.Send(2, 1, 1, 1, 20, 1, 2, 20);
        await _caspar.NextCommandAsync();
        await _caspar.NextCommandAsync();

        _dmx.Lose(2);

        Assert.Equal("CLEAR 1-20", await _caspar.NextCommandAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _caspar.NextCommandAsync(300));
    }
}
