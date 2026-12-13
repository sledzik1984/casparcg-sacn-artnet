using CasparBridge.Core.Config;
using CasparBridge.Core.Media;

namespace CasparBridge.Core.Layers;

/// <summary>What the controller believes is in the layer's foreground.</summary>
public enum LayerPlayState { Empty, Playing, Paused }

/// <summary>
/// Turns the DMX channels of one fixture into actions on one Caspar layer.
///
/// Rules:
/// <list type="bullet">
/// <item>Bank, slot and transport zone are debounced together: a new combination is acted on only after it
/// has been stable for <see cref="LayerConfig.DebounceMs"/>. Edge-triggered: nothing happens while it stays the same.</item>
/// <item>Bank/slot 0 and transport "no change" keep the previous value.</item>
/// <item>New clip selected: transport play → PLAY, pause → LOAD (frozen first frame),
/// otherwise → LOADBG (ready, invisible).</item>
/// <item>Transport → play: RESUME if the clip is paused on the layer, PLAY (bg→fg) if it is in the background,
/// otherwise PLAY "clip". Pause → PAUSE (only while playing). Stop → STOP. Clear → CLEAR.</item>
/// <item>Loop and fade time are read when a clip is loaded; a loop change on a loaded clip sends CALL LOOP.
/// They are not debounced.</item>
/// <item>Play once: like play, but without looping, and with a fade-out armed in Caspar
/// (LOADBG EMPTY MIX n AUTO) so that it ends on the last frame. Leaving play once for play disarms it;
/// the loop channel applies again.</item>
/// <item>Opacity gate (only with <see cref="LayerConfig.ControlMixer"/>): while opacity is 0, play and play once hold
/// the clip instead of running it, like a media server whose layer does not advance at zero intensity.
/// Playing → PAUSE; new clip → LOAD (first frame); opacity above 0 → RESUME. The gate is debounced together
/// with bank, slot and transport, so "new clip + dimmer up" in one cue starts the new clip only.</item>
/// <item>MIXER values are exposed as <see cref="Mixer"/>; the engine sends changes (latest value wins).</item>
/// </list>
/// The controller tracks the layer state it believes Caspar has; it does not read it back.
/// Not thread-safe: the caller serializes calls. Time is passed in (milliseconds, monotonic).
/// </summary>
public sealed class LayerController
{
    private readonly record struct Inputs(byte Bank, byte Slot, Transport Transport, bool Gate);

    private enum Foreground { Empty, Playing, Paused }

    private sealed record Loaded(string Name, bool Loop, TimeSpan Fade);

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private readonly Func<MediaIndex> _index;

    private Inputs _candidate;
    private long _candidateSinceMs;
    private Inputs _applied;

    private int? _bank;
    private int? _slot;
    private Transport _transport = Transport.NoChange;
    private bool _gate = true;
    private bool _loop;
    private TimeSpan _fade;

    private string? _fgClip;
    private Foreground _fg = Foreground.Empty;
    private bool _fgLoop;
    private bool _armed;
    private Loaded? _bg;

    public LayerController(LayerConfig config, Func<MediaIndex> index)
    {
        Config = config;
        _index = index;
    }

    public LayerConfig Config { get; }

    /// <summary>Selection that was not found in the index, waiting for <see cref="Retry"/>.</summary>
    public (int Bank, int Slot)? Unresolved { get; private set; }

    /// <summary>Latest MIXER channel values, or null before the first DMX frame.</summary>
    public MixerInputs? Mixer { get; private set; }

    public int? Bank => _bank;
    public int? Slot => _slot;
    public Transport Transport => _transport;

    /// <summary>Clip the controller believes is in the foreground (it may have ended in Caspar).</summary>
    public string? ForegroundClip => _fgClip;
    public LayerPlayState PlayState => (LayerPlayState)_fg;
    public bool Looping => _fgLoop;
    public bool FadeOutArmed => _armed;

    /// <summary>Transport asks for playback, but opacity is 0: the clip is held.</summary>
    public bool Held => IsPlayTransport && !_gate;
    public string? BackgroundClip => _bg?.Name;

    /// <param name="universe">Merged universe data, slot 1 at index 0.</param>
    public IReadOnlyList<LayerAction> OnDmx(ReadOnlySpan<byte> universe, long nowMs)
    {
        var fixture = Slice(universe, Config.StartAddress - 1);

        Mixer = new MixerInputs(
            Opacity: fixture[ChannelMap.Opacity],
            Volume: fixture[ChannelMap.Volume],
            PosX: Word(fixture, ChannelMap.PosX),
            PosY: Word(fixture, ChannelMap.PosY),
            Scale: Word(fixture, ChannelMap.Scale),
            Rotation: Word(fixture, ChannelMap.Rotation),
            Blend: fixture[ChannelMap.BlendMode],
            Saturation: fixture[ChannelMap.Saturation],
            CropLeft: Word(fixture, ChannelMap.CropLeft),
            CropTop: Word(fixture, ChannelMap.CropTop),
            CropRight: Word(fixture, ChannelMap.CropRight),
            CropBottom: Word(fixture, ChannelMap.CropBottom));

        _fade = TimeSpan.FromSeconds(fixture[ChannelMap.FadeTime] * ChannelMap.FadeSecondsPerStep);

        List<LayerAction>? actions = null;
        _loop = fixture[ChannelMap.Loop] >= 128;
        if (_fg != Foreground.Empty && !_armed && _loop != _fgLoop)
        {
            (actions ??= []).Add(new SetLoop(_loop));
            _fgLoop = _loop;
        }

        var inputs = new Inputs(fixture[ChannelMap.Bank], fixture[ChannelMap.Slot],
            TransportChannel.FromDmx(fixture[ChannelMap.Transport]),
            Gate: !Config.ControlMixer || fixture[ChannelMap.Opacity] > 0);
        if (inputs != _candidate)
        {
            _candidate = inputs;
            _candidateSinceMs = nowMs;
        }

        var applied = Tick(nowMs);
        if (actions is null)
            return applied;
        actions.AddRange(applied);
        return actions;
    }

    /// <summary>The fixture's channels; slots past the end of the universe read as 0.</summary>
    private static byte[] Slice(ReadOnlySpan<byte> universe, int start)
    {
        var fixture = new byte[ChannelMap.Footprint];
        if (start < universe.Length)
            universe[start..Math.Min(universe.Length, start + ChannelMap.Footprint)].CopyTo(fixture);
        return fixture;
    }

    private static ushort Word(byte[] fixture, int offset) => (ushort)((fixture[offset] << 8) | fixture[offset + 1]);

    /// <summary>Call periodically: applies a candidate once it has been stable long enough.</summary>
    public IReadOnlyList<LayerAction> Tick(long nowMs)
    {
        if (_candidate == _applied || nowMs - _candidateSinceMs < Config.DebounceMs)
            return [];
        _applied = _candidate;
        return Apply(_applied);
    }

    public IReadOnlyList<LayerAction> OnSignalLost()
    {
        if (Config.OnSignalLoss != SignalLossBehavior.Clear)
            return [];

        _candidate = _applied = default;
        _bank = _slot = null;
        _transport = Transport.NoChange;
        _gate = true;
        _fgClip = null;
        _fg = Foreground.Empty;
        _fgLoop = _armed = false;
        _bg = null;
        Unresolved = null;
        return [new Clear()];
    }

    /// <summary>Call after the index changed: acts on a selection that was not found before.</summary>
    public IReadOnlyList<LayerAction> Retry()
    {
        if (Unresolved is not { } u || u != (_bank, _slot) || !_index().TryResolve(u.Bank, u.Slot, out _))
            return [];

        var actions = new List<LayerAction>();
        LoadSelection(actions);
        return actions;
    }

    private List<LayerAction> Apply(Inputs inputs)
    {
        var actions = new List<LayerAction>();

        var bank = inputs.Bank != 0 ? inputs.Bank : _bank;
        var slot = inputs.Slot != 0 ? inputs.Slot : _slot;
        var selectionChanged = bank != _bank || slot != _slot;
        _bank = bank;
        _slot = slot;

        var transport = inputs.Transport != Transport.NoChange ? inputs.Transport : _transport;
        var transportChanged = transport != _transport;
        _transport = transport;

        var gateChanged = inputs.Gate != _gate;
        _gate = inputs.Gate;

        if (transportChanged)
        {
            switch (transport)
            {
                case Transport.Stop:
                    actions.Add(new Stop());
                    SetForeground(null, Foreground.Empty);
                    _armed = false;
                    break;
                case Transport.Clear:
                    actions.Add(new Clear());
                    SetForeground(null, Foreground.Empty);
                    _armed = false;
                    _bg = null;
                    break;
                case Transport.Pause when _fg == Foreground.Playing:
                    actions.Add(new Pause());
                    _fg = Foreground.Paused;
                    break;
            }
        }

        var played = selectionChanged && LoadSelection(actions);

        if ((transportChanged || gateChanged) && IsPlayTransport && !played)
        {
            if (_gate)
                StartPlayback(actions);
            else
                HoldPlayback(actions);
        }

        return actions;
    }

    /// <summary>Acts on the current bank/slot. Returns true when it issued a PLAY, or held the clip for one.</summary>
    private bool LoadSelection(List<LayerAction> actions)
    {
        Unresolved = null;
        if (ResolveSelection(actions) is not { } clip)
            return false;

        switch (_transport)
        {
            case Transport.Play or Transport.PlayOnce when !_gate:
                CueClip(clip, actions);
                SyncFadeOut(actions);
                return true;
            case Transport.Play or Transport.PlayOnce:
                actions.Add(new PlayClip(clip, ClipLoop, _fade));
                SetForeground(clip.Name, Foreground.Playing, ClipLoop);
                _bg = null;
                _armed = false; // PLAY "clip" replaces the background
                SyncFadeOut(actions);
                return true;
            case Transport.Pause:
                CueClip(clip, actions);
                return false;
            default:
                actions.Add(new LoadBackground(clip, _loop, _fade));
                _bg = new Loaded(clip.Name, _loop, _fade);
                _armed = false;
                return false;
        }
    }

    private void StartPlayback(List<LayerAction> actions)
    {
        var clip = ResolveSelection(actions);

        if (clip is null || Names.Equals(_fgClip, clip.Name))
        {
            if (_fg == Foreground.Paused)
            {
                actions.Add(new Resume());
                _fg = Foreground.Playing;
            }
            if (clip is null || _fg != Foreground.Empty)
            {
                SyncFadeOut(actions);
                return;
            }
        }

        // The background clip can be used only if it was prepared with the current loop and fade settings.
        if (_bg is { } bg && Names.Equals(bg.Name, clip.Name) && bg.Loop == ClipLoop && bg.Fade == _fade)
            actions.Add(new PlayBackground(clip));
        else
            actions.Add(new PlayClip(clip, ClipLoop, _fade));

        SetForeground(clip.Name, Foreground.Playing, ClipLoop);
        _bg = null;
        _armed = false;
        SyncFadeOut(actions);
    }

    /// <summary>LOAD: the clip waits on its first frame in the foreground.</summary>
    private void CueClip(MediaClip clip, List<LayerAction> actions)
    {
        if (_armed)
        {
            actions.Add(new DisarmFadeOut());
            _armed = false;
        }
        actions.Add(new LoadClip(clip, ClipLoop));
        SetForeground(clip.Name, Foreground.Paused, ClipLoop);
        _bg = null;
    }

    /// <summary>Play or play once with opacity 0: freeze a playing clip, or cue the selected one.</summary>
    private void HoldPlayback(List<LayerAction> actions)
    {
        if (_fg == Foreground.Playing)
        {
            actions.Add(new Pause());
            _fg = Foreground.Paused;
        }
        else if (_fg == Foreground.Empty && ResolveSelection(actions) is { } clip)
        {
            CueClip(clip, actions);
        }
        SyncFadeOut(actions);
    }

    private bool IsPlayTransport => _transport is Transport.Play or Transport.PlayOnce;

    /// <summary>Loop setting for a clip started now: play once never loops.</summary>
    private bool ClipLoop => _transport != Transport.PlayOnce && _loop;

    /// <summary>Arms the fade-out in play once, disarms it otherwise.</summary>
    private void SyncFadeOut(List<LayerAction> actions)
    {
        var wanted = _transport == Transport.PlayOnce && _fg != Foreground.Empty;
        if (wanted && !_armed)
        {
            if (_fgLoop)
            {
                actions.Add(new SetLoop(false));
                _fgLoop = false;
            }
            actions.Add(new ArmFadeOut(_fade));
            _armed = true;
        }
        else if (!wanted && _armed)
        {
            actions.Add(new DisarmFadeOut());
            _armed = false;
            if (_fg != Foreground.Empty && _fgLoop != _loop)
            {
                actions.Add(new SetLoop(_loop));
                _fgLoop = _loop;
            }
        }
    }

    /// <summary>Resolves bank/slot; adds <see cref="ClipNotFound"/> (once per selection) when missing.</summary>
    private MediaClip? ResolveSelection(List<LayerAction> actions)
    {
        if (_bank is not { } bank || _slot is not { } slot)
            return null;
        if (_index().TryResolve(bank, slot, out var clip))
        {
            Unresolved = null;
            return clip;
        }
        if (Unresolved != (bank, slot))
        {
            Unresolved = (bank, slot);
            actions.Add(new ClipNotFound(bank, slot));
        }
        return null;
    }

    private void SetForeground(string? clip, Foreground state, bool loop = false)
    {
        _fgClip = clip;
        _fg = state;
        _fgLoop = loop;
    }
}
