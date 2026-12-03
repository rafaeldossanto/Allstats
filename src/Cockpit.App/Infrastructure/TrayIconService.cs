using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Cockpit.App.Infrastructure;

/// <summary>The icon beside the clock: click to show or hide the window, menu to refresh or quit.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _image;

    /// <summary>Creates and shows the icon.</summary>
    public TrayIconService(Action show, Action toggle, Action refreshNow, Action exit)
    {
        _image = AppIcon.CreateIcon(Forms.SystemInformation.SmallIconSize.Width);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir o Cockpit", null, (_, _) => show());
        menu.Items.Add("Atualizar agora", null, (_, _) => refreshNow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = _image,
            Text = "Cockpit",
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
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _image.Dispose();
    }
}
