using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Laggy;

/// <summary>
/// Builders for code-made pages. Grouped rows on one lighter surface with large round corners,
/// separated by hairlines, with the control for each row on its right. Buttons, fields and strips are pills.
/// </summary>
internal static class Ui
{
    public static Style S(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Txt(string text, double size = 14, Brush? fg = null, FontWeight? weight = null, Thickness? margin = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? Theme.Fg,
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        Margin = margin ?? new Thickness(0),
    };

    /// <summary>The display font, for headings and measurements.</summary>
    public static TextBlock Display(string text, double size, FontWeight? weight = null, Brush? fg = null) => new()
    {
        Text = text,
        FontFamily = Theme.Display,
        FontSize = size,
        FontWeight = weight ?? FontWeights.SemiBold,
        Foreground = fg ?? Theme.Fg,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Title(string text) => Txt(text, 15.5, null, FontWeights.SemiBold);

    public static TextBlock Sub(string text, Thickness? margin = null)
    {
        var t = Txt(text, 13, Theme.Sub, null, margin ?? new Thickness(0, 3, 0, 0));
        t.LineHeight = 18;
        return t;
    }

    /// <summary>The heading above a group of rows.</summary>
    public static TextBlock Heading(string text, bool first = false) => new()
    {
        Text = text,
        FontSize = 20,
        FontWeight = FontWeights.Bold,
        Foreground = Theme.Fg,
        Margin = new Thickness(10, first ? 0 : 32, 0, 12),
    };

    private static readonly object RowTag = new();
    /// <summary>An 18 px icon and the space after it.</summary>
    private const double IconRoom = 36;
    private static bool HasIcon(Grid row) => row.Children.Cast<UIElement>().Any(c => Grid.GetColumn(c) == 0);

    /// <summary>Rows on one rounded surface, separated by hairlines.</summary>
    public static Border Group(IEnumerable<UIElement> rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0 && row is Border b && b.BorderThickness == default)
                b.BorderThickness = new Thickness(0, 1, 0, 0);
            stack.Children.Add(row);
        }
        // Texts start on one line: when some rows have an icon, the ones without keep its place free.
        var grids = stack.Children.OfType<Border>().Select(b => b.Child).OfType<Grid>().Where(g => ReferenceEquals(g.Tag, RowTag)).ToList();
        if (grids.Any(HasIcon))
            foreach (var g in grids) g.ColumnDefinitions[0].MinWidth = IconRoom;
        return new Surface
        {
            Child = stack,
            SnapsToDevicePixels = true,
        };
    }

    public static Border Group(params UIElement[] rows) => Group((IEnumerable<UIElement>)rows);

    /// <summary>
    /// A setting row: optional icon, title and description on the left, a control on the right.
    /// </summary>
    public static Border Row(string title, string? description = null, UIElement? right = null, string? glyph = null, UIElement? extra = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        text.Children.Add(Title(title));
        if (description != null) text.Children.Add(Sub(description));
        if (extra != null) text.Children.Add(extra);
        return Row(text, right, glyph);
    }

    public static Border Row(UIElement content, UIElement? right = null, string? glyph = null)
    {
        var grid = new Grid { Tag = RowTag };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (!string.IsNullOrEmpty(glyph))
        {
            var icon = Icon(glyph, 18, Theme.Fg);
            icon.Margin = new Thickness(0, 0, 18, 0);
            grid.Children.Add(icon);
        }
        Grid.SetColumn(content, 1);
        if (content is TextBlock line) line.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(content);
        if (right != null)
        {
            Grid.SetColumn(right, 2);
            if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(right);
        }
        return new Border
        {
            BorderBrush = Theme.Hairline,
            Padding = new Thickness(26, 16, 24, 16),
            MinHeight = 70,
            Child = grid,
        };
    }

    public static Button Btn(string text, Action click, string style = "Btn")
    {
        var b = new Button { Content = text, Style = S(style) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A button that stays disabled while its work runs.</summary>
    public static Button AsyncBtn(string text, Func<Task> click, string style = "Btn")
    {
        var b = new Button { Content = text, Style = S(style) };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await click(); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    /// <summary>A switch with an On/Off label; the callback only fires when the user clicks it.</summary>
    public static ToggleButton Switch(bool on, Action<bool> changed)
    {
        var t = new ToggleButton { Style = S("Switch"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        t.Click += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    /// <summary>
    /// The "Start with Windows, in the tray" switch (one scheduled task, shown on more than one page).
    /// Call <see cref="RefreshStartupSwitch"/> when the page is shown.
    /// </summary>
    public static ToggleButton StartupSwitch()
    {
        ToggleButton? t = null;
        t = Switch(false, async on =>
        {
            t!.IsEnabled = false;
            bool ok = await Task.Run(() => StartupTask.Set(on));
            t.IsChecked = await Task.Run(StartupTask.Exists);
            t.IsEnabled = !TweakEngine.ReadOnly;
            if (!ok) Dialog.Info("Task Scheduler refused the change", "Details are in log.txt (Backup & Restore > Open data folder).");
        });
        t.IsEnabled = !TweakEngine.ReadOnly;
        return t;
    }

    public static async void RefreshStartupSwitch(ToggleButton t) => t.IsChecked = await Task.Run(StartupTask.Exists);

    /// <summary>A switch with "On"/"Off" written before it, as Windows does.</summary>
    public static StackPanel LabeledSwitch(ToggleButton toggle)
    {
        var label = Txt(toggle.IsChecked == true ? "On" : "Off", 13, Theme.Sub, null, new Thickness(0, 0, 12, 0));
        label.VerticalAlignment = VerticalAlignment.Center;
        toggle.Checked += (_, _) => label.Text = "On";
        toggle.Unchecked += (_, _) => label.Text = "Off";
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        p.Children.Add(label);
        p.Children.Add(toggle);
        return p;
    }

    public static StackPanel Stack(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Line(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>Text on the left, a control on the right.</summary>
    public static Grid TwoCol(UIElement left, UIElement right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (left is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 0, 24, 0);
        Grid.SetColumn(right, 1);
        if (right is FrameworkElement r) r.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    /// <summary>A segmented control: one choice out of a few.</summary>
    public static Border Segmented<T>(IEnumerable<(string Label, T Value)> options, T current, Action<T> changed)
    {
        var group = "seg" + Guid.NewGuid().ToString("N");
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, value) in options)
        {
            var rb = new RadioButton { Content = label, Style = S("Segment"), GroupName = group, IsChecked = Equals(value, current) };
            rb.Checked += (_, _) => changed(value);
            line.Children.Add(rb);
        }
        return new Border
        {
            Background = Theme.Control,
            CornerRadius = new CornerRadius(21),
            Padding = new Thickness(3),
            Child = line,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    public static TextBlock Icon(string glyph, double size, Brush fg) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = size,
        Foreground = fg,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static Border Dot(Brush fill, double size = 8) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = fill,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A small tag such as "Certain" on a leftover.</summary>
    public static Border Tag(string text, Brush fg, Brush bg) => new()
    {
        Background = bg,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 2, 9, 3),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = fg, FontSize = 11.5 },
    };

    /// <summary>An explanatory note under a group.</summary>
    public static TextBlock Note(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = Theme.Dim,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(10, 10, 0, 0),
        MaxWidth = 760,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" :
        bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" :
        bytes > 0 ? $"{Math.Max(1, bytes / 1024)} KB" : "";
}

/// <summary>
/// The surface every group of rows sits on: large round corners that also cut what is inside, so a row that lights up
/// under the pointer keeps the panel's shape.
/// </summary>
internal sealed class Surface : Border
{
    public const double Radius = 28;

    public Surface(double radius = Radius)
    {
        Background = Theme.Group;
        CornerRadius = new CornerRadius(radius);
        SizeChanged += (_, _) =>
        {
            if (Child == null) return;
            var at = Child.TranslatePoint(new Point(), this);
            Child.Clip = new RectangleGeometry(new Rect(-at.X, -at.Y, ActualWidth, ActualHeight), radius, radius);
        };
    }
}
