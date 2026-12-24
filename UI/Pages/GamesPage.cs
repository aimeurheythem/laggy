using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace Laggy;

using Side = System.Windows.Controls.Dock;

/// <summary>The user's games, each with boosts Windows applies by itself at every launch.</summary>
public sealed class GamesPage : PageBase
{
    private readonly StackPanel _list = new();
    private List<string> _shown = [];
    private static AppSettings S => AppSettings.Current;

    public override string Title => "My Games";
    public override string Subtitle => "Boosts Windows applies by itself every time a game starts, even when Laggy is closed.";

    protected override FrameworkElement Build()
    {
        Library.Changed += () =>
        {
            // The list changed somewhere else (the startup scan, Add game), or its art was read.
            if (!_shown.SequenceEqual(Library.Games.Select(g => g.Exe).Order())) Rebuild();
        };
        Library.Refresh();
        Rebuild();
        return _list;
    }

    public override void Shown() => Rebuild(); // Game Booster changes the same boosts

    protected override IEnumerable<UIElement> Actions()
    {
        yield return Ui.AsyncBtn("Find my games", FindAsync);
        yield return Ui.Btn("Add a game", AddGame, "BtnPrimary");
    }

    /// <summary>Scans Steam, Epic, GOG, EA, Ubisoft and Riot for installed games and adds the new ones.</summary>
    private async Task FindAsync()
    {
        var found = await Task.Run(GameScanner.Scan);
        // An explicit search brings back games removed earlier too.
        S.GamesRemoved = [];
        S.Save();
        var added = GameScanner.AddNew(found);
        Booster.Apply();
        Library.Reload();
        Rebuild();
        var list = added.Count == 0
            ? $"Laggy found {found.Count} installed game(s), all already in My Games."
            : string.Join("\n", added.Select(g => $"\u2022  {g.Name} ({g.Store})"));
        Dialog.Info(added.Count == 0 ? "No new games" : $"Added {added.Count} game(s)",
            list + "\n\nLaggy looks in Steam, Epic, GOG, EA, Ubisoft and Riot. For a game from somewhere else, use Add a game.");
    }

    /// <summary>Asks for the game's .exe and adds it. The button at the top of Home and Game Booster does the same.</summary>
    public static void AddGame()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the game's .exe or its desktop shortcut",
            Filter = "Games (*.exe, shortcuts)|*.exe;*.lnk|All files|*.*",
            DereferenceLinks = true,
        };
        if (dialog.ShowDialog() != true) return;
        var path = dialog.FileName;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Dialog.Info("Choose the game's .exe file",
                "That shortcut doesn't point to a program file (Steam and Epic shortcuts are web links). In Steam, right-click the game, choose Manage > Browse local files, and pick the .exe there.");
            return;
        }
        if (!S.Games.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            S.Games = [.. S.Games, path];
            S.GamesRemoved = S.GamesRemoved.Where(g => !g.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
            S.Save();
            Booster.Apply();
            Log.Write("Game added: " + path);
        }
        Library.Reload(select: path);
    }

    private void Rebuild()
    {
        _list.Children.Clear();
        _shown = Library.Games.Select(g => g.Exe).Order().ToList();
        if (S.Games.Count == 0)
        {
            var add = Ui.Btn("Add a game", AddGame, "BtnPrimary");
            add.Margin = new Thickness(0);
            _list.Children.Add(Ui.Group(Ui.Row("No games added yet",
                "Laggy finds games from Steam, Epic, GOG, EA, Ubisoft and Riot by itself (Find my games). For others, pick the game's .exe. You can then give each one high priority, the fast graphics card, real fullscreen and fewer antivirus scans.",
                add, "")));
            return;
        }
        foreach (var exe in S.Games)
        {
            if (_list.Children.Count > 0) _list.Children[^1].SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 20));
            _list.Children.Add(GameGroup(exe));
        }
    }

    private Border GameGroup(string exe)
    {
        bool exists = File.Exists(exe);
        var remove = Ui.AsyncBtn("Remove", async () =>
        {
            if (!Dialog.Ask("Remove " + Library.ProductName(exe) + " from My Games?", "Its boosts are turned off and Laggy forgets it. The game itself stays installed.", "Remove", danger: true)) return;
            await Task.Run(() =>
            {
                foreach (var o in GameTweaks.OptionsFor(exe))
                    try { if (o.IsOn(exe)) o.Set(exe, false); } catch { }
            });
            S.Games = S.Games.Where(g => !g.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!S.GamesRemoved.Contains(exe, StringComparer.OrdinalIgnoreCase)) S.GamesRemoved = [.. S.GamesRemoved, exe];
            S.Save();
            Booster.Apply();
            Log.Write("Game removed: " + exe);
            Library.Reload();
            Rebuild();
        });

        var header = Header(exe, exists, remove);
        var rows = new List<UIElement> { header };
        var switches = new List<(ToggleButton Toggle, GameTweaks.Option Option)>();
        rows.AddRange(GameTweaks.OptionsFor(exe).Select(o => OptionRow(exe, o, switches)));
        return Ui.Group(rows);
    }

    /// <summary>The game's name on a band in the colours and art of its card.</summary>
    private static UIElement Header(string exe, bool exists, UIElement remove)
    {
        var game = Library.Games.FirstOrDefault(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        Brush ink = game?.Palette.Ink ?? Theme.Fg, mute = game?.Palette.Mute ?? Theme.Sub;
        var face = new Ellipse { Width = 52, Height = 52, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        if (game != null) face.Fill = game.AvatarBrush;
        else if (Library.IconOf(exe) is { } icon) face.Fill = new ImageBrush(icon);
        var path = CardParts.Label(exists ? exe : exe + " (file not found)", 13, exists || game != null ? mute : Theme.Critical, FontWeights.Medium, 1);
        path.ToolTip = exe;
        var title = Ui.Stack(CardParts.Label(game?.Name ?? Library.ProductName(exe), 22, ink, FontWeights.Bold), path);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0, 0, 20, 0);
        var line = new DockPanel { Margin = new Thickness(26, 0, 24, 0) };
        DockPanel.SetDock(remove, Side.Right);
        ((FrameworkElement)remove).VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(remove);
        line.Children.Add(face);
        line.Children.Add(title);
        var band = new Grid { Height = 92 };
        if (game != null)
        {
            band.Background = new LinearGradientBrush(game.Palette.Top.Color, game.Palette.Bottom.Color, 0);
            if (game.Small != null)
            {
                var mask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Colors.Black, 0.35), new(Colors.Black, 0.6), new(Colors.Transparent, 1) }, 0);
                band.Children.Add(new Rectangle { Width = 230, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 130, 0), OpacityMask = mask, Fill = new ImageBrush(game.Small) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center } });
            }
        }
        band.Children.Add(line);
        return band;
    }

    /// <param name="group">Every switch of this game: turning one on can turn another off (the two CPU priorities).</param>
    private static Border OptionRow(string exe, GameTweaks.Option option, List<(ToggleButton Toggle, GameTweaks.Option Option)> group)
    {
        bool on = false;
        try { on = option.IsOn(exe); } catch { }
        var error = Ui.Txt("", 12.5, Theme.Critical, null, new Thickness(0, 6, 0, 0));
        error.Visibility = Visibility.Collapsed;
        ToggleButton? toggle = null;
        toggle = Ui.Switch(on, async value =>
        {
            toggle!.IsEnabled = false;
            string? problem = null;
            try { await Task.Run(() => option.Set(exe, value)); }
            catch (Exception ex) { problem = ex.Message; }
            bool now = value;
            try { now = await Task.Run(() => option.IsOn(exe)); } catch { }
            toggle.IsChecked = now;
            toggle.IsEnabled = !TweakEngine.ReadOnly;
            if (problem == null && now != value) problem = "Windows didn't accept the change.";
            error.Text = problem == null ? "" : "Not changed: " + problem;
            error.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
            foreach (var (other, o) in group.Where(g => g.Toggle != toggle && g.Toggle.IsChecked == true))
                try { other.IsChecked = await Task.Run(() => o.IsOn(exe)); } catch { }
            Log.Write($"{Path.GetFileName(exe)}: {option.Title} {(now ? "on" : "off")}" + (problem != null ? " (" + problem + ")" : ""));
        });
        toggle.IsEnabled = !TweakEngine.ReadOnly;
        group.Add((toggle, option));
        var row = Ui.Row(option.Title, option.Description, Ui.LabeledSwitch(toggle), extra: error);
        row.Padding = new Thickness(94, 14, 24, 14);
        return row;
    }
}
