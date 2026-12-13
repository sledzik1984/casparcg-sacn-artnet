using System.Globalization;

namespace CasparBridge.Core.Layers;

public static class MixerCommands
{
    /// <summary>
    /// MIXER commands that take the layer from <paramref name="sent"/> to <paramref name="desired"/>.
    /// With <paramref name="sent"/> null (state unknown, e.g. after connecting) everything is sent,
    /// including ANCHOR 0.5 0.5 so that position, scale and rotation work around the layer centre.
    /// </summary>
    public static IEnumerable<string> Diff(MixerInputs? sent, MixerInputs desired, string target)
    {
        if (sent is null)
            yield return $"MIXER {target} ANCHOR 0.5 0.5";

        if (sent?.Opacity != desired.Opacity)
            yield return $"MIXER {target} OPACITY {F(desired.OpacityValue)}";
        if (sent?.Volume != desired.Volume)
            yield return $"MIXER {target} VOLUME {F(desired.VolumeValue)}";
        if (sent?.PosX != desired.PosX || sent?.PosY != desired.PosY || sent?.Scale != desired.Scale)
            yield return $"MIXER {target} FILL {F(desired.FillX)} {F(desired.FillY)} {F(desired.ScaleValue)} {F(desired.ScaleValue)}";
        if (sent?.Rotation != desired.Rotation)
            yield return $"MIXER {target} ROTATION {F(desired.RotationDegrees)}";
        if (sent is not { } s || !s.CropEquals(desired))
        {
            var c = desired.CropEdges;
            yield return $"MIXER {target} CROP {F(c.Left)} {F(c.Top)} {F(c.Right)} {F(c.Bottom)}";
        }
        if (sent?.Saturation != desired.Saturation)
            yield return $"MIXER {target} SATURATION {F(desired.SaturationValue)}";
        if (sent?.BlendMode != desired.BlendMode)
            yield return $"MIXER {target} BLEND {desired.BlendMode}";
    }

    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
