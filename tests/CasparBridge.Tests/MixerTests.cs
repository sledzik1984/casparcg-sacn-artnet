using CasparBridge.Core;
using CasparBridge.Core.Layers;

namespace CasparBridge.Tests;

public class MixerCommandsTests
{
    [Fact]
    public void Unknown_state_sends_everything_with_anchor()
    {
        var commands = MixerCommands.Diff(null, MixerInputs.Neutral, "1-10").ToList();

        Assert.Equal(
            [
                "MIXER 1-10 ANCHOR 0.5 0.5",
                "MIXER 1-10 OPACITY 1",
                "MIXER 1-10 VOLUME 1",
                "MIXER 1-10 FILL 0.5 0.5 1 1",
                "MIXER 1-10 ROTATION 0",
                "MIXER 1-10 CROP 0 0 1 1",
                "MIXER 1-10 SATURATION 1",
                "MIXER 1-10 BLEND normal",
            ],
            commands);
    }

    [Fact]
    public void Only_changed_values_are_sent()
    {
        var a = MixerInputs.Neutral;
        Assert.Empty(MixerCommands.Diff(a, a, "1-10"));

        var b = a with { Opacity = 0 };
        Assert.Equal(["MIXER 1-10 OPACITY 0"], MixerCommands.Diff(a, b, "1-10"));

        var c = a with { Scale = 32768 };
        Assert.Equal(["MIXER 1-10 FILL 0.5 0.5 2 2"], MixerCommands.Diff(a, c, "1-10"));
    }

    [Fact]
    public void Crop_channels_cut_from_their_own_side()
    {
        var a = MixerInputs.Neutral;
        // Full scale is 65535, so 16384 is 0.250004 and 32768 is 0.500008.
        Assert.Equal(["MIXER 1-10 CROP 0.250004 0 1 1"], MixerCommands.Diff(a, a with { CropLeft = 16384 }, "1-10"));
        Assert.Equal(["MIXER 1-10 CROP 0 0 0.749996 1"], MixerCommands.Diff(a, a with { CropRight = 16384 }, "1-10"));
        Assert.Equal(["MIXER 1-10 CROP 0 0.500008 1 0.500008"], MixerCommands.Diff(a, a with { CropTop = 32768, CropBottom = 32767 }, "1-10"));
        Assert.Equal(["MIXER 1-10 CROP 0 0 0 1"], MixerCommands.Diff(a, a with { CropRight = 65535 }, "1-10"));
    }

    [Fact]
    public void Overlapping_crop_collapses_instead_of_inverting()
    {
        var c = (MixerInputs.Neutral with { CropLeft = 49151, CropRight = 49151 }).CropEdges;
        Assert.Equal(0.75, c.Left, 4);
        Assert.Equal(c.Left, c.Right);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(64, "0.5")]
    [InlineData(128, "1")]
    [InlineData(192, "1.5")]
    [InlineData(255, "1.992188")]
    public void Saturation_128_is_unchanged(byte value, string expected) =>
        Assert.Equal([$"MIXER 1-10 SATURATION {expected}"],
            MixerCommands.Diff(MixerInputs.Neutral with { Saturation = (byte)(value == 128 ? 0 : 128) }, MixerInputs.Neutral with { Saturation = value }, "1-10"));

    [Theory]
    [InlineData(0, "normal")]
    [InlineData(7, "normal")]
    [InlineData(8, "lighten")]
    [InlineData(24, "multiply")]
    [InlineData(40, "add")]
    [InlineData(80, "screen")]
    [InlineData(88, "overlay")]
    [InlineData(224, "luminosity")]
    [InlineData(231, "luminosity")]
    [InlineData(232, "normal")]
    [InlineData(255, "normal")]
    public void Blend_mode_ranges(byte value, string expected) => Assert.Equal(expected, BlendModes.FromDmx(value));

    [Fact]
    public void Blend_is_sent_only_when_the_mode_changes()
    {
        var a = MixerInputs.Neutral;
        Assert.Empty(MixerCommands.Diff(a, a with { Blend = 7 }, "1-10"));          // still normal
        Assert.Equal(["MIXER 1-10 BLEND screen"], MixerCommands.Diff(a, a with { Blend = 85 }, "1-10"));
        Assert.Equal(["MIXER 1-10 BLEND normal"], MixerCommands.Diff(a with { Blend = 85 }, a with { Blend = 250 }, "1-10"));
    }

    [Fact]
    public void Position_up_moves_fill_y_up()
    {
        var up = MixerInputs.Neutral with { PosY = 65535 };
        Assert.Equal(-0.5, up.FillY, 6);
        var left = MixerInputs.Neutral with { PosX = 0 };
        Assert.Equal(-0.5, left.FillX, 6);
    }

    [Fact]
    public void Numbers_use_invariant_culture()
    {
        var prev = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pl-PL");
            var cmd = MixerCommands.Diff(MixerInputs.Neutral, MixerInputs.Neutral with { Volume = 51 }, "1-10").Single();
            Assert.Equal("MIXER 1-10 VOLUME 0.2", cmd);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = prev;
        }
    }
}

public class ChannelFormatsTests
{
    [Theory]
    [InlineData("720p5000", 50.0)]
    [InlineData("1080p2500", 25.0)]
    [InlineData("1080i5000", 25.0)]
    [InlineData("1080p5994", 59.94)]
    [InlineData("1080i5994", 29.97)]
    [InlineData("2160p6000", 60.0)]
    [InlineData("PAL", 25.0)]
    public void Fps(string mode, double fps) => Assert.Equal(fps, ChannelFormats.FpsOf(mode)!.Value, 3);

    [Fact]
    public void Unknown_mode_is_null() => Assert.Null(ChannelFormats.FpsOf("invalid"));

    [Fact]
    public void Parses_real_251_info() =>
        Assert.Equal(new Dictionary<int, double> { [1] = 50, [2] = 25 },
            ChannelFormats.ParseInfo(["1 720p5000 PLAYING", "2 1080i5000 PLAYING"]));
}
