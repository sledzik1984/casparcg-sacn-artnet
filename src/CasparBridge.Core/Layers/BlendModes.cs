namespace CasparBridge.Core.Layers;

/// <summary>
/// Blend mode channel: Caspar's MIXER BLEND modes in steps of 8 DMX values, in Caspar's own order.
/// 0–7 normal, 8–15 lighten, … 224–231 luminosity; 232–255 reserved (normal).
/// </summary>
public static class BlendModes
{
    public const int Step = 8;

    /// <summary>Names as Caspar's AMCP parser accepts them (src/core/mixer/image/blend_modes.cpp).</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "normal", "lighten", "darken", "multiply", "average", "add", "subtract", "difference", "negation",
        "exclusion", "screen", "overlay", "soft_light", "hard_light", "color_dodge", "color_burn", "linear_dodge",
        "linear_burn", "linear_light", "vivid_light", "pin_light", "hard_mix", "reflect", "glow", "phoenix",
        "contrast", "saturation", "color", "luminosity",
    ];

    public static string FromDmx(byte value)
    {
        var index = value / Step;
        return index < Names.Count ? Names[index] : Names[0];
    }
}