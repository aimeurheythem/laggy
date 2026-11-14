using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Laggy.Net;

/// <summary>
/// Block TCP matches: a Windows Firewall rule (Laggy_NoTcpMatch) that blocks a game's outgoing TCP to the ports in its
/// config entry (eFootball: 30000-35000, Konami's TCP relay), so matches fall back to UDP. Scoped to the game's own exe
/// from My Games. Nothing in the game is touched, and turning the tweak off deletes the rule.
/// </summary>
public static class TcpMatchBlock
{
    public const string TweakId = "net.notcpmatch";
    public const string RuleName = "Laggy_NoTcpMatch";

    /// <summary>The exe paths from My Games for every game whose config entry has TCP ports to block.</summary>
    public static List<(string Program, string Ports)> Targets() =>
        Targets(NetServices.Config.Games, AppSettings.Current.Games);

    internal static List<(string Program, string Ports)> Targets(IEnumerable<GameDef> games, IEnumerable<string> paths) =>
        [.. from g in games
            where Supported(g)
            from p in paths
            where g.Exes.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            select (p, g.TcpBlock!.Ports)];

    /// <summary>The config is user-editable, so only plain port lists ("30000-35000", "80,443") reach netsh.</summary>
    public static bool Supported(GameDef game) => game.TcpBlock?.Ports is { } p && Regex.IsMatch(p, @"^\d{1,5}(-\d{1,5})?(,\d{1,5}(-\d{1,5})?)*$");
}

/// <summary>Creates or deletes the Laggy_NoTcpMatch rules. Nothing existed before, so the backup is empty and undo deletes them.</summary>
public sealed class TcpMatchBlockChange(Func<IReadOnlyList<(string Program, string Ports)>> targets) : IChange
{
    /// <summary>On when the rule exists for exactly the current exe paths and ports (they are written into its description).</summary>
    public bool IsApplied()
    {
        var want = targets();
        return want.Count > 0 && FirewallRule.Has(TcpMatchBlock.RuleName, Describe(want));
    }

    internal static string Describe(IReadOnlyList<(string Program, string Ports)> targets) =>
        "Laggy no TCP matches: " + string.Join("; ", targets.Select(t => t.Ports + " " + t.Program));

    public JsonNode? Capture() => null;

    public void Apply()
    {
        var want = targets();
        if (want.Count == 0) throw new InvalidOperationException("Add the game in My Games first, so Laggy knows where its exe is.");
        if (NetServices.Games.Find() is { } game && NetServices.Config.Game(game.Id) is { } def && TcpMatchBlock.Supported(def))
            throw new InvalidOperationException($"Close {game.Name} first: changing this during a match could drop it.");
        string description = Describe(want);
        FirewallRule.Replace(TcpMatchBlock.RuleName, want.Select(t => Command(t.Program, t.Ports, description)));
    }

    public void Restore(JsonNode? saved) => FirewallRule.Delete(TcpMatchBlock.RuleName);

    internal static string Command(string program, string ports, string description) =>
        $"advfirewall firewall add rule name=\"{TcpMatchBlock.RuleName}\" dir=out action=block protocol=TCP remoteport={ports} program=\"{program}\" description=\"{description}\"";
}
