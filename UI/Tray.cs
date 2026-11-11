using System.Windows;
using WinForms = System.Windows.Forms;

namespace Laggy;

/// <summary>The notification-area icon that keeps Laggy's live helpers running with the window closed.</summary>
internal sealed class Tray : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private bool _hinted;

    public Tray(Action open, Action exit)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Laggy", null, (_, _) => open());
        menu.Items.Add("Empty standby memory now", null, (_, _) => Booster.Clean("tray"));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        _icon = new WinForms.NotifyIcon
        {
            Text = "Laggy",
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) open();
        };
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Laggy.ico"));
            if (info != null)
            {
                using var stream = info.Stream;
                return new System.Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
            }
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    /// <summary>Tells the user once that closing the window kept Laggy running.</summary>
    public void HintOnce()
    {
        if (_hinted) return;
        _hinted = true;
        _icon.ShowBalloonTip(4000, "Laggy is still running",
            "The timer and memory helpers keep working. Right-click the tray icon to exit.", WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
