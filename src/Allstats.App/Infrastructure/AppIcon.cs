using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Allstats.App.Infrastructure;

/// <summary>
/// The app icon for the taskbar, Alt+Tab and the tray, painted by <see cref="AppIconPainter"/> (the same drawing the build
/// embeds in the .exe). No letter and no name: it is a personal panel. The window itself shows no icon.
/// </summary>
public static class AppIcon
{
    /// <summary>Creates the icon for the tray, with a red dot in the corner when <paramref name="alert"/> is set.</summary>
    public static Drawing.Icon CreateIcon(int size = 32, bool alert = false)
    {
        using var stream = new MemoryStream(AppIconFile.Create([size], alert));
        return new Drawing.Icon(stream, size, size);
    }

    /// <summary>Creates the window icon with every size, so Windows picks the right one for the taskbar and Alt+Tab.</summary>
    public static BitmapSource CreateImage()
    {
        using var stream = new MemoryStream(AppIconFile.Create(AppIconPainter.IconSizes));
        BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }
}
