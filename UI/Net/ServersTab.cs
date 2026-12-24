using System.Net;
using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// Servers: the game servers Laggy saw in your matches, with your ping to each, and a Keep/Block choice per server or
/// "Only this" for one. Blocking goes through the net.serverlock tweak (Windows Firewall rules), never while the game runs.
/// </summary>
internal sealed class ServersTab : NetTab
{
    private static readonly double[] Cols = [0, 84, 70, 236];
    private static readonly (string, double)[] Limits = [("50 ms", 50), ("65 ms", 65), ("80 ms", 80)];

    private readonly StackPanel _game = new();
    private readonly StackPanel _state = new();
    private readonly StackPanel _list = new();
    /// <summary>Hidden until there is a game with servers to show under them.</summary>
    private readonly UIElement _lockHead = Ui.Heading("Lock"), _listHead = Ui.Heading("Servers you played on");
    private readonly Dictionary<string, double?> _pings = [];
    private CancellationTokenSource? _pinging;
    private DateTime? _pingedAt;
    private string? _gameId;
    private double _limit = 65;

    public override string Title => "Servers";
    private static NetConfig Config => NetServices.Config;

    protected override FrameworkElement Build()
    {
        ServerLockSync.Changed += () => _state.Dispatcher.InvokeAsync(() =>
        {
            Redraw();
        });
        return Ui.Stack(
            Ui.Heading("Game", true), _game,
            _lockHead, _state,
            _listHead, _list);
    }

    public override void Shown()
    {
        var games = Games();
        if (_gameId == null || games.All(g => g.Id != _gameId))
            _gameId = (NetServices.Games.Find() is { } running && games.Any(g => g.Id == running.Id) ? running.Id : null) ?? games.FirstOrDefault()?.Id;
        Refresh();
        if (_gameId != null) _ = PingAsync();
        if (ServerLockSync.Pending) _ = ServerLockSync.ApplyAsync(); // the game may have closed while Laggy wasn't watching
    }

    public override void Hidden() => _pinging?.Cancel();

    /// <summary>Games with at least one server seen (or blocked).</summary>
    private static List<GameDef> Games() => Config.Games.Where(g => ServerLock.Servers(g.Id).Count > 0).ToList();

    private GameDef? Game => _gameId == null ? null : Config.Game(_gameId);

    private void Refresh()
    {
        BuildGame();
        Redraw();
    }

    private void Redraw()
    {
        BuildState();
        BuildList();
    }

    private void BuildGame()
    {
        _game.Children.Clear();
        var rows = new List<UIElement>();
        var games = Games();
        if (games.Count == 0)
            rows.Add(Ui.Row("No servers seen yet",
                "Laggy learns which servers your games connect to while Watch matches runs. Play a match, then come back here to pick the servers you want.",
                null, NetUi.GlyphInfo));
        else
            rows.Add(Ui.Row("Which game", "Servers Laggy saw in your own matches.", Ui.Segmented(games.Select(g => (Short(g), g.Id)), _gameId!, id =>
            {
                _gameId = id;
                _pings.Clear();
                _pingedAt = null;
                Refresh();
                _ = PingAsync();
            }), "\uE7FC"));
        if (!NetSettings.Current.LiveEnabled)
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "Watch matches is off",
                "Without it Laggy can't see new servers, and \"Only this\" can't block the new ones after a match.",
                Ui.Btn("Turn on", () =>
                {
                    NetSettings.Current.LiveEnabled = true;
                    NetSettings.Current.Save();
                    NetServices.Live.Apply();
                    BuildGame();
                })));
        _game.Children.Add(Ui.Group(rows));
    }

    private static string Short(GameDef g) => g.Id switch
    {
        "cs2" => "CS2",
        "fc27" => "FC 27",
        _ => g.Name,
    };

    private void BuildState()
    {
        _state.Children.Clear();
        _lockHead.Visibility = _listHead.Visibility = Game == null ? Visibility.Collapsed : Visibility.Visible;
        if (Game is not { } game) return;
        var picks = NetSettings.Current.ServerLock.GetValueOrDefault(game.Id);
        var places = (LearnedServers.All().GetValueOrDefault(game.Id) ?? []).GroupBy(s => s.Address).ToDictionary(g => g.Key, g => g.First().Place);
        int blocked = picks?.Blocked.Count(a => a != picks.Only && Peers.Of(a, places.GetValueOrDefault(a)) == PeerKind.Server) ?? 0;
        bool on = Hub.Find(ServerLock.TweakId)?.IsOn == true;
        var allowAll = Ui.Btn("Allow all servers", () =>
        {
            ServerLock.Clear(game.Id);
            Changed();
        });

        var rows = new List<UIElement>();
        if (!game.ServerLock)
        {
            rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Sub, $"{game.Name} servers are never blocked",
                $"{game.Name} (and FACEIT) assign you one server; if Laggy blocked it, the match couldn't connect. " + (game.HowToPickRegion ?? "")));
            _state.Children.Add(Ui.Group(rows));
            return;
        }
        if (blocked > 0 && !game.PathsIn(AppSettings.Current.Games).Any())
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"Add {game.Name} in My Games",
                "The firewall rule only blocks the game's own exe, so Laggy needs its path. Until then nothing is blocked."));
        else if (ServerLockSync.Pending)
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"Waiting for {game.Name} to close",
                "Your choice is saved. It goes into the firewall when the game closes, so the match you're in isn't dropped."));
        else if (ServerLockSync.LastError is { } error)
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Critical, "The firewall rule wasn't set", error, Ui.Btn("Try again", () => _ = ServerLockSync.ApplyAsync())));
        else if (blocked > 0 && !on)
            rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Caution, "Lock is off",
                $"{NetUi.Plural(blocked, "server")} picked, but the rules aren't in place (turned off on the Network page or by Undo everything).",
                Ui.Btn("Turn on", () => _ = ServerLockSync.ApplyAsync(), "BtnPrimary")));
        else if (picks?.Only is { } only)
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"Only {PlaceOf(game.Id, only).Title}",
                $"{only}. The other {NetUi.Plural(blocked, "server")} Laggy saw are blocked, and new ones are blocked after each match.", allowAll));
        else if (blocked > 0)
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"Blocking {NetUi.Plural(blocked, "server")}",
                "Matchmaking has to use the servers you keep.", allowAll));
        else
            rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "Every server allowed",
                "Block the far ones below, or press Only this on the server you want."));

        var block = Ui.Btn("Block slower", () =>
        {
            var measured = _pings.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!.Value);
            if (ServerLock.BlockSlowerThan(game.Id, measured, _limit) > 0) Changed();
        });
        block.IsEnabled = _pinging == null && _pings.Values.Any(v => v != null);
        rows.Add(Ui.Row("Block slow servers", "Blocks every server slower than the limit, measured just now. Servers that don't answer ping are left alone.",
            Ui.Line(Ui.Segmented(Limits, _limit, v => _limit = v), Spaced(block)), "\uE733"));
        if (RegionLock.Supported(game)) rows.Add(RegionRow(game));
        if (RegionLock.Supported(game)) rows.Add(DetourRow(game));
        if (TcpMatchBlock.Supported(game)) rows.Add(TcpRow(game));
        _state.Children.Add(Ui.Group(rows));
    }

    /// <summary>Region lock (net.regionlock): every Google Cloud region but the allowed one is blocked for the game's exe.</summary>
    private static UIElement RegionRow(GameDef game)
    {
        var def = game.RegionLock!;
        return FirewallRow(game, RegionLock.TweakId, $"Only {def.Name} servers",
            $"Blocks {game.Name}'s UDP to every Google Cloud region except {def.Name}" + (def.BlockAws.Count > 0 ? $", and to {def.BlockAws.Count} Amazon (AWS) regions such as Milan" : "")
            + $", from the published lists of server ranges (downloaded when you turn it on). Matches can only run in {def.Name}, from the first one. Logins and menus keep working. If no opponent fits, finding a match takes longer.",
            "Turning this on during a match could drop it.");
    }

    /// <summary>No detours (net.nodetour): closes the relay and TCP paths a far match used to get around the region lock.</summary>
    private static UIElement DetourRow(GameDef game)
    {
        var def = game.RegionLock!;
        return FirewallRow(game, NoDetour.TweakId, "No detours to far servers",
            $"With the region lock on, far matches still came through: over TCP, then through Amazon relays (\"Seattle\", about 29 ms, but that ping stops at Amazon's nearest entry, not the far server). This blocks {game.Name}'s UDP to Amazon's relays and its TCP outside {def.Name}, except ports 80 and 443, so logins and menus keep working (Laggy_NoDetour). Use it with the region lock. Not tested with {game.Name} yet: a far match won't connect at all.",
            "Turning this on during a match could drop it.");
    }

    /// <summary>Block TCP matches (net.notcpmatch): only flipped with the game closed so a TCP match in progress isn't cut.</summary>
    private static UIElement TcpRow(GameDef game)
    {
        return FirewallRow(game, TcpMatchBlock.TweakId, "Block TCP matches",
            $"{game.Name} has a TCP relay mode that players call the laggiest. This blocks its TCP to server ports {game.TcpBlock!.Ports} with a firewall rule (Laggy_NoTcpMatch), so matches use UDP. Ports reported by players, not confirmed by Konami.",
            "Changing this during a match could drop it if the match runs over TCP.");
    }

    /// <summary>A per-exe firewall tweak's row. Its switch needs the game in My Games and refuses to change while the game runs.</summary>
    private static UIElement FirewallRow(GameDef game, string tweakId, string title, string body, string whyClose)
    {
        bool found = game.PathsIn(AppSettings.Current.Games).Any();
        var vm = Hub.Find(tweakId);
        System.Windows.Controls.Primitives.ToggleButton? sw = null;
        sw = Ui.Switch(vm?.IsOn == true, async on =>
        {
            if (vm == null) return;
            if (NetServices.Games.Find()?.Id == game.Id)
            {
                sw!.IsChecked = vm.IsOn;
                Dialog.Info($"Close {game.Name} first", whyClose);
                return;
            }
            sw!.IsEnabled = false;
            await Hub.Toggle(vm, on);
            sw.IsChecked = vm.IsOn;
            sw.IsEnabled = true;
        });
        sw.IsEnabled = vm != null && found && !TweakEngine.ReadOnly;
        return Ui.Row(title, found ? body : $"Add {game.Name} in My Games first: the firewall rule needs the path of its exe.", Ui.LabeledSwitch(sw), "\uE72E");
    }

    private void BuildList()
    {
        _list.Children.Clear();
        if (Game is not { } game) return;
        var picks = NetSettings.Current.ServerLock.GetValueOrDefault(game.Id);
        var servers = ServerLock.Servers(game.Id)
            .OrderBy(s => _pings.GetValueOrDefault(s.Address) ?? double.MaxValue)
            .ThenByDescending(s => s.Matches)
            .ToList();

        var test = Ui.Btn(_pinging != null ? "Testing…" : "Test ping", () => _ = PingAsync(), "BtnPrimary");
        test.IsEnabled = _pinging == null;
        int answered = servers.Count(s => _pings.GetValueOrDefault(s.Address) != null);
        string status = _pinging != null ? $"Pinging {NetUi.Plural(servers.Count, "server")}, 3 pings each. About 3 seconds."
            : _pingedAt is { } at ? $"Pinged {NetUi.Plural(servers.Count, "server")} at {at:HH:mm}: {answered} answered. Press Test ping for fresh numbers."
            : "Press Test ping to measure your ping to every server.";
        var rows = new List<UIElement>
        {
            Ui.Row(Ui.Sub(status, new Thickness(0)), test, "\uE9D2"),
            NetUi.TableRow([NetUi.Head("Server", false), NetUi.Head("Ping"), NetUi.Head("Matches"), NetUi.Head("")], Cols, true),
        };
        bool noDetour = RegionLock.Supported(game) && Hub.Find(NoDetour.TweakId)?.IsOn == true;
        foreach (var s in servers)
        {
            var kind = Peers.Of(s.Address, s.Place);
            bool isOnly = picks?.Only == s.Address;
            bool blocked = game.ServerLock && !isOnly && kind == PeerKind.Server && picks?.Blocked.Contains(s.Address) == true;
            var (title, org) = PlaceOf(game.Id, s.Address);
            var name = NetUi.Name(title, s.Address + (org != null ? "  ·  " + org : "") + (kind != PeerKind.Server ? "  ·  " + Peers.Label(kind) : s.Matches == 0 ? "  ·  blocked earlier" : ""));
            if (blocked) name.Opacity = 0.5;

            // The server lock never blocks opponents or relays: that would cut peer-to-peer matches (see ServerLock.Ranges).
            // Relays are blocked only by the "No detours" switch.
            FrameworkElement actions = game.ServerLock && (kind == PeerKind.Server || isOnly) ? Actions(game.Id, s.Address, isOnly, blocked)
                : Right(Ui.Tag(game.ServerLock && kind == PeerKind.Relay ? (noDetour ? "Blocked by No detours" : "Block with No detours") : "Never blocked", Theme.Sub, Theme.Control));
            rows.Add(NetUi.TableRow([name, PingCell(s.Address, blocked), NetUi.Num(s.Matches > 0 ? s.Matches.ToString() : "–", Theme.Dim), actions], Cols));
        }
        _list.Children.Add(Ui.Group(rows));
        _list.Children.Add(Ui.Note(
            "Only servers from your own matches are listed: a server you never played on shows up after you do. Blocking a server also blocks its neighbours " +
            "(the same /24 range) unless you keep one of them. The rules are Windows Firewall rules named Laggy_ServerLock, UDP only and for this game's exe only, so logins, menus and other games keep working; " +
            "nothing in the game is touched, and Undo everything removes them. The game still decides where you play: with fewer servers allowed, finding a match can take longer or fail. " +
            "Opponents (peer-to-peer matches, on their home line) and relays are never blocked: blocking them cuts the match. If a server the game picks is blocked, the match " +
            "falls back to a slower path, so block as few servers as you can."));
    }

    private TextBlock PingCell(string address, bool blocked)
    {
        if (!_pings.TryGetValue(address, out var ms))
            return NetUi.Num(_pinging != null ? "…" : "–", Theme.Dim);
        if (ms is not { } v) return NetUi.Num("no reply", Theme.Dim, 12);
        return NetUi.Num(NetUi.Ms(v), blocked ? Theme.Dim : v > _limit ? Theme.Caution : Theme.Fg);
    }

    private FrameworkElement Actions(string gameId, string address, bool isOnly, bool blocked)
    {
        FrameworkElement content;
        if (isOnly)
            content = Ui.Tag("Only this server", Theme.Good, Theme.GoodSoft);
        else
        {
            var keepBlock = Ui.Segmented([("Keep", false), ("Block", true)], blocked, b =>
            {
                ServerLock.SetBlocked(gameId, address, b);
                Changed();
            });
            content = Ui.Line(keepBlock, Spaced(Ui.Btn("Only this", () =>
            {
                ServerLock.SetOnly(gameId, address);
                Changed();
            })));
        }
        content.HorizontalAlignment = HorizontalAlignment.Right;
        return content;
    }

    private static T Right<T>(T e) where T : FrameworkElement
    {
        e.HorizontalAlignment = HorizontalAlignment.Right;
        return e;
    }

    private static T Spaced<T>(T e) where T : FrameworkElement
    {
        e.Margin = new Thickness(8, 0, 0, 0);
        return e;
    }

    /// <summary>"Madrid, ES (Google LLC)" as ("Madrid, ES", "Google LLC"); the address when the place is unknown.</summary>
    private static (string Title, string? Org) PlaceOf(string gameId, string address)
    {
        var place = LearnedServers.All().GetValueOrDefault(gameId)?.FirstOrDefault(s => s.Address == address)?.Place;
        if (string.IsNullOrEmpty(place)) return (address, null);
        int i = place.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? (place[..i], place[(i + 2)..].TrimEnd(')')) : (place, null);
    }

    /// <summary>A pick changed: redraw now (the radio button's own click finishes first), then update the firewall.</summary>
    private void Changed() => _list.Dispatcher.InvokeAsync(() =>
    {
        Redraw();
        _ = ServerLockSync.ApplyAsync();
    });

    /// <summary>Three pings to each server, one a second, all servers at once (about 3 seconds).</summary>
    private async Task PingAsync()
    {
        if (Game is not { } game) return;
        _pinging?.Cancel();
        var cts = _pinging = new CancellationTokenSource();
        Redraw();
        try
        {
            var servers = ServerLock.Servers(game.Id);
            var results = await Task.WhenAll(servers.Select(async s =>
                (s.Address, Stats: await NetServices.Pinger.SeriesAsync(IPAddress.Parse(s.Address), 3, 1000, 443, cts.Token))));
            if (cts.IsCancellationRequested) return;
            foreach (var (address, stats) in results) _pings[address] = stats.Answered ? stats.Median : null;
            _pingedAt = DateTime.Now;
        }
        catch (Exception ex) { Log.Write("Servers ping: " + ex.Message); }
        finally
        {
            if (_pinging == cts) _pinging = null;
            cts.Dispose();
        }
        if (_gameId == game.Id)
        {
            Redraw();
        }
    }
}

/// <summary>
/// Puts the Servers tab's picks into the firewall through the normal tweak flow (restore point, backup, Undo everything).
/// Never while a game with picks is running: blocking the server of the match you're in would drop it, so the change
/// waits until the game closes.
/// </summary>
internal static class ServerLockSync
{
    public static event Action? Changed;
    public static bool Pending { get; private set; }
    public static string? LastError { get; private set; }

    public static async Task ApplyAsync()
    {
        if (NetServices.Games.Find() is { } running && ServerLock.Locks(running.Id))
        {
            Pending = true;
            Changed?.Invoke();
            return;
        }
        Pending = false;
        if (Hub.Find(ServerLock.TweakId) is not { } vm) return;
        while (vm.Busy) await Task.Delay(200); // a quick second click waits for the first, then applies the latest picks
        var targets = ServerLock.Targets();
        bool want = targets.Count > 0;
        if (want || vm.IsOn)
        {
            await Hub.Toggle(vm, want);
            LastError = want && !vm.IsOn ? (TweakEngine.ReadOnly ? "Laggy is not running as administrator." : "Windows didn't accept the firewall rule. See log.txt.") : null;
            Log.Write(want ? $"Server lock: {(vm.IsOn ? "blocking " + string.Join("; ", targets.Select(t => Path.GetFileName(t.Program) + ": " + string.Join(", ", t.Ranges))) : "failed")}" : "Server lock: off, every server allowed");
        }
        else LastError = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// At launch: server lock rules that no longer match the picks (built by an older Laggy that still blocked peer-to-peer
    /// opponents and relays) are rebuilt, so the first match after an update isn't cut by them.
    /// </summary>
    public static void RefreshStale(System.Windows.Threading.Dispatcher ui)
    {
        if (TweakEngine.ReadOnly) return;
        Task.Run(() =>
        {
            try
            {
                if (!FirewallRule.Exists(ServerLock.RuleName)) return;
                if (ServerLock.Targets().Count == 0)
                {
                    // Nothing is left to block (everything the old rules blocked is now an opponent, a relay, or a game
                    // that is never server-locked, like CS2). The Undo path can't see these rules (the tweak reads as
                    // off with no targets), so remove them here.
                    if (NetServices.Games.Find() is { } game && ServerLock.Locks(game.Id)) return;
                    FirewallRule.Delete(ServerLock.RuleName);
                    Log.Write("Server lock: old rules blocked only opponents or relays, removed them");
                    ui.InvokeAsync(() => Changed?.Invoke());
                    return;
                }
                if (new ServerLockChange(ServerLock.Targets).IsApplied()) return;
                Log.Write("Server lock: rules are out of date, rebuilding them");
                ui.InvokeAsync(() => _ = ApplyAsync());
            }
            catch (Exception ex) { Log.Write("Server lock check: " + ex.Message); }
        });
    }

    /// <summary>A watched game closed: apply what waited, and in "only this server" mode block the servers seen in that match.</summary>
    public static void AfterMatch(string gameId)
    {
        if (ServerLock.AbsorbNew(gameId) || Pending) _ = ApplyAsync();
    }
}
