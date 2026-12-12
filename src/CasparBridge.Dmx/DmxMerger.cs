namespace CasparBridge.Dmx;

/// <summary>One received DMX frame, protocol-independent.</summary>
/// <param name="SourceId">Stable identity of the sender (sACN CID, Art-Net IP address).</param>
/// <param name="Priority">0–200; protocols without priorities use 100.</param>
/// <param name="Sequence">Packet sequence number, or null when the sender does not use one.</param>
/// <param name="Terminated">The sender announced it stops sending (sACN stream terminated).</param>
/// <param name="Data">Slot values, slot 1 first (up to 512).</param>
public sealed record DmxPacket(
    string SourceId,
    string SourceName,
    ushort Universe,
    byte Priority,
    byte? Sequence,
    bool Terminated,
    byte[] Data);

public sealed record DmxSourceInfo(string SourceId, string Name, byte Priority, bool IsActive);

/// <summary>
/// Per-universe source arbitration: only sources with the highest priority count; several of them are
/// merged HTP. Sources disappear after a timeout or when they terminate.
/// Not thread-safe: the caller serializes access. Time is passed in (milliseconds, monotonic).
/// </summary>
public sealed class DmxMerger
{
    private sealed class Source(string id)
    {
        public string Id { get; } = id;
        public string Name = "";
        public byte Priority;
        public byte? Sequence;
        public long LastSeenMs;
        public readonly byte[] Data = new byte[DmxUniverse.Size];
    }

    private sealed class UniverseState
    {
        public readonly Dictionary<string, Source> Sources = [];
        public readonly byte[] Output = new byte[DmxUniverse.Size];
        public bool HasSignal;
    }

    private readonly Dictionary<ushort, UniverseState> _universes = [];

    public int SourceTimeoutMs { get; set; } = 2500;

    /// <summary>Feeds one packet. Returns true when the universe's output or signal state changed.</summary>
    public bool Process(DmxPacket packet, long nowMs)
    {
        if (!_universes.TryGetValue(packet.Universe, out var state))
            _universes[packet.Universe] = state = new UniverseState();

        if (state.Sources.TryGetValue(packet.SourceId, out var source))
        {
            // Discard out-of-order packets (also drops duplicates received on two NICs).
            // A jump back of 20 or more is taken as a sender restart (E1.31 6.7.2).
            if (packet.Sequence is { } seq && source.Sequence is { } last)
            {
                var diff = (sbyte)(seq - last);
                if (diff is <= 0 and > -20)
                    return false;
            }

            if (packet.Terminated)
            {
                state.Sources.Remove(packet.SourceId);
                return Recompute(state);
            }
        }
        else
        {
            if (packet.Terminated)
                return false;
            state.Sources[packet.SourceId] = source = new Source(packet.SourceId);
        }

        source.Name = packet.SourceName;
        source.Priority = packet.Priority;
        source.Sequence = packet.Sequence;
        source.LastSeenMs = nowMs;
        var length = Math.Min(packet.Data.Length, DmxUniverse.Size);
        packet.Data.AsSpan(0, length).CopyTo(source.Data);
        Array.Clear(source.Data, length, DmxUniverse.Size - length);

        return Recompute(state);
    }

    /// <summary>Drops timed-out sources. Returns the universes whose output or signal state changed.</summary>
    public IReadOnlyList<ushort> Expire(long nowMs)
    {
        List<ushort>? changed = null;
        foreach (var (universe, state) in _universes)
        {
            var removed = false;
            foreach (var source in state.Sources.Values.ToList())
            {
                if (nowMs - source.LastSeenMs > SourceTimeoutMs)
                {
                    state.Sources.Remove(source.Id);
                    removed = true;
                }
            }
            if (removed && Recompute(state))
                (changed ??= []).Add(universe);
        }
        return changed ?? (IReadOnlyList<ushort>)[];
    }

    public bool HasSignal(ushort universe) =>
        _universes.TryGetValue(universe, out var s) && s.HasSignal;

    /// <summary>Merged output. After signal loss it still holds the last merged values.</summary>
    public ReadOnlyMemory<byte> GetOutput(ushort universe) =>
        _universes.TryGetValue(universe, out var s) ? s.Output : new byte[DmxUniverse.Size];

    public IReadOnlyList<DmxSourceInfo> GetSources(ushort universe)
    {
        if (!_universes.TryGetValue(universe, out var s) || s.Sources.Count == 0)
            return [];
        var top = s.Sources.Values.Max(x => x.Priority);
        return s.Sources.Values
            .OrderByDescending(x => x.Priority)
            .Select(x => new DmxSourceInfo(x.Id, x.Name, x.Priority, x.Priority == top))
            .ToList();
    }

    private static bool Recompute(UniverseState state)
    {
        if (state.Sources.Count == 0)
        {
            var wasLive = state.HasSignal;
            state.HasSignal = false;
            return wasLive;
        }

        Span<byte> merged = stackalloc byte[DmxUniverse.Size];
        var top = state.Sources.Values.Max(x => x.Priority);
        foreach (var source in state.Sources.Values)
        {
            if (source.Priority != top)
                continue;
            for (var i = 0; i < DmxUniverse.Size; i++)
            {
                if (source.Data[i] > merged[i])
                    merged[i] = source.Data[i];
            }
        }

        var changed = !state.HasSignal || !merged.SequenceEqual(state.Output);
        merged.CopyTo(state.Output);
        state.HasSignal = true;
        return changed;
    }
}
