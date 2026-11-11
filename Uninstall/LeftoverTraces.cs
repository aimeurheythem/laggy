using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// Deep registry scan for the traces Windows and other programs keep about an app's files, found by
/// the app's folder paths even after its own uninstaller deleted them: MuiCache, compatibility records
/// (AppCompatFlags), UserAssist, taskbar usage, background activity (bam), Game Bar records, graphics
/// preferences, Windows Installer folder records, shared DLL counters, and any other value whose name
/// or data points into those folders.
/// </summary>
internal static partial class LeftoverScanner
{
    /// <summary>Stop walking after this many keys, so a huge registry can't stall the scan.</summary>
    private const int MaxKeys = 2_000_000;

    /// <summary>Sub-trees not walked: covered by the dedicated scans, or Windows' own stores that never hold app traces worth removing.</summary>
    private static readonly string[] SkippedTrees =
    [
        "Classes", "WOW6432Node",
        @"Microsoft\Windows\CurrentVersion\Installer\UserData", @"Microsoft\Windows\CurrentVersion\Component Based Servicing",
        @"Microsoft\Windows\CurrentVersion\WINEVT", @"Microsoft\Windows\CurrentVersion\Uninstall", @"Microsoft\Windows\CurrentVersion\App Paths",
        @"Microsoft\Windows\CurrentVersion\Run", @"Microsoft\Windows\CurrentVersion\RunOnce", @"Microsoft\Windows\CurrentVersion\AppModel",
        @"Microsoft\Windows Defender", @"Microsoft\Windows Search", @"Microsoft\WindowsRuntime", @"Microsoft\SystemCertificates",
        @"Microsoft\Cryptography", @"Microsoft\EnterpriseCertificates", @"Microsoft\Windows NT\CurrentVersion\Fonts",
        @"Microsoft\Windows NT\CurrentVersion\ProfileList", @"Policies",
    ];

    /// <summary>Keys whose values are never removed because one value holds settings for many apps (PATH and the like).</summary>
    private static readonly string[] NeverTouchKeys = [@"Environment", @"Volatile Environment", @"Control\Session Manager\Environment"];

    private sealed class TraceTarget
    {
        public required string Dir;          // C:\Games\Counter-Strike 1.6
        public required string DirSlash;     // C:\Games\Counter-Strike 1.6\
        public string? DevicePrefix;         // \Device\HarddiskVolume3\Games\Counter-Strike 1.6\  (background activity records)
        /// <summary>A surviving folder that only held the uninstaller or icon and may be shared: its matches are never ticked.</summary>
        public bool Weak;
    }

    private static void ScanTraces(List<string> own, List<string> weak, List<string> shortcuts, string appName, Action<Leftover> add, Action<string> status)
    {
        var targets = own.Select(d => new TraceTarget { Dir = d, DirSlash = Paths.WithSlash(d), DevicePrefix = DevicePath(d) })
            .Concat(weak.Select(d => new TraceTarget { Dir = d, DirSlash = Paths.WithSlash(d), DevicePrefix = DevicePath(d), Weak = true }))
            .ToList();
        if (targets.Count == 0) return;

        status("Looking for Windows' records of the app (MuiCache, compatibility, usage)…");
        foreach (var sid in UserHives())
        {
            ScanUserAssist(sid, targets, shortcuts, appName, add);
            ScanGameConfigStore(sid, targets, appName, add);
        }
        ScanBackgroundActivity(targets, appName, add);

        status("Searching the whole registry for references to the app's folders…");
        int keys = 0;
        var roots = new List<(RegistryHive Hive, RegistryView View, string Path)>
        {
            (Reg.Machine, RegistryView.Registry64, "SOFTWARE"),
            (Reg.Machine, RegistryView.Registry32, "SOFTWARE"),
        };
        foreach (var sid in UserHives())
        {
            roots.Add((RegistryHive.Users, RegistryView.Registry64, sid + @"\Software"));
            roots.Add((RegistryHive.Users, RegistryView.Registry64, sid + "_Classes"));
        }
        foreach (var (hive, view, path) in roots)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(path);
                if (key != null) Walk(key, hive, view, path, path, 0, targets, appName, add, ref keys);
            }
            catch (Exception ex) { Log.Write($"Leftover scan: couldn't search {HiveName(hive)}\\{path}: {ex.Message}"); }
            status($"Searching the whole registry for references to the app's folders… {keys:N0} keys");
        }
    }

    private static void Walk(RegistryKey key, RegistryHive hive, RegistryView view, string path, string rootPath, int depth,
        List<TraceTarget> targets, string appName, Action<Leftover> add, ref int keys)
    {
        if (++keys > MaxKeys || depth > 14) return;

        if (!NeverTouchKeys.Any(n => path.EndsWith("\\" + n, StringComparison.OrdinalIgnoreCase)))
        {
            string[] names;
            try { names = key.GetValueNames(); } catch { names = []; }
            foreach (var name in names)
            {
                var hit = targets.FirstOrDefault(t => NamePointsInto(name, t));
                if (hit != null)
                {
                    add(Value(hive, view, path, name, hit.Weak ? Confidence.Check : Confidence.Certain, TraceReason(path), appName));
                    continue;
                }
                object? data;
                try { data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); } catch { continue; }
                var match = DataMatch(data, targets);
                if (match != null) add(Value(hive, view, path, name, match.Value, TraceReason(path), appName));
            }
        }

        string[] subs;
        try { subs = key.GetSubKeyNames(); } catch { return; }
        foreach (var sub in subs)
        {
            var subPath = path + "\\" + sub;
            var relative = subPath[(rootPath.Length + 1)..];
            if (SkippedTrees.Any(s => relative.Equals(s, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                using var child = key.OpenSubKey(sub);
                if (child != null) Walk(child, hive, view, subPath, rootPath, depth + 1, targets, appName, add, ref keys);
            }
            catch { }
        }
    }

    /// <summary>A value named after a file or folder of the app ("C:\Games\X\x.exe.FriendlyAppName", "C:\Games\X\").</summary>
    private static bool NamePointsInto(string name, TraceTarget t)
    {
        if (name.Length < t.Dir.Length) return false;
        var n = name.TrimStart('"');
        return n.StartsWith(t.DirSlash, StringComparison.OrdinalIgnoreCase) || n.Equals(t.Dir, StringComparison.OrdinalIgnoreCase)
            || (t.DevicePrefix != null && n.StartsWith(t.DevicePrefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Certain when the value is a path into the app's folders (or a command starting with one);
    /// "Check first" when the path is only part of a longer text, such as a list of folders.
    /// </summary>
    private static Confidence? DataMatch(object? data, List<TraceTarget> targets)
    {
        if (data is string[] list)
            return list.Any(s => targets.Any(t => Mentions(s, t))) ? Confidence.Check : null;
        if (data is not string s || s.Length < 4) return null;
        var text = Environment.ExpandEnvironmentVariables(s).Trim();
        foreach (var t in targets)
        {
            if (!Mentions(text, t)) continue;
            var start = text.TrimStart('"', ' ', '@');
            bool pointer = (start.StartsWith(t.DirSlash, StringComparison.OrdinalIgnoreCase) || start.Equals(t.Dir, StringComparison.OrdinalIgnoreCase))
                && !text.Contains(';');
            return pointer && !t.Weak ? Confidence.Certain : Confidence.Check;
        }
        return null;
    }

    private static bool Mentions(string text, TraceTarget t) =>
        text.Contains(t.DirSlash, StringComparison.OrdinalIgnoreCase) || text.EndsWith(t.Dir, StringComparison.OrdinalIgnoreCase)
        || text.Contains(t.Dir + "\"", StringComparison.OrdinalIgnoreCase);

    private static string TraceReason(string key)
    {
        bool Has(string part) => key.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Has("MuiCache")) return "Windows' cache of the app's program name (MuiCache)";
        if (Has(@"AppCompatFlags\Compatibility Assistant")) return "Windows compatibility record of the app's program";
        if (Has(@"AppCompatFlags\Layers")) return "Compatibility settings of the app's program";
        if (Has(@"AppCompatFlags")) return "Windows compatibility record of the app's program";
        if (Has(@"DirectX\UserGpuPreferences")) return "Graphics card preference of the app's program";
        if (Has(@"Installer\Folders")) return "Windows Installer record of the app's folder";
        if (Has("SharedDLLs")) return "Shared file counter for one of the app's files";
        if (Has("FeatureUsage")) return "Taskbar usage record of the app";
        if (Has("JumplistData")) return "Jump list record of the app";
        if (Has("RecentDocs") || Has("MRU")) return "Recent files list entry";
        if (Has("Firewall")) return "Firewall record of the app's program";
        return "Refers to the app's folder";
    }

    private static Leftover Value(RegistryHive hive, RegistryView view, string key, string name, Confidence c, string reason, string appName) => new()
    {
        Kind = LeftoverKind.RegistryValue, Confidence = c, Hive = hive, View = view, Key = key, ValueName = name,
        Display = KeyDisplay(hive, view, key) + "  [" + (name.Length == 0 ? "(default)" : name) + "]",
        Reason = reason, AppName = appName,
    };

    // ---------------------------------------------------------------- UserAssist (names are ROT13)

    private static readonly Dictionary<string, Func<string?, string?>> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = _ => Paths.ProgramFilesX86,
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = _ => Paths.ProgramFiles,
        ["{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}"] = _ => Paths.ProgramData,
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = p => p == null ? null : Path.Combine(p, @"AppData\Local"),
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = p => p == null ? null : Path.Combine(p, @"AppData\Roaming"),
        ["{5E6C858F-0E22-4760-9AFE-EA3317B67173}"] = p => p,
        ["{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}"] = p => p == null ? null : Path.Combine(p, "Desktop"),
        ["{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}"] = p => p == null ? null : Path.Combine(p, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"),
        ["{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}"] = _ => Path.Combine(Paths.ProgramData, @"Microsoft\Windows\Start Menu\Programs"),
    };

    /// <summary>Program starts recorded by Explorer, by program path or by the shortcut used (the app's own shortcuts count too).</summary>
    private static void ScanUserAssist(string sid, List<TraceTarget> targets, List<string> shortcuts, string appName, Action<Leftover> add)
    {
        var root = sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        var profile = ProfileOf(sid);
        foreach (var guid in SubKeyNames(RegistryHive.Users, RegistryView.Registry64, root))
        {
            var count = root + "\\" + guid + @"\Count";
            foreach (var name in ValueNamesOf(RegistryHive.Users, RegistryView.Registry64, count))
            {
                if (name == null) continue;
                var decoded = Rot13(name);
                if (decoded.StartsWith('{') && decoded.IndexOf('}') is var end and > 0
                    && KnownFolders.TryGetValue(decoded[..(end + 1)], out var folder) && folder(profile) is { } basePath)
                    decoded = basePath.TrimEnd('\\') + decoded[(end + 1)..];
                if (targets.Any(t => NamePointsInto(decoded, t)) || shortcuts.Contains(decoded, StringComparer.OrdinalIgnoreCase))
                    add(new Leftover
                    {
                        Kind = LeftoverKind.RegistryValue, Confidence = Confidence.Certain, Hive = RegistryHive.Users, View = RegistryView.Registry64,
                        Key = count, ValueName = name, Display = KeyDisplay(RegistryHive.Users, RegistryView.Registry64, count) + "  [" + decoded + "]",
                        Reason = "Windows' record of how often the app was started (UserAssist)", AppName = appName,
                    });
            }
        }
    }

    private static string Rot13(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s)
            b.Append(c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c,
            });
        return b.ToString();
    }

    private static string? ProfileOf(string sid) =>
        ValueOf(Reg.Machine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid, "ProfileImagePath") is string p
            ? Environment.ExpandEnvironmentVariables(p) : null;

    // ---------------------------------------------------------------- Game Bar, background activity

    /// <summary>Game Bar keeps one key per game it has seen, with the game's full path in MatchedExeFullPath.</summary>
    private static void ScanGameConfigStore(string sid, List<TraceTarget> targets, string appName, Action<Leftover> add)
    {
        var children = sid + @"\System\GameConfigStore\Children";
        foreach (var child in SubKeyNames(RegistryHive.Users, RegistryView.Registry64, children))
        {
            var key = children + "\\" + child;
            if (ValueOf(RegistryHive.Users, RegistryView.Registry64, key, "MatchedExeFullPath") is string exe && targets.Any(t => NamePointsInto(exe, t)))
                add(Key(RegistryHive.Users, RegistryView.Registry64, key, Confidence.Certain, "Game Bar's record of the app's program", appName));
        }
    }

    /// <summary>Background activity records (bam): one value per program a user ran, named by its \Device\... path.</summary>
    private static void ScanBackgroundActivity(List<TraceTarget> targets, string appName, Action<Leftover> add)
    {
        foreach (var root in new[] { @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings", @"SYSTEM\CurrentControlSet\Services\bam\UserSettings" })
            foreach (var sid in SubKeyNames(Reg.Machine, RegistryView.Registry64, root))
            {
                var key = root + "\\" + sid;
                foreach (var name in ValueNamesOf(Reg.Machine, RegistryView.Registry64, key))
                    if (name != null && targets.Any(t => NamePointsInto(name, t)))
                        add(Value(Reg.Machine, RegistryView.Registry64, key, name, Confidence.Certain, "Windows' record of when the app's program last ran", appName));
            }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);

    /// <summary>"C:\Games\X" as the kernel names it: "\Device\HarddiskVolume3\Games\X\".</summary>
    private static string? DevicePath(string dir)
    {
        if (dir.Length < 3 || dir[1] != ':') return null;
        var buffer = new StringBuilder(512);
        if (QueryDosDevice(dir[..2], buffer, buffer.Capacity) == 0) return null;
        return Paths.WithSlash(buffer + dir[2..]);
    }
}
