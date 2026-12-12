namespace CasparBridge.Dmx.Sacn;

public sealed record SacnSourceInfo(Guid Cid, string Name, byte Priority, bool IsActive);

/// <summary>
/// Per-universe source arbitration, as in E1.31 section 6.2.3 and common receiver practice:
/// only sources with the highest priority count; several of them are merged HTP.
/// Not thread-safe: the caller serializes access. Time is passed in (milliseconds, monotonic).
/// </summary>
public sealed class SacnMerger
{
    private sealed class Source(Guid cid)
    {
        public Guid Cid { get; } = cid;
        public string Name = "";
        public byte Priority;
        public byte Sequence;
        public long LastSeenMs;
        public readonly byte[] Data = new byte[DmxUniverse.Size];
    }

    private sealed class UniverseState
    {
        public readonly Dictionary<Guid, Source> Sources = [];
        public readonly byte[] Output = new byte[DmxUniverse.Size];
        public bool HasSignal;
    }

    private readonly Dictionary<ushort, UniverseState> _universes = [];

    /// <summary>E1.31 "network data loss" timeout is 2.5 s.</summary>
    public int SourceTimeoutMs { get; set; } = 2500;

    /// <summary>Feeds one packet. Returns true when the universe's output or signal state changed.</summary>
    public bool Process(SacnDataPacket packet, long nowMs)
    {
        if (packet.Options.HasFlag(SacnOptions.PreviewData) || packet.StartCode != 0x00)
            return false;

        if (!_universes.TryGetValue(packet.Universe, out var state))
            _universes[packet.Universe] = state = new UniverseState();

        var terminated = packet.Options.HasFlag(SacnOptions.StreamTerminated);

        if (state.Sources.TryGetValue(packet.Cid, out var source))
        {
            // E1.31 6.7.2: discard out-of-order packets (also drops duplicates received on two NICs).
            var diff = (sbyte)(packet.Sequence - source.Sequence);
            if (diff is <= 0 and > -20)
                return false;

            if (terminated)
            {
                state.Sources.Remove(packet.Cid);
                return Recompute(state);
            }
        }
        else
        {
            if (terminated)
                return false;
            state.Sources[packet.Cid] = source = new Source(packet.Cid);
        }

        source.Name = packet.SourceName;
        source.Priority = packet.Priority;
        source.Sequence = packet.Sequence;
        source.LastSeenMs = nowMs;
        packet.Data.CopyTo(source.Data, 0);
        Array.Clear(source.Data, packet.Data.Length, DmxUniverse.Size - packet.Data.Length);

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
                    state.Sources.Remove(source.Cid);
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

    public IReadOnlyList<SacnSourceInfo> GetSources(ushort universe)
    {
        if (!_universes.TryGetValue(universe, out var s) || s.Sources.Count == 0)
            return [];
        var top = s.Sources.Values.Max(x => x.Priority);
        return s.Sources.Values
            .OrderByDescending(x => x.Priority)
            .Select(x => new SacnSourceInfo(x.Cid, x.Name, x.Priority, x.Priority == top))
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
