using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Laggy;

/// <summary>Looks: the Mac dock theme for Windows' own taskbar.</summary>
public sealed class CustomizationPage : PageBase
{
    private TextBlock _status = null!;
    private ToggleButton _startup = null!, _autoHide = null!;
    private Border _magnifyRow = null!, _sizeRow = null!;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private static DockSettings C => Dock.Current;

    public override string Title => "Customization";
    public override string Subtitle => "Change how Windows looks. Every change here is instant and goes back the moment you turn it off.";

    protected override FrameworkElement Build()
    {
        _tick.Tick += (_, _) => UpdateStatus();
        var root = new StackPanel();

        // Each setting is saved at once; the plugin in Explorer follows within a moment.
        Action<T> Set<T>(Action<T> apply) => value =>
        {
            apply(value);
            Dock.Save();
            Refresh();
        };

        root.Children.Add(Ui.Heading("Taskbar", first: true));
        _status = Ui.Txt("", 12.5, Theme.Dim, null, new Thickness(0, 4, 0, 0));
        var dock = Ui.Switch(C.Enabled, Set<bool>(on => C.Enabled = on));
        dock.IsEnabled = Dock.Supported;
        var magnify = Ui.Switch(C.Magnify, Set<bool>(on => C.Magnify = on));
        var size = Ui.Segmented(new[] { ("Small", 120), ("Medium", 130), ("Large", 140) }, C.Size, Set<int>(s => C.Size = s));

        var dockRow = Ui.Row("Mac dock",
            "Start, your apps, the tray icons and the clock move together into one floating dock in the middle of the taskbar. " +
            "It is still Windows' own taskbar: pinning, previews, jump lists and the calendar all work as before.",
            Ui.LabeledSwitch(dock), "", _status);
        _magnifyRow = Ui.Row("Magnify icons under the pointer",
            "Icons grow as the pointer passes over them and the ones beside them make room, like on a Mac.",
            Ui.LabeledSwitch(magnify), "");
        _sizeRow = Ui.Row("Magnified icon size", null, size, "");
        // Windows' own setting, separate from the dock: it works with the dock on or off.
        _autoHide = Ui.Switch(TaskbarAutoHide.IsOn, on =>
        {
            TaskbarAutoHide.Set(on);
            _autoHide.IsChecked = TaskbarAutoHide.IsOn;
        });
        var autoHideRow = Ui.Row("Hide the taskbar automatically",
            "The taskbar slides away and comes back when you move the pointer to the bottom of the screen. This is the same switch as in Windows Settings.",
            Ui.LabeledSwitch(_autoHide), "");
        root.Children.Add(Ui.Group(dockRow, _magnifyRow, _sizeRow, autoHideRow));

        // Laggy puts the dock back after a restart of Windows or Explorer, so it has to start with Windows.
        root.Children.Add(Ui.Heading("Keeping it on"));
        _startup = Ui.StartupSwitch();
        root.Children.Add(Ui.Group(
            Ui.Row("Start with Windows, in the tray",
                "Windows forgets the dock when you sign out or Explorer restarts. With this on, Laggy starts hidden and brings the dock back within a few seconds.",
                Ui.LabeledSwitch(_startup), "")));
        root.Children.Add(Ui.Note("The dock works with taskbar auto-hide, on every screen and with left or centred icons. Closing Laggy's window keeps the dock; exiting Laggy from the tray keeps it until Explorer next restarts."));

        Refresh();
        return root;
    }

    private void Refresh()
    {
        // Rows dim as a whole, text included, when the setting above them is off.
        static void Dim(UIElement row, bool on)
        {
            row.IsEnabled = on;
            row.Opacity = on ? 1 : 0.45;
        }
        Dim(_magnifyRow, C.Enabled);
        Dim(_sizeRow, C.Enabled && C.Magnify);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        string text = Dock.WhyUnavailable ?? (!C.Enabled ? "" : Dock.IsLoaded ? "On. The taskbar is a dock now." : "Turning on…");
        _status.Text = text;
        _status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public override void Shown()
    {
        UpdateStatus();
        _tick.Start();
        Ui.RefreshStartupSwitch(_startup);
        _autoHide.IsChecked = TaskbarAutoHide.IsOn; // may have changed in Windows Settings
    }

    public override void Hidden() => _tick.Stop();
}
