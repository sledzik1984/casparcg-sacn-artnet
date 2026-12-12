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
    public const int Saturation = 15;   // reserved
    public const int BlendMode = 16;    // reserved
    public const int CropLeft = 17;     // 16 bit, reserved
    public const int CropTop = 19;      // 16 bit, reserved
    public const int CropRight = 21;    // 16 bit, reserved
    public const int CropBottom = 23;   // 16 bit, reserved

    public const int Footprint = 25;

    /// <summary>Fade time step: one DMX unit = 0.1 s (255 = 25.5 s).</summary>
    public const double FadeSecondsPerStep = 0.1;
}

/// <summary>Raw MIXER-related channel values of one fixture. Compared as raw values, so change detection is exact.</summary>
public readonly record struct MixerInputs(byte Opacity, byte Volume, ushort PosX, ushort PosY, ushort Scale, ushort Rotation)
{
    public const ushort Center16 = 32768;
    public const ushort ScaleUnity = 16384;   // 100 %
    public const double ScaleMax = 4.0;       // 65536 / 16384

    /// <summary>Values that leave the layer untouched: full opacity and volume, centred, 100 %, no rotation.</summary>
    public static MixerInputs Neutral => new(255, 255, Center16, Center16, ScaleUnity, Center16);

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
