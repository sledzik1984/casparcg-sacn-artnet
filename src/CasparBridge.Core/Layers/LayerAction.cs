using CasparBridge.Amcp;
using CasparBridge.Core.Media;

namespace CasparBridge.Core.Layers;

/// <summary>What a layer controller wants done on its Caspar layer.</summary>
public abstract record LayerAction
{
    /// <summary>The AMCP command for this action on <paramref name="target"/> ("channel-layer"), or null.</summary>
    public abstract string? ToAmcp(string target);
}

/// <summary>PLAY ch-l "clip": load and start immediately.</summary>
public sealed record PlayClip(MediaClip Clip) : LayerAction
{
    public override string ToAmcp(string target) => $"PLAY {target} {AmcpQuoting.Quote(Clip.Name)}";
}

/// <summary>LOAD ch-l "clip": show the first frame, paused.</summary>
public sealed record LoadClip(MediaClip Clip) : LayerAction
{
    public override string ToAmcp(string target) => $"LOAD {target} {AmcpQuoting.Quote(Clip.Name)}";
}

/// <summary>LOADBG ch-l "clip": prepare invisibly in the background.</summary>
public sealed record LoadBackground(MediaClip Clip) : LayerAction
{
    public override string ToAmcp(string target) => $"LOADBG {target} {AmcpQuoting.Quote(Clip.Name)}";
}

/// <summary>PLAY ch-l: move the background clip to the foreground and start it.</summary>
public sealed record PlayBackground(MediaClip Clip) : LayerAction
{
    public override string ToAmcp(string target) => $"PLAY {target}";
}

public sealed record Resume : LayerAction
{
    public override string ToAmcp(string target) => $"RESUME {target}";
}

public sealed record Pause : LayerAction
{
    public override string ToAmcp(string target) => $"PAUSE {target}";
}

public sealed record Stop : LayerAction
{
    public override string ToAmcp(string target) => $"STOP {target}";
}

public sealed record Clear : LayerAction
{
    public override string ToAmcp(string target) => $"CLEAR {target}";
}

/// <summary>Bank/slot not in the index: the engine refreshes the index (CLS) and calls Retry.</summary>
public sealed record ClipNotFound(int Bank, int Slot) : LayerAction
{
    public override string? ToAmcp(string target) => null;
}
