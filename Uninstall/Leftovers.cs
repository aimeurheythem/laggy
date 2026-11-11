using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Laggy;

public enum LeftoverKind { Folder, File, Shortcut, RegistryKey, RegistryValue, Service, Task }

/// <summary>How sure the scanner is that an item belongs to the removed app.</summary>
public enum Confidence { Certain, Likely, Check }

/// <summary>Something an app left behind, with what's needed to remove it.</summary>
public sealed class Leftover : INotifyPropertyChanged
{
    private bool _selected;
    private string? _result;

    public required LeftoverKind Kind { get; init; }
    public required Confidence Confidence { get; set; }
    public required string Display { get; init; }
    public required string Reason { get; init; }
    public string AppName { get; init; } = "";
    public long Size { get; set; }

    public string? Path { get; init; }
    public RegistryHive Hive { get; init; }
    public RegistryView View { get; init; } = RegistryView.Registry64;
    public string? Key { get; init; }
    public string? ValueName { get; init; }
    public string? ServiceName { get; init; }
    public string? TaskName { get; init; }

    public string Identity => Kind + "|" + (Path ?? $"{Hive}\\{View}\\{Key}\\{ValueName}{ServiceName}{TaskName}");

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Raise(); }
    }

    public string? Result
    {
        get => _result;
        set { _result = value; Raise(); Raise(nameof(HasResult)); }
    }

    public bool HasResult => _result != null;
    public string SizeText => Ui.Size(Size);
    public string ConfidenceText => Confidence switch { Confidence.Certain => "Certain", Confidence.Likely => "Likely", _ => "Check first" };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Finds what an app left behind: its folders, data folders in every user profile, shortcuts, registry
/// keys, startup entries, services, scheduled tasks, firewall rules and COM/file-type registrations.
/// Anything pointing into the app's own folders is "Certain"; matches by name are "Likely"; loose
/// matches are "Check first" and are not ticked.
/// </summary>
internal static partial class LeftoverScanner
{
    /// <summary>Names that are never treated as an app's own folder or key, because many apps share them.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "microsoftcorporation", "intel", "intelcorporation", "amd", "advancedmicrodevices", "nvidia", "nvidiacorporation",
        "realtek", "realteksemiconductor", "google", "apple", "oracle", "classes", "policies", "wow6432node", "clients", "odbc", "khronos",
        "app", "apps", "application", "applications", "tool", "tools", "update", "updates", "updater", "setup", "installer", "install", "launcher",
        "driver", "drivers", "service", "services", "client", "helper", "software", "games", "game", "data", "cache", "config", "settings",
        "plugins", "plugin", "common", "commonfiles", "shared", "system", "temp", "tmp", "programs", "packages", "package", "user", "users",
        "local", "roaming", "locallow", "default", "public", "documents", "downloads", "desktop", "music", "pictures", "videos", "logs", "log",
        "crashdumps", "crashreports", "backup", "backups", "runtime", "runtimes", "redistributable", "redist", "sdk", "framework", "net",
        "dotnet", "vcredist", "visualc", "directx", "java", "python", "node", "nodejs", "git", "media", "player", "browser", "viewer", "editor",
        "manager", "studio", "center", "centre", "suite", "pro", "lite", "free", "plus", "x64", "x86", "64bit", "32bit", "bin", "lib", "share",
        "programdata", "programfiles", "appdata", "startmenu", "inc", "llc", "ltd", "gmbh", "corp", "corporation", "company", "co", "team",
    };

    private sealed class Target
    {
        public required InstalledApp App;
        public List<string> Names = [];          // compact, lower-case forms ("discord", "mozillafirefox")
        public string? Publisher;                 // compact publisher, when usable
        public bool PublisherShared;
        public List<string> Dirs = [];            // the app's own folders (references into these are Certain)
        public List<string> Refs = [];            // folders the app was installed in, kept even when its uninstaller already deleted them
    }

    public static Task<List<Leftover>> ScanAsync(IReadOnlyList<InstalledApp> apps, IReadOnlyList<InstalledApp> everyone, Action<string> status) => Task.Run(() =>
    {
        var others = everyone.Where(o => apps.All(a => a.Id != o.Id)).ToList();
        var otherNames = others.SelectMany(o => NamesOf(o)).ToHashSet();
        var otherPublishers = others.Select(o => Compact(CleanPublisher(o.Publisher))).Where(p => p.Length > 0).ToHashSet();
        var otherDirs = others.Select(o => o.InstallLocation).Where(d => !string.IsNullOrEmpty(d)).Select(d => Paths.Clean(d)).ToList();

        var found = new Dictionary<string, Leftover>(StringComparer.OrdinalIgnoreCase);
        void Add(Leftover item)
        {
            if (item.Path != null && (Paths.IsProtected(item.Path) || otherDirs.Any(d => Paths.IsInside(d, item.Path)))) return;
            if (item.Kind == LeftoverKind.RegistryKey && IsProtectedKey(item.Key!)) return;
            if (found.TryGetValue(item.Identity, out var existing))
            {
                if (item.Confidence < existing.Confidence) existing.Confidence = item.Confidence;
                return;
            }
            found[item.Identity] = item;
        }

        var targets = apps.Select(a => new Target
        {
            App = a,
            Names = NamesOf(a).ToList(),
            Publisher = Compact(CleanPublisher(a.Publisher)) is { Length: >= 3 } p && !Generic.Contains(p) ? p : null,
        }).ToList();
        foreach (var t in targets)
        {
            t.PublisherShared = t.Publisher != null && otherPublishers.Contains(t.Publisher);
            t.Names = t.Names.Where(n => n.Length >= 3 && !Generic.Contains(n)).ToList();
        }

        status("Looking for program and data folders…");
        foreach (var t in targets) ScanFolders(t, otherNames, Add);

        status("Looking for shortcuts…");
        foreach (var t in targets) ScanShortcuts(t, Add);

        status("Looking through the registry…");
        foreach (var t in targets) ScanRegistry(t, otherNames, Add);

        // The app's folders, existing or already deleted, minus any shared with another installed app.
        var dirs = targets.SelectMany(t => t.Dirs.Concat(t.Refs)).Select(d => Paths.Clean(d)).Where(d => d.Length > 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !otherDirs.Any(o => Paths.IsInside(d, o) || Paths.IsInside(o, d)))
            .ToList();
        // Only the app's own folders (or folders that are already gone) can make a reference Certain. A
        // surviving folder that just held its uninstaller or icon may be shared with other programs
        // (Office's ClickToRun, a vendor folder in Common Files): it only feeds Windows' caches and
        // "Check first" items, never services, tasks, startup entries or file types.
        var ownDirs = targets.SelectMany(t => t.Dirs).Select(d => Paths.Clean(d)).ToList();
        var own = dirs.Where(d => ownDirs.Any(o => Paths.IsInside(d, o)) || !Directory.Exists(d)).ToList();
        var weak = dirs.Except(own, StringComparer.OrdinalIgnoreCase).ToList();
        if (dirs.Count > 0)
        {
            var label = apps.Count == 1 ? apps[0].Name : "";
            if (own.Count > 0)
            {
                status("Checking startup entries, services and scheduled tasks…");
                ScanReferences(own, label, Add);
                status("Checking firewall rules and COM registrations…");
                ScanClasses(own, targets.SelectMany(t => t.Names).Where(n => n.Length >= 4).Distinct().ToList(), label, Add);
            }
            var shortcuts = found.Values.Where(i => i.Kind == LeftoverKind.Shortcut && i.Path != null).Select(i => i.Path!).ToList();
            ScanTraces(own, weak, shortcuts, label, Add, status);
        }

        status("Measuring folder sizes…");
        var list = found.Values.ToList();
        // A file or folder inside another listed folder of equal or higher confidence is covered by it.
        list = list.Where(i => i.Path == null || !list.Any(o => o != i && o.Path != null && o.Kind == LeftoverKind.Folder
            && o.Confidence <= i.Confidence && Paths.IsInside(i.Path, o.Path) && !o.Path.Equals(i.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var i in list)
        {
            if (i.Kind == LeftoverKind.Folder && i.Path != null) i.Size = NativeFiles.FolderSize(i.Path);
            else if (i.Path != null && File.Exists(i.Path)) i.Size = new FileInfo(i.Path).Length;
            i.Selected = i.Confidence != Confidence.Check;
        }
        return list.OrderBy(i => i.Kind).ThenBy(i => i.Confidence).ThenBy(i => i.Display, StringComparer.OrdinalIgnoreCase).ToList();
    });

    // ---------------------------------------------------------------- names

    private static IEnumerable<string> NamesOf(InstalledApp a)
    {
        var names = new List<string> { Compact(CleanName(a.Name)), Compact(a.Name) };
        if (a.KeyName != null && a.MsiCode == null) names.Add(Compact(Regex.Replace(a.KeyName, "_is1$", "", RegexOptions.IgnoreCase)));
        if (!string.IsNullOrEmpty(a.InstallLocation)) names.Add(Compact(Path.GetFileName(a.InstallLocation)));
        if (a.PackageName != null)
        {
            names.Add(Compact(a.PackageName));
            names.Add(Compact(a.PackageName.Split('.').Last()));
        }
        return names.Where(n => n.Length > 0).Distinct();
    }

    /// <summary>"Foo Bar 2.3.1 (64-bit)" becomes "Foo Bar".</summary>
    private static string CleanName(string name)
    {
        var n = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");
        n = Regex.Replace(n, @"\bv?\d+([.\-_]\d+)+\b", " ");
        n = Regex.Replace(n, @"\b(x64|x86|64-bit|32-bit|64 bit|32 bit|amd64|win64|win32)\b", " ", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+\d+\s*$", " ");
        return n.Trim(' ', '-', '_', '.');
    }

    private static string CleanPublisher(string publisher) =>
        Regex.Replace(publisher, @"[,.]?\s*\b(inc|llc|ltd|limited|gmbh|corp|corporation|co|s\.?a|s\.?r\.?l|ag|bv|oy|ab|pty|plc|kg)\b\.?", "", RegexOptions.IgnoreCase).Trim();

    /// <summary>Lower-case letters and digits only, so "Mozilla Firefox" matches "MozillaFirefox".</summary>
    private static string Compact(string? s) => s == null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Same compact name, or the name followed by a number ("WinSCP 2", "Discord2").</summary>
    private static bool NameMatch(string folder, Target t)
    {
        var c = Compact(folder);
        return t.Names.Contains(c) || t.Names.Any(n => c.Length > n.Length && c.StartsWith(n) && c[n.Length..].All(char.IsDigit));
    }

    private static bool LooseMatch(string folder, Target t)
    {
        var c = Compact(folder);
        // A shared folder ("Microsoft", "Google") is inside many app names; it never counts as similar.
        return c.Length >= 5 && !Generic.Contains(c) && t.Names.Any(n => n.Length >= 5 && (c.Contains(n) || n.Contains(c)));
    }

    // ---------------------------------------------------------------- folders

    private static IEnumerable<(string Root, bool Data)> FolderRoots()
    {
        yield return (Paths.ProgramFiles, false);
        yield return (Paths.ProgramFilesX86, false);
        yield return (Path.Combine(Paths.ProgramFiles, "Common Files"), false);
        yield return (Path.Combine(Paths.ProgramFilesX86, "Common Files"), false);
        yield return (Paths.ProgramData, true);
        foreach (var profile in Paths.Profiles())
        {
            yield return (Path.Combine(profile, @"AppData\Roaming"), true);
            yield return (Path.Combine(profile, @"AppData\Local"), true);
            yield return (Path.Combine(profile, @"AppData\LocalLow"), true);
            yield return (Path.Combine(profile, @"AppData\Local\Programs"), false);
            yield return (Path.Combine(profile, @"AppData\Local\Temp"), true);
        }
    }

    private static void ScanFolders(Target t, HashSet<string> otherNames, Action<Leftover> add)
    {
        var app = t.App;
        if (app.InstallLocation is { } loc && Directory.Exists(loc) && !Paths.IsProtected(loc))
        {
            // Some installers record a parent folder ("D:\Games") as their location. A folder right below
            // a drive root that isn't named after the app may hold other programs: offer it, don't tick it.
            bool topLevel = loc.TrimEnd('\\').Count(c => c == '\\') <= 1;
            if (topLevel && !LooksNamedAfter(Path.GetFileName(loc), app))
                add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Check, Path = loc, Display = loc, AppName = app.Name,
                    Reason = "Recorded as the install folder, but it sits at the top of the drive and isn't named after the app: look inside first" });
            else
            {
                t.Dirs.Add(loc);
                add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Certain, Path = loc, Display = loc, Reason = "The app's install folder", AppName = app.Name });
            }
        }

        // Where the app lived, even if its uninstaller already deleted the folder: Windows keeps
        // records of the programs that ran from there (MuiCache, compatibility, usage...).
        foreach (var candidate in new[] { app.InstallLocation, ExeDir(app.DisplayIcon), ExeDir(app.UninstallString) })
        {
            var dir = Paths.Clean(candidate);
            if (dir.Length > 3 && !Paths.IsProtected(dir) && !Generic.Contains(Compact(Path.GetFileName(dir)))
                && !dir.Contains("Package Cache", StringComparison.OrdinalIgnoreCase) && !dir.Contains(@"\Installer", StringComparison.OrdinalIgnoreCase)
                && !dir.Contains(@"\Temp", StringComparison.OrdinalIgnoreCase))
                t.Refs.Add(dir);
        }

        if (app.IsStore && app.PackageFamilyName != null)
        {
            foreach (var profile in Paths.Profiles())
            {
                var data = Path.Combine(profile, @"AppData\Local\Packages", app.PackageFamilyName);
                if (Directory.Exists(data))
                    add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Certain, Path = data, Display = data, Reason = "The app's data folder", AppName = app.Name });
            }
        }

        foreach (var (root, _) in FolderRoots())
        {
            string[] children;
            try { children = Directory.GetDirectories(root); } catch { continue; }
            foreach (var dir in children)
            {
                var leaf = Path.GetFileName(dir);
                var compact = Compact(leaf);
                bool shared = otherNames.Contains(compact);
                if (NameMatch(leaf, t))
                {
                    if (!shared) t.Dirs.Add(dir); // program or data folder: apps such as Discord run from AppData
                    add(new Leftover
                    {
                        Kind = LeftoverKind.Folder,
                        Confidence = shared ? Confidence.Check : Confidence.Likely,
                        Path = dir, Display = dir, AppName = app.Name,
                        Reason = shared ? "Same name as the app, but another installed app uses this name too" : "Named after the app",
                    });
                    continue;
                }
                if (t.Publisher != null && compact == t.Publisher)
                {
                    ScanPublisherFolder(t, dir, otherNames, add);
                    continue;
                }
                if (LooseMatch(leaf, t) && !shared)
                    add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Check, Path = dir, Display = dir, AppName = app.Name, Reason = "Name looks similar to the app" });
            }
        }

        // Saved games and documents: offered, never ticked.
        foreach (var profile in Paths.Profiles())
        {
            foreach (var sub in new[] { "Documents", @"Documents\My Games", "Saved Games" })
            {
                string[] children;
                try { children = Directory.GetDirectories(Path.Combine(profile, sub)); } catch { continue; }
                foreach (var dir in children.Where(d => NameMatch(Path.GetFileName(d), t)))
                    add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Check, Path = dir, Display = dir, AppName = app.Name, Reason = "Your documents or saved games for this app" });
            }
        }
    }

    /// <summary>
    /// True when a folder name shares a real word with the app's name ("Counter-Strike 1.6" and
    /// "Counter-Strike 1.6 version 8949"). Unlike <see cref="NameMatch"/>, the install folder's own name
    /// doesn't count, so a recorded "D:\Games" can't vouch for itself.
    /// </summary>
    private static bool LooksNamedAfter(string folder, InstalledApp app)
    {
        var compact = Compact(folder);
        if (compact.Length < 3 || Generic.Contains(compact)) return false;
        if (Compact(app.Name).Contains(compact)) return true;
        return Regex.Split(app.Name, @"[^\p{L}]+").Select(Compact)
            .Any(word => word.Length >= 4 && !Generic.Contains(word) && compact.Contains(word));
    }

    /// <summary>The folder of the program in a command such as "\"C:\X\unins000.exe\" /S" or "C:\X\app.exe,0".</summary>
    private static string? ExeDir(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var text = Environment.ExpandEnvironmentVariables(command.Trim());
        string file;
        if (text.StartsWith('"')) file = text[1..Math.Max(1, text.IndexOf('"', 1))];
        else
        {
            int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            file = exe > 0 ? text[..(exe + 4)] : text.Split(',')[0];
        }
        if (file.Contains("msiexec", StringComparison.OrdinalIgnoreCase) || file.Contains("rundll32", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Path.GetDirectoryName(file); } catch { return null; }
    }

    /// <summary>A folder named after the publisher: the app's own subfolder is Likely; the publisher folder only when nothing else is in it.</summary>
    private static void ScanPublisherFolder(Target t, string publisherDir, HashSet<string> otherNames, Action<Leftover> add)
    {
        string[] children;
        try { children = Directory.GetFileSystemEntries(publisherDir); } catch { return; }
        var mine = children.Where(c => Directory.Exists(c) && NameMatch(Path.GetFileName(c), t)).ToList();
        foreach (var dir in mine)
        {
            t.Dirs.Add(dir);
            add(new Leftover
            {
                Kind = LeftoverKind.Folder,
                Confidence = otherNames.Contains(Compact(Path.GetFileName(dir))) ? Confidence.Check : Confidence.Likely,
                Path = dir, Display = dir, AppName = t.App.Name, Reason = "The app's folder inside its publisher's folder",
            });
        }
        bool onlyMine = children.Length == 0 || children.All(c => mine.Contains(c));
        if (!t.PublisherShared && onlyMine)
            add(new Leftover
            {
                Kind = LeftoverKind.Folder, Confidence = Confidence.Likely, Path = publisherDir, Display = publisherDir, AppName = t.App.Name,
                Reason = "The publisher's folder, holding nothing else",
            });
    }

    // ---------------------------------------------------------------- shortcuts

    private static void ScanShortcuts(Target t, Action<Leftover> add)
    {
        var places = new List<(string Dir, bool Deep)>
        {
            (Path.Combine(Paths.ProgramData, @"Microsoft\Windows\Start Menu\Programs"), true),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false),
        };
        foreach (var profile in Paths.Profiles())
        {
            places.Add((Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"), true));
            places.Add((Path.Combine(profile, "Desktop"), false));
            places.Add((Path.Combine(profile, @"OneDrive\Desktop"), false));
            places.Add((Path.Combine(profile, @"AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), false));
        }

        foreach (var (dir, deep) in places)
        {
            if (!Directory.Exists(dir)) continue;
            if (deep)
            {
                // Start menu folders named after the app.
                try
                {
                    foreach (var folder in Directory.GetDirectories(dir).Where(d => NameMatch(Path.GetFileName(d), t)))
                        add(new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Likely, Path = folder, Display = folder, AppName = t.App.Name, Reason = "Start menu folder named after the app" });
                }
                catch { }
            }
            IEnumerable<string> links;
            try { links = Directory.EnumerateFiles(dir, "*.lnk", deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList(); }
            catch { continue; }
            foreach (var lnk in links)
            {
                var target = NativeFiles.ShortcutTarget(lnk);
                if (target != null && t.Dirs.Any(d => Paths.IsInside(target, d)))
                    add(new Leftover { Kind = LeftoverKind.Shortcut, Confidence = Confidence.Certain, Path = lnk, Display = lnk, AppName = t.App.Name, Reason = "Opens a file in the app's folder" });
                else if (target != null && !File.Exists(target) && !Directory.Exists(target) && NameMatch(Path.GetFileNameWithoutExtension(lnk), t))
                    add(new Leftover { Kind = LeftoverKind.Shortcut, Confidence = Confidence.Likely, Path = lnk, Display = lnk, AppName = t.App.Name, Reason = "Broken shortcut named after the app" });
            }
        }
    }

    // ---------------------------------------------------------------- registry

    private static IEnumerable<(RegistryHive Hive, RegistryView View, string Software)> SoftwareRoots()
    {
        yield return (Reg.Machine, RegistryView.Registry64, "SOFTWARE");
        yield return (Reg.Machine, RegistryView.Registry32, "SOFTWARE");
        foreach (var sid in UserHives()) yield return (RegistryHive.Users, RegistryView.Registry64, sid + @"\Software");
    }

    /// <summary>Loaded user hives (signed-in users), as HKEY_USERS sub-keys.</summary>
    private static IEnumerable<string> UserHives()
    {
        string[] names;
        try
        {
            using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
            names = users.GetSubKeyNames();
        }
        catch { yield break; }
        foreach (var n in names)
            if (n.StartsWith("S-1-5-21-") && !n.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) yield return n;
    }

    private static string[] SubKeyNames(RegistryHive hive, RegistryView view, string path)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(path);
            return k?.GetSubKeyNames() ?? [];
        }
        catch { return []; }
    }

    private static string?[] ValueNamesOf(RegistryHive hive, RegistryView view, string path)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(path);
            return k?.GetValueNames() ?? [];
        }
        catch { return []; }
    }

    private static object? ValueOf(RegistryHive hive, RegistryView view, string path, string? name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(path);
            return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch { return null; }
    }

    public static string HiveName(RegistryHive hive) => hive switch
    {
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.Users => "HKU",
        RegistryHive.ClassesRoot => "HKCR",
        _ => hive.ToString(),
    };

    private static string KeyDisplay(RegistryHive hive, RegistryView view, string key) =>
        HiveName(hive) + "\\" + (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine && key.StartsWith("SOFTWARE\\", StringComparison.OrdinalIgnoreCase)
            ? "SOFTWARE\\WOW6432Node\\" + key[9..] : key);

    private static void ScanRegistry(Target t, HashSet<string> otherNames, Action<Leftover> add)
    {
        var app = t.App;
        if (app.KeyPath != null && SubKeyNames(app.Hive, app.View, InstalledApps.UninstallRoot).Contains(app.KeyName, StringComparer.OrdinalIgnoreCase))
            add(Key(app.Hive, app.View, app.KeyPath, Confidence.Certain, "The app's uninstall entry, still listed", app.Name));

        foreach (var (hive, view, software) in SoftwareRoots())
        {
            foreach (var sub in SubKeyNames(hive, view, software))
            {
                var compact = Compact(sub);
                if (NameMatch(sub, t))
                {
                    bool shared = otherNames.Contains(compact);
                    add(Key(hive, view, software + "\\" + sub, shared ? Confidence.Check : Confidence.Likely,
                        shared ? "Named after the app, but another installed app uses this name too" : "Settings key named after the app", app.Name));
                }
                else if (t.Publisher != null && compact == t.Publisher)
                {
                    var publisherKey = software + "\\" + sub;
                    var children = SubKeyNames(hive, view, publisherKey);
                    var mine = children.Where(c => NameMatch(c, t)).ToList();
                    foreach (var c in mine)
                        add(Key(hive, view, publisherKey + "\\" + c, Confidence.Likely, "Settings key inside the publisher's key", app.Name));
                    if (!t.PublisherShared && children.All(c => mine.Contains(c)) && ValueNamesOf(hive, view, publisherKey).Length == 0)
                        add(Key(hive, view, publisherKey, Confidence.Likely, "The publisher's key, holding nothing else", app.Name));
                }
            }
        }
    }

    private static Leftover Key(RegistryHive hive, RegistryView view, string key, Confidence c, string reason, string appName) => new()
    {
        Kind = LeftoverKind.RegistryKey, Confidence = c, Hive = hive, View = view, Key = key,
        Display = KeyDisplay(hive, view, key), Reason = reason, AppName = appName,
    };

    private static bool PointsInto(object? value, List<string> dirs)
    {
        var text = value switch { string s => s, string[] a => string.Join(" ", a), _ => null };
        if (string.IsNullOrEmpty(text)) return false;
        text = Environment.ExpandEnvironmentVariables(text);
        return dirs.Any(d => text.Contains(Paths.WithSlash(d), StringComparison.OrdinalIgnoreCase)
            || text.EndsWith(d, StringComparison.OrdinalIgnoreCase) || text.Contains(d + "\"", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Startup entries, App Paths, services and scheduled tasks that run something from the app's folders.</summary>
    private static void ScanReferences(List<string> dirs, string appName, Action<Leftover> add)
    {
        var runKeys = new List<(RegistryHive, RegistryView, string)>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            runKeys.Add((Reg.Machine, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"));
            runKeys.Add((Reg.Machine, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"));
        }
        foreach (var sid in UserHives())
        {
            runKeys.Add((RegistryHive.Users, RegistryView.Registry64, sid + @"\Software\Microsoft\Windows\CurrentVersion\Run"));
            runKeys.Add((RegistryHive.Users, RegistryView.Registry64, sid + @"\Software\Microsoft\Windows\CurrentVersion\RunOnce"));
        }
        foreach (var (hive, view, key) in runKeys)
            foreach (var name in ValueNamesOf(hive, view, key))
                if (name != null && PointsInto(ValueOf(hive, view, key, name), dirs))
                    add(new Leftover
                    {
                        Kind = LeftoverKind.RegistryValue, Confidence = Confidence.Certain, Hive = hive, View = view, Key = key, ValueName = name,
                        Display = KeyDisplay(hive, view, key) + "  [" + name + "]", Reason = "Starts the app with Windows", AppName = appName,
                    });

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            const string appPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
            foreach (var sub in SubKeyNames(Reg.Machine, view, appPaths))
            {
                var key = appPaths + "\\" + sub;
                if (PointsInto(ValueOf(Reg.Machine, view, key, null), dirs) || PointsInto(ValueOf(Reg.Machine, view, key, "Path"), dirs))
                    add(Key(Reg.Machine, view, key, Confidence.Certain, "Lets Windows find the app's program by name", appName));
            }
        }

        const string services = @"SYSTEM\CurrentControlSet\Services";
        foreach (var name in SubKeyNames(Reg.Machine, RegistryView.Registry64, services))
            if (PointsInto(ValueOf(Reg.Machine, RegistryView.Registry64, services + "\\" + name, "ImagePath"), dirs))
                add(new Leftover
                {
                    Kind = LeftoverKind.Service, Confidence = Confidence.Certain, ServiceName = name, Hive = Reg.Machine, Key = services + "\\" + name,
                    Display = "Service: " + name, Reason = "A background service that runs from the app's folder", AppName = appName,
                });

        var tasksRoot = Path.Combine(Environment.SystemDirectory, "Tasks");
        IEnumerable<string> taskFiles;
        try { taskFiles = Directory.EnumerateFiles(tasksRoot, "*", SearchOption.AllDirectories).ToList(); } catch { taskFiles = []; }
        foreach (var file in taskFiles)
        {
            string xml;
            try { xml = File.ReadAllText(file); } catch { continue; }
            var commands = Regex.Matches(xml, @"<(Command|WorkingDirectory|Arguments)>(.*?)</\1>", RegexOptions.Singleline).Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[2].Value));
            if (!commands.Any(c => PointsInto(c, dirs))) continue;
            var name = file[tasksRoot.Length..];
            add(new Leftover
            {
                Kind = LeftoverKind.Task, Confidence = Confidence.Certain, TaskName = name,
                Display = "Scheduled task: " + name, Reason = "Runs something from the app's folder", AppName = appName,
            });
        }
    }

    /// <summary>Firewall rules, COM classes and file types registered to the app's folders.</summary>
    private static void ScanClasses(List<string> dirs, List<string> names, string appName, Action<Leftover> add)
    {
        const string rules = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
        foreach (var name in ValueNamesOf(Reg.Machine, RegistryView.Registry64, rules))
        {
            if (name == null) continue;
            if (ValueOf(Reg.Machine, RegistryView.Registry64, rules, name) is not string rule) continue;
            var m = Regex.Match(rule, @"\|App=([^|]+)");
            if (m.Success && PointsInto(m.Groups[1].Value, dirs))
            {
                var label = Regex.Match(rule, @"\|Name=([^|]+)") is { Success: true } n ? n.Groups[1].Value : name;
                add(new Leftover
                {
                    Kind = LeftoverKind.RegistryValue, Confidence = Confidence.Certain, Hive = Reg.Machine, Key = rules, ValueName = name,
                    Display = "Firewall rule: " + label, Reason = "Allows the app's program through Windows Firewall", AppName = appName,
                });
            }
        }

        var classRoots = new List<(RegistryHive, RegistryView, string)>
        {
            (Reg.Machine, RegistryView.Registry64, @"SOFTWARE\Classes"),
            (Reg.Machine, RegistryView.Registry32, @"SOFTWARE\Classes"),
        };
        foreach (var sid in UserHives()) classRoots.Add((RegistryHive.Users, RegistryView.Registry64, sid + @"\Software\Classes"));

        foreach (var (hive, view, classes) in classRoots)
        {
            foreach (var clsid in SubKeyNames(hive, view, classes + @"\CLSID"))
            {
                var key = classes + @"\CLSID\" + clsid;
                if (PointsInto(ValueOf(hive, view, key + @"\InprocServer32", null), dirs) || PointsInto(ValueOf(hive, view, key + @"\LocalServer32", null), dirs))
                    add(Key(hive, view, key, Confidence.Certain, "A COM component (shell extension, plug-in) from the app's folder", appName));
            }
            foreach (var sub in SubKeyNames(hive, view, classes))
            {
                if (sub.StartsWith('.') || sub.Equals("CLSID", StringComparison.OrdinalIgnoreCase) || sub.Equals("Applications", StringComparison.OrdinalIgnoreCase)
                    || sub.Equals("Interface", StringComparison.OrdinalIgnoreCase) || sub.Equals("TypeLib", StringComparison.OrdinalIgnoreCase)
                    || sub.Equals("Local Settings", StringComparison.OrdinalIgnoreCase) || sub == "*" || sub.Equals("Directory", StringComparison.OrdinalIgnoreCase)
                    || sub.Equals("Folder", StringComparison.OrdinalIgnoreCase) || sub.Equals("AllFilesystemObjects", StringComparison.OrdinalIgnoreCase)
                    || sub.Equals("Drive", StringComparison.OrdinalIgnoreCase)) continue;
                var key = classes + "\\" + sub;
                if (PointsInto(ValueOf(hive, view, key + @"\shell\open\command", null), dirs))
                {
                    // A type named after the app is its own; a shared one (ftp, ssh, .zip...) existed before it and stays,
                    // only the app's "open" command is offered, unticked
                    if (names.Any(n => Compact(sub).Contains(n)))
                        add(Key(hive, view, key, Confidence.Likely, "A file type that opens with the app", appName));
                    else
                        add(Key(hive, view, key + @"\shell\open", Confidence.Check, $"The app's \"open\" command for the shared type \"{sub}\"", appName));
                }
            }
            foreach (var exe in SubKeyNames(hive, view, classes + @"\Applications"))
            {
                var key = classes + @"\Applications\" + exe;
                if (PointsInto(ValueOf(hive, view, key + @"\shell\open\command", null), dirs))
                    add(Key(hive, view, key, Confidence.Certain, "\"Open with\" entry for the app's program", appName));
            }
        }
    }

    // ---------------------------------------------------------------- safety

    private static readonly string[] CriticalKeys =
    [
        "SOFTWARE", @"SOFTWARE\Microsoft", @"SOFTWARE\Classes", @"SOFTWARE\WOW6432Node", @"SOFTWARE\Policies", @"SOFTWARE\Microsoft\Windows",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion", @"SOFTWARE\Microsoft\Windows NT", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
        @"SOFTWARE\Classes\CLSID", @"SOFTWARE\Classes\Applications", "SYSTEM", @"SYSTEM\CurrentControlSet", @"SYSTEM\CurrentControlSet\Services",
        @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", "Software", @"Software\Classes", @"Software\Microsoft",
    ];

    /// <summary>True for Windows' own keys and any key above them; never deleted as a whole.</summary>
    public static bool IsProtectedKey(string key)
    {
        var k = Regex.Replace(key.Trim('\\'), @"^S-1-5-21-[\d\-]+(_Classes)?\\", "", RegexOptions.IgnoreCase);
        if (k.Count(ch => ch == '\\') < 1) return true;
        if (CriticalKeys.Any(c => c.Equals(k, StringComparison.OrdinalIgnoreCase) || c.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))) return true;
        var parts = k.Split('\\');
        return parts.Length >= 2 && parts[0].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase) && Generic.Contains(Compact(parts[1]))
            && parts.Length == 2;
    }
}

/// <summary>Removes chosen leftovers. Registry items and tasks are backed up first; locked files go at the next restart.</summary>
internal static class LeftoverRemover
{
    public static Task<string> RemoveAsync(IReadOnlyList<Leftover> items, bool recycle, string appLabel, Action<string> status) => Task.Run(() =>
    {
        var backup = Path.Combine(AppPaths.Data, "Uninstall backups", $"{DateTime.Now:yyyy-MM-dd HHmmss} {Safe(appLabel)}");
        Directory.CreateDirectory(backup);
        var report = new StringBuilder();
        int n = 0;
        // Services and tasks first (they may hold files open), then registry, then files and folders.
        foreach (var item in items.OrderBy(i => i.Kind switch
                 {
                     LeftoverKind.Service => 0, LeftoverKind.Task => 1, LeftoverKind.RegistryValue => 2, LeftoverKind.RegistryKey => 3,
                     LeftoverKind.Shortcut => 4, LeftoverKind.File => 5, _ => 6,
                 }))
        {
            status($"Removing {++n} of {items.Count}…");
            string result;
            try { result = Remove(item, recycle, backup, n); }
            catch (Exception ex) { result = "Couldn't remove: " + ex.Message; }
            item.Result = result;
            report.AppendLine($"{result}\t{item.Display}");
        }
        File.WriteAllText(Path.Combine(backup, "removed.txt"), report.ToString());
        Log.Write($"Leftovers removed for {appLabel}: {items.Count} items, backup in {backup}");
        return backup;
    });

    private static string Remove(Leftover item, bool recycle, string backup, int n)
    {
        switch (item.Kind)
        {
            case LeftoverKind.Folder:
            case LeftoverKind.File:
            case LeftoverKind.Shortcut:
            {
                var path = item.Path!;
                if (Paths.IsProtected(path)) return "Skipped: protected folder";
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) return "Already gone";
                if (recycle && NativeFiles.Recycle(path)) return "Moved to Recycle Bin";
                if (isDir)
                {
                    int later = NativeFiles.DeleteTree(path);
                    return later > 0 ? $"Removed; {later} locked item{(later == 1 ? "" : "s")} go at the next restart" : "Deleted";
                }
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    return "Deleted";
                }
                catch
                {
                    return NativeFiles.DeleteAtRestart(path) ? "Goes at the next restart (in use)" : "Couldn't remove: in use";
                }
            }
            case LeftoverKind.RegistryKey:
            {
                if (LeftoverScanner.IsProtectedKey(item.Key!)) return "Skipped: protected key";
                Export(item.Hive, item.View, item.Key!, Path.Combine(backup, $"{n:000} key.reg"));
                using var root = RegistryKey.OpenBaseKey(item.Hive, item.View);
                using (var k = root.OpenSubKey(item.Key!))
                    if (k == null) return "Already gone";
                root.DeleteSubKeyTree(item.Key!, false);
                return "Deleted (backed up)";
            }
            case LeftoverKind.RegistryValue:
            {
                Export(item.Hive, item.View, item.Key!, Path.Combine(backup, $"{n:000} values.reg"));
                using var root = RegistryKey.OpenBaseKey(item.Hive, item.View);
                using var k = root.OpenSubKey(item.Key!, true);
                if (k?.GetValue(item.ValueName) == null) return "Already gone";
                k.DeleteValue(item.ValueName!, false);
                return "Deleted (backed up)";
            }
            case LeftoverKind.Service:
            {
                Export(Reg.Machine, RegistryView.Registry64, item.Key!, Path.Combine(backup, $"{n:000} service.reg"));
                var sc = Shell.Sys("sc.exe");
                Shell.Run(sc, $"stop \"{item.ServiceName}\"", 20_000);
                var (code, output) = Shell.Run(sc, $"delete \"{item.ServiceName}\"");
                return code == 0 ? "Deleted (backed up)" : "Couldn't remove: " + Shell.FirstLine(output);
            }
            case LeftoverKind.Task:
            {
                var tasks = Shell.Sys("schtasks.exe");
                var (_, xml) = Shell.Run(tasks, $"/Query /TN \"{item.TaskName}\" /XML ONE");
                File.WriteAllText(Path.Combine(backup, $"{n:000} task.xml"), xml, Encoding.Unicode);
                var (code, output) = Shell.Run(tasks, $"/Delete /TN \"{item.TaskName}\" /F");
                return code == 0 ? "Deleted (backed up)" : "Couldn't remove: " + Shell.FirstLine(output);
            }
        }
        return "Skipped";
    }

    /// <summary>Saves a key as a .reg file that can be double-clicked to put it back.</summary>
    private static void Export(RegistryHive hive, RegistryView view, string key, string file)
    {
        var args = $"export \"{LeftoverScanner.HiveName(hive)}\\{key}\" \"{file}\" /y" + (hive == RegistryHive.LocalMachine ? (view == RegistryView.Registry32 ? " /reg:32" : " /reg:64") : "");
        var (code, output) = Shell.Run(Shell.Sys("reg.exe"), args);
        if (code != 0) throw new InvalidOperationException("Backup failed, nothing was deleted: " + Shell.FirstLine(output));
    }

    private static string Safe(string name)
    {
        var s = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length > 60 ? s[..60] : s;
    }
}
