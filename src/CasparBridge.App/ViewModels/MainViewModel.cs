using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using CasparBridge.App.Services;
using CasparBridge.Amcp;
using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Core.Media;

namespace CasparBridge.App.ViewModels;

public enum Health { Off, Ok, Warning, Error }

/// <summary>Polls the engine status (4×/s) and exposes it to the main window and the tray icon.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly BridgeService _service;
    private readonly DispatcherTimer _timer;
    private MediaIndex? _shownIndex;

    private string _casparText = "";
    private string _casparDetail = "";
    private Health _casparHealth;
    private string _dmxText = "";
    private string _dmxDetail = "";
    private Health _dmxHealth;
    private string _mediaText = "";
    private string _mediaDetail = "";
    private Health _mediaHealth;
    private Health _overall;
    private string? _bridgeError;
    private string _mediaSummary = "";

    public MainViewModel(BridgeService service)
    {
        _service = service;
        Settings = new SettingsViewModel(service);
        RestartCommand = new AsyncCommand(service.RestartAsync);
        RefreshMediaCommand = new AsyncCommand(RefreshMediaAsync, () => _service.Engine is not null);

        service.EngineChanged += () =>
        {
            Layers.Clear();
            _shownIndex = null;
            Refresh();
        };

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Refresh(),
            Dispatcher.CurrentDispatcher);
        _timer.Start();
        Refresh();
    }

    public SettingsViewModel Settings { get; }
    public ObservableCollection<LayerRowViewModel> Layers { get; } = [];
    public ObservableCollection<MediaRowViewModel> Media { get; } = [];
    public ObservableCollection<string> MediaIssues { get; } = [];

    public ICommand RestartCommand { get; }
    public ICommand RefreshMediaCommand { get; }

    public string CasparText { get => _casparText; private set => Set(ref _casparText, value); }
    public string CasparDetail { get => _casparDetail; private set => Set(ref _casparDetail, value); }
    public Health CasparHealth { get => _casparHealth; private set => Set(ref _casparHealth, value); }
    public string DmxText { get => _dmxText; private set => Set(ref _dmxText, value); }
    public string DmxDetail { get => _dmxDetail; private set => Set(ref _dmxDetail, value); }
    public Health DmxHealth { get => _dmxHealth; private set => Set(ref _dmxHealth, value); }
    public string MediaText { get => _mediaText; private set => Set(ref _mediaText, value); }
    public string MediaDetail { get => _mediaDetail; private set => Set(ref _mediaDetail, value); }
    public Health MediaHealth { get => _mediaHealth; private set => Set(ref _mediaHealth, value); }
    public string MediaSummary { get => _mediaSummary; private set => Set(ref _mediaSummary, value); }

    /// <summary>Why the bridge is not running, null while it runs.</summary>
    public string? BridgeError { get => _bridgeError; private set => Set(ref _bridgeError, value); }

    /// <summary>Worst of Caspar, DMX and media health; the tray icon shows it.</summary>
    public Health Overall { get => _overall; private set => Set(ref _overall, value); }

    /// <summary>One-line summary for the tray icon tooltip.</summary>
    public string Summary => BridgeError is not null ? "Bridge stopped" : $"{CasparText} · {DmxText}";

    private void Refresh()
    {
        BridgeError = _service.Error;
        if (_service.Engine is not { } engine)
        {
            CasparHealth = DmxHealth = MediaHealth = Health.Off;
            CasparText = "Bridge stopped";
            CasparDetail = BridgeError ?? "";
            DmxText = MediaText = "";
            DmxDetail = MediaDetail = "";
            Overall = BridgeError is null ? Health.Off : Health.Error;
            OnPropertyChanged(nameof(Summary));
            return;
        }

        var status = engine.GetStatus();
        UpdateCaspar(status);
        UpdateDmx(status);
        UpdateLayers(status);
        UpdateMedia(engine, status);

        Overall = new[] { CasparHealth, DmxHealth, MediaHealth }.Max();
        OnPropertyChanged(nameof(Summary));
    }

    private void UpdateCaspar(BridgeStatus status)
    {
        CasparText = $"Caspar {status.Host}:{status.Port}";
        if (status.Connected)
        {
            CasparHealth = Health.Ok;
            CasparDetail = status.ChannelFps.Count == 0
                ? "Connected"
                : "Connected · " + string.Join(", ", status.ChannelFps.OrderBy(c => c.Key).Select(c => $"channel {c.Key}: {c.Value:0.##} fps"));
        }
        else
        {
            CasparHealth = Health.Error;
            CasparDetail = status.ConnectionError is null ? "Connecting…" : $"Not connected: {status.ConnectionError}";
        }
    }

    private void UpdateDmx(BridgeStatus status)
    {
        DmxText = string.Join(" · ", status.InputPorts.OrderBy(p => p.Key)
            .Select(p => $"{(p.Key == DmxProtocol.Sacn ? "sACN" : "Art-Net")} :{p.Value}"));
        var withSignal = status.Layers.Count(l => l.HasSignal);
        DmxHealth = withSignal == status.Layers.Count ? Health.Ok : Health.Warning;
        DmxDetail = $"DMX signal on {withSignal} of {status.Layers.Count} layer(s)";
    }

    private void UpdateLayers(BridgeStatus status)
    {
        if (Layers.Count != status.Layers.Count)
        {
            Layers.Clear();
            foreach (var _ in status.Layers)
                Layers.Add(new LayerRowViewModel());
        }
        for (var i = 0; i < status.Layers.Count; i++)
            Layers[i].Update(status.Layers[i]);
    }

    private void UpdateMedia(BridgeEngine engine, BridgeStatus status)
    {
        var index = engine.Library.Current;
        if (!ReferenceEquals(index, _shownIndex))
        {
            _shownIndex = index;
            Media.Clear();
            foreach (var row in MediaRowViewModel.From(index))
                Media.Add(row);
            MediaIssues.Clear();
            foreach (var issue in index.Issues)
                MediaIssues.Add(issue.Description);
        }

        var clips = Media.Count;
        var banks = index.Banks.Count;
        MediaSummary = $"{clips} clip(s) in {banks} bank(s) · {index.Issues.Count} issue(s)";
        if (status.MediaError is { } error)
        {
            MediaHealth = Health.Error;
            MediaText = "Media: CLS failed";
            MediaDetail = $"{error}\nIs the CasparCG media scanner running?";
        }
        else
        {
            MediaHealth = index.Issues.Count > 0 ? Health.Warning : Health.Ok;
            MediaText = $"Media: {clips} clip(s)";
            MediaDetail = MediaSummary;
        }
    }

    private async Task RefreshMediaAsync()
    {
        if (_service.Engine is not { } engine)
            return;
        try
        {
            await engine.Library.RefreshAsync();
        }
        catch (AmcpException)
        {
            // Shown through MediaError in the next status refresh.
        }
        Refresh();
    }
}
