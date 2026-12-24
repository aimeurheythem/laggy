using System.Windows;
using System.Windows.Controls;

namespace Laggy;

/// <summary>A screen in the main window: title, subtitle, header buttons and content (built once, on first visit).</summary>
public abstract class PageBase
{
    private FrameworkElement? _view;
    private UIElement[]? _actions;

    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    /// <summary>True when the page has its own scrolling list and must get the window's full height.</summary>
    public virtual bool ScrollsItself => false;
    /// <summary>
    /// True when the page draws its own top bar and wants the whole window: no title or subtitle above it, and the
    /// page scrolls itself (Home, Game Booster, Community).
    /// </summary>
    public virtual bool Immersive => false;
    /// <summary>The page's own scroller, when it scrolls itself.</summary>
    public virtual ScrollViewer? OwnScroller => null;
    /// <summary>True when the strip at the top of the window is the Boosted / Normal choice and Add game is shown.</summary>
    public virtual bool Launcher => false;
    public FrameworkElement View => _view ??= Build();
    public UIElement[] HeaderActions => _actions ??= Actions().ToArray();

    protected abstract FrameworkElement Build();
    protected virtual IEnumerable<UIElement> Actions() => [];
    public virtual void Shown() { }
    public virtual void Hidden() { }
}

/// <summary>All tweaks of one category, grouped by how safe they are.</summary>
public sealed class TweakPage(Category category) : PageBase
{
    public static string Name(Category c) => c switch
    {
        Category.Input => "Input & Latency",
        Category.Gaming => "Gaming & GPU",
        Category.Power => "CPU & Power",
        Category.Network => "Network",
        Category.Windows => "Snappy Windows",
        Category.Privacy => "Clean & Private",
        _ => "Services",
    };

    /// <summary>The name in the strip at the top of the window, where seven names share one line.</summary>
    public static string ShortName(Category c) => c switch
    {
        Category.Input => "Input",
        Category.Gaming => "Graphics",
        Category.Power => "CPU",
        Category.Windows => "Windows",
        Category.Privacy => "Privacy",
        _ => Name(c),
    };

    public static string Glyph(Category c) => c switch
    {
        Category.Input => "",
        Category.Gaming => "",
        Category.Power => "",
        Category.Network => "",
        Category.Windows => "",
        Category.Privacy => "",
        _ => "",
    };

    public override string Title => Name(category);

    public override string Subtitle => category switch
    {
        Category.Input => "Cut the delay between your hand and the screen: mouse, keyboard and system timing.",
        Category.Gaming => "How Windows hands frames to your graphics card, and what runs on it in the background.",
        Category.Power => "Keep the processor and devices at full speed while you play.",
        Category.Network => "Fewer ping spikes, and Windows stops using your bandwidth behind your back.",
        Category.Windows => "Instant menus and windows, and nothing extra starting with Windows.",
        Category.Privacy => "No ads, telemetry, Copilot or Bing. The PC works for you.",
        _ => "Background services most gaming PCs never use. Each one can be turned back on.",
    };

    private IEnumerable<TweakVM> Mine => Hub.All.Where(v => v.Tweak.Category == category);

    protected override FrameworkElement Build()
    {
        var root = new StackPanel();
        (Level Level, string Label)[] groups =
        [
            (Level.Recommended, "Recommended"),
            (Level.Advanced, "Advanced, for dedicated gaming PCs"),
            (Level.Situational, "Only if you need it"),
            (Level.Tradeoff, "Trade-offs"),
        ];
        foreach (var (level, label) in groups)
        {
            var items = Mine.Where(v => v.Tweak.Level == level).ToList();
            if (items.Count == 0) continue;
            root.Children.Add(Ui.Heading(label, root.Children.Count == 0));
            root.Children.Add(new Surface
            {
                Child = new ItemsControl
                {
                    ItemsSource = items,
                    ItemTemplate = (DataTemplate)Application.Current.FindResource("TweakRow"),
                    AlternationCount = 1000,
                    Focusable = false,
                },
            });
        }
        root.Children.Add(Ui.Note("The bars show how much each change does on a typical gaming PC: one bar is small, three is big. Every change is recorded first and can be undone here or in Backup & Restore."));
        return root;
    }

    protected override IEnumerable<UIElement> Actions()
    {
        yield return Ui.AsyncBtn("Undo this page", async () =>
        {
            var list = Mine.Where(v => Backup.Has(v.Tweak.Id)).ToList();
            if (list.Count == 0)
            {
                Dialog.Info("Nothing to undo", "Laggy hasn't changed anything on this page.");
                return;
            }
            if (Dialog.Ask("Undo " + Title + "?", $"{list.Count} settings on this page go back to exactly what they were before Laggy.", "Undo", danger: true))
                await Hub.ApplyMany(list, false);
        });
        yield return Ui.AsyncBtn("Turn on recommended", async () =>
        {
            var list = Mine.Where(v => v.Tweak.Level == Level.Recommended && !v.IsOn && v.Reason == null).ToList();
            if (list.Count == 0)
            {
                Dialog.Info("Already on", "Every recommended change on this page is on.");
                return;
            }
            if (Dialog.Ask("Turn on recommended?", $"Turn on the {list.Count} recommended changes on this page?", $"Turn on {list.Count}"))
                await Hub.ApplyMany(list, true);
        }, "BtnPrimary");
    }
}
