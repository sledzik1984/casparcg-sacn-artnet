using System.Globalization;
using System.Text.RegularExpressions;

namespace CasparBridge.Amcp;

public static partial class ClsParser
{
    // "NAME"  TYPE  SIZE DATETIME FRAMES RATE   (fields separated by one or more spaces)
    [GeneratedRegex(
        """^"(?<name>(?:[^"\\]|\\.)*)"\s+(?<type>\S+)(?:\s+(?<size>\d+))?(?:\s+(?<date>\d{14}))?(?:\s+(?<frames>\d+))?(?:\s+(?<rate>\S+))?\s*$""")]
    private static partial Regex LineRegex();

    /// <summary>Parses the data lines of a CLS response. Lines that do not match are skipped.</summary>
    public static IReadOnlyList<MediaFile> Parse(IEnumerable<string> lines)
    {
        var result = new List<MediaFile>();
        foreach (var line in lines)
        {
            if (TryParseLine(line, out var file))
                result.Add(file);
        }
        return result;
    }

    public static bool TryParseLine(string line, out MediaFile file)
    {
        file = null!;
        var m = LineRegex().Match(line.Trim());
        if (!m.Success)
            return false;

        DateTime? modified = null;
        if (m.Groups["date"].Success &&
            DateTime.TryParseExact(m.Groups["date"].Value, "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            modified = dt;
        }

        file = new MediaFile(
            Name: AmcpQuoting.Unescape(m.Groups["name"].Value),
            Type: m.Groups["type"].Value,
            Size: m.Groups["size"].Success ? long.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture) : 0,
            Modified: modified,
            Frames: m.Groups["frames"].Success ? long.Parse(m.Groups["frames"].Value, CultureInfo.InvariantCulture) : 0,
            FrameRate: m.Groups["rate"].Success ? m.Groups["rate"].Value : "");
        return true;
    }
}
