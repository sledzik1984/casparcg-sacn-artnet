using CasparBridge.Core.Config;
using CasparBridge.Core.Media;

namespace CasparBridge.Core.Layers;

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
/// </list>
/// The controller tracks the layer state it believes Caspar has; it does not read it back.
/// Not thread-safe: the caller serializes calls. Time is passed in (milliseconds, monotonic).
/// </summary>
public sealed class LayerController
{
    private readonly record struct Inputs(byte Bank, byte Slot, Transport Transport);

    private enum Foreground { Empty, Playing, Paused }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private readonly Func<MediaIndex> _index;

    private Inputs _candidate;
    private long _candidateSinceMs;
    private Inputs _applied;

    private int? _bank;
    private int? _slot;
    private Transport _transport = Transport.NoChange;

    private string? _fgClip;
    private Foreground _fg = Foreground.Empty;
    private string? _bgClip;

    public LayerController(LayerConfig config, Func<MediaIndex> index)
    {
        Config = config;
        _index = index;
    }

    public LayerConfig Config { get; }

    /// <summary>Selection that was not found in the index, waiting for <see cref="Retry"/>.</summary>
    public (int Bank, int Slot)? Unresolved { get; private set; }

    /// <param name="universe">Merged universe data, slot 1 at index 0.</param>
    public IReadOnlyList<LayerAction> OnDmx(ReadOnlySpan<byte> universe, long nowMs)
    {
        var i = Config.StartAddress - 1;
        var inputs = new Inputs(At(universe, i), At(universe, i + 1), TransportChannel.FromDmx(At(universe, i + 2)));
        if (inputs != _candidate)
        {
            _candidate = inputs;
            _candidateSinceMs = nowMs;
        }
        return Tick(nowMs);
    }

    private static byte At(ReadOnlySpan<byte> data, int index) => index < data.Length ? data[index] : (byte)0;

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
        _fgClip = _bgClip = null;
        _fg = Foreground.Empty;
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

        if (transportChanged)
        {
            switch (transport)
            {
                case Transport.Stop:
                    actions.Add(new Stop());
                    SetForeground(null, Foreground.Empty);
                    break;
                case Transport.Clear:
                    actions.Add(new Clear());
                    SetForeground(null, Foreground.Empty);
                    _bgClip = null;
                    break;
                case Transport.Pause when _fg == Foreground.Playing:
                    actions.Add(new Pause());
                    _fg = Foreground.Paused;
                    break;
            }
        }

        var played = selectionChanged && LoadSelection(actions);

        if (transportChanged && transport == Transport.Play && !played)
            StartPlayback(actions);

        return actions;
    }

    /// <summary>Acts on the current bank/slot. Returns true when it issued a PLAY.</summary>
    private bool LoadSelection(List<LayerAction> actions)
    {
        Unresolved = null;
        if (ResolveSelection(actions) is not { } clip)
            return false;

        switch (_transport)
        {
            case Transport.Play:
                actions.Add(new PlayClip(clip));
                SetForeground(clip.Name, Foreground.Playing);
                _bgClip = null;
                return true;
            case Transport.Pause:
                actions.Add(new LoadClip(clip));
                SetForeground(clip.Name, Foreground.Paused);
                _bgClip = null;
                return false;
            default:
                actions.Add(new LoadBackground(clip));
                _bgClip = clip.Name;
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
                return;
        }

        if (Names.Equals(_bgClip, clip.Name))
            actions.Add(new PlayBackground(clip));
        else
            actions.Add(new PlayClip(clip));

        SetForeground(clip.Name, Foreground.Playing);
        _bgClip = null;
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

    private void SetForeground(string? clip, Foreground state)
    {
        _fgClip = clip;
        _fg = state;
    }
}
