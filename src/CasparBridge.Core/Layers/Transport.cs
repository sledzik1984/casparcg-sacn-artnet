namespace CasparBridge.Core.Layers;

public enum Transport
{
    /// <summary>0–9 and 210–255: keep the current transport state.</summary>
    NoChange,
    Play,
    Pause,
    Stop,
    Clear,

    /// <summary>Play without looping and fade out (fade time channel) so the fade ends on the last frame.</summary>
    PlayOnce,
}

public static class TransportChannel
{
    /// <summary>
    /// 0–9 no change · 10–49 play · 50–89 pause · 90–129 stop · 130–169 clear · 170–209 play once
    /// · 210–255 reserved (no change).
    /// </summary>
    public static Transport FromDmx(byte value) => value switch
    {
        < 10 => Transport.NoChange,
        < 50 => Transport.Play,
        < 90 => Transport.Pause,
        < 130 => Transport.Stop,
        < 170 => Transport.Clear,
        < 210 => Transport.PlayOnce,
        _ => Transport.NoChange,
    };
}
