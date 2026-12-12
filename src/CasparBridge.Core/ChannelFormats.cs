using System.Globalization;
using System.Text.RegularExpressions;

namespace CasparBridge.Core;

/// <summary>Frame rates of Caspar channels, from the INFO response ("1 720p5000 PLAYING").</summary>
public static partial class ChannelFormats
{
    [GeneratedRegex(@"^(?<ch>\d+)\s+(?<mode>\S+)")]
    private static partial Regex InfoLine();

    [GeneratedRegex(@"(?<scan>[pi])(?<rate>\d{3,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex ModeRate();

    public static Dictionary<int, double> ParseInfo(IEnumerable<string> lines)
    {
        var result = new Dictionary<int, double>();
        foreach (var line in lines)
        {
            var m = InfoLine().Match(line.Trim());
            if (m.Success && FpsOf(m.Groups["mode"].Value) is { } fps)
                result[int.Parse(m.Groups["ch"].Value, CultureInfo.InvariantCulture)] = fps;
        }
        return result;
    }

    /// <summary>
    /// Frames per second for transitions: "1080p5000" → 50, "1080i5000" → 25 (two fields per frame),
    /// "PAL" → 25, "NTSC" → 29.97. Null when unknown.
    /// </summary>
    public static double? FpsOf(string mode)
    {
        if (mode.Equals("PAL", StringComparison.OrdinalIgnoreCase))
            return 25;
        if (mode.Equals("NTSC", StringComparison.OrdinalIgnoreCase))
            return 30000 / 1001.0;

        var m = ModeRate().Match(mode);
        if (!m.Success)
            return null;
        var rate = int.Parse(m.Groups["rate"].Value, CultureInfo.InvariantCulture) / 100.0;
        return char.ToLowerInvariant(m.Groups["scan"].Value[0]) == 'i' ? rate / 2 : rate;
    }
}
