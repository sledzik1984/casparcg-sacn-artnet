using CasparBridge.Amcp;

namespace CasparBridge.Tests;

public class ClsParserTests
{
    // Captured from CasparCG 2.5.1 (2026-12-12).
    private static readonly string[] RealSample =
    [
        "\"001_TEST/001_1920_1080_30FPS\"  MOVIE  15205573 20261212185206 642 1/30",
        "\"001_TEST/002_UHD_3840_2160_25FPS\"  MOVIE  25993679 20261212185158 301 1/25",
    ];

    [Fact]
    public void Parses_real_251_sample()
    {
        var files = ClsParser.Parse(RealSample);

        Assert.Equal(2, files.Count);
        var f = files[0];
        Assert.Equal("001_TEST/001_1920_1080_30FPS", f.Name);
        Assert.Equal("MOVIE", f.Type);
        Assert.Equal(15205573, f.Size);
        Assert.Equal(new DateTime(2026, 12, 12, 18, 52, 6), f.Modified);
        Assert.Equal(642, f.Frames);
        Assert.Equal("1/30", f.FrameRate);
        Assert.Equal("1/25", files[1].FrameRate);
    }

    [Fact]
    public void Skips_garbage_lines()
    {
        var files = ClsParser.Parse(["", "not a cls line", RealSample[0]]);
        Assert.Single(files);
    }

    [Fact]
    public void Tolerates_missing_trailing_fields()
    {
        Assert.True(ClsParser.TryParseLine("\"001_A/001_STILL\"  STILL", out var f));
        Assert.Equal("001_A/001_STILL", f.Name);
        Assert.Equal("STILL", f.Type);
        Assert.Null(f.Modified);
    }

    [Fact]
    public void Unescapes_quotes_in_name()
    {
        Assert.True(ClsParser.TryParseLine("\"001_A/001_SAY \\\"HI\\\"\"  MOVIE  1 20261212185206 1 1/25", out var f));
        Assert.Equal("001_A/001_SAY \"HI\"", f.Name);
    }

    [Fact]
    public void Quote_roundtrips()
    {
        const string name = "001_A/001_SAY \"HI\" \\ X";
        var quoted = AmcpQuoting.Quote(name);
        Assert.Equal(name, AmcpQuoting.Unescape(quoted[1..^1]));
    }
}
