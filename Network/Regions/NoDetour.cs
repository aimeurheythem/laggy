using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>
/// No detours: Windows Firewall rules (Laggy_NoDetour) that close the two ways a far match still reached the player with
/// the region lock on. The log showed eFootball, once Milan or Finland was blocked over UDP, connecting to that server
/// over TCP and then playing through an Amazon Global Accelerator relay, whose ping (about 29 ms) is only to Amazon's
/// nearest entry point, not to the far server behind it. So this blocks the game exe's outgoing UDP to Amazon's Global
/// Accelerator ranges, and its outgoing TCP to the same regions the region lock blocks, except ports 80 and 443 (logins,
/// menus, store). Same lists as the region lock; turning the tweak off deletes the rules.
/// </summary>
public static class NoDetour
{
    public const string TweakId = "net.nodetour";
    public const string RuleName = Edition.Prefix + "NoDetour";
    /// <summary>Every TCP port but HTTP and HTTPS, which logins, menus and the store use.</summary>
    internal const string TcpPorts = "1-79,81-442,444-65535";

    /// <summary>The same games and exe paths as the region lock: the detours only matter where the far regions are blocked.</summary>
    public static List<(string Program, RegionLockDef Lock)> Targets() => RegionLock.Targets();

    internal static string Describe(RegionLockDef def, string googleToken, string awsToken, string program) =>
        $"Laggy no detours: no Amazon relays, no TCP outside {def.Name}, Google list {googleToken}, Amazon list {awsToken}, {program}";
}

/// <summary>Creates or deletes the Laggy_NoDetour rules. Nothing existed before, so the backup is empty and undo deletes them.</summary>
public sealed class NoDetourChange(Func<IReadOnlyList<(string Program, RegionLockDef Lock)>> targets) : IChange
{
    /// <summary>On when every target exe has its rules for the saved copies of both lists (read from disk, no download).</summary>
    public bool IsApplied()
    {
        var want = targets();
        if (want.Count == 0 || RegionLock.Google.CachedToken() is not { } google || RegionLock.Aws.CachedToken() is not { } aws) return false;
        return FirewallRule.HasAll(NoDetour.RuleName, [.. want.Select(t => NoDetour.Describe(t.Lock, google, aws, t.Program))]);
    }

    public JsonNode? Capture() => null;

    public void Apply()
    {
        var want = targets();
        FirewallRule.RequireReady(want.Count, RegionLock.Supported);
        var (google, googlePrefixes) = RegionLock.Google.Download();
        var (aws, awsPrefixes) = RegionLock.Aws.Download();
        var relays = RegionLock.Relays(awsPrefixes);
        if (relays.Count == 0) throw new InvalidOperationException("Amazon's list has no Global Accelerator ranges, so there is nothing to block.");
        FirewallRule.Replace(NoDetour.RuleName, want.SelectMany(t =>
        {
            string description = NoDetour.Describe(t.Lock, google, aws, t.Program);
            List<string> far = [.. RegionLock.Blocked(googlePrefixes, t.Lock.Allow), .. RegionLock.BlockedAws(awsPrefixes, t.Lock.BlockAws)];
            return Commands(t.Program, "UDP", null, relays, description).Concat(Commands(t.Program, "TCP", NoDetour.TcpPorts, far, description));
        }));
    }

    public void Restore(JsonNode? saved) => FirewallRule.Delete(NoDetour.RuleName);

    /// <summary>One outgoing block rule per <see cref="RegionLock.PerRule"/> ranges, for this exe only.</summary>
    internal static IEnumerable<string> Commands(string program, string protocol, string? ports, IReadOnlyList<string> ranges, string description) =>
        ranges.Chunk(RegionLock.PerRule).Select(chunk =>
            $"advfirewall firewall add rule name=\"{NoDetour.RuleName}\" dir=out action=block protocol={protocol}"
            + (ports == null ? "" : $" remoteport={ports}")
            + $" remoteip={string.Join(",", chunk)} program=\"{program}\" description=\"{description}\"");
}
