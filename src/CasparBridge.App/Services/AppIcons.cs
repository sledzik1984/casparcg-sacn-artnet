using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CasparBridge.App.ViewModels;

namespace CasparBridge.App.Services;

/// <summary>Window and tray icons: the application artwork with a status-coloured dot in the lower left corner.</summary>
public static class AppIcons
{
    private static readonly Dictionary<(Health, int), Icon> Cache = [];
    private static readonly Lazy<Bitmap> Artwork = new(() =>
        new Bitmap(typeof(AppIcons).Assembly.GetManifestResourceStream("CasparBridge.App.Assets.app.png")!));

    public static Icon Get(Health health, int size = 32)
    {
        if (!Cache.TryGetValue((health, size), out var icon))
            Cache[(health, size)] = icon = Draw(health, size);
        return icon;
    }

    public static System.Windows.Media.ImageSource GetImageSource(Health health) =>
        Imaging.CreateBitmapSourceFromHIcon(Get(health, 64).Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

    private static Icon Draw(Health health, int size)
    {
        var status = health switch
        {
            Health.Ok => Color.FromArgb(0x5F, 0xB8, 0x65),
            Health.Warning => Color.FromArgb(0xE0, 0xA3, 0x36),
            Health.Error => Color.FromArgb(0xE5, 0x53, 0x4B),
            _ => Color.FromArgb(0x9D, 0xA0, 0xA8),
        };

        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(Artwork.Value, new Rectangle(0, 0, size, size));

            // Large enough to read at 16 px; white ring keeps it visible on dark and light taskbars.
            float d = size * 0.42f, ring = Math.Max(1f, size / 16f);
            var dot = new RectangleF(ring / 2, size - d - ring / 2, d, d);
            using var fill = new SolidBrush(status);
            using var pen = new Pen(Color.White, ring);
            g.FillEllipse(fill, dot);
            g.DrawEllipse(pen, dot);
        }

        var handle = bitmap.GetHicon();
        try
        {
            // Clone so that the icon owns its handle, then free the GDI one.
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
