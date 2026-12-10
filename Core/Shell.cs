using System.Diagnostics;
using System.Text;

namespace Laggy;

/// <summary>Where Laggy keeps its backup, settings and log (machine-wide, so every user's undo data survives).</summary>
internal static class AppPaths
{
    public static readonly string Data = Init();

    private static string Init()
    {
        var args = Environment.GetCommandLineArgs();
        bool selfTest = args.Contains("--selftest") || args.Contains("--scantest") || args.Contains("--nettest");
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        // Unit tests point this at a temporary folder so they never touch the real backup.
        var custom = Environment.GetEnvironmentVariable("LAGGY_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try { Directory.CreateDirectory(custom); } catch { }
            return custom;
        }
        var dir = selfTest ? Path.Combine(Path.GetTempPath(), "Laggy-selftest") : Path.Combine(common, Edition.AppId);
        // The app was called ZeroLag before: keep its backups (needed for undo), settings and log.
        var old = Path.Combine(common, "ZeroLag");
        if (!selfTest && !Edition.Dev && Directory.Exists(old) && !Directory.Exists(dir))
            try { Directory.Move(old, dir); } catch { }
        try { Directory.CreateDirectory(dir); } catch { }
        return dir;
    }
}

/// <summary>Plain-text log of every change Laggy makes, for troubleshooting.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string LogFile => Path.Combine(AppPaths.Data, "log.txt");

    public static void Write(string line)
    {
        try
        {
            lock (Gate) File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch { }
    }
}

/// <summary>Runs Windows' own tools (powercfg, bcdedit, sc, PowerShell) hidden and captures their output.</summary>
internal static class Shell
{
    /// <summary>Full path of a tool in System32, so a same-named program elsewhere on PATH is never run.</summary>
    public static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public static (int Code, string Output) Run(string file, string args, int timeoutMs = 120_000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "Timed out");
            }
            return (p.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    /// <summary>Runs a Windows PowerShell 5.1 script (passed encoded, so no quoting issues).</summary>
    public static (int Code, string Output) PowerShell(string script, int timeoutMs = 300_000)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';" + script));
        return Run(Sys(@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, timeoutMs);
    }

    /// <summary>A PowerShell single-quoted literal.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Throws with the tool's message when it failed.</summary>
    public static void Check((int Code, string Output) result)
    {
        if (result.Code != 0) throw new InvalidOperationException(FirstLine(result.Output));
    }

    public static string FirstLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return string.IsNullOrEmpty(line) ? "Windows reported an error." : line;
    }
}
