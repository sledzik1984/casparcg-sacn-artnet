using CasparBridge.Amcp;
using CasparBridge.Core.Config;
using CasparBridge.Core.Layers;
using CasparBridge.Core.Media;

namespace CasparBridge.Tests;

public class TransportChannelTests
{
    [Theory]
    [InlineData(0, Transport.NoChange)]
    [InlineData(9, Transport.NoChange)]
    [InlineData(10, Transport.Play)]
    [InlineData(49, Transport.Play)]
    [InlineData(50, Transport.Pause)]
    [InlineData(89, Transport.Pause)]
    [InlineData(90, Transport.Stop)]
    [InlineData(129, Transport.Stop)]
    [InlineData(130, Transport.Clear)]
    [InlineData(169, Transport.Clear)]
    [InlineData(170, Transport.NoChange)]
    [InlineData(255, Transport.NoChange)]
    public void Ranges(byte value, Transport expected) => Assert.Equal(expected, TransportChannel.FromDmx(value));
}

public class LayerControllerTests
{
    private const byte Play = 20, Pause = 60, Stop = 100, Clear = 140, NoChange = 0;

    private MediaIndex _index = Index("001_A/001_ONE", "001_A/002_TWO", "002_B/001_THREE");
    private readonly LayerController _c;
    private long _now;

    public LayerControllerTests()
    {
        _c = new LayerController(new LayerConfig { StartAddress = 10, DebounceMs = 100, CasparChannel = 1, CasparLayer = 10 }, () => _index);
    }

    private static MediaIndex Index(params string[] names) =>
        MediaIndex.Build(names.Select(n => new MediaFile(n, "MOVIE", 1, null, 1, "1/25")));

    /// <summary>Sets the fixture's channels and lets the debounce time pass. Returns AMCP commands.</summary>
    private List<string> Set(byte bank, byte slot, byte transport)
    {
        var dmx = new byte[512];
        dmx[9] = bank;
        dmx[10] = slot;
        dmx[11] = transport;
        var actions = _c.OnDmx(dmx, _now).ToList();
        _now += 100;
        actions.AddRange(_c.Tick(_now));
        _now += 1000;
        return Render(actions);
    }

    private List<string> Render(IEnumerable<LayerAction> actions) =>
        actions.Select(a => a.ToAmcp(_c.Config.Target) ?? a.ToString()).ToList();

    [Fact]
    public void Debounce_ignores_intermediate_values()
    {
        var dmx = new byte[512];
        dmx[11] = Play;
        dmx[9] = 1;
        dmx[10] = 1;
        Assert.Empty(_c.OnDmx(dmx, 0));
        dmx[10] = 2;                       // slot moves on before 100 ms
        Assert.Empty(_c.OnDmx(dmx, 50));
        Assert.Empty(_c.Tick(149));        // 99 ms after the last change
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\""], Render(_c.Tick(150)));
        Assert.Empty(_c.Tick(1000));       // edge-triggered: nothing more
    }

    [Fact]
    public void Selection_with_play_plays_and_is_edge_triggered()
    {
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], Set(1, 1, Play));
        Assert.Empty(Set(1, 1, Play));
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\""], Set(1, 2, Play));
        Assert.Equal(["PLAY 1-10 \"002_B/001_THREE\""], Set(2, 1, Play));
    }

    [Fact]
    public void Zero_bank_or_slot_keeps_previous_value()
    {
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\""], Set(1, 2, Play));
        Assert.Empty(Set(0, 0, Play));
        // Bank 2 with the kept slot 2 does not exist.
        Assert.Equal(["ClipNotFound { Bank = 2, Slot = 2 }"], Set(2, 0, Play));
        // Bank 2 kept, slot 1.
        Assert.Equal(["PLAY 1-10 \"002_B/001_THREE\""], Set(0, 1, Play));
    }

    [Fact]
    public void Incomplete_selection_does_nothing()
    {
        Assert.Empty(Set(1, 0, Play));
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], Set(1, 1, Play));
    }

    [Fact]
    public void Selection_without_transport_loads_in_background_then_play_takes_it()
    {
        Assert.Equal(["LOADBG 1-10 \"001_A/001_ONE\""], Set(1, 1, NoChange));
        Assert.Equal(["PLAY 1-10"], Set(1, 1, Play));
    }

    [Fact]
    public void Selection_while_paused_loads_frozen_frame_then_play_resumes()
    {
        Set(1, 1, Play);
        Assert.Equal(["PAUSE 1-10"], Set(1, 1, Pause));
        Assert.Equal(["LOAD 1-10 \"001_A/002_TWO\""], Set(1, 2, Pause));
        Assert.Equal(["RESUME 1-10"], Set(1, 2, Play));
    }

    [Fact]
    public void Pause_and_resume_same_clip()
    {
        Set(1, 1, Play);
        Assert.Equal(["PAUSE 1-10"], Set(1, 1, Pause));
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Play));
    }

    [Fact]
    public void Pause_with_nothing_playing_sends_nothing()
    {
        Assert.Empty(Set(0, 0, Pause));
    }

    [Fact]
    public void Stop_then_play_restarts_clip()
    {
        Set(1, 1, Play);
        Assert.Equal(["STOP 1-10"], Set(1, 1, Stop));
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], Set(1, 1, Play));
    }

    [Fact]
    public void Selection_change_while_stopped_preloads()
    {
        Set(1, 1, Play);
        Set(1, 1, Stop);
        Assert.Equal(["LOADBG 1-10 \"001_A/002_TWO\""], Set(1, 2, Stop));
        Assert.Equal(["PLAY 1-10"], Set(1, 2, Play));
    }

    [Fact]
    public void Clear_drops_background_too()
    {
        Set(1, 1, NoChange);              // LOADBG
        Assert.Equal(["CLEAR 1-10"], Set(1, 1, Clear));
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], Set(1, 1, Play));
    }

    [Fact]
    public void Stop_and_new_selection_in_one_step()
    {
        Set(1, 1, Play);
        Assert.Equal(["STOP 1-10", "LOADBG 1-10 \"001_A/002_TWO\""], Set(1, 2, Stop));
    }

    [Fact]
    public void Transport_no_change_value_keeps_play()
    {
        Set(1, 1, Play);
        Assert.Empty(Set(1, 1, NoChange));
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\""], Set(1, 2, NoChange));
    }

    [Fact]
    public void Missing_clip_is_reported_once_and_retried_after_index_change()
    {
        Assert.Equal(["ClipNotFound { Bank = 3, Slot = 1 }"], Set(3, 1, Play));
        Assert.Equal((3, 1), _c.Unresolved);
        Assert.Equal(["STOP 1-10"], Set(3, 1, Stop));
        Assert.Empty(Set(3, 1, Play));       // still missing: not reported again
        Assert.Empty(_c.Retry());            // index unchanged

        _index = Index("001_A/001_ONE", "003_NEW/001_LATE");
        Assert.Equal(["PLAY 1-10 \"003_NEW/001_LATE\""], Render(_c.Retry()));
        Assert.Null(_c.Unresolved);
    }

    [Fact]
    public void Retry_does_nothing_when_selection_moved_on()
    {
        Set(3, 1, Play);
        Set(1, 1, Play);
        _index = Index("003_NEW/001_LATE");
        Assert.Empty(_c.Retry());
    }

    [Fact]
    public void Signal_loss_hold_keeps_state()
    {
        Set(1, 1, Play);
        Assert.Empty(_c.OnSignalLost());
        Assert.Empty(Set(1, 1, Play));
    }

    [Fact]
    public void Signal_loss_clear_clears_and_retriggers_on_return()
    {
        var c = new LayerController(new LayerConfig { OnSignalLoss = SignalLossBehavior.Clear, DebounceMs = 0 }, () => _index);
        var dmx = new byte[512];
        dmx[0] = 1; dmx[1] = 1; dmx[2] = Play;
        Assert.Single(c.OnDmx(dmx, 0));

        Assert.Equal(["CLEAR 1-10"], c.OnSignalLost().Select(a => a.ToAmcp("1-10")).ToList());
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], c.OnDmx(dmx, 10).Select(a => a.ToAmcp("1-10")).ToList());
    }

    [Fact]
    public void Clip_names_are_quoted()
    {
        _index = Index("001_A/001_SAY \"HI\"");
        Assert.Equal(["PLAY 1-10 \"001_A/001_SAY \\\"HI\\\"\""], Set(1, 1, Play));
    }
}
