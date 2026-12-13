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
    [InlineData(170, Transport.PlayOnce)]
    [InlineData(209, Transport.PlayOnce)]
    [InlineData(210, Transport.NoChange)]
    [InlineData(255, Transport.NoChange)]
    public void Ranges(byte value, Transport expected) => Assert.Equal(expected, TransportChannel.FromDmx(value));
}

public class LayerControllerTests
{
    private const byte Play = 20, Pause = 60, Stop = 100, Clear = 140, Once = 190, NoChange = 0;
    private static readonly AmcpTarget Target = new("1-10", 50);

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
    private List<string> Set(byte bank, byte slot, byte transport, byte loop = 0, byte fade = 0, byte opacity = 255)
    {
        var dmx = Frame();
        dmx[9 + ChannelMap.Opacity] = opacity;
        dmx[9] = bank;
        dmx[10] = slot;
        dmx[11] = transport;
        dmx[9 + ChannelMap.Loop] = loop;
        dmx[9 + ChannelMap.FadeTime] = fade;
        var actions = _c.OnDmx(dmx, _now).ToList();
        _now += 100;
        actions.AddRange(_c.Tick(_now));
        _now += 1000;
        return Render(actions);
    }

    /// <summary>Empty universe with the fixture at full opacity (opacity 0 holds playback).</summary>
    private static byte[] Frame()
    {
        var dmx = new byte[512];
        dmx[9 + ChannelMap.Opacity] = 255;
        return dmx;
    }

    private List<string> Render(IEnumerable<LayerAction> actions) =>
        actions.Select(a => a.ToAmcp(Target) ?? a.ToString()).ToList();

    [Fact]
    public void Debounce_ignores_intermediate_values()
    {
        var dmx = Frame();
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
        var dmx = Frame();
        dmx[0] = 1; dmx[1] = 1; dmx[2] = Play; dmx[3] = 255;
        Assert.Single(c.OnDmx(dmx, 0));

        Assert.Equal(["CLEAR 1-10"], c.OnSignalLost().Select(a => a.ToAmcp(Target)).ToList());
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], c.OnDmx(dmx, 10).Select(a => a.ToAmcp(Target)).ToList());
    }

    [Fact]
    public void Loop_and_fade_go_into_play()
    {
        // fade 10 × 0.1 s = 1 s = 50 frames at 50 fps
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\" LOOP MIX 50"], Set(1, 1, Play, loop: 200, fade: 10));
    }

    [Fact]
    public void Loop_and_fade_go_into_loadbg_and_play_takes_background()
    {
        Assert.Equal(["STOP 1-10", "LOADBG 1-10 \"001_A/001_ONE\" LOOP MIX 25"], Set(1, 1, Stop, loop: 128, fade: 5));
        Assert.Equal(["PLAY 1-10"], Set(1, 1, Play, loop: 128, fade: 5));
    }

    [Fact]
    public void Background_prepared_with_other_fade_is_replayed_explicitly()
    {
        Set(1, 1, Stop, fade: 5);
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\" MIX 100"], Set(1, 1, Play, fade: 20));
    }

    [Fact]
    public void Load_has_no_transition()
    {
        Set(1, 1, Play);
        Set(1, 1, Pause);
        // The loop change reaches the paused clip first (not debounced), then the new clip loads.
        Assert.Equal(["CALL 1-10 LOOP 1", "LOAD 1-10 \"001_A/002_TWO\" LOOP"], Set(1, 2, Pause, loop: 255, fade: 50));
    }

    [Fact]
    public void Loop_change_on_loaded_clip_sends_call_loop_immediately()
    {
        Set(1, 1, Play);
        var dmx = Frame();
        dmx[9] = 1; dmx[10] = 1; dmx[11] = Play;
        dmx[9 + ChannelMap.Loop] = 255;
        Assert.Equal(["CALL 1-10 LOOP 1"], Render(_c.OnDmx(dmx, _now))); // no debounce
        dmx[9 + ChannelMap.Loop] = 0;
        Assert.Equal(["CALL 1-10 LOOP 0"], Render(_c.OnDmx(dmx, _now)));
    }

    [Fact]
    public void Loop_change_on_empty_layer_sends_nothing()
    {
        Assert.Empty(Set(0, 0, NoChange, loop: 255));
    }

    [Fact]
    public void Mixer_inputs_are_read_as_16_bit()
    {
        var dmx = Frame();
        var o = 9; // start address 10
        dmx[o + ChannelMap.Opacity] = 255;
        dmx[o + ChannelMap.Volume] = 51;
        dmx[o + ChannelMap.PosX] = 0xC0; dmx[o + ChannelMap.PosX + 1] = 0x00;          // 49152
        dmx[o + ChannelMap.PosY] = 0x80; dmx[o + ChannelMap.PosY + 1] = 0x00;          // 32768
        dmx[o + ChannelMap.Scale] = 0x40; dmx[o + ChannelMap.Scale + 1] = 0x00;        // 16384
        dmx[o + ChannelMap.Rotation] = 0xFF; dmx[o + ChannelMap.Rotation + 1] = 0xFF;  // 65535
        dmx[o + ChannelMap.Saturation] = 64;
        dmx[o + ChannelMap.BlendMode] = 80;
        dmx[o + ChannelMap.CropLeft] = 0x40;                                            // 16384
        dmx[o + ChannelMap.CropBottom] = 0x80; dmx[o + ChannelMap.CropBottom + 1] = 0x01; // 32769
        _c.OnDmx(dmx, 0);

        var m = _c.Mixer!.Value;
        Assert.Equal(new MixerInputs(255, 51, 49152, 32768, 16384, 65535, Blend: 80, Saturation: 64, CropLeft: 16384, CropBottom: 32769), m);
        Assert.Equal(0.5, m.SaturationValue, 6);
        Assert.Equal("screen", m.BlendMode);
        Assert.Equal(0.2, m.VolumeValue, 6);
        Assert.Equal(0.5, m.OffsetX, 3);
        Assert.Equal(1.0, m.FillX, 3);
        Assert.Equal(0.5, m.FillY, 6);
        Assert.Equal(1.0, m.ScaleValue, 6);
        Assert.Equal(180.0, m.RotationDegrees, 6);
    }

    [Fact]
    public void Fixture_at_end_of_universe_reads_missing_slots_as_zero()
    {
        var c = new LayerController(new LayerConfig { StartAddress = 500, DebounceMs = 0 }, () => _index);
        var dmx = Frame();
        dmx[499] = 1; dmx[500] = 1; dmx[501] = Play; dmx[502] = 255;
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], c.OnDmx(dmx, 0).Select(a => a.ToAmcp(Target)).ToList());
    }

    [Fact]
    public void Clip_names_are_quoted()
    {
        _index = Index("001_A/001_SAY \"HI\"");
        Assert.Equal(["PLAY 1-10 \"001_A/001_SAY \\\"HI\\\"\""], Set(1, 1, Play));
    }

    [Fact]
    public void Play_once_plays_with_fade_and_arms_the_fade_out()
    {
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\" MIX 50", "LOADBG 1-10 EMPTY MIX 50 AUTO"], Set(1, 1, Once, fade: 10));
    }

    [Fact]
    public void Play_once_ignores_loop_and_cuts_without_fade()
    {
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\"", "LOADBG 1-10 EMPTY AUTO"], Set(1, 1, Once, loop: 255));
        Assert.Empty(Set(1, 1, Once, loop: 0));   // loop changes are ignored while armed
        Assert.Empty(Set(1, 1, Once, loop: 255));
    }

    [Fact]
    public void Play_to_play_once_stops_looping_and_arms()
    {
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\" LOOP"], Set(1, 1, Play, loop: 255));
        Assert.Equal(["CALL 1-10 LOOP 0", "LOADBG 1-10 EMPTY MIX 25 AUTO"], Set(1, 1, Once, loop: 255, fade: 5));
    }

    [Fact]
    public void Play_once_to_play_disarms_and_restores_loop()
    {
        Set(1, 1, Once, loop: 255);
        Assert.Equal(["LOADBG 1-10 EMPTY", "CALL 1-10 LOOP 1"], Set(1, 1, Play, loop: 255));
        Assert.Equal(["CALL 1-10 LOOP 0"], Set(1, 1, Play, loop: 0)); // loop channel works again
    }

    [Fact]
    public void Play_once_new_slot_plays_and_arms_again()
    {
        Set(1, 1, Once);
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\"", "LOADBG 1-10 EMPTY AUTO"], Set(1, 2, Once));
    }

    [Fact]
    public void Play_once_pause_and_resume_keep_the_fade_out()
    {
        Set(1, 1, Once);
        Assert.Equal(["PAUSE 1-10"], Set(1, 1, Pause));
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Once));
    }

    [Fact]
    public void Play_once_retriggers_after_stop()
    {
        Set(1, 1, Once);
        Assert.Equal(["STOP 1-10"], Set(1, 1, Stop));
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\"", "LOADBG 1-10 EMPTY AUTO"], Set(1, 1, Once));
    }

    [Fact]
    public void Pause_with_new_slot_disarms_before_load()
    {
        Set(1, 1, Once);
        Assert.Equal(["PAUSE 1-10", "LOADBG 1-10 EMPTY", "LOAD 1-10 \"001_A/002_TWO\""], Set(1, 2, Pause));
    }

    [Fact]
    public void Play_once_from_background_clip_uses_play_and_arms()
    {
        Assert.Equal(["STOP 1-10", "LOADBG 1-10 \"001_A/001_ONE\""], Set(1, 1, Stop));
        Assert.Equal(["PLAY 1-10", "LOADBG 1-10 EMPTY AUTO"], Set(1, 1, Once));
    }

    // Opacity gate: opacity 0 holds play / play once.

    [Fact]
    public void Zero_opacity_cues_new_clip_and_opacity_up_starts_it()
    {
        Assert.Equal(["LOAD 1-10 \"001_A/001_ONE\""], Set(1, 1, Play, opacity: 0));
        Assert.True(_c.Held);
        Assert.Equal(LayerPlayState.Paused, _c.PlayState);

        Assert.Equal(["RESUME 1-10"], Set(1, 1, Play, opacity: 1));
        Assert.False(_c.Held);
        Assert.Equal(LayerPlayState.Playing, _c.PlayState);
    }

    [Fact]
    public void Opacity_to_zero_pauses_and_back_up_resumes()
    {
        Set(1, 1, Play);
        Assert.Equal(["PAUSE 1-10"], Set(1, 1, Play, opacity: 0));
        Assert.Empty(Set(1, 1, Play, opacity: 0));
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Play, opacity: 128));
        Assert.Empty(Set(1, 1, Play, opacity: 255));    // only the 0 edge matters
    }

    [Fact]
    public void Opacity_gate_ignored_outside_play()
    {
        Set(1, 1, Pause);
        Assert.Empty(Set(1, 1, Pause, opacity: 0));
        Assert.Empty(Set(1, 1, Pause, opacity: 255));
        Set(1, 1, Stop);
        Assert.Empty(Set(1, 1, Stop, opacity: 0));
        Assert.False(_c.Held);
    }

    [Fact]
    public void Stop_to_play_at_zero_opacity_cues_the_clip()
    {
        Set(1, 1, Stop);
        Assert.Equal(["LOAD 1-10 \"001_A/001_ONE\""], Set(1, 1, Play, opacity: 0));
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Play));
    }

    [Fact]
    public void Slot_change_at_zero_opacity_cues_the_new_clip()
    {
        Set(1, 1, Play);
        Set(1, 1, Play, opacity: 0);
        Assert.Equal(["LOAD 1-10 \"001_A/002_TWO\""], Set(1, 2, Play, opacity: 0));
        Assert.Equal(["RESUME 1-10"], Set(1, 2, Play));
    }

    [Fact]
    public void New_clip_and_opacity_up_in_one_cue_plays_only_the_new_clip()
    {
        Set(1, 1, Play);
        Set(1, 1, Play, opacity: 0);
        Assert.Equal(["PLAY 1-10 \"001_A/002_TWO\""], Set(1, 2, Play));
    }

    [Fact]
    public void Opacity_gate_is_debounced_with_the_selection()
    {
        Set(1, 1, Play);
        var dmx = Frame();
        dmx[9] = 1; dmx[10] = 1; dmx[11] = Play; dmx[9 + ChannelMap.Opacity] = 0;
        Assert.Empty(_c.OnDmx(dmx, _now));
        dmx[9 + ChannelMap.Opacity] = 255;           // dimmer bounces back within the debounce time
        Assert.Empty(_c.OnDmx(dmx, _now + 50));
        Assert.Empty(_c.Tick(_now + 500));
    }

    [Fact]
    public void Play_once_at_zero_opacity_cues_without_loop_and_arms_fade_out()
    {
        Assert.Equal(["LOAD 1-10 \"001_A/001_ONE\"", "LOADBG 1-10 EMPTY MIX 50 AUTO"], Set(1, 1, Once, loop: 255, fade: 10, opacity: 0));
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Once, loop: 255, fade: 10));
    }

    [Fact]
    public void Play_once_paused_by_opacity_keeps_the_armed_fade_out()
    {
        Set(1, 1, Once);
        Assert.Equal(["PAUSE 1-10"], Set(1, 1, Once, opacity: 0));
        Assert.True(_c.FadeOutArmed);
        Assert.Equal(["RESUME 1-10"], Set(1, 1, Once));
    }

    [Fact]
    public void Opacity_gate_off_without_mixer_control()
    {
        var c = new LayerController(new LayerConfig { StartAddress = 1, DebounceMs = 0, ControlMixer = false }, () => _index);
        var dmx = new byte[512];
        dmx[0] = 1; dmx[1] = 1; dmx[2] = Play;    // opacity 0
        Assert.Equal(["PLAY 1-10 \"001_A/001_ONE\""], c.OnDmx(dmx, 0).Select(a => a.ToAmcp(Target)).ToList());
        Assert.False(c.Held);
    }
}