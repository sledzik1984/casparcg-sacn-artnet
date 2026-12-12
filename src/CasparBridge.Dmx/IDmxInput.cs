namespace CasparBridge.Dmx;

public static class DmxUniverse
{
    public const int Size = 512;
}

/// <summary>
/// Merged state of one universe. Raised when the data or the signal state changes.
/// </summary>
/// <param name="Data">Always <see cref="DmxUniverse.Size"/> bytes; slot 1 is at index 0.</param>
/// <param name="HasSignal">False when the last source timed out or terminated.</param>
public sealed record DmxUniverseUpdate(ushort Universe, ReadOnlyMemory<byte> Data, bool HasSignal);

public interface IDmxInput : IDisposable
{
    event Action<DmxUniverseUpdate>? UniverseChanged;

    void Start(IEnumerable<ushort> universes);

    /// <summary>UDP port the input listens on, 0 before <see cref="Start"/>.</summary>
    int LocalPort { get; }

    /// <summary>Sources currently sending to the universe (for status display).</summary>
    IReadOnlyList<DmxSourceInfo> GetSources(ushort universe);
}
