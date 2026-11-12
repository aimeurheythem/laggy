using System.Windows;
using WinForms = System.Windows.Forms;

namespace Laggy;

/// <summary>The notification-area icon that keeps Laggy's live helpers running with the window closed.</summary>
internal sealed class Tray : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private bool _hinted;
    /// <summary>The running tray icon, for notifications from background services.</summary>
    public static Tray? Current { get; private set; }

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
        Current = this;
    }

    /// <summary>A Windows notification from the tray icon. Safe to call from any thread.</summary>
    public static void Notify(string title, string text) =>
        Application.Current?.Dispatcher.BeginInvoke(() => Current?._icon.ShowBalloonTip(5000, title, text, WinForms.ToolTipIcon.Info));

    /// <summary>The tray tooltip (Windows cuts it at 63 characters). Null puts back "Laggy".</summary>
    private static string? _status;

    /// <summary>Tooltip text. Only an actual change reaches Explorer (Live calls this every second during a match).</summary>
    public static void SetStatus(string? text)
    {
        if (Interlocked.Exchange(ref _status, text) == text) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Current == null) return;
            var t = string.IsNullOrEmpty(text) ? "Laggy" : "Laggy: " + text;
            Current._icon.Text = t.Length > 63 ? t[..63] : t;
        });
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
            "What you turned on keeps working. Right-click the tray icon to exit.", WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
