using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Win32;

namespace Laggy;

/// <summary>A program that starts with Windows (a Run entry or a Startup folder shortcut).</summary>
public sealed class StartupApp : INotifyPropertyChanged
{
    private bool _enabled;
    private long _memory;
    private ImageSource? _icon;

    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Location { get; init; }
    public string Publisher { get; init; } = "";
    public string? ExePath { get; init; }

    // Where Windows (and Task Manager) record whether it's turned on.
    public RegistryHive ApprovedHive { get; init; }
    public required string ApprovedKey { get; init; }
    public required string ApprovedName { get; init; }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Raise(); }
    }

    /// <summary>Memory the program uses right now, when it's running.</summary>
    public long MemoryNow
    {
        get => _memory;
        set { _memory = value; Raise(); Raise(nameof(MemoryText)); }
    }

    public string MemoryText => _memory > 0 ? "Using " + Ui.Size(_memory) + " now" : "Not running now";

    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; Raise(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Reads and switches start-up programs the way Task Manager does: the entry stays where it is, and an
/// "approved" flag in Explorer\StartupApproved says whether Windows starts it. Turning one back on
/// restores it exactly.
/// </summary>
internal static class StartupApps
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupApp> Load()
    {
        var list = new List<StartupApp>();
        (RegistryHive Hive, RegistryView View, string Approved, string Label)[] runs =
        [
            (Reg.User, RegistryView.Registry64, Approved + "Run", "Starts for you"),
            (Reg.Machine, RegistryView.Registry64, Approved + "Run", "Starts for every user"),
            (Reg.Machine, RegistryView.Registry32, Approved + "Run32", "Starts for every user"),
        ];
        foreach (var (hive, view, approved, label) in runs)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(Run);
                if (key == null) continue;
                foreach (var name in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name) || key.GetValue(name) is not string command || command.Trim().Length == 0) continue;
                    var exe = ExeOf(command);
                    list.Add(Make(name, command, exe, label, hive, approved, name));
                }
            }
            catch { }
        }

        (string Dir, RegistryHive Hive, string Label)[] folders =
        [
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), Reg.User, "Startup folder, for you"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Reg.Machine, "Startup folder, every user"),
        ];
        foreach (var (dir, hive, label) in folders)
        {
            string[] files;
            try { files = Directory.Exists(dir) ? Directory.GetFiles(dir) : []; } catch { files = []; }
            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var exe = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? NativeFiles.ShortcutTarget(file) : file;
                list.Add(Make(Path.GetFileNameWithoutExtension(file), file, exe, label, hive, Approved + "StartupFolder", fileName));
            }
        }
        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static StartupApp Make(string name, string command, string? exe, string location, RegistryHive hive, string approvedKey, string approvedName)
    {
        string display = name, publisher = "";
        if (exe != null && File.Exists(exe))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) display = info.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(info.ProductName)) display = info.ProductName.Trim();
                publisher = info.CompanyName?.Trim() ?? "";
            }
            catch { }
        }
        return new StartupApp
        {
            Name = display,
            Command = command,
            ExePath = exe,
            Location = location,
            Publisher = publisher,
            ApprovedHive = hive,
            ApprovedKey = approvedKey,
            ApprovedName = approvedName,
            Enabled = IsEnabled(hive, approvedKey, approvedName),
        };
    }

    private static string? ExeOf(string command)
    {
        try
        {
            var (exe, _) = UninstallRunner.Split(command);
            exe = Environment.ExpandEnvironmentVariables(exe);
            if (!Path.IsPathRooted(exe)) exe = Path.Combine(Environment.SystemDirectory, exe);
            return exe;
        }
        catch { return null; }
    }

    /// <summary>No flag means on; the first byte is odd (3) when the user turned it off.</summary>
    private static bool IsEnabled(RegistryHive hive, string key, string name) =>
        Reg.Get(hive, key, name) is not byte[] b || b.Length == 0 || (b[0] & 1) == 0;

    public static void SetEnabled(StartupApp app, bool on)
    {
        var data = new byte[12];
        data[0] = (byte)(on ? 0x02 : 0x03);
        if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
        Reg.Set(app.ApprovedHive, app.ApprovedKey, app.ApprovedName, data, RegistryValueKind.Binary);
        app.Enabled = IsEnabled(app.ApprovedHive, app.ApprovedKey, app.ApprovedName);
        Log.Write($"Startup app {(on ? "turned on" : "turned off")}: {app.Name} ({app.Command})");
    }

    /// <summary>Fills in icons and the memory each start-up program uses right now.</summary>
    /// <summary>Memory in use right now per program file, all its processes together.</summary>
    public static Dictionary<string, long> MemoryByPath()
    {
        var memory = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var path = NativeFiles.ProcessPath((uint)p.Id);
                if (path == null) continue;
                try { memory[path] = memory.GetValueOrDefault(path) + p.WorkingSet64; } catch { }
            }
        }
        return memory;
    }

    public static void FillDetails(IReadOnlyList<StartupApp> apps, System.Windows.Threading.Dispatcher ui)
    {
        var memory = MemoryByPath();
        foreach (var app in apps)
        {
            var icon = NativeFiles.Icon(app.ExePath);
            long mem = app.ExePath != null ? memory.GetValueOrDefault(app.ExePath) : 0;
            ui.InvokeAsync(() =>
            {
                app.Icon = icon;
                app.MemoryNow = mem;
            });
        }
    }
}
