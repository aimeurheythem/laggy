using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Laggy;

/// <summary>Windows 11 style content dialogs: text on top, a footer band with the buttons.</summary>
internal static class Dialog
{
    private static Window Make(string title, string message, out StackPanel buttons, out TextBlock body)
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            FontFamily = Theme.Font,
            Foreground = Theme.Fg,
            Title = title,
        };
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        var owner = Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && owner != w)
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var heading = Ui.Display(title, 20);
        heading.MaxWidth = 460;
        body = Ui.Txt(message, 14, Theme.Fg, null, new Thickness(0, 12, 0, 0));
        body.MaxWidth = 460;
        body.LineHeight = 20;
        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        var content = new Border { Padding = new Thickness(24, 22, 24, 24), Child = Ui.Stack(heading, body) };
        var footer = new Border
        {
            Background = Theme.Layer,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 18, 24, 18),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Child = buttons,
        };
        w.Content = new Border
        {
            Background = Theme.Group,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(24),
            MinWidth = 400,
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = 0.5, Color = Colors.Black },
            Child = Ui.Stack(content, footer),
        };
        w.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                try { w.DragMove(); } catch { }
        };
        w.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) w.DialogResult = false;
        };
        return w;
    }

    private static Button Footer(string text, Action click, string style)
    {
        var b = Ui.Btn(text, click, style);
        b.MinWidth = 110;
        return b;
    }

    public static bool Ask(string title, string message, string yes = "Continue", string no = "Cancel", bool danger = false)
    {
        var w = Make(title, message, out var buttons, out _);
        var ok = Footer(yes, () => w.DialogResult = true, danger ? "Btn" : "BtnPrimary");
        if (danger) ok.Foreground = Theme.Critical;
        ok.IsDefault = !danger;
        buttons.Children.Add(ok);
        buttons.Children.Add(Footer(no, () => w.DialogResult = false, "Btn"));
        return w.ShowDialog() == true;
    }

    public static void Info(string title, string message)
    {
        var w = Make(title, message, out var buttons, out _);
        var ok = Footer("OK", () => w.DialogResult = true, "BtnPrimary");
        ok.IsDefault = true;
        buttons.Children.Add(ok);
        w.ShowDialog();
    }

    /// <summary>"Keep this change?" that undoes itself when nobody answers, like Windows' display settings.</summary>
    public static bool KeepChanges(string message, int seconds)
    {
        var w = Make("Keep this setting?", message, out var buttons, out var body);
        int left = seconds;
        string Text() => $"{message}\n\nGoing back in {left} seconds.";
        body.Text = Text();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            left--;
            body.Text = Text();
            if (left > 0) return;
            timer.Stop();
            w.DialogResult = false;
        };
        var keep = Footer("Keep", () => w.DialogResult = true, "BtnPrimary");
        keep.IsDefault = true;
        buttons.Children.Add(keep);
        buttons.Children.Add(Footer("Go back", () => w.DialogResult = false, "Btn"));
        w.Loaded += (_, _) => timer.Start();
        w.Closed += (_, _) => timer.Stop();
        return w.ShowDialog() == true;
    }
}
