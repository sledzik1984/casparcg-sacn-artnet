using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Core.Layers;

namespace CasparBridge.App.ViewModels;

/// <summary>One row of the Layers tab, updated in place from <see cref="LayerStatus"/> snapshots.</summary>
public sealed class LayerRowViewModel : ObservableObject
{
    private string _name = "";
    private string _input = "";
    private string _target = "";
    private bool _hasSignal;
    private string _sources = "";
    private string _selection = "";
    private string _clip = "";
    private bool _clipMissing;
    private string _state = "";
    private string _transport = "";
    private string _lastCommand = "";
    private string _lastResult = "";
    private bool _lastFailed;

    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Input { get => _input; private set => Set(ref _input, value); }
    public string Target { get => _target; private set => Set(ref _target, value); }
    public bool HasSignal { get => _hasSignal; private set => Set(ref _hasSignal, value); }
    public string Sources { get => _sources; private set => Set(ref _sources, value); }
    public string Selection { get => _selection; private set => Set(ref _selection, value); }
    public string Clip { get => _clip; private set => Set(ref _clip, value); }
    public bool ClipMissing { get => _clipMissing; private set => Set(ref _clipMissing, value); }
    public string State { get => _state; private set => Set(ref _state, value); }
    public string Transport { get => _transport; private set => Set(ref _transport, value); }
    public string LastCommand { get => _lastCommand; private set => Set(ref _lastCommand, value); }
    public string LastResult { get => _lastResult; private set => Set(ref _lastResult, value); }
    public bool LastFailed { get => _lastFailed; private set => Set(ref _lastFailed, value); }

    public void Update(LayerStatus s)
    {
        Name = s.Name;
        Input = $"{(s.Protocol == DmxProtocol.Sacn ? "sACN" : "Art-Net")} {s.Universe} @ {s.StartAddress}";
        Target = s.Target;
        HasSignal = s.HasSignal;
        Sources = s.Sources.Count == 0
            ? "no source"
            : string.Join("\n", s.Sources.Select(src => $"{src.Name} (priority {src.Priority}{(src.IsActive ? "" : ", not used")})"));
        Selection = s.Bank is { } b && s.Slot is { } sl ? $"{b:000} / {sl:000}" : "–";

        ClipMissing = s.Unresolved is not null;
        Clip = s.Unresolved is { } u ? $"bank {u.Bank:000} slot {u.Slot:000} not found" : s.Clip ?? "";

        State = s.PlayState switch
        {
            LayerPlayState.Paused when s.Held => "Held · opacity 0",
            LayerPlayState.Playing when s.FadeOutArmed => "Playing · fade-out armed",
            LayerPlayState.Playing when s.Looping => "Playing · loop",
            LayerPlayState.Playing => "Playing",
            LayerPlayState.Paused => "Paused",
            _ when s.BackgroundClip is not null => "Ready (background)",
            _ => "Empty",
        };

        Transport = s.Transport switch
        {
            Core.Layers.Transport.PlayOnce => "Play once",
            Core.Layers.Transport.NoChange => "–",
            var t => t.ToString(),
        };

        LastCommand = s.LastCommand is null ? "" : $"{s.LastCommandAt:HH:mm:ss}  {s.LastCommand}";
        LastResult = s.LastResult ?? "";
        LastFailed = s.LastCommandFailed;
    }
}
