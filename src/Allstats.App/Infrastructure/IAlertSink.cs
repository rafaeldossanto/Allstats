namespace Allstats.App.Infrastructure;

/// <summary>Where alerts surface outside the window: the tray icon. A seam so view models can be tested without Windows Forms.</summary>
public interface IAlertSink
{
    /// <summary>Shows how many alerts there are (a dot and a tooltip on the tray icon; none for 0).</summary>
    void SetAlertCount(int count);

    /// <summary>Pops a Windows notification. The text may show on a locked screen, so it must not carry values or names.</summary>
    void Notify(string title, string text);
}

/// <summary>The <see cref="IAlertSink"/> of the app: forwards to the tray icon once it exists, and does nothing before that.</summary>
public sealed class TrayAlertSink : IAlertSink
{
    private TrayIconService? _tray;

    /// <summary>Connects the tray icon (created after the host).</summary>
    public void Attach(TrayIconService tray) => _tray = tray;

    /// <inheritdoc />
    public void SetAlertCount(int count) => _tray?.SetAlertCount(count);

    /// <inheritdoc />
    public void Notify(string title, string text) => _tray?.Notify(title, text);
}
