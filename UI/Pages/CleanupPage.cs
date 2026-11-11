using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Laggy;

/// <summary>Deep cleanup of junk files and a finder for the largest files on a drive.</summary>
public sealed class CleanupPage : PageBase
{
    private readonly List<CleanupItem> _items = Cleanup.Items();
    private TextBlock _total = null!, _searchStatus = null!;
    private Button _clean = null!, _find = null!;
    private StackPanel _results = null!;
    private Border _largeAnchor = null!;
    private string _drive = Cleanup.FixedDrives().FirstOrDefault() ?? @"C:\";
    private long _minSize = 500L << 20;
    private bool _measuring;
    private CancellationTokenSource? _search;

    public override string Title => "Cleanup";
    public override string Subtitle => "Free up disk space: junk Windows and programs leave behind, and the biggest files on your drives.";

    protected override IEnumerable<UIElement> Actions()
    {
        yield return Ui.AsyncBtn("Scan again", Measure);
    }

    protected override FrameworkElement Build()
    {
        var root = new StackPanel();
        root.Children.Add(Ui.Heading("Deep cleanup", first: true));
        var rows = new List<UIElement>();
        foreach (var item in _items)
        {
            var check = new CheckBox { Style = Ui.S("Check"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(CleanupItem.Selected)) { Source = item, Mode = BindingMode.TwoWay });
            var size = new TextBlock { FontFamily = Theme.Display, FontSize = 15, Foreground = Theme.Fg, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, MinWidth = 120 };
            size.SetBinding(TextBlock.TextProperty, new Binding(nameof(CleanupItem.SizeText)) { Source = item });
            var warning = item.Warning == null ? null : Ui.Txt(item.Warning, 12.5, Theme.Caution, null, new Thickness(0, 4, 0, 0));
            var text = Ui.Stack(Ui.Title(item.Title), Ui.Sub(item.Description));
            if (warning != null) text.Children.Add(warning);
            text.MaxWidth = 680;
            text.HorizontalAlignment = HorizontalAlignment.Left;
            var row = Ui.Row(Ui.Line(check, text), size);
            ((StackPanel)((Grid)row.Child).Children[0]).Margin = new Thickness(0, 0, 24, 0);
            rows.Add(row);
            item.PropertyChanged += (_, _) => UpdateTotal();
        }
        _total = Ui.Display("", 17);
        _total.VerticalAlignment = VerticalAlignment.Center;
        _clean = Ui.AsyncBtn("Clean up", Clean, "BtnPrimary");
        var footer = Ui.Row(_total, _clean);
        footer.Background = Theme.GroupHover;
        rows.Add(footer);
        root.Children.Add(Ui.Group(rows));
        root.Children.Add(Ui.Note("Deep cleanup only removes caches and leftovers that Windows and programs make again when needed. Files in use are skipped."));

        // Large files
        root.Children.Add(Ui.Heading("Large files"));
        var drives = Ui.Segmented(Cleanup.FixedDrives().Select(d => (d.TrimEnd('\\'), d)), _drive, d => _drive = d);
        var sizes = Ui.Segmented(new[] { ("100 MB", 100L << 20), ("500 MB", 500L << 20), ("1 GB", 1L << 30), ("5 GB", 5L << 30) }, _minSize, s => _minSize = s);
        _find = Ui.AsyncBtn("Find large files", FindLarge, "BtnPrimary");
        _searchStatus = Ui.Sub("Windows and program folders are skipped, so only your own files are listed.", new Thickness(0));
        var options = new Border
        {
            BorderBrush = Theme.Hairline,
            Padding = new Thickness(18, 14, 18, 14),
            Child = Ui.TwoCol(Ui.Line(Ui.Txt("Drive", 13, Theme.Sub, null, new Thickness(0, 5, 10, 0)), drives,
                Ui.Txt("Bigger than", 13, Theme.Sub, null, new Thickness(24, 5, 10, 0)), sizes), _find),
        };
        _results = new StackPanel();
        _largeAnchor = Ui.Group(options, Ui.Row(_searchStatus), new Border { Child = _results });
        root.Children.Add(_largeAnchor);
        return root;
    }

    public override void Shown()
    {
        if (_items.All(i => i.Size < 0)) _ = Measure();
    }

    public void ShowLargeFiles() => _largeAnchor?.BringIntoView();

    private async Task Measure()
    {
        if (_measuring) return;
        _measuring = true;
        foreach (var item in _items) item.Size = -1;
        UpdateTotal();
        await Task.WhenAll(_items.Select(async item =>
        {
            long size = await Task.Run(() => { try { return item.Measure(); } catch { return 0L; } });
            item.Size = size;
        }));
        _measuring = false;
        UpdateTotal();
    }

    private void UpdateTotal()
    {
        long total = _items.Where(i => i.Selected && i.Size > 0).Sum(i => i.Size);
        _total.Text = _items.Any(i => i.Size < 0) ? "Measuring…" : total > 0 ? Ui.Size(total) + " selected" : "Nothing selected to clean";
        _clean.IsEnabled = total > 0 && !_measuring && !TweakEngine.ReadOnly;
    }

    private async Task Clean()
    {
        var chosen = _items.Where(i => i.Selected && i.Size > 0).ToList();
        if (chosen.Count == 0) return;
        bool permanent = chosen.Any(i => i.Id == "recycle");
        if (!Dialog.Ask($"Clean up {Ui.Size(chosen.Sum(i => i.Size))}?",
                string.Join("\n", chosen.Select(i => "•  " + i.Title + "  " + Ui.Size(i.Size))) +
                "\n\nThese files are deleted, not moved to the Recycle Bin." + (permanent ? " Emptying the Recycle Bin can't be undone." : ""),
                "Clean up", danger: permanent))
            return;
        Hub.ShowBanner("Cleaning up…");
        long freed = 0;
        foreach (var item in chosen)
        {
            Hub.ShowBanner($"Cleaning {item.Title.ToLowerInvariant()}…");
            freed += await Task.Run(() => { try { return item.Clean(); } catch { return 0L; } });
        }
        Hub.ShowBanner(null);
        Log.Write($"Deep cleanup freed {Ui.Size(freed)} ({string.Join(", ", chosen.Select(i => i.Id))})");
        Dialog.Info("Cleanup finished", $"{Ui.Size(freed)} freed. Some files were in use and stay until the programs using them close.");
        await Measure();
    }

    private async Task FindLarge()
    {
        _search?.Cancel();
        _search = new CancellationTokenSource();
        _results.Children.Clear();
        _searchStatus.Text = "Searching…";
        var found = await Cleanup.FindLargeAsync(_drive, _minSize, s => _searchStatus.Dispatcher.InvokeAsync(() => _searchStatus.Text = s), _search.Token);
        _searchStatus.Text = found.Count == 0
            ? $"No files bigger than {Ui.Size(_minSize)} on {_drive.TrimEnd('\\')} outside Windows and program folders."
            : $"{found.Count} files, {Ui.Size(found.Sum(f => f.Size))} in all. Biggest first.";
        foreach (var file in found) _results.Children.Add(LargeRow(file));
    }

    private Border LargeRow(Cleanup.LargeFile file)
    {
        var name = Ui.Txt(Path.GetFileName(file.Path), 14);
        var folder = Ui.Txt(Path.GetDirectoryName(file.Path) ?? "", 12, Theme.Dim, null, new Thickness(0, 2, 0, 0));
        var size = new TextBlock { Text = Ui.Size(file.Size), FontFamily = Theme.Display, FontSize = 14, Foreground = Theme.Fg, VerticalAlignment = VerticalAlignment.Center, MinWidth = 80, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 8, 0) };
        var date = Ui.Txt(file.Modified.ToString("d MMM yyyy"), 12.5, Theme.Sub, null, new Thickness(0, 0, 16, 0));
        date.VerticalAlignment = VerticalAlignment.Center;
        Border? row = null;
        var show = Ui.Btn("Show in folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file.Path}\"") { UseShellExecute = true }), "BtnSubtle");
        var delete = Ui.AsyncBtn("Delete", async () =>
        {
            if (!Dialog.Ask("Delete " + Path.GetFileName(file.Path) + "?", $"{Ui.Size(file.Size)}. It goes to the Recycle Bin, so you can still get it back.", "Delete", danger: true)) return;
            bool ok = await Task.Run(() => NativeFiles.Recycle(file.Path));
            if (ok)
            {
                Log.Write("Large file moved to the Recycle Bin: " + file.Path);
                _results.Children.Remove(row);
            }
            else Dialog.Info("The file wasn't deleted", "It may be open in a program. Close it and try again.");
        });
        if (TweakEngine.ReadOnly) delete.IsEnabled = false;
        row = Ui.Row(Ui.Stack(name, folder), Ui.Line(date, size, show, delete));
        row.BorderThickness = new Thickness(0, 1, 0, 0);
        row.MinHeight = 56;
        row.Padding = new Thickness(18, 10, 14, 10);
        return row;
    }
}
