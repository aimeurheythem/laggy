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
    Task<List<(string Name, string Store)>> ListAsync(string prefix = "Laggy_");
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
        return code == 0 ? null : "Windows refused the QoS policy: " + FirstLine(output);
    }

    public async Task<bool> RemoveAsync(IEnumerable<(string Name, string Store)> policies)
    {
        var list = policies.Where(p => p.Name.StartsWith("Laggy_", StringComparison.Ordinal)).ToList();
        if (list.Count == 0) return true;
        if (TweakEngine.ReadOnly) return false;
        var script = new StringBuilder();
        foreach (var (name, store) in list)
            script.Append($"Remove-NetQosPolicy -Name '{Safe(name)}' -PolicyStore {(store == Saved ? Saved : Temporary)} -Confirm:$false -ErrorAction SilentlyContinue\n");
        var (code, output) = await RunAsync(script.ToString());
        foreach (var (name, store) in list) Log.Write(code == 0 ? $"QoS policy removed: {name} ({store})" : $"QoS policy removal failed: {name} ({store}): {FirstLine(output)}");
        return code == 0;
    }

    public async Task<List<(string Name, string Store)>> ListAsync(string prefix = "Laggy_")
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

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no details";

    private static async Task<(int Code, string Output)> RunAsync(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                     Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (-1, "PowerShell didn't answer within 30 seconds.");
            }
            var err = await stderr;
            return (p.ExitCode, p.ExitCode == 0 ? await stdout : err + await stdout);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, ex.Message);
        }
    }
}
