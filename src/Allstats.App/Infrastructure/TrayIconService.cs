using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Allstats.App.Infrastructure;

/// <summary>The icon beside the clock: click to show or hide the window, menu to refresh or quit, a red dot when there are alerts.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly int _iconSize;
    private Drawing.Icon _image;
    private int _alertCount;

    /// <summary>Creates and shows the icon.</summary>
    public TrayIconService(Action show, Action toggle, Action refreshNow, Action exit)
    {
        _iconSize = Forms.SystemInformation.SmallIconSize.Width;
        _image = AppIcon.CreateIcon(_iconSize);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir o Allstats", null, (_, _) => show());
        menu.Items.Add("Atualizar agora", null, (_, _) => refreshNow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = _image,
            Text = "Allstats",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                toggle();
            }
        };
        _icon.BalloonTipClicked += (_, _) => show();
    }

    /// <summary>Shows or clears the red dot and the tooltip ("Allstats: 2 alertas"). Safe to call with the same count.</summary>
    public void SetAlertCount(int count)
    {
        if (count == _alertCount)
        {
            return;
        }

        _alertCount = count;
        Drawing.Icon previous = _image;
        _image = AppIcon.CreateIcon(_iconSize, alert: count > 0);
        _icon.Icon = _image;
        previous.Dispose();
        _icon.Text = count switch
        {
            0 => "Allstats",
            1 => "Allstats: 1 alerta",
            _ => $"Allstats: {count} alertas",
        };
    }

    /// <summary>Pops a Windows notification from the icon. The caller keeps the text free of values and names.</summary>
    public void Notify(string title, string text) => _icon.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.Warning);

    /// <inheritdoc />
    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _image.Dispose();
    }
}
