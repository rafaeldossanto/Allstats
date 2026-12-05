using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Text = System.Drawing.Text;

namespace Allstats.App.Infrastructure;

/// <summary>
/// The app icon for the taskbar and the tray, drawn at startup so the repository holds no binary asset: a rounded blue square
/// with three white bars. No letter and no name: it is a personal panel. The window itself shows no icon.
/// </summary>
public static class AppIcon
{
    /// <summary>Creates the icon for the tray, with a red dot in the corner when <paramref name="alert"/> is set.</summary>
    public static Drawing.Icon CreateIcon(int size = 32, bool alert = false)
    {
        using Drawing.Bitmap bitmap = Draw(size, alert);
        nint handle = bitmap.GetHicon();
        try
        {
            using Drawing.Icon temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    /// <summary>Creates the icon for the window title bar.</summary>
    public static BitmapSource CreateImage(int size = 32)
    {
        using Drawing.Bitmap bitmap = Draw(size);
        nint handle = bitmap.GetHicon();
        try
        {
            BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Drawing.Bitmap Draw(int size, bool alert = false)
    {
        var bitmap = new Drawing.Bitmap(size, size);
        using Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap);
        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Drawing.Color.Transparent);

        float radius = size * 0.24f;
        using var path = new Drawing2D.GraphicsPath();
        float d = radius * 2;
        path.AddArc(0, 0, d, d, 180, 90);
        path.AddArc(size - d - 1, 0, d, d, 270, 90);
        path.AddArc(size - d - 1, size - d - 1, d, d, 0, 90);
        path.AddArc(0, size - d - 1, d, d, 90, 90);
        path.CloseFigure();
        using var fill = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml("#3D5AFE"));
        g.FillPath(fill, path);

        // Three bars of different heights, standing on a common baseline.
        using var ink = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml("#FFFFFF"));
        float bar = Math.Max(2f, size * 0.15f);
        float gap = Math.Max(1f, size * 0.08f);
        float left = (size - ((3 * bar) + (2 * gap))) / 2;
        float baseline = size * 0.76f;
        float[] heights = [size * 0.30f, size * 0.52f, size * 0.40f];
        for (int i = 0; i < heights.Length; i++)
        {
            g.FillRectangle(ink, left + (i * (bar + gap)), baseline - heights[i], bar, heights[i]);
        }

        if (alert)
        {
            float dot = size * 0.42f;
            var area = new Drawing.RectangleF(size - dot - 1, 0, dot, dot);
            using var ring = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml("#0B0B0C"));
            using var red = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml("#F87171"));
            g.FillEllipse(ring, Drawing.RectangleF.Inflate(area, size * 0.06f, size * 0.06f));
            g.FillEllipse(red, area);
        }

        return bitmap;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
