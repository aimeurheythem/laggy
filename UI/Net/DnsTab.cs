using System.Net;
using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>DNS: benchmark your current DNS against public providers, and switch with one click (undoable).</summary>
internal sealed class DnsTab : NetTab
{
    private static readonly double[] Cols = [36, 0, 84, 92, 64, 56, 96];

    private readonly StackPanel _current = new();
    private readonly StackPanel _results = new();
    private readonly StackPanel _custom = new();
    private readonly TextBlock _status = Ui.Sub("", new Thickness(0));
    private readonly ContentControl _runRight = new();
    private Border _runRow = null!;
    private Button _test = null!;
    private CancellationTokenSource? _run;
    private List<DnsResult>? _last;
    private DateTime _lastAt;
    private List<string> _deadLocal = [];

    public override string Title => "DNS";
    private static NetSettings S => NetSettings.Current;
    private static TweakVM? DnsTweak => Hub.Find("net.dns");

    protected override FrameworkElement Build()
    {
        _test = Ui.Btn("Test DNS servers", () => _ = RunAsync(), "BtnPrimary");
        _runRight.Content = _test;
        _runRow = Ui.Row(Ui.Stack(Ui.Title("Benchmark"), _status), _runRight, "");
        return Ui.Stack(
            Ui.Heading("Your DNS", true), _current,
            Ui.Heading("Results"), _results,
            Ui.Heading("Your own servers"), _custom);
    }

    public override void Shown()
    {
        BuildCurrent();
        ShowResults();
        BuildCustom();
    }

    public override async Task<bool> SelfTestAsync()
    {
        await RunAsync();
        return true;
    }

    private void BuildCurrent()
    {
        var adapter = NetServices.Adapters.Read();
        var dns = adapter.DnsServers.Count == 0 ? "none found" : string.Join(", ", adapter.DnsServers);
        bool changed = DnsTweak is { IsOn: true };
        var rows = new List<UIElement>
        {
            Ui.Row(changed ? $"Laggy set {S.DnsChoice?.Name ?? "a DNS server"}" : "Set by your network",
                $"DNS servers on {(adapter.Name.Length > 0 ? adapter.Name : "your adapter")}: {dns}.", changed ? PutBackButton() : null, ""),
        };
        if (_run == null && _status.Text.Length == 0)
            _status.Text = "Times cached and uncached lookups on your current DNS and on Cloudflare, Google, Quad9, OpenDNS and AdGuard. About 15 seconds.";
        (_runRow.Parent as Panel)?.Children.Remove(_runRow);
        rows.Add(_runRow);
        _current.Children.Clear();
        _current.Children.Add(Ui.Group(rows));
        _current.Children.Add(Ui.Note("DNS only turns names (like api.steampowered.com) into addresses when something connects. It does not change your ping during a match. A faster DNS helps menus, store pages and matchmaking start a little sooner, nothing more."));
    }

    private Button PutBackButton() => Ui.Btn("Put back the original", () => _ = SetAsync(false));

    private async Task RunAsync()
    {
        if (_run != null) return;
        _run = new CancellationTokenSource();
        _runRight.Content = Ui.Btn("Cancel", () => _run?.Cancel());
        _status.Foreground = Theme.Sub;
        try
        {
            var adapter = NetServices.Adapters.Read();
            if (!adapter.Connected)
            {
                _status.Text = "No network connection. Connect, then test again.";
                _status.Foreground = Theme.Critical;
                return;
            }
            // While Laggy's choice is set, "current" is that choice; the original comes back with Put back.
            var servers = DnsBenchmark.Candidates(NetServices.Config, adapter.DnsV4, S.DnsCustom);
            var domains = NetServices.Config.DnsTestDomains;
            bool v6 = adapter.HasIPv6 && adapter.GatewayV6 != null;
            var progress = new Progress<(int Done, string Name)>(p => _status.Text = p.Done < servers.Count ? $"Testing {p.Name} ({p.Done + 1} of {servers.Count})…" : "Ranking…");
            _lastAt = DateTime.Now;
            _last = await Task.Run(() => NetServices.DnsBenchmark().RunAsync(servers, domains, v6, progress, _run.Token));
            var best = _last.FirstOrDefault(r => r.Answered);
            Log.Write("DNS benchmark: best " + (best == null ? "none answered" : $"{best.Server.Name} {best.Cached.Median:0.0} ms cached"));
            _deadLocal = await Task.Run(() => DeadLocalDnsAsync(adapter.LocalDns.Where(l => !adapter.DnsV4.Contains(l)), domains[0], _run.Token));
            _status.Text = $"Done at {_lastAt:HH:mm}. {servers.Count} servers, {domains.Count} names each.";
            ShowResults();
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Test cancelled.";
        }
        catch (Exception ex)
        {
            Log.Write("DNS benchmark failed: " + ex);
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

    private void ShowResults()
    {
        _results.Children.Clear();
        if (_last == null)
        {
            _results.Children.Add(Ui.Group(Ui.Row("Not tested yet", "Press Test DNS servers above.", null, NetUi.GlyphInfo)));
            return;
        }
        var answered = _last.Where(r => r.Answered).ToList();
        if (answered.Count == 0)
        {
            _results.Children.Add(Ui.Group(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "No DNS server answered",
                "Your network may block DNS to outside servers (some ISPs and workplaces do). Your current DNS keeps working.")));
            return;
        }
        var top = new List<UIElement> { Verdict(answered) };
        if (_deadLocal.Count > 0)
            top.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"{string.Join(", ", _deadLocal)} doesn't answer",
                "Your adapter's IPv6 DNS list points at this PC, but nothing answers there (often left behind by a VPN such as Cloudflare WARP). Windows may wait for it before using your other DNS. To remove it: Settings > Network & internet > your adapter > DNS server assignment > Edit, and clear the IPv6 DNS boxes."));
        _results.Children.Add(Ui.Group(top));

        var rows = new List<UIElement>
        {
            NetUi.TableRow([NetUi.Head("#", false), NetUi.Head("Server", false), NetUi.Head("Cached"), NetUi.Head("Uncached"), NetUi.Head("Failed"), NetUi.Head("Score"), NetUi.Head("")], Cols, true),
        };
        int rank = 0;
        foreach (var r in _last)
        {
            if (r.Answered) rank++;
            var detail = r.Address + (r.Server.Note != null ? ". " + r.Server.Note : "") + (r.Server.Verified ? "" : " (unverified)");
            var rankText = NetUi.Num(r.Answered ? rank.ToString() : "–", Theme.Dim);
            rankText.TextAlignment = TextAlignment.Left;
            rows.Add(NetUi.TableRow([
                rankText,
                NetUi.Name(r.Server.Name, detail),
                NetUi.Num(NetUi.Ms(r.Cached.Median)),
                NetUi.Num(NetUi.Ms(r.Uncached.Median)),
                NetUi.Num(NetUi.Pct(r.FailPercent), NetUi.LossBrush(r.FailPercent)),
                NetUi.Num(r.Answered ? $"{r.Score:0}" : "–", r == answered[0] ? Theme.Good : Theme.Fg),
                UseCell(r),
            ], Cols));
        }
        _results.Children.Add(Ui.Group(rows));
        _results.Children.Add(Ui.Note("Cached: the median of repeated lookups of game and launcher names (what you get most of the time). Uncached: a new made-up name under each domain, so the server has to ask that domain's own servers. Score = cached + half of uncached + 10 per 1% failed (Windows waits about a second after a failed lookup); lower is better."));
    }

    /// <summary>DNS entries on this PC that give no answer to a plain lookup.</summary>
    private static async Task<List<string>> DeadLocalDnsAsync(IEnumerable<string> local, string domain, CancellationToken ct)
    {
        var dead = new List<string>();
        var q = new DnsClientQuery();
        foreach (var l in local)
            if (IPAddress.TryParse(l, out var ip) && await q.TimeAsync(ip, domain, ct) == null) dead.Add(l);
        return dead;
    }

    private UIElement Verdict(List<DnsResult> answered)
    {
        var best = answered[0];
        var current = answered.FirstOrDefault(r => r.Server.IsCurrent);
        if (best.Server.IsCurrent)
            return NetUi.Status(NetUi.GlyphOk, Theme.Good, "Your current DNS is the fastest", "Nothing to change.");
        if (current != null && best.Server.V4.Contains(current.Address))
            return NetUi.Status(NetUi.GlyphOk, Theme.Good, $"You already use {best.Server.Name}, the fastest here",
                $"Your current DNS ({current.Address}) is {best.Server.Name}. Nothing to change.");
        if (current != null && current.Score - best.Score <= 5)
            return NetUi.Status(NetUi.GlyphOk, Theme.Good, "Your current DNS is about as fast as the best",
                $"{best.Server.Name} is only {current.Score - best.Score:0} points better. Changing DNS won't make a difference you can feel.");
        if (current == null)
            return NetUi.Status(NetUi.GlyphInfo, Theme.Accent, $"{best.Server.Name} scores best",
                $"{NetUi.Ms(best.Cached.Median)} cached, {NetUi.Ms(best.Uncached.Median)} uncached. Your current DNS didn't answer the test.");
        // Only call it "fastest" when it is; a better score can also come from fewer failed lookups.
        if (best.Cached.Median <= current.Cached.Median)
            return NetUi.Status(NetUi.GlyphInfo, Theme.Accent, $"{best.Server.Name} answers fastest",
                $"{NetUi.Ms(best.Cached.Median)} cached against {NetUi.Ms(current.Cached.Median)} for your current DNS. Lookups start sooner; your ping in matches stays the same.");
        return NetUi.Status(NetUi.GlyphInfo, Theme.Accent, $"{best.Server.Name} is more reliable, not faster",
            $"{NetUi.Pct(best.FailPercent)} of its lookups failed against {NetUi.Pct(current.FailPercent)} for your current DNS, but it's slower: {NetUi.Ms(best.Cached.Median)} cached against {NetUi.Ms(current.Cached.Median)}. Change only if lookups often fail for you.");
    }

    private UIElement UseCell(DnsResult r)
    {
        if (r.Server.IsCurrent || !r.Answered) return new TextBlock();
        var currentAddress = _last?.FirstOrDefault(x => x.Server.IsCurrent)?.Address;
        bool laggySet = DnsTweak is { IsOn: true } && S.DnsChoice?.Id == r.Server.Id;
        if (!laggySet && currentAddress != null && r.Server.V4.Contains(currentAddress)) return RightTag("Current", Theme.Sub, Theme.Control);
        if (laggySet) return RightTag("In use", Theme.Good, Theme.GoodSoft);
        var b = Ui.Btn("Use", () => _ = UseAsync(r));
        b.IsEnabled = !TweakEngine.ReadOnly && DnsTweak is { Busy: false };
        if (TweakEngine.ReadOnly) b.ToolTip = "Changing DNS needs Laggy running as administrator.";
        return b;
    }

    private static Border RightTag(string text, System.Windows.Media.Brush fg, System.Windows.Media.Brush bg)
    {
        var t = Ui.Tag(text, fg, bg);
        t.HorizontalAlignment = HorizontalAlignment.Right;
        t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    private async Task UseAsync(DnsResult r)
    {
        var choice = new DnsChoice
        {
            Id = r.Server.Id,
            Name = r.Server.Name,
            V4 = r.Server.V4.ToList(),
            V6 = r.V6Works ? r.Server.V6.ToList() : [],
        };
        if (!Dialog.Ask($"Use {r.Server.Name} for DNS?",
                $"Laggy sets {string.Join(", ", choice.V4)}{(choice.V6.Count > 0 ? " and " + string.Join(", ", choice.V6) : "")} on your connected adapters and flushes the DNS cache. Your current settings are saved first; Put back the original (or Undo everything) restores them exactly.\n\nAdministrator rights are needed because DNS is a system-wide network setting.",
                "Use " + r.Server.Name))
            return;
        var previous = S.DnsChoice;
        S.DnsChoice = choice;
        S.Save();
        if (!await SetAsync(true))
        {
            S.DnsChoice = previous;
            S.Save();
        }
    }

    /// <summary>Applies or undoes net.dns through the normal tweak flow (restore point, backup.json, refresh).</summary>
    private async Task<bool> SetAsync(bool on)
    {
        if (DnsTweak is not { } vm) return false;
        await Hub.Toggle(vm, on);
        bool ok = vm.IsOn == on;
        Log.Write(on ? $"DNS set to {S.DnsChoice?.Name}: {(ok ? "done" : "failed")}" : $"DNS put back: {(ok ? "done" : "failed")}");
        if (!ok) Dialog.Info("DNS not changed", "Windows didn't accept the change. Your previous DNS settings are still in place.");
        BuildCurrent();
        ShowResults();
        return ok;
    }

    private void BuildCustom()
    {
        var box = new TextBox { Style = Ui.S("Search"), Tag = "IPv4 address, e.g. 1.1.1.2", Width = 260 };
        var add = Ui.Btn("Add", () =>
        {
            var text = box.Text.Trim();
            if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                Dialog.Info("Not an IPv4 address", "Type an address like 1.1.1.2.");
                return;
            }
            if (!S.DnsCustom.Contains(ip.ToString())) S.DnsCustom.Add(ip.ToString());
            S.Save();
            BuildCustom();
        });
        var rows = new List<UIElement> { Ui.Row("Add a DNS server", "It's tested with the others next time.", Ui.Line(box, add), "") };
        foreach (var c in S.DnsCustom)
            rows.Add(Ui.Row(c, "Added by you", Ui.Btn("Remove", () =>
            {
                S.DnsCustom.Remove(c);
                S.Save();
                BuildCustom();
            }), ""));
        _custom.Children.Clear();
        _custom.Children.Add(Ui.Group(rows));
    }
}
