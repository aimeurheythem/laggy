using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Laggy.Net;

/// <summary>
/// A Windows QoS policy. <see cref="App"/> null matches every app (TCP and UDP). The throttle limits the total upload
/// of everything the policy matches (0 = no throttle). <see cref="Dscp"/> marks outgoing packets with that DSCP value.
/// Windows only applies QoS to traffic leaving the PC.
/// </summary>
public sealed record QosPolicy(string Name, string? App, ulong ThrottleBps, string Store, int? Dscp = null);

/// <summary>Creates and removes QoS policies. Every name starts with "Laggy_" (hard rule 4).</summary>
public interface IQosStore
{
    /// <summary>Creates the policies in one go; returns an error message or null.</summary>
    Task<string?> CreateAsync(IReadOnlyList<QosPolicy> policies);
    /// <summary>Removes the policies; false when PowerShell failed (the policies may still exist).</summary>
    Task<bool> RemoveAsync(IEnumerable<(string Name, string Store)> policies);
    /// <summary>Laggy policies that exist now, in both the temporary (ActiveStore) and the saved (localhost) store.</summary>
    Task<List<(string Name, string Store)>> ListAsync(string prefix = Edition.Prefix);
}

/// <summary>QoS policies through the NetQos PowerShell module (New-NetQosPolicy). Needs administrator rights.</summary>
public sealed partial class PowerShellQosStore : IQosStore
{
    /// <summary>Lost when Windows restarts, so a crash can never leave a limit behind for long.</summary>
    public const string Temporary = "ActiveStore";
    /// <summary>Saved in the computer's local policy; used only if the Guard check shows the temporary store has no effect.</summary>
    public const string Saved = "localhost";
    /// <summary>A throttle so high it never limits anything: lets an app escape the catch-all limit without touching its packets.</summary>
    public const ulong Unlimited = 10_000_000_000;

    [GeneratedRegex("[^A-Za-z0-9_.-]")]
    private static partial Regex Unsafe();

    /// <summary>Policy names and app names may only hold letters, digits, dot, dash and underscore.</summary>
    public static string Safe(string s) => Unsafe().Replace(s, "_");

    public async Task<string?> CreateAsync(IReadOnlyList<QosPolicy> policies)
    {
        if (policies.Count == 0) return null;
        if (TweakEngine.ReadOnly) return "Creating QoS policies needs Laggy to run as administrator.";
        var script = new StringBuilder("$ErrorActionPreference = 'Stop'\n");
        foreach (var p in policies)
        {
            if (!p.Name.StartsWith("Laggy_", StringComparison.Ordinal)) throw new ArgumentException("QoS policy names must start with Laggy_");
            var store = p.Store == Saved ? Saved : Temporary;
            script.Append($"Remove-NetQosPolicy -Name '{Safe(p.Name)}' -PolicyStore {store} -Confirm:$false -ErrorAction SilentlyContinue\n");
            script.Append($"New-NetQosPolicy -Name '{Safe(p.Name)}' -PolicyStore {store} ");
            script.Append(p.App != null ? $"-AppPathNameMatchCondition '{Safe(p.App)}' " : "-IPProtocolMatchCondition Both ");
            if (p.ThrottleBps > 0) script.Append($"-ThrottleRateActionBitsPerSecond {p.ThrottleBps} ");
            if (p.Dscp is { } dscp) script.Append($"-DSCPAction {dscp} -NetworkProfile All ");
            script.Append("-Confirm:$false | Out-Null\n");
        }
        var (code, output) = await RunAsync(script.ToString());
        foreach (var p in policies)
            Log.Write($"QoS policy {(code == 0 ? "created" : "failed")}: {p.Name} ({p.App ?? "all apps"}, " +
                      (p.Dscp is { } d ? $"DSCP {d}" : p.ThrottleBps == 0 || p.ThrottleBps >= Unlimited ? "no limit" : $"{p.ThrottleBps / 1e6:0.#} Mbps") + $", {p.Store})");
        return code == 0 ? null : "Windows refused the QoS policy: " + Shell.FirstLine(output);
    }

    public async Task<bool> RemoveAsync(IEnumerable<(string Name, string Store)> policies)
    {
        var list = policies.Where(p => p.Name.StartsWith("Laggy_", StringComparison.Ordinal)).ToList();
        if (list.Count == 0) return true;
        if (TweakEngine.ReadOnly) return false;
        bool all = true;
        foreach (var script in RemovalScripts(list))
        {
            var (code, output) = await RunAsync(script);
            if (code == 0) continue;
            all = false;
            Log.Write("QoS policy removal failed: " + Shell.FirstLine(output));
        }
        if (all) Log.Write($"QoS policies removed: {string.Join(", ", list.Select(p => p.Name).Distinct().Take(8))}{(list.Count > 8 ? $" ({list.Count} in all)" : "")}");
        return all;
    }

    /// <summary>
    /// The commands that remove these policies, each policy once and in parts: Windows takes at most 32,767 characters
    /// for a program's command line, and one that is longer fails as a whole. A policy that is already gone (temporary
    /// ones go when Windows restarts) counts as removed; only one that is still there afterwards is a failure.
    /// </summary>
    internal static List<string> RemovalScripts(IEnumerable<(string Name, string Store)> policies) =>
        policies.Select(p => $"'{Safe(p.Name)}|{(p.Store == Saved ? Saved : Temporary)}'").Distinct().Chunk(100).Select(part => $$"""
            $left = @()
            foreach ($p in {{string.Join(',', part)}}) {
              $n, $s = $p.Split('|')
              Remove-NetQosPolicy -Name $n -PolicyStore $s -Confirm:$false -ErrorAction SilentlyContinue
              if (Get-NetQosPolicy -Name $n -PolicyStore $s -ErrorAction SilentlyContinue) { $left += $n }
            }
            if ($left) { 'Still there: ' + ($left -join ', '); exit 1 }
            exit 0
            """).ToList();

    public async Task<List<(string Name, string Store)>> ListAsync(string prefix = Edition.Prefix)
    {
        var result = new List<(string, string)>();
        if (TweakEngine.ReadOnly) return result;
        var p = Safe(prefix);
        var script =
            $"foreach ($s in '{Temporary}','{Saved}') {{ Get-NetQosPolicy -PolicyStore $s -ErrorAction SilentlyContinue | " +
            $"Where-Object {{ $_.Name -like '{p}*' }} | ForEach-Object {{ $s + '|' + $_.Name }} }}";
        var (code, output) = await RunAsync(script);
        if (code != 0) return result;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (line.Split('|', 2) is [var store, var name] && name.StartsWith(prefix, StringComparison.Ordinal))
                result.Add((name, store));
        return result;
    }

    /// <summary>Windows PowerShell from System32 (never a same-named exe on PATH), 30-second limit.</summary>
    private static Task<(int Code, string Output)> RunAsync(string script) => Task.Run(() => Shell.PowerShell(script, 30_000));
}
