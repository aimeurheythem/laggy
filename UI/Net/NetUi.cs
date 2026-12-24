using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Laggy.Net;

namespace Laggy;

/// <summary>A tab of the Network Optimizer page: built once on first visit, told when it is shown or hidden.</summary>
internal abstract class NetTab
{
    private FrameworkElement? _view;
    public abstract string Title { get; }
    public FrameworkElement View => _view ??= Build();
    protected abstract FrameworkElement Build();
    public virtual void Shown() { }
    public virtual void Hidden() { }
    /// <summary>Selftest only: run a read-only action (pings, lookups) so the screenshots show results. False = nothing to run.</summary>
    public virtual Task<bool> SelfTestAsync() => Task.FromResult(false);
}

/// <summary>Table rows and measurement text for the network tabs, in the same grouped-row language as the rest of Laggy.</summary>
internal static class NetUi
{
    /// <summary>
    /// The region a game's config prefers (eFootball: Madrid), and whether the match server's city is in it: null when
    /// the game has no preferred region or the city isn't known yet. The Live banner and the FPS overlay color by it.
    /// </summary>
    public static (string? Preferred, bool? InIt) ServerRegion(string? gameId, string? place)
    {
        var preferred = gameId == null ? null : NetServices.Config.Game(gameId)?.RegionLock?.Name;
        return (preferred, preferred == null || place == null ? null : place.Contains(preferred, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Column width: positive = fixed pixels, 0 = takes the rest.</summary>
    public static Border TableRow(IReadOnlyList<UIElement> cells, IReadOnlyList<double> widths, bool header = false)
    {
        var grid = new Grid();
        for (int i = 0; i < cells.Count; i++)
        {
            double w = i < widths.Count ? widths[i] : 0;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w) : new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(cells[i], i);
            if (cells[i] is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(cells[i]);
        }
        return new Border
        {
            BorderBrush = Theme.Hairline,
            Padding = header ? new Thickness(18, 10, 18, 8) : new Thickness(18, 10, 18, 10),
            MinHeight = header ? 0 : 48,
            Child = grid,
        };
    }

    /// <summary>A small column heading; numbers are right-aligned under it.</summary>
    public static TextBlock Head(string text, bool right = true) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Theme.Dim,
        TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>A measurement in the app font with even-width digits, so columns line up.</summary>
    public static TextBlock Num(string text, Brush? fg = null, double size = 14)
    {
        var t = new TextBlock
        {
            Text = text,
            FontFamily = Theme.Display,
            FontSize = size,
            Foreground = fg ?? Theme.Fg,
            TextAlignment = TextAlignment.Right,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    /// <summary>Name on top, a dimmer detail (an address) under it.</summary>
    public static StackPanel Name(string name, string? detail)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        p.Children.Add(new TextBlock { Text = name, FontSize = 14, Foreground = Theme.Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(detail))
            p.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        return p;
    }

    public static string Ms(double ms) => Stats.Ms(ms);
    public static string Pct(double p) => p < 0.05 ? "0%" : $"{p:0.#}%";
    public static string Plural(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
    public static string Mbps(double v) => v <= 0 ? "-" : v >= 100 ? $"{v:0} Mbps" : $"{v:0.0} Mbps";

    /// <summary>Lost pings: no colour at 0, caution below 2%, critical from 2%.</summary>
    public static Brush LossBrush(double loss) => loss < 0.05 ? Theme.Fg : loss < 2 ? Theme.Caution : Theme.Critical;

    public static Brush GradeBrush(string grade) => grade switch
    {
        "A+" or "A" => Theme.Good,
        "B" or "C" => Theme.Caution,
        "" => Theme.Dim,
        _ => Theme.Critical,
    };

    /// <summary>A one-line status row with an icon: good, caution or critical.</summary>
    public static Border Status(string glyph, Brush color, string title, string? detail, UIElement? right = null)
    {
        var row = Ui.Row(title, detail, right, null);
        if (row.Child is Grid g)
        {
            var icon = Ui.Icon(glyph, 18, color);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 1, 18, 0);
            g.Children.Add(icon);
        }
        return row;
    }

    public const string GlyphOk = "";       // CheckMark
    public const string GlyphWarn = "";     // Warning
    public const string GlyphInfo = "";     // Info
    public const string GlyphEthernet = "";
    public const string GlyphWifi = "";
}
