namespace CasparBridge.Core.Layers;

public enum Transport
{
    /// <summary>0–9 and 170–255: keep the current transport state.</summary>
    NoChange,
    Play,
    Pause,
    Stop,
    Clear,
}

public static class TransportChannel
{
    /// <summary>
    /// 0–9 no change · 10–49 play · 50–89 pause · 90–129 stop · 130–169 clear · 170–255 reserved (no change).
    /// </summary>
    public static Transport FromDmx(byte value) => value switch
    {
        < 10 => Transport.NoChange,
        < 50 => Transport.Play,
        < 90 => Transport.Pause,
        < 130 => Transport.Stop,
        < 170 => Transport.Clear,
        _ => Transport.NoChange,
    };
}
