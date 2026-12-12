using System.Globalization;
using CasparBridge.Core.Media;

namespace CasparBridge.App.ViewModels;

/// <summary>One clip of the media index.</summary>
public sealed record MediaRowViewModel(string Bank, string Folder, string Slot, string Clip, string Type, string Duration, string Fps)
{
    public static IEnumerable<MediaRowViewModel> From(MediaIndex index) =>
        from bank in index.Banks.Values.OrderBy(b => b.Number)
        from clip in bank.Slots.Values.OrderBy(c => c.Slot)
        select new MediaRowViewModel(
            $"{bank.Number:000}",
            bank.FolderName,
            $"{clip.Slot:000}",
            clip.Name[(clip.Name.LastIndexOf('/') + 1)..],
            clip.File.Type,
            FormatDuration(clip.File.Frames, clip.File.FrameRate),
            FormatFps(clip.File.FrameRate));

    /// <summary>CLS reports the frame duration as a fraction of a second, e.g. "1/25".</summary>
    private static bool TryFrameDuration(string rate, out double seconds)
    {
        seconds = 0;
        var parts = rate.Split('/');
        return parts.Length == 2
               && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
               && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
               && num > 0 && den > 0
               && (seconds = num / den) > 0;
    }

    private static string FormatDuration(long frames, string rate) =>
        frames > 0 && TryFrameDuration(rate, out var s)
            ? TimeSpan.FromSeconds(frames * s).ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture)
            : "";

    private static string FormatFps(string rate) =>
        TryFrameDuration(rate, out var s) ? (1 / s).ToString("0.##", CultureInfo.InvariantCulture) : "";
}
