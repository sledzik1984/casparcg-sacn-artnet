using System.Threading.Channels;
using CasparBridge.Amcp;
using CasparBridge.Core.Config;
using CasparBridge.Core.Layers;
using CasparBridge.Core.Media;
using CasparBridge.Dmx;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CasparBridge.Core;

/// <summary>
/// Wires DMX inputs → layer controllers → AMCP. Keeps the AMCP connection up and the media index loaded.
/// Commands are sent one at a time in the order the controllers produced them.
/// MIXER updates are coalesced per layer: while one is queued, newer DMX values replace it (latest wins).
/// Commands produced while Caspar is disconnected are dropped (a stale PLAY later would be worse);
/// MIXER state is re-sent in full after every (re)connect.
/// </summary>
public sealed class BridgeEngine : IAsyncDisposable
{
    private sealed class LayerState(LayerController controller)
    {
        public LayerController Controller { get; } = controller;
        public MixerInputs? SentMixer;
        public bool MixerFlushQueued;
        public bool HasSignal;
        public string? LastCommand;
        public string? LastResult;
        public bool LastCommandFailed;
        public DateTime? LastCommandAt;
    }

    /// <summary>Queue marker: send the layer's current MIXER values.</summary>
    private sealed record FlushMixer : LayerAction
    {
        public static readonly FlushMixer Instance = new();
        public override string? ToAmcp(AmcpTarget t) => null;
    }

    private readonly BridgeConfig _config;
    private readonly IAmcpClient _amcp;
    private readonly IReadOnlyDictionary<DmxProtocol, IDmxInput> _inputs;
    private readonly ILogger _log;
    private readonly List<LayerState> _layers;
    private readonly object _sync = new();
    private readonly Channel<(LayerState Layer, LayerAction Action)> _queue =
        Channel.CreateUnbounded<(LayerState, LayerAction)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _tasks = [];
    private readonly List<(IDmxInput Input, Action<DmxUniverseUpdate> Handler)> _subscriptions = [];
    private volatile IReadOnlyDictionary<int, double> _channelFps = new Dictionary<int, double>();
    private volatile string? _connectionError;

    public BridgeEngine(BridgeConfig config, IAmcpClient amcp, IReadOnlyDictionary<DmxProtocol, IDmxInput> inputs,
        ILoggerFactory? loggers = null)
    {
        loggers ??= NullLoggerFactory.Instance;
        _config = config;
        _amcp = amcp;
        _inputs = inputs;
        _log = loggers.CreateLogger<BridgeEngine>();
        Library = new MediaLibrary(amcp, loggers.CreateLogger<MediaLibrary>());
        _layers = config.Layers.Select(l => new LayerState(new LayerController(l, () => Library.Current))).ToList();
    }

    public MediaLibrary Library { get; }

    public IEnumerable<LayerController> Layers => _layers.Select(l => l.Controller);

    /// <summary>How often the AMCP connection is checked and retried.</summary>
    public TimeSpan ReconnectInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Raised after each command: layer, command, response (null on failure).</summary>
    public event Action<LayerController, string, AmcpResponse?>? CommandSent;

    public void Start()
    {
        var errors = _config.Validate().ToList();
        foreach (var protocol in _config.Layers.Select(l => l.Protocol).Distinct())
        {
            if (!_inputs.ContainsKey(protocol))
                errors.Add($"No input for {protocol}");
        }
        if (errors.Count > 0)
            throw new InvalidOperationException("Invalid configuration:\n" + string.Join("\n", errors));

        Library.Changed += _ => Post(l => l.Controller.Retry());

        var ct = _cts.Token;
        _tasks.Add(Task.Run(() => ConnectionLoopAsync(ct)));
        _tasks.Add(Task.Run(() => TickLoopAsync(ct)));
        _tasks.Add(Task.Run(() => CommandLoopAsync(ct)));

        foreach (var group in _config.Layers.GroupBy(l => l.Protocol))
        {
            var input = _inputs[group.Key];
            var protocol = group.Key;
            Action<DmxUniverseUpdate> handler = u => OnUniverse(protocol, u);
            input.UniverseChanged += handler;
            _subscriptions.Add((input, handler));
            input.Start(group.Select(l => l.Universe).Distinct());
        }
    }

    private static long NowMs => Environment.TickCount64;

    private AmcpTarget TargetOf(LayerConfig c) =>
        new(c.Target, _channelFps.TryGetValue(c.CasparChannel, out var fps) ? fps : _config.Caspar.FallbackFps);

    private void OnUniverse(DmxProtocol protocol, DmxUniverseUpdate update)
    {
        var now = NowMs;
        lock (_sync)
        {
            foreach (var layer in _layers)
            {
                var c = layer.Controller;
                if (c.Config.Protocol != protocol || c.Config.Universe != update.Universe)
                    continue;
                layer.HasSignal = update.HasSignal;
                if (update.HasSignal)
                {
                    PostLocked(layer, c.OnDmx(update.Data.Span, now));
                    RequestMixerFlushLocked(layer);
                }
                else
                {
                    PostLocked(layer, c.OnSignalLost());
                }
            }
        }
    }

    private void Post(Func<LayerState, IReadOnlyList<LayerAction>> step)
    {
        lock (_sync)
        {
            foreach (var layer in _layers)
                PostLocked(layer, step(layer));
        }
    }

    private void PostLocked(LayerState layer, IReadOnlyList<LayerAction> actions)
    {
        foreach (var action in actions)
            _queue.Writer.TryWrite((layer, action));
    }

    private void RequestMixerFlushLocked(LayerState layer)
    {
        if (!layer.Controller.Config.ControlMixer || layer.MixerFlushQueued
            || layer.Controller.Mixer is not { } desired || desired == layer.SentMixer)
        {
            return;
        }
        layer.MixerFlushQueued = true;
        _queue.Writer.TryWrite((layer, FlushMixer.Instance));
    }

    private async Task TickLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = NowMs;
                Post(l => l.Controller.Tick(now));
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task CommandLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var (layer, action) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                switch (action)
                {
                    case FlushMixer:
                        await SendMixerAsync(layer, ct).ConfigureAwait(false);
                        break;
                    case ClipNotFound missing:
                        await HandleMissingClipAsync(layer, missing, ct).ConfigureAwait(false);
                        break;
                    default:
                        if (action.ToAmcp(TargetOf(layer.Controller.Config)) is { } command)
                            await SendAsync(layer, command, LogLevel.Information, ct).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendMixerAsync(LayerState layer, CancellationToken ct)
    {
        List<string> commands;
        lock (_sync)
        {
            layer.MixerFlushQueued = false;
            if (layer.Controller.Mixer is not { } desired || !_amcp.IsConnected)
                return; // re-sent in full after connecting
            commands = MixerCommands.Diff(layer.SentMixer, desired, layer.Controller.Config.Target).ToList();
            layer.SentMixer = desired;
        }

        foreach (var command in commands)
        {
            if (!await SendAsync(layer, command, LogLevel.Debug, ct).ConfigureAwait(false))
            {
                lock (_sync)
                    layer.SentMixer = null; // unknown now: re-send everything next time
                return;
            }
        }
    }

    private async Task HandleMissingClipAsync(LayerState state, ClipNotFound missing, CancellationToken ct)
    {
        var layer = state.Controller;
        _log.LogInformation("[{Layer}] Bank {Bank:000} slot {Slot:000} not in the index, refreshing CLS",
            layer.Config.Name, missing.Bank, missing.Slot);
        try
        {
            // A changed index raises Library.Changed, which retries every controller.
            await Library.RefreshAsync(ct).ConfigureAwait(false);
        }
        catch (AmcpException ex)
        {
            _log.LogWarning("Index refresh failed: {Error}", ex.Message);
        }

        bool stillMissing;
        lock (_sync)
            stillMissing = layer.Unresolved == (missing.Bank, missing.Slot);
        if (stillMissing)
        {
            _log.LogWarning("[{Layer}] No clip: bank {Bank:000} slot {Slot:000}", layer.Config.Name, missing.Bank, missing.Slot);
            Record(state, $"bank {missing.Bank:000} slot {missing.Slot:000}", "not in the media index", failed: true);
        }
    }

    /// <returns>True when Caspar answered with a 2xx code.</returns>
    private async Task<bool> SendAsync(LayerState state, string command, LogLevel successLevel, CancellationToken ct)
    {
        var layer = state.Controller;
        // MIXER commands (sent at Debug level) are too frequent to be the "last command" of a layer.
        var record = successLevel >= LogLevel.Information;
        if (!_amcp.IsConnected)
        {
            _log.LogWarning("[{Layer}] Not connected to Caspar, dropped: {Command}", layer.Config.Name, command);
            if (record)
                Record(state, command, "dropped: not connected", failed: true);
            CommandSent?.Invoke(layer, command, null);
            return false;
        }

        try
        {
            var response = await _amcp.SendAsync(command, ct).ConfigureAwait(false);
            _log.Log(response.IsSuccess ? successLevel : LogLevel.Warning,
                "[{Layer}] {Command} → {Status}", layer.Config.Name, command, response.StatusLine);
            if (record || !response.IsSuccess)
                Record(state, command, response.StatusLine, failed: !response.IsSuccess);
            CommandSent?.Invoke(layer, command, response);
            return response.IsSuccess;
        }
        catch (AmcpException ex)
        {
            _log.LogWarning("[{Layer}] {Command} failed: {Error}", layer.Config.Name, command, ex.Message);
            Record(state, command, ex.Message, failed: true);
            CommandSent?.Invoke(layer, command, null);
            return false;
        }
    }

    private void Record(LayerState state, string command, string result, bool failed)
    {
        lock (_sync)
        {
            state.LastCommand = command;
            state.LastResult = result;
            state.LastCommandFailed = failed;
            state.LastCommandAt = DateTime.Now;
        }
    }

    /// <summary>Snapshot for status display. Safe to call from any thread.</summary>
    public BridgeStatus GetStatus()
    {
        // Sources are read before taking _sync: inputs raise events under their own lock and then take _sync.
        var sources = _layers
            .Select(l => _inputs.TryGetValue(l.Controller.Config.Protocol, out var input)
                ? input.GetSources(l.Controller.Config.Universe)
                : (IReadOnlyList<DmxSourceInfo>)[])
            .ToList();
        var ports = _inputs.ToDictionary(i => i.Key, i => i.Value.LocalPort);

        List<LayerStatus> layers;
        lock (_sync)
        {
            layers = _layers.Select((l, i) =>
            {
                var c = l.Controller;
                return new LayerStatus(c.Config.Name, c.Config.Protocol, c.Config.Universe, c.Config.StartAddress,
                    c.Config.Target, l.HasSignal, sources[i], c.Bank, c.Slot, c.Transport, c.ForegroundClip, c.PlayState,
                    c.Looping, c.FadeOutArmed, c.Held, c.BackgroundClip, c.Unresolved, l.LastCommand, l.LastResult,
                    l.LastCommandFailed, l.LastCommandAt);
            }).ToList();
        }

        var connected = _amcp.IsConnected;
        return new BridgeStatus(connected, _config.Caspar.Host, _config.Caspar.Port, connected ? null : _connectionError,
            _channelFps, ports, Library.LastError, layers);
    }

    private async Task ConnectionLoopAsync(CancellationToken ct)
    {
        var reportedFailure = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_amcp.IsConnected)
                {
                    try
                    {
                        await _amcp.ConnectAsync(_config.Caspar.Host, _config.Caspar.Port, ct).ConfigureAwait(false);
                        _log.LogInformation("Connected to CasparCG {Host}:{Port}", _config.Caspar.Host, _config.Caspar.Port);
                        _connectionError = null;
                        reportedFailure = false;
                        await OnConnectedAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _connectionError = ex.Message;
                        if (!reportedFailure)
                            _log.LogWarning("Cannot connect to CasparCG {Host}:{Port}: {Error}. Retrying every {Interval} s",
                                _config.Caspar.Host, _config.Caspar.Port, ex.Message, ReconnectInterval.TotalSeconds);
                        reportedFailure = true;
                    }
                }
                await Task.Delay(ReconnectInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task OnConnectedAsync(CancellationToken ct)
    {
        var info = await _amcp.SendAsync("INFO", ct).ConfigureAwait(false);
        if (info.IsSuccess)
        {
            _channelFps = ChannelFormats.ParseInfo(info.Data);
            foreach (var (channel, fps) in _channelFps)
                _log.LogInformation("Channel {Channel}: {Fps} fps", channel, fps);
        }
        foreach (var channel in _config.Layers.Select(l => l.CasparChannel).Distinct())
        {
            if (!_channelFps.ContainsKey(channel))
                _log.LogWarning("Unknown format of channel {Channel}, fades use {Fps} fps", channel, _config.Caspar.FallbackFps);
        }

        try
        {
            await Library.RefreshAsync(ct).ConfigureAwait(false);
        }
        catch (AmcpCommandException ex)
        {
            // Caspar is up but CLS failed (e.g. the media scanner is not running). Stay connected:
            // the index is refreshed again when a clip that is not in it is selected.
            _log.LogWarning("Media index refresh failed: {Error}. Is the media scanner running?", ex.Message);
        }

        lock (_sync)
        {
            foreach (var layer in _layers)
            {
                layer.SentMixer = null;
                RequestMixerFlushLocked(layer);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (input, handler) in _subscriptions)
            input.UniverseChanged -= handler;
        _cts.Cancel();
        _queue.Writer.TryComplete();
        await Task.WhenAll(_tasks).ConfigureAwait(false);
        foreach (var input in _inputs.Values)
            input.Dispose();
        await _amcp.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
