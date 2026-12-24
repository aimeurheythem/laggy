using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>The servers the user blocked for one game on the Servers tab, and the one server they want only (or null).</summary>
public sealed class ServerPicks
{
    public List<string> Blocked { get; set; } = [];
    /// <summary>"Only this server": every other server Laggy sees for the game gets blocked, now and after each match.</summary>
    public string? Only { get; set; }
}

/// <summary>
/// Server lock: Windows Firewall rules (Laggy_ServerLock, UDP, in and out, scoped to the game's exe) that block the game
/// servers the user picked, so matchmaking has to use the others. Only servers Laggy saw in the user's own matches can be picked. Nothing in the
/// game is touched: a firewall rule is a Windows setting, and turning the tweak off deletes the rules.
/// </summary>
public static class ServerLock
{
    public const string TweakId = "net.serverlock";
    public const string RuleName = Edition.Prefix + "ServerLock";

    private static NetSettings S => NetSettings.Current;

    /// <summary>True when the game has picks that go into the firewall (it isn't marked <c>serverLock: false</c>, like CS2).</summary>
    public static bool Locks(string gameId) => S.ServerLock.ContainsKey(gameId) && NetServices.Config.Game(gameId)?.ServerLock != false;

    public static ServerPicks For(string gameId)
    {
        if (!S.ServerLock.TryGetValue(gameId, out var p)) S.ServerLock[gameId] = p = new();
        return p;
    }

    /// <summary>The servers to show for a game: those Laggy saw in matches, plus blocked ones that fell off that list.</summary>
    public static List<LearnedServer> Servers(string gameId)
    {
        var seen = LearnedServers.All().GetValueOrDefault(gameId) ?? [];
        var picks = S.ServerLock.GetValueOrDefault(gameId);
        var extra = (picks?.Blocked ?? []).Where(a => seen.All(s => s.Address != a)).Select(a => new LearnedServer { Address = a });
        return [.. seen.Where(s => IsV4(s.Address)), .. extra];
    }

    public static void SetBlocked(string gameId, string address, bool block)
    {
        var p = For(gameId);
        p.Blocked.Remove(address);
        if (block) p.Blocked.Add(address);
        // Keeping another server ends "only this server"; the blocks stay as they are.
        else if (p.Only != null && p.Only != address) p.Only = null;
        if (block && p.Only == address) p.Only = null;
        S.Save();
    }

    /// <summary>Only this server: blocks every other server seen for the game, and new ones after each match.</summary>
    public static void SetOnly(string gameId, string address)
    {
        var p = For(gameId);
        p.Only = address;
        p.Blocked = [.. p.Blocked.Union(Servers(gameId).Select(s => s.Address)).Where(a => a != address).Distinct()];
        S.Save();
    }

    /// <summary>Unblocks everything for the game.</summary>
    public static void Clear(string gameId)
    {
        S.ServerLock.Remove(gameId);
        S.Save();
    }

    /// <summary>Blocks every measured server slower than <paramref name="limitMs"/>; servers that didn't answer are left alone.</summary>
    public static int BlockSlowerThan(string gameId, IReadOnlyDictionary<string, double> pings, double limitMs)
    {
        var p = For(gameId);
        var slow = pings.Where(x => x.Value > limitMs && x.Key != p.Only && !p.Blocked.Contains(x.Key)).Select(x => x.Key).ToList();
        p.Blocked.AddRange(slow);
        S.Save();
        return slow.Count;
    }

    /// <summary>After a match in "only this server" mode: servers seen since get blocked too. True when something was added.</summary>
    public static bool AbsorbNew(string gameId)
    {
        if (S.ServerLock.GetValueOrDefault(gameId) is not { Only: { } only } p) return false;
        var fresh = Servers(gameId).Where(s => Peers.Of(s.Address, s.Place) == PeerKind.Server)
            .Select(s => s.Address).Where(a => a != only && !p.Blocked.Contains(a)).ToList();
        if (fresh.Count == 0) return false;
        p.Blocked.AddRange(fresh);
        S.Save();
        return true;
    }

    /// <summary>What the firewall rules block now: each game's own picks, for that game's exe from My Games only.</summary>
    public static List<(string Program, List<string> Ranges)> Targets() =>
        Targets(S.ServerLock, LearnedServers.All(), NetServices.Config.Games, AppSettings.Current.Games);

    /// <summary>
    /// One target per game exe in My Games, carrying only that game's ranges, so one game's picks never block another
    /// program. Games the config marks <c>serverLock: false</c> (CS2) are skipped, and so is a game not in My Games.
    /// </summary>
    internal static List<(string Program, List<string> Ranges)> Targets(IReadOnlyDictionary<string, ServerPicks> picks,
        IReadOnlyDictionary<string, List<LearnedServer>> learned, IEnumerable<GameDef> games, IEnumerable<string> paths,
        Func<string, string?, PeerKind>? kind = null) =>
        [.. from g in games
            where g.ServerLock && picks.ContainsKey(g.Id)
            let ranges = Ranges(new Dictionary<string, ServerPicks> { [g.Id] = picks[g.Id] }, learned, kind)
            where ranges.Count > 0
            from p in g.PathsIn(paths)
            select (p, ranges)];

    /// <summary>
    /// A blocked server's whole /24 is blocked, so the servers next to it go too, unless a server the user keeps is in
    /// the same /24: then only that address. Sorted, so the same picks always give the same rule.
    /// </summary>
    /// <remarks>
    /// Opponents (peer-to-peer matches run on their home line) and relays (Amazon Global Accelerator, where the game goes
    /// when a direct connection fails) are never blocked, even when picked or added by "only this server": blocking them
    /// cuts the match, and blocking a player's /24 blocks everyone on that ISP.
    /// </remarks>
    internal static List<string> Ranges(IReadOnlyDictionary<string, ServerPicks> picks, IReadOnlyDictionary<string, List<LearnedServer>> learned,
        Func<string, string?, PeerKind>? kind = null)
    {
        kind ??= (a, place) => Peers.Of(a, place);
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (game, p) in picks)
        {
            var places = (learned.GetValueOrDefault(game) ?? []).GroupBy(s => s.Address).ToDictionary(g => g.Key, g => g.First().Place);
            var blocked = p.Blocked.Where(a => a != p.Only && IsV4(a) && kind(a, places.GetValueOrDefault(a)) == PeerKind.Server).ToHashSet();
            var kept = (learned.GetValueOrDefault(game) ?? []).Select(s => s.Address).Where(a => !blocked.Contains(a))
                .Append(p.Only).OfType<string>().Where(IsV4).Select(Prefix).ToHashSet();
            foreach (var a in blocked) result.Add(kept.Contains(Prefix(a)) ? a : Prefix(a) + ".0/24");
        }
        return [.. result];
    }

    internal static bool IsV4(string address) => IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;

    private static string Prefix(string v4) => v4[..v4.LastIndexOf('.')];

    internal static string Describe(IReadOnlyList<string> ranges, string program) => "Laggy server lock: " + string.Join(",", ranges) + ", " + program;
}

/// <summary>Laggy's own firewall rules through netsh: replace a named rule set, delete it, check it by its description.</summary>
internal static class FirewallRule
{
    private static string Netsh => Shell.Sys("netsh.exe");

    /// <summary>
    /// True when a rule with this name exists and carries exactly this description. Matched as the end of an output line,
    /// so it works whatever language Windows prints the "Description" label in.
    /// </summary>
    public static bool Has(string name, string description) => HasAll(name, [description]);

    /// <summary>True when rules with this name carry every one of these descriptions (one netsh run for all of them).</summary>
    public static bool HasAll(string name, IReadOnlyCollection<string> descriptions)
    {
        var (code, output) = Shell.Run(Netsh, $"advfirewall firewall show rule name=\"{name}\" verbose", 15_000);
        if (code != 0) return false;
        var lines = output.Split('\n').Select(l => l.TrimEnd()).ToList();
        return descriptions.All(d => lines.Any(l => l.EndsWith(d, StringComparison.Ordinal)));
    }

    /// <summary>
    /// The checks before a per-exe rule goes in: the game is in My Games (the rule needs its exe path), and a game that
    /// uses the rule isn't running (changing it mid-match could drop the match).
    /// </summary>
    public static void RequireReady(int targets, Func<GameDef, bool> uses)
    {
        if (targets == 0) throw new InvalidOperationException("Add the game in My Games first, so Laggy knows where its exe is.");
        if (NetServices.Games.Find() is { } game && NetServices.Config.Game(game.Id) is { } def && uses(def))
            throw new InvalidOperationException($"Close {game.Name} first: changing this during a match could drop it.");
    }

    /// <summary>True when at least one rule with this name exists.</summary>
    public static bool Exists(string name) => Shell.Run(Netsh, $"advfirewall firewall show rule name=\"{name}\"", 15_000).Item1 == 0;

    /// <summary>Deletes every rule with this name; "no rules match" when there are none is fine.</summary>
    public static void Delete(string name) => Shell.Run(Netsh, $"advfirewall firewall delete rule name=\"{name}\"", 15_000);

    /// <summary>Deletes the old rules and adds the new ones. If one add fails, none stay, so a failed tweak blocks nothing.</summary>
    public static void Replace(string name, IEnumerable<string> addCommands)
    {
        Delete(name);
        try
        {
            foreach (var args in addCommands) Shell.Check(Shell.Run(Netsh, args, 15_000));
        }
        catch
        {
            Delete(name);
            throw;
        }
    }
}

/// <summary>Creates or deletes the Laggy_ServerLock firewall rules. Nothing existed before, so the backup is empty and undo deletes them.</summary>
public sealed class ServerLockChange(Func<IReadOnlyList<(string Program, List<string> Ranges)>> targets) : IChange
{
    /// <summary>On when every game exe has its rules for exactly the current picks (picks and exe are written into the description).</summary>
    public bool IsApplied()
    {
        var want = targets();
        return want.Count > 0 && FirewallRule.HasAll(ServerLock.RuleName, [.. want.Select(t => ServerLock.Describe(t.Ranges, t.Program))]);
    }

    public JsonNode? Capture() => null;

    public void Apply()
    {
        var want = targets();
        if (want.Count == 0) throw new InvalidOperationException("Pick the servers to block on the Network Optimizer's Servers tab first, with the game in My Games.");
        if (NetServices.Games.Find() is { } game && ServerLock.Locks(game.Id))
            throw new InvalidOperationException($"Close {game.Name} first: blocking servers during a match could drop it.");
        FirewallRule.Replace(ServerLock.RuleName, want.SelectMany(t => new[] { Commands("out", t.Ranges, t.Program), Commands("in", t.Ranges, t.Program) }));
    }

    public void Restore(JsonNode? saved) => FirewallRule.Delete(ServerLock.RuleName);

    /// <summary>One UDP block rule for this game's exe only, so other programs (another game, a FACEIT client) are never blocked.</summary>
    internal static string Commands(string dir, IReadOnlyList<string> ranges, string program) =>
        $"advfirewall firewall add rule name=\"{ServerLock.RuleName}\" dir={dir} action=block protocol=UDP remoteip={string.Join(",", ranges)} program=\"{program}\" description=\"{ServerLock.Describe(ranges, program)}\"";
}
