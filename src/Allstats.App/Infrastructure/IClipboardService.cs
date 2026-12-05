using System.Runtime.InteropServices;
using System.Windows;

namespace Allstats.App.Infrastructure;

/// <summary>Puts text on the Windows clipboard.</summary>
public interface IClipboardService
{
    /// <summary>Copies the text. Returns <c>false</c> when the clipboard is busy.</summary>
    bool TrySetText(string text);
}

/// <summary><see cref="IClipboardService"/> over the WPF clipboard.</summary>
public sealed class WpfClipboardService : IClipboardService
{
    /// <inheritdoc />
    public bool TrySetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }
}
