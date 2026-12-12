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
/// Wires DMX input → layer controllers → AMCP. Keeps the AMCP connection up and the media index loaded.
/// Commands are sent one at a time in the order the controllers produced them.
/// Commands produced while Caspar is disconnected are dropped (a stale PLAY later would be worse).
/// </summary>
public sealed class BridgeEngine : IAsyncDisposable
{
    private readonly BridgeConfig _config;
    private readonly IAmcpClient _amcp;
    private readonly IDmxInput _input;
    private readonly ILogger _log;
    private readonly List<LayerController> _controllers;
    private readonly object _sync = new();
    private readonly Channel<(LayerController Layer, LayerAction Action)> _queue =
        Channel.CreateUnbounded<(LayerController, LayerAction)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _tasks = [];

    public BridgeEngine(BridgeConfig config, IAmcpClient amcp, IDmxInput input, ILoggerFactory? loggers = null)
    {
        loggers ??= NullLoggerFactory.Instance;
        _config = config;
        _amcp = amcp;
        _input = input;
        _log = loggers.CreateLogger<BridgeEngine>();
        Library = new MediaLibrary(amcp, loggers.CreateLogger<MediaLibrary>());
        _controllers = config.Layers.Select(l => new LayerController(l, () => Library.Current)).ToList();
    }

    public MediaLibrary Library { get; }

    public IReadOnlyList<LayerController> Layers => _controllers;

    /// <summary>How often the AMCP connection is checked and retried.</summary>
    public TimeSpan ReconnectInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Raised after each command: layer, command, response (null on failure).</summary>
    public event Action<LayerController, string, AmcpResponse?>? CommandSent;

    public void Start()
    {
        var errors = _config.Validate().ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException("Błędna konfiguracja:\n" + string.Join("\n", errors));

        Library.Changed += _ => Enqueue(c => c.Retry());
        _input.UniverseChanged += OnUniverse;

        var ct = _cts.Token;
        _tasks.Add(Task.Run(() => ConnectionLoopAsync(ct)));
        _tasks.Add(Task.Run(() => TickLoopAsync(ct)));
        _tasks.Add(Task.Run(() => CommandLoopAsync(ct)));

        _input.Start(_controllers.Select(c => c.Config.Universe).Distinct());
    }

    private static long NowMs => Environment.TickCount64;

    private void OnUniverse(DmxUniverseUpdate update)
    {
        var now = NowMs;
        Enqueue(c => c.Config.Universe != update.Universe ? []
            : update.HasSignal ? c.OnDmx(update.Data.Span, now)
            : c.OnSignalLost());
    }

    private void Enqueue(Func<LayerController, IReadOnlyList<LayerAction>> step)
    {
        lock (_sync)
        {
            foreach (var controller in _controllers)
            {
                foreach (var action in step(controller))
                    _queue.Writer.TryWrite((controller, action));
            }
        }
    }

    private async Task TickLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = NowMs;
                Enqueue(c => c.Tick(now));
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
                if (action is ClipNotFound missing)
                    await HandleMissingClipAsync(layer, missing, ct).ConfigureAwait(false);
                else if (action.ToAmcp(layer.Config.Target) is { } command)
                    await SendAsync(layer, command, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandleMissingClipAsync(LayerController layer, ClipNotFound missing, CancellationToken ct)
    {
        _log.LogInformation("[{Layer}] Bank {Bank:000} slot {Slot:000} nie ma w indeksie, odświeżam CLS",
            layer.Config.Name, missing.Bank, missing.Slot);
        try
        {
            // A changed index raises Library.Changed, which retries every controller.
            await Library.RefreshAsync(ct).ConfigureAwait(false);
        }
        catch (AmcpException ex)
        {
            _log.LogWarning("Odświeżenie indeksu nie powiodło się: {Error}", ex.Message);
        }

        bool stillMissing;
        lock (_sync)
            stillMissing = layer.Unresolved == (missing.Bank, missing.Slot);
        if (stillMissing)
            _log.LogWarning("[{Layer}] Brak klipu: bank {Bank:000} slot {Slot:000}", layer.Config.Name, missing.Bank, missing.Slot);
    }

    private async Task SendAsync(LayerController layer, string command, CancellationToken ct)
    {
        if (!_amcp.IsConnected)
        {
            _log.LogWarning("[{Layer}] Brak połączenia z Casparem, pominięto: {Command}", layer.Config.Name, command);
            CommandSent?.Invoke(layer, command, null);
            return;
        }

        try
        {
            var response = await _amcp.SendAsync(command, ct).ConfigureAwait(false);
            if (response.IsSuccess)
                _log.LogInformation("[{Layer}] {Command} → {Status}", layer.Config.Name, command, response.StatusLine);
            else
                _log.LogWarning("[{Layer}] {Command} → {Status}", layer.Config.Name, command, response.StatusLine);
            CommandSent?.Invoke(layer, command, response);
        }
        catch (AmcpException ex)
        {
            _log.LogWarning("[{Layer}] {Command} nie powiodło się: {Error}", layer.Config.Name, command, ex.Message);
            CommandSent?.Invoke(layer, command, null);
        }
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
                        _log.LogInformation("Połączono z CasparCG {Host}:{Port}", _config.Caspar.Host, _config.Caspar.Port);
                        reportedFailure = false;
                        await Library.RefreshAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (!reportedFailure)
                            _log.LogWarning("Brak połączenia z CasparCG {Host}:{Port}: {Error}. Ponawiam co {Interval} s",
                                _config.Caspar.Host, _config.Caspar.Port, ex.Message, ReconnectInterval.TotalSeconds);
                        reportedFailure = true;
                    }
                }
                await Task.Delay(ReconnectInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _input.UniverseChanged -= OnUniverse;
        _cts.Cancel();
        _queue.Writer.TryComplete();
        await Task.WhenAll(_tasks).ConfigureAwait(false);
        _input.Dispose();
        await _amcp.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
