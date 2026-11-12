using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>Regions: ping every server region of a game, rank them, and say how to pick the best one in the game.</summary>
internal sealed class RegionsTab : NetTab
{
    private static readonly double[] Cols = [36, 0, 84, 76, 64, 64];

    private readonly StackPanel _picker = new();
    private readonly StackPanel _results = new();
    private readonly StackPanel _history = new();
    private readonly TextBlock _status = Ui.Sub("", new Thickness(0));
    private readonly ContentControl _runRight = new();
    private Button _test = null!;
    private Border _runRow = null!;
    private CancellationTokenSource? _run;

    public override string Title => "Regions";
    private static NetSettings S => NetSettings.Current;
    private static NetConfig Config => NetServices.Config;

    private static GameDef SelectedGame =>
        Config.Game(S.RegionsGame ?? "") ?? (NetServices.Games.Find() is { } g ? Config.Game(g.Id) : null) ?? Config.Games[0];

    protected override FrameworkElement Build()
    {
        _test = Ui.Btn("Test regions", () => _ = RunAsync(), "BtnPrimary");
        _runRight.Content = _test;
        _runRow = Ui.Row(_status, _runRight, "");
        return Ui.Stack(
            Ui.Heading("Game", true), _picker,
            Ui.Heading("Results"), _results,
            Ui.Heading("Best region by time of day"), _history);
    }

    public override void Shown()
    {
        BuildPicker();
        if (_run == null) ShowEmpty();
        BuildHistory();
    }

    public override async Task<bool> SelfTestAsync()
    {
        await RunAsync();
        return true;
    }

    private void BuildPicker()
    {
        var game = SelectedGame;
        var games = Ui.Segmented(Config.Games.Select(g => (Short(g), g.Id)), game.Id, id =>
        {
            S.RegionsGame = id;
            S.Save();
            if (_run == null) ShowEmpty();
            BuildHistory();
            BuildPicker();
        });
        var all = Ui.Switch(S.RegionsAllAreas, on =>
        {
            S.RegionsAllAreas = on;
            S.Save();
        });
        _picker.Children.Clear();
        (_runRow.Parent as Panel)?.Children.Remove(_runRow); // the run row is kept across rebuilds
        _picker.Children.Add(Ui.Group(
            Ui.Row("Which game", $"Where the regions come from depends on the game. {game.Name}: {SourceText(game)}", games, ""),
            Ui.Row("Test other continents too", "Off: only Europe and the Middle East (the nearest regions to you), which is faster. On: every region the game has.", Ui.LabeledSwitch(all), ""),
            _runRow));
        if (_run == null) _status.Text = "About 10 pings per region, 8 regions at a time. Takes 10 to 30 seconds and uses almost no bandwidth, so it's fine while a game is open.";
    }

    private static string Short(GameDef g) => g.Id switch
    {
        "cs2" => "CS2",
        "fc27" => "FC 27",
        _ => g.Name,
    };

    private static string SourceText(GameDef g) => g.Regions.Kind switch
    {
        "steam-sdr" => "Valve's live relay list.",
        "epic" => "Epic's ping hosts for each matchmaking region.",
        _ => "the game doesn't publish its servers, so Amazon data centres stand in for them.",
    };

    private void ShowEmpty()
    {
        _results.Children.Clear();
        var last = RegionHistory.All().GetValueOrDefault(SelectedGame.Id)?.LastOrDefault();
        _results.Children.Add(Ui.Group(Ui.Row(last == null ? "Not tested yet" : $"Last tested {last.At:ddd d MMM, HH:mm} ({last.TimeOfDay})",
            last == null ? "Press Test regions to rank them for your connection." : $"Best then: {last.Top[0].Name}, {NetUi.Ms(last.Top[0].Median)}. Test again for a fresh ranking.",
            null, NetUi.GlyphInfo)));
    }

    private async Task RunAsync()
    {
        if (_run != null) return;
        var game = SelectedGame;
        _run = new CancellationTokenSource();
        var cancel = Ui.Btn("Cancel", () => _run?.Cancel());
        _runRight.Content = cancel;
        _status.Foreground = Theme.Sub;
        _status.Text = "Getting the region list…";
        try
        {
            var (regions, note) = await NetServices.Regions.ForGameAsync(game, _run.Token);
            if (!S.RegionsAllAreas) regions = regions.Where(r => r.Area == "" || RegionScore.FirstAreas.Contains(r.Area)).ToList();
            if (regions.Count == 0)
            {
                _status.Text = note;
                _status.Foreground = Theme.Critical;
                return;
            }
            var progress = new Progress<int>(n => _status.Text = $"Pinging {regions.Count} regions… {n} done");
            _status.Text = $"Pinging {regions.Count} regions…";
            var at = DateTime.Now;
            var ranked = await NetServices.RegionTester().RunAsync(regions, progress, _run.Token);
            await Task.Run(() => RegionHistory.Add(game.Id, at, ranked));
            Log.Write($"Regions tested for {game.Name}: best " + (ranked.FirstOrDefault(r => r.Stats.Answered)?.Region.Name ?? "none answered"));
            ShowResults(game, ranked, note);
            BuildHistory();
            _status.Text = $"Done. Tested {regions.Count} regions at {at:HH:mm}.";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Test cancelled. Nothing was saved.";
        }
        catch (Exception ex)
        {
            Log.Write("Region test failed: " + ex);
            _status.Text = "The test failed: " + ex.Message;
            _status.Foreground = Theme.Critical;
        }
        finally
        {
            _run.Dispose();
            _run = null;
            _runRight.Content = _test;
        }
    }

    private void ShowResults(GameDef game, List<RegionResult> ranked, string note)
    {
        _results.Children.Clear();
        var answered = ranked.Where(r => r.Stats.Answered).ToList();
        if (answered.Count == 0)
        {
            _results.Children.Add(Ui.Group(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "No region answered",
                "Your connection may be down, or your network blocks ping. Run a Quick check on the Diagnose tab.")));
            return;
        }

        var best = answered[0];
        var close = answered.Skip(1).Where(r => r.Score - best.Score <= 5).Select(r => r.Region.Name).Take(2).ToList();
        string verdict = $"{NetUi.Ms(best.Stats.Median)} median, {NetUi.Ms(best.Stats.Jitter)} jitter, {NetUi.Pct(best.Stats.LossPercent)} lost." +
            (close.Count > 0 ? $" {string.Join(" and ", close)} {(close.Count == 1 ? "is" : "are")} about as good (within 5 points), so any of them is fine." : "");
        var bestRows = new List<UIElement>
        {
            NetUi.Status(NetUi.GlyphOk, Theme.Good, $"Best for you right now: {best.Region.Name}", verdict),
        };
        if (game.HowToPickRegion != null) bestRows.Add(Ui.Row("In the game", game.HowToPickRegion, null, ""));
        _results.Children.Add(Ui.Group(bestRows));

        var rows = new List<UIElement>
        {
            NetUi.TableRow([NetUi.Head("#", false), NetUi.Head("Region", false), NetUi.Head("Median"), NetUi.Head("Jitter"), NetUi.Head("Lost"), NetUi.Head("Score")], Cols, true),
        };
        int rank = 0;
        foreach (var r in ranked)
        {
            rank++;
            var detail = RegionScore.AreaName(r.Region.Area) + (r.Address != null ? $", {r.Address}{(r.Stats.Tcp ? " (TCP)" : "")}" : ", didn't answer") +
                         (r.Region.Verified ? "" : ", unverified");
            rows.Add(NetUi.TableRow([
                Rank(r.Stats.Answered ? rank.ToString() : "–"),
                NetUi.Name(r.Region.Name, detail),
                NetUi.Num(NetUi.Ms(r.Stats.Median)),
                NetUi.Num(NetUi.Ms(r.Stats.Jitter)),
                NetUi.Num(r.Stats.Answered ? NetUi.Pct(r.Stats.LossPercent) : "–", NetUi.LossBrush(r.Stats.LossPercent)),
                NetUi.Num(r.Stats.Answered ? $"{r.Score:0}" : "–", r == best ? Theme.Good : Theme.Fg),
            ], Cols));
        }
        _results.Children.Add(Ui.Group(rows));
        _results.Children.Add(Ui.Note("Score = median + 2 x jitter + 10 per 1% lost; lower is better. " + note));
    }

    private static TextBlock Rank(string text)
    {
        var t = NetUi.Num(text, Theme.Dim);
        t.TextAlignment = TextAlignment.Left;
        return t;
    }

    private void BuildHistory()
    {
        var game = SelectedGame;
        var runs = RegionHistory.All().GetValueOrDefault(game.Id) ?? [];
        var lines = RegionHistory.ByTimeOfDay(runs);
        _history.Children.Clear();
        if (lines.Count == 0)
        {
            _history.Children.Add(Ui.Group(Ui.Row("Nothing remembered yet",
                "Each test is saved by time of day (morning, afternoon, evening, night). Test at different times to see whether the best region changes when your ISP is busy.",
                null, NetUi.GlyphInfo)));
            return;
        }
        _history.Children.Add(Ui.Group(lines.Select(l => (UIElement)Ui.Row(
            $"{char.ToUpper(l.TimeOfDay[0])}{l.TimeOfDay[1..]}: {l.BestName}",
            $"Best in {l.Wins} of {l.Tests} test{(l.Tests == 1 ? "" : "s")}, usually {NetUi.Ms(l.Median)}.", null, ""))));
        if (lines.Select(l => l.BestName).Distinct().Count() > 1)
            _history.Children.Add(Ui.Note("The best region changes with the time of day. Pick it again in the game when you play at a different time."));
    }
}
