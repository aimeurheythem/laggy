using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using Laggy.Net;
using Microsoft.Win32;

namespace Laggy;

/// <summary>Reports: hourly background tests, the best hours to play, matches against your baseline, and export.</summary>
internal sealed class ReportsTab : NetTab
{
    private readonly StackPanel _hourly = new();
    private readonly StackPanel _best = new();
    private readonly StackPanel _matches = new();
    private readonly StackPanel _export = new();
    private readonly StackPanel _settings = new();
    private bool _visible;
    private bool _running;

    public override string Title => "Reports";
    private static NetSettings S => NetSettings.Current;
    private static HourlyProbes Hourly => NetServices.Hourly;

    protected override FrameworkElement Build() => Ui.Stack(
        Ui.Heading("Hourly tests", true), _hourly,
        Ui.Heading("Best hours to play"), _best,
        Ui.Heading("Matches against your baseline"), _matches,
        Ui.Heading("Export"), _export,
        Ui.Heading("Data and settings"), _settings);

    public override void Shown()
    {
        _visible = true;
        Hourly.Changed += OnChanged;
        _ = RefreshAsync();
    }

    public override void Hidden()
    {
        _visible = false;
        Hourly.Changed -= OnChanged;
    }

    private void OnChanged() => _hourly.Dispatcher.BeginInvoke(() => { if (_visible) _ = RefreshAsync(); });

    public override async Task<bool> SelfTestAsync()
    {
        await RunNowAsync();
        return true;
    }

    private async Task RefreshAsync()
    {
        var (probes, sessions, baseline) = await Task.Run(() => (ProbeStore.All(), NetServices.Live.Sessions.List(200), NetServices.Snapshots.Baseline()));
        BuildHourly(probes);
        BuildBest(probes, sessions);
        BuildMatches(sessions, baseline);
        BuildExport(probes.Count, sessions.Count);
        BuildSettings();
    }

    // ---------------------------------------------------------------- hourly

    private void BuildHourly(List<HourlyProbe> probes)
    {
        var toggle = Ui.Switch(S.HourlyEnabled, on =>
        {
            S.HourlyEnabled = on;
            S.Save();
            Hourly.Apply();
            Log.Write("Hourly tests " + (on ? "enabled" : "disabled"));
        });
        var last = probes.LastOrDefault();
        string status = _running ? "Testing now (about 15 seconds)…"
            : last == null ? "No tests yet."
            : $"Last test {last.At:ddd d MMM, HH:mm}: internet {NetUi.Ms(last.Internet.Median)} median, {NetUi.Pct(last.Internet.LossPercent)} lost. {NetUi.Plural(probes.Count, "test")} saved.";
        if (!_running && Hourly.LastSkip != null) status += " " + Hourly.LastSkip;
        var now = Ui.Btn("Test now", () => _ = RunNowAsync());
        now.IsEnabled = !_running;
        _hourly.Children.Clear();
        _hourly.Children.Add(Ui.Group(
            Ui.Row("Test every hour", "While Laggy runs (it stays in the tray), it pings your router and the internet for 15 seconds once an hour. Never while a game is open, and no speed test, so it uses almost no data.", Ui.LabeledSwitch(toggle), ""),
            Ui.Row(Ui.Stack(Ui.Title("Latest"), Ui.Sub(status)), now, "")));
    }

    private async Task RunNowAsync()
    {
        if (_running) return;
        _running = true;
        BuildHourly(await Task.Run(ProbeStore.All));
        try { await Task.Run(() => Hourly.RunAsync(manual: true)); }
        finally
        {
            _running = false;
            await RefreshAsync();
        }
    }

    // ---------------------------------------------------------------- best hours

    private void BuildBest(List<HourlyProbe> probes, List<MatchSession> sessions)
    {
        var hours = BestHours.Compute(probes, sessions);
        var ranked = BestHours.Ranked(hours);
        _best.Children.Clear();
        var chart = new HourChart(hours) { Margin = new Thickness(18, 16, 18, 8) };
        var rows = new List<UIElement>();
        if (ranked.Count < 3)
        {
            int covered = hours.Count(h => h.Samples >= BestHours.MinSamples);
            rows.Add(Ui.Row("Not enough data yet",
                $"Each hour of the day needs at least {BestHours.MinSamples} tests or matches. {covered} of 24 hours have that so far. Turn on hourly tests and leave Laggy in the tray for a few days.",
                null, NetUi.GlyphInfo));
        }
        else
        {
            var best = ranked.Take(3).ToList();
            var worst = ranked.Count >= 6 ? ranked.TakeLast(3).ToList() : [];
            double spread = ranked[^1].Score - ranked[0].Score;
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, "Best: " + string.Join(", ", BestHours.Ranges(best.Select(b => b.Hour))),
                $"Usually {NetUi.Ms(best[0].Median)} median, {NetUi.Pct(best[0].Loss)} lost."));
            if (worst.Count > 0 && spread > 5)
                rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "Worst: " + string.Join(", ", BestHours.Ranges(worst.Select(w => w.Hour))),
                    $"Usually {NetUi.Ms(worst[^1].Median)} median, 95% under {NetUi.Ms(worst[^1].P95)}, {NetUi.Pct(worst[^1].Loss)} lost. That's your ISP's busy time; the Guard and settings on this PC can't fix it."));
            else
                rows.Add(Ui.Row("Every hour is about the same", "Your line doesn't get noticeably worse at any time of day.", null, NetUi.GlyphOk));
        }
        rows.Add(new Border { Child = chart });
        _best.Children.Add(Ui.Group(rows));
        _best.Children.Add(Ui.Note($"Bars: median ping to the internet target per hour of the day, from hourly tests and watched matches. Faded bars have fewer than {BestHours.MinSamples} samples. Red marks: hours with lost pings."));
    }

    // ---------------------------------------------------------------- matches

    private void BuildMatches(List<MatchSession> sessions, Snapshot? baseline)
    {
        _matches.Children.Clear();
        var baseRouter = baseline?.Pings.FirstOrDefault(p => p.Router)?.Stats;
        var rows = new List<UIElement>();
        if (baseline == null)
            rows.Add(Ui.Row("No baseline set", "On the Diagnose tab, run a check when your connection feels normal and choose Set as baseline. Matches are then compared with it.", null, NetUi.GlyphInfo));
        else
            rows.Add(Ui.Row($"Baseline: {baseline.Label}", baseRouter is { Answered: true } r ? $"Router {NetUi.Ms(r.Median)} median, {NetUi.Pct(r.LossPercent)} lost." : "No router reading in the baseline.", null, NetUi.GlyphInfo));
        if (sessions.Count == 0)
            rows.Add(Ui.Row("No matches saved yet", "Turn on Watch my matches on the Live tab. Each match of at least a minute is saved here.", null, NetUi.GlyphInfo));
        foreach (var s in sessions.Take(15))
        {
            var router = s.Targets.FirstOrDefault(t => t.Name == "Your router")?.Stats;
            var line = LiveTab.Summary(s);
            if (router is { Answered: true } && baseRouter is { Answered: true })
            {
                bool worse = SnapshotCompare.Meaningful(baseRouter.Median, router.Median) && router.Median > baseRouter.Median
                             || router.LossPercent - baseRouter.LossPercent >= 1;
                line += worse
                    ? $" Your router answered slower than in the baseline ({NetUi.Ms(router.Median)} against {NetUi.Ms(baseRouter.Median)}, {NetUi.Pct(router.LossPercent)} lost): something on your home network was busy."
                    : " Your home network was as good as in the baseline.";
            }
            rows.Add(Ui.Row($"{s.Game}, {s.Start:ddd d MMM, HH:mm}, {s.Length.TotalMinutes:0} min", line, null, s.Spikes.Count == 0 ? NetUi.GlyphOk : NetUi.GlyphWarn));
        }
        _matches.Children.Add(Ui.Group(rows));
    }

    // ---------------------------------------------------------------- export

    private void BuildExport(int probes, int sessions)
    {
        _export.Children.Clear();
        var json = Ui.Btn("Export JSON", () => _ = ExportAsync(false));
        var csv = Ui.Btn("Export CSV", () => _ = ExportAsync(true));
        json.IsEnabled = csv.IsEnabled = probes + sessions > 0;
        _export.Children.Add(Ui.Group(Ui.Row("Save everything measured",
            $"{NetUi.Plural(probes, "hourly test")} and {NetUi.Plural(sessions, "match", "matches")}. JSON keeps every detail (and your diagnostics snapshots); CSV opens in Excel.", Ui.Line(json, csv), "")));
    }

    private async Task ExportAsync(bool csv)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"laggy-network-{DateTime.Now:yyyyMMdd}." + (csv ? "csv" : "json"),
            Filter = csv ? "CSV file|*.csv" : "JSON file|*.json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var path = dialog.FileName;
            await Task.Run(() =>
            {
                var probes = ProbeStore.All();
                var sessions = NetServices.Live.Sessions.List(10_000);
                File.WriteAllText(path, csv ? ReportExport.Csv(probes, sessions) : ReportExport.Json(probes, sessions, NetServices.Snapshots.List(1000)));
            });
            Log.Write("Network report exported: " + path);
            Dialog.Info("Exported", "Saved to " + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialog.Info("Couldn't save", ex.Message);
        }
    }
    // ---------------------------------------------------------------- data and settings

    private void BuildSettings()
    {
        static string OnOff(bool on) => on ? "on" : "off";
        var config = NetServices.Config;
        var unverifiedText = NetUi.Plural(config.Games.Count(g => !g.Verified), "game");
        var folder = Ui.Btn("Open folder", () => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + NetPaths.Root + "\"") { UseShellExecute = true }));
        var edit = Ui.Btn("Show file", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{NetConfigStore.FilePath}\"") { UseShellExecute = true }));
        var delete = Ui.Btn("Delete measurements", () => _ = DeleteAsync(), "BtnDanger");
        string configText = NetConfigStore.LoadError is { } err
            ? $"Your edited file couldn't be read, so Laggy uses its built-in copy. {err}"
            : $"Games, game servers, DNS servers, profiles and the never-limit list. Edit it with any text editor and restart Laggy. Entries marked \"unverified\" ({unverifiedText}) come from public sources Laggy couldn't check; correct them if you know better.";
        _settings.Children.Clear();
        _settings.Children.Add(Ui.Group(
            Ui.Row("Running in the background",
                $"Watch my matches: {OnOff(S.LiveEnabled)}. Bandwidth Guard: {OnOff(S.GuardEnabled)}. Hourly tests: {OnOff(S.HourlyEnabled)}. While a game runs these only ping and count bytes per app (about 1% CPU or less); speed and bufferbloat tests never run during a game.",
                null, ""),
            Ui.Row("Data folder", NetPaths.Root + ". Snapshots, matches, hourly tests and settings are plain JSON files.", folder, ""),
            Ui.Row("Network config", configText, edit, NetConfigStore.LoadError == null ? "" : NetUi.GlyphWarn),
            Ui.Row("Delete measurements", "Deletes snapshots (including the baseline), saved matches, hourly tests, region history and tweak measurements. Your tweaks, the Guard and settings stay as they are.", delete, "")));
    }

    private async Task DeleteAsync()
    {
        if (!Dialog.Ask("Delete measurements?", "Snapshots (including your baseline), saved matches, hourly tests, region history and tweak measurements are deleted. This can't be undone. Tweaks, the Guard and settings are not touched.", "Delete", danger: true))
            return;
        int n = await Task.Run(NetPaths.DeleteMeasurements);
        Dialog.Info("Deleted", $"{NetUi.Plural(n, "file")} deleted.");
        await RefreshAsync();
    }
}

/// <summary>24 bars, one per hour of the day: median ping, faded when there are few samples, a red mark when pings were lost.</summary>
internal sealed class HourChart : FrameworkElement
{
    private readonly Dictionary<int, HourSummary> _hours;

    public HourChart(IEnumerable<HourSummary> hours)
    {
        _hours = hours.ToDictionary(h => h.Hour);
        Height = 150;
        SnapsToDevicePixels = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, left = 44, top = 10, bottom = h - 20;
        if (w <= left + 48) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var values = _hours.Values.Select(x => x.Median).Where(v => !double.IsNaN(v)).ToList();
        double max = values.Count == 0 ? 50 : Math.Max(50, values.Max() * 1.15);
        max = Math.Ceiling(max / 25) * 25;
        var grid = new Pen(Theme.Hairline, 1);
        var label = new Typeface(Theme.Display, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FormattedText Text(string s) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, label, 11, Theme.Dim, dpi);

        for (int i = 0; i <= 2; i++)
        {
            double y = Math.Round(top + (bottom - top) * i / 2) + 0.5;
            dc.DrawLine(grid, new Point(left, y), new Point(w, y));
            var t = Text($"{max * (2 - i) / 2:0} ms");
            dc.DrawText(t, new Point(left - 8 - t.Width, y - t.Height / 2));
        }

        double slot = (w - left) / 24, bar = Math.Max(4, slot * 0.6);
        var ranked = BestHours.Ranked(_hours.Values);
        var best = ranked.Take(3).Select(x => x.Hour).ToHashSet();
        var worst = ranked.Count >= 6 ? ranked.TakeLast(3).Select(x => x.Hour).ToHashSet() : [];
        for (int hour = 0; hour < 24; hour++)
        {
            double x = left + slot * hour + (slot - bar) / 2;
            if (hour % 3 == 0)
            {
                var t = Text($"{hour:00}");
                dc.DrawText(t, new Point(left + slot * hour + slot / 2 - t.Width / 2, bottom + 4));
            }
            if (!_hours.TryGetValue(hour, out var s) || double.IsNaN(s.Median))
            {
                dc.DrawRectangle(Theme.Stroke, null, new Rect(x, bottom - 2, bar, 2));
                continue;
            }
            Brush fill = best.Contains(hour) ? Theme.Good : worst.Contains(hour) ? Theme.Caution : Theme.Sub;
            if (s.Samples < BestHours.MinSamples) fill = Theme.Stroke;
            double height = Math.Max(2, (bottom - top) * Math.Min(1, s.Median / max));
            dc.DrawRoundedRectangle(fill, null, new Rect(x, bottom - height, bar, height), 2, 2);
            if (s.Loss > 0) dc.DrawRectangle(Theme.Critical, null, new Rect(x, top - 6, bar, 3));
        }
    }
}
