using CasparBridge.Amcp;
using CasparBridge.Core.Media;

namespace CasparBridge.Core.Layers;

/// <param name="Target">"channel-layer", e.g. "1-10".</param>
/// <param name="Fps">Frame rate of the Caspar channel, for converting fade times to frames.</param>
public readonly record struct AmcpTarget(string Target, double Fps)
{
    public int Frames(TimeSpan duration) => (int)Math.Round(duration.TotalSeconds * Fps);
}

/// <summary>What a layer controller wants done on its Caspar layer.</summary>
public abstract record LayerAction
{
    /// <summary>The AMCP command for this action, or null when it is not a Caspar command.</summary>
    public abstract string? ToAmcp(AmcpTarget t);

    private protected static string ClipArgs(MediaClip clip, bool loop, TimeSpan fade, AmcpTarget t)
    {
        var args = AmcpQuoting.Quote(clip.Name);
        if (loop)
            args += " LOOP";
        if (t.Frames(fade) is var frames and > 0)
            args += $" MIX {frames}";
        return args;
    }
}

/// <summary>PLAY ch-l "clip" [LOOP] [MIX n]: load and start, with an optional crossfade.</summary>
public sealed record PlayClip(MediaClip Clip, bool Loop = false, TimeSpan Fade = default) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"PLAY {t.Target} {ClipArgs(Clip, Loop, Fade, t)}";
}

/// <summary>LOAD ch-l "clip" [LOOP]: show the first frame, paused. No transition.</summary>
public sealed record LoadClip(MediaClip Clip, bool Loop = false) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"LOAD {t.Target} {ClipArgs(Clip, Loop, TimeSpan.Zero, t)}";
}

/// <summary>LOADBG ch-l "clip" [LOOP] [MIX n]: prepare invisibly; the transition runs on the next PLAY.</summary>
public sealed record LoadBackground(MediaClip Clip, bool Loop = false, TimeSpan Fade = default) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"LOADBG {t.Target} {ClipArgs(Clip, Loop, Fade, t)}";
}

/// <summary>PLAY ch-l: move the background clip to the foreground and start it.</summary>
public sealed record PlayBackground(MediaClip Clip) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"PLAY {t.Target}";
}

/// <summary>CALL ch-l LOOP 0|1: change looping of the clip on the layer.</summary>
public sealed record SetLoop(bool Loop) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"CALL {t.Target} LOOP {(Loop ? 1 : 0)}";
}

/// <summary>
/// LOADBG ch-l EMPTY [MIX n] AUTO: Caspar starts the transition to empty by itself n frames before the
/// foreground clip ends, so the fade-out ends on the last frame.
/// </summary>
public sealed record ArmFadeOut(TimeSpan Fade) : LayerAction
{
    public override string ToAmcp(AmcpTarget t) =>
        t.Frames(Fade) is var frames and > 0 ? $"LOADBG {t.Target} EMPTY MIX {frames} AUTO" : $"LOADBG {t.Target} EMPTY AUTO";
}

/// <summary>LOADBG ch-l EMPTY: replaces an armed fade-out, so the clip stays on its last frame.</summary>
public sealed record DisarmFadeOut : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"LOADBG {t.Target} EMPTY";
}

public sealed record Resume : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"RESUME {t.Target}";
}

public sealed record Pause : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"PAUSE {t.Target}";
}

public sealed record Stop : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"STOP {t.Target}";
}

public sealed record Clear : LayerAction
{
    public override string ToAmcp(AmcpTarget t) => $"CLEAR {t.Target}";
}

/// <summary>Bank/slot not in the index: the engine refreshes the index (CLS) and calls Retry.</summary>
public sealed record ClipNotFound(int Bank, int Slot) : LayerAction
{
    public override string? ToAmcp(AmcpTarget t) => null;
}
