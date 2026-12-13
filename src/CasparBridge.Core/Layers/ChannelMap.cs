namespace CasparBridge.Core.Layers;

/// <summary>
/// Fixture channel layout (offsets from the start address, 0-based). 16-bit values are coarse, fine.
/// The footprint already includes channels reserved for later features, so desk patches stay valid.
/// </summary>
public static class ChannelMap
{
    public const int Bank = 0;
    public const int Slot = 1;
    public const int Transport = 2;
    public const int Opacity = 3;
    public const int Volume = 4;
    public const int Loop = 5;
    public const int FadeTime = 6;
    public const int PosX = 7;          // 16 bit
    public const int PosY = 9;          // 16 bit
    public const int Scale = 11;        // 16 bit
    public const int Rotation = 13;     // 16 bit
    public const int Saturation = 15;   // 128 = normal
    public const int BlendMode = 16;    // see BlendModes
    public const int CropLeft = 17;     // 16 bit, 0 = no crop
    public const int CropTop = 19;      // 16 bit
    public const int CropRight = 21;    // 16 bit
    public const int CropBottom = 23;   // 16 bit

    public const int Footprint = 25;

    /// <summary>Fade time step: one DMX unit = 0.1 s (255 = 25.5 s).</summary>
    public const double FadeSecondsPerStep = 0.1;
}

/// <summary>Raw MIXER-related channel values of one fixture. Compared as raw values, so change detection is exact.</summary>
public readonly record struct MixerInputs(byte Opacity, byte Volume, ushort PosX, ushort PosY, ushort Scale, ushort Rotation, byte Blend = 0,
    byte Saturation = MixerInputs.SaturationUnity,
    ushort CropLeft = 0, ushort CropTop = 0, ushort CropRight = 0, ushort CropBottom = 0)
{
    public const ushort Center16 = 32768;
    public const ushort ScaleUnity = 16384;   // 100 %
    public const double ScaleMax = 4.0;       // 65536 / 16384
    public const byte SaturationUnity = 128;  // 100 %

    /// <summary>Values that leave the layer untouched: full opacity and volume, centred, 100 %, no rotation, normal blend, 100 % saturation, no crop.</summary>
    public static MixerInputs Neutral => new(255, 255, Center16, Center16, ScaleUnity, Center16);

    public string BlendMode => BlendModes.FromDmx(Blend);

    /// <summary>0 = greyscale, 1 = unchanged (DMX 128), up to ~2 = oversaturated (DMX 255).</summary>
    public double SaturationValue => Saturation / (double)SaturationUnity;

    /// <summary>
    /// Caspar CROP edges (left, top, right, bottom in 0…1 of the frame). Each channel is the part cut away from its
    /// own side, 0 = nothing, 65535 = all of it; overlapping crops collapse to an empty area instead of inverting.
    /// </summary>
    public (double Left, double Top, double Right, double Bottom) CropEdges
    {
        get
        {
            double left = CropLeft / 65535.0, top = CropTop / 65535.0;
            return (left, top, Math.Max(left, 1 - CropRight / 65535.0), Math.Max(top, 1 - CropBottom / 65535.0));
        }
    }

    public bool CropEquals(MixerInputs other) =>
        CropLeft == other.CropLeft && CropTop == other.CropTop && CropRight == other.CropRight && CropBottom == other.CropBottom;

    public double OpacityValue => Opacity / 255.0;
    public double VolumeValue => Volume / 255.0;

    /// <summary>Horizontal offset in screen widths, −1…+1, positive = right.</summary>
    public double OffsetX => Signed(PosX);

    /// <summary>Vertical offset in screen heights, −1…+1, positive = up.</summary>
    public double OffsetY => Signed(PosY);

    public double ScaleValue => Scale / (double)ScaleUnity;

    /// <summary>Degrees, −180…+180.</summary>
    public double RotationDegrees => Signed(Rotation) * 180.0;

    /// <summary>Caspar MIXER FILL x/y for anchor 0.5 0.5 (Caspar's y grows downwards).</summary>
    public double FillX => 0.5 + OffsetX;
    public double FillY => 0.5 - OffsetY;

    private static double Signed(ushort v) => Math.Clamp((v - Center16) / 32767.0, -1.0, 1.0);
}
