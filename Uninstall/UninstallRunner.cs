using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Laggy;

public sealed record UninstallOutcome(bool Ran, bool StillInstalled, string? Error);

/// <summary>Runs an app's own uninstaller and waits for it, including the copies it starts of itself.</summary>
internal static class UninstallRunner
{
    public static async Task<UninstallOutcome> RunAsync(InstalledApp app, bool quiet, Func<bool> stopWaiting)
    {
        if (app.IsStore) return await Task.Run(() => RemoveStoreApp(app));

        var command = Command(app, quiet);
        if (command == null) return new(false, true, "This app has no uninstaller.");
        var (exe, args) = Split(command);
        var started = DateTime.Now;
        Process process;
        try
        {
            var dir = Path.GetDirectoryName(exe);
            process = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                WorkingDirectory = dir != null && Directory.Exists(dir) ? dir : Environment.SystemDirectory,
            })!;
        }
        catch (Exception ex)
        {
            Log.Write($"Uninstaller of {app.Name} failed to start: {ex.Message}");
            return new(false, true, "The uninstaller couldn't start: " + ex.Message);
        }
        Log.Write($"Uninstalling {app.Name}: {exe} {args}");
        await WaitForTree((uint)process.Id, started, stopWaiting);
        bool still = await Task.Run(() => InstalledApps.StillInstalled(app));
        Log.Write($"Uninstaller of {app.Name} finished" + (still ? " (the app is still registered)" : ""));
        return new(true, still, null);
    }

    private static string? Command(InstalledApp app, bool quiet)
    {
        if (quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString)) return app.QuietUninstallString;
        bool msi = app.MsiCode != null && (app.IsMsi || app.UninstallString?.Contains("msiexec", StringComparison.OrdinalIgnoreCase) == true);
        if (msi) return $"MsiExec.exe /X{app.MsiCode}" + (quiet ? " /qb /norestart" : "");
        var s = app.UninstallString;
        if (string.IsNullOrWhiteSpace(s)) return null;
        // Some MSI entries say /I (repair) where /X (remove) is meant.
        return Regex.Replace(s, @"(?i)(msiexec(\.exe)?\s+)/I\s*\{", "$1/X{");
    }

    public static (string Exe, string Args) Split(string command)
    {
        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int space = cmd.IndexOf(' ');
        return space > 0 ? (cmd[..space], cmd[(space + 1)..].Trim()) : (cmd, "");
    }

    /// <summary>
    /// Waits until the uninstaller and every process it started have exited. Many uninstallers copy
    /// themselves to a temporary folder, start the copy and exit at once, so waiting for the first
    /// process alone isn't enough.
    /// </summary>
    private static async Task WaitForTree(uint root, DateTime started, Func<bool> stopWaiting)
    {
        var tracked = new Dictionary<uint, DateTime> { [root] = StartTime(root) ?? started };
        int quietRounds = 0;
        while (!stopWaiting())
        {
            var snapshot = await Task.Run(NativeFiles.Processes);
            var alive = new HashSet<uint>();
            foreach (var (pid, parent, _) in snapshot)
            {
                if (tracked.ContainsKey(pid)) alive.Add(pid);
                else if (tracked.ContainsKey(parent) && StartTime(pid) is { } t && t >= started.AddSeconds(-2))
                {
                    tracked[pid] = t;
                    alive.Add(pid);
                }
            }
            // A finished process's number can be reused; only count it while its start time still matches.
            bool running = alive.Any(pid => StartTime(pid) is { } t && Math.Abs((t - tracked[pid]).TotalSeconds) < 1);
            quietRounds = running ? 0 : quietRounds + 1;
            if (quietRounds >= 3) return;
            await Task.Delay(500);
        }
    }

    private static DateTime? StartTime(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.StartTime;
        }
        catch { return null; }
    }

    private static UninstallOutcome RemoveStoreApp(InstalledApp app)
    {
        var full = Shell.Quote(app.PackageFullName ?? "");
        var name = Shell.Quote(app.PackageName ?? "");
        var (_, output) = Shell.PowerShell(
            $"try {{ Remove-AppxPackage -Package {full} -AllUsers -ErrorAction Stop }} catch {{ try {{ Remove-AppxPackage -Package {full} -ErrorAction Stop }} catch {{ 'ZL-ERR ' + $_.Exception.Message }} }};" +
            $"Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq {name} | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null");
        bool still = InstalledApps.StillInstalled(app);
        string? error = null;
        int i = output.IndexOf("ZL-ERR ", StringComparison.Ordinal);
        if (still && i >= 0) error = Shell.FirstLine(output[(i + 7)..]);
        Log.Write($"Removed Store app {app.PackageFullName}" + (still ? " (still installed: " + error + ")" : ""));
        return new(true, still, error);
    }
}
