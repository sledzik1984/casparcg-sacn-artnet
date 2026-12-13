using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using CasparBridge.Amcp;
using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Core.Layers;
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
    public volatile bool ClsFails;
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
            // The reply is decided before the command is reported, so a test reacting to the command
            // (e.g. changing ClsFails) cannot change the answer to it.
            var reply = line switch
            {
                "CLS" when ClsFails => "501 CLS FAILED\r\n",
                "CLS" => "200 CLS OK\r\n" + string.Concat(Media.Select(m => $"\"{m}\"  MOVIE  1 20261212185206 100 1/25\r\n")) + "\r\n",
                "INFO" => "200 INFO OK\r\n1 720p5000 PLAYING\r\n2 1080i5000 PLAYING\r\n\r\n",
                _ => $"202 {line.Split(' ')[0]} OK\r\n",
            };
            Commands.Writer.TryWrite(line);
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

    public int LocalPort => 0;

    public IReadOnlyList<DmxSourceInfo> GetSources(ushort universe) => [];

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
    private readonly FakeDmxInput _sacn = new();
    private readonly FakeDmxInput _artNet = new();
    private BridgeEngine _engine = null!;

    public async Task InitializeAsync()
    {
        _caspar.Media = ["001_TEST/001_FIRST", "001_TEST/002_SECOND"];
        // A and B overlap on purpose (B starts inside A's footprint); their MIXER control is off.
        var config = new BridgeConfig
        {
            Caspar = { Host = "127.0.0.1", Port = _caspar.Port },
            Layers =
            [
                new LayerConfig { Name = "A", Universe = 2, StartAddress = 1, CasparChannel = 1, CasparLayer = 10, DebounceMs = 30, ControlMixer = false },
                new LayerConfig { Name = "B", Universe = 2, StartAddress = 4, CasparChannel = 1, CasparLayer = 20, DebounceMs = 30, ControlMixer = false,
                    OnSignalLoss = SignalLossBehavior.Clear },
                new LayerConfig { Name = "Art", Protocol = DmxProtocol.ArtNet, Universe = 2, StartAddress = 1, CasparChannel = 2, CasparLayer = 5, DebounceMs = 0 },
            ],
        };
        _engine = new BridgeEngine(config, new AmcpClient(),
            new Dictionary<DmxProtocol, IDmxInput> { [DmxProtocol.Sacn] = _sacn, [DmxProtocol.ArtNet] = _artNet })
        {
            ReconnectInterval = TimeSpan.FromMilliseconds(100),
        };
        _engine.Start();
        Assert.Equal("INFO", await _caspar.NextCommandAsync()); // channel frame rates
        Assert.Equal("CLS", await _caspar.NextCommandAsync());  // initial index load

        // The fake server has received CLS, but the engine may not have built the index from the answer yet.
        // DMX arriving before that would (correctly) trigger another CLS and shift the expected commands.
        for (var i = 0; i < 300 && _engine.Library.Current.Banks.Count == 0; i++)
            await Task.Delay(10);
        Assert.NotEmpty(_engine.Library.Current.Banks);
    }

    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        await _caspar.DisposeAsync();
    }

    [Fact]
    public async Task Status_reports_signal_clip_and_last_command()
    {
        _sacn.Send(2, 1, 1, 2, 20);
        Assert.Equal("PLAY 1-10 \"001_TEST/002_SECOND\"", await _caspar.NextCommandAsync());

        LayerStatus? a = null;
        for (var i = 0; i < 100 && a?.LastResult is null; i++)
        {
            await Task.Delay(10);
            a = _engine.GetStatus().Layers.Single(l => l.Name == "A");
        }

        var status = _engine.GetStatus();
        Assert.True(status.Connected);
        Assert.Equal(50, status.ChannelFps[1]);
        Assert.Null(status.MediaError);
        Assert.NotNull(a);
        Assert.True(a.HasSignal);
        Assert.Equal((1, 2), (a.Bank, a.Slot));
        Assert.Equal(Transport.Play, a.Transport);
        Assert.Equal("001_TEST/002_SECOND", a.Clip);
        Assert.Equal(LayerPlayState.Playing, a.PlayState);
        Assert.Equal("PLAY 1-10 \"001_TEST/002_SECOND\"", a.LastCommand);
        Assert.Equal("202 PLAY OK", a.LastResult);
        Assert.False(a.LastCommandFailed);
        Assert.False(status.Layers.Single(l => l.Name == "Art").HasSignal);
    }

    [Fact]
    public async Task Subscribes_configured_universes_per_protocol()
    {
        await Task.Yield();
        Assert.Equal([2], _sacn.Universes);
        Assert.Equal([2], _artNet.Universes);
    }

    [Fact]
    public async Task Dmx_change_plays_clip_on_the_right_layer()
    {
        _sacn.Send(2, 1, 1, 2, 20, 1, 1, 20);

        var commands = new[] { await _caspar.NextCommandAsync(), await _caspar.NextCommandAsync() };
        Assert.Contains("PLAY 1-10 \"001_TEST/002_SECOND\"", commands);
        Assert.Contains("PLAY 1-20 \"001_TEST/001_FIRST\"", commands);
    }

    [Fact]
    public async Task Fade_uses_channel_fps_from_info()
    {
        // Fake INFO reports channel 1 at 50 fps; fade 20 × 0.1 s = 2 s = 100 frames.
        var data = new byte[25];
        data[0] = 1; data[1] = 1; data[2] = 20; data[6] = 20;
        _sacn.Send(2, 1, data);

        Assert.Equal("PLAY 1-10 \"001_TEST/001_FIRST\" MIX 100", await _caspar.NextCommandAsync());
    }

    [Fact]
    public async Task Missing_clip_triggers_cls_and_plays_after_it_appears()
    {
        _caspar.Media = ["001_TEST/001_FIRST", "001_TEST/002_SECOND", "002_NEW/001_JUST_COPIED"];

        _sacn.Send(2, 1, 2, 1, 20);

        Assert.Equal("CLS", await _caspar.NextCommandAsync());
        Assert.Equal("PLAY 1-10 \"002_NEW/001_JUST_COPIED\"", await _caspar.NextCommandAsync());
    }

    [Fact]
    public async Task Signal_loss_clears_only_layers_configured_to_clear()
    {
        _sacn.Send(2, 1, 1, 1, 20, 1, 2, 20);
        await _caspar.NextCommandAsync();
        await _caspar.NextCommandAsync();

        _sacn.Lose(2);

        Assert.Equal("CLEAR 1-20", await _caspar.NextCommandAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _caspar.NextCommandAsync(300));
    }

    [Fact]
    public async Task ArtNet_layer_gets_mixer_state_then_clip()
    {
        // Same universe number on Art-Net must not reach the sACN layers.
        _artNet.Send(2, 1, 1, 1, 20, 255, 128);

        var commands = new List<string>();
        for (var i = 0; i < 9; i++)
            commands.Add(await _caspar.NextCommandAsync());

        Assert.Contains("PLAY 2-5 \"001_TEST/001_FIRST\"", commands);
        Assert.Contains("MIXER 2-5 ANCHOR 0.5 0.5", commands);
        Assert.Contains("MIXER 2-5 OPACITY 1", commands);
        Assert.Contains("MIXER 2-5 VOLUME 0.501961", commands);
        Assert.Contains("MIXER 2-5 ROTATION -180", commands);
        Assert.Contains("MIXER 2-5 BLEND normal", commands);
        Assert.Contains("MIXER 2-5 SATURATION 0", commands);
        Assert.Contains("MIXER 2-5 CROP 0 0 1 1", commands);
        Assert.DoesNotContain(commands, c => c.Contains(" 1-10") || c.Contains(" 1-20"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _caspar.NextCommandAsync(300));
    }

    [Fact]
    public async Task Mixer_updates_send_only_changes()
    {
        var data = new byte[25];
        data[3] = 255; data[4] = 255;
        data[7] = 0x80; data[9] = 0x80; data[11] = 0x40; data[13] = 0x80; // neutral
        _artNet.Send(2, 1, data);
        for (var i = 0; i < 8; i++)
            await _caspar.NextCommandAsync(); // ANCHOR, OPACITY, VOLUME, FILL, ROTATION, CROP, SATURATION, BLEND

        data[3] = 0;
        _artNet.Send(2, 1, data);

        Assert.Equal("MIXER 2-5 OPACITY 0", await _caspar.NextCommandAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _caspar.NextCommandAsync(300));
    }
}

public sealed class BridgeEngineClsFailureTests
{
    [Fact]
    public async Task Failed_cls_on_connect_keeps_connection_and_index_loads_later()
    {
        await using var caspar = new FakeCaspar { Media = ["001_TEST/001_FIRST"], ClsFails = true };
        var sacn = new FakeDmxInput();
        var config = new BridgeConfig
        {
            Caspar = { Host = "127.0.0.1", Port = caspar.Port },
            Layers = [new LayerConfig { Name = "A", Universe = 1, StartAddress = 1, CasparChannel = 1, CasparLayer = 10, DebounceMs = 0, ControlMixer = false }],
        };
        await using var engine = new BridgeEngine(config, new AmcpClient(), new Dictionary<DmxProtocol, IDmxInput> { [DmxProtocol.Sacn] = sacn })
        {
            ReconnectInterval = TimeSpan.FromMilliseconds(100),
        };
        engine.Start();
        Assert.Equal("INFO", await caspar.NextCommandAsync());
        Assert.Equal("CLS", await caspar.NextCommandAsync());   // 501: media scanner down

        caspar.ClsFails = false;                                 // scanner started
        sacn.Send(1, 1, 1, 1, 20);

        Assert.Equal("CLS", await caspar.NextCommandAsync());   // refresh on the missing clip, no reconnect
        Assert.Equal("PLAY 1-10 \"001_TEST/001_FIRST\"", await caspar.NextCommandAsync());
    }
}