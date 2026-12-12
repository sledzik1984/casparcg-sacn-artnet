using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CasparBridge.App.ViewModels;

namespace CasparBridge.App.Services;

/// <summary>Draws the application icon at run time: a dark tile with a status-coloured play triangle.</summary>
public static class AppIcons
{
    private static readonly Dictionary<(Health, int), Icon> Cache = [];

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
        var accent = health switch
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
            g.Clear(Color.Transparent);

            float s = size;
            using var tile = RoundedRect(new RectangleF(0.5f, 0.5f, s - 1, s - 1), s * 0.2f);
            using var tileBrush = new SolidBrush(Color.FromArgb(0x2B, 0x2D, 0x30));
            using var tilePen = new Pen(accent, Math.Max(1f, s / 16f));
            g.FillPath(tileBrush, tile);
            g.DrawPath(tilePen, tile);

            using var playBrush = new SolidBrush(accent);
            g.FillPolygon(playBrush, [new PointF(s * 0.36f, s * 0.26f), new PointF(s * 0.36f, s * 0.74f), new PointF(s * 0.76f, s * 0.5f)]);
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

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
