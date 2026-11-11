using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32;

namespace Laggy;

/// <summary>An installed program or Store app, as listed by Windows.</summary>
public sealed class InstalledApp : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private long _size;
    private bool _selected;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public string? DisplayIcon { get; init; }
    public string? MsiCode { get; init; }
    public bool IsMsi { get; init; }

    // Where the uninstall entry lives.
    public RegistryHive Hive { get; init; }
    public RegistryView View { get; init; }
    public string? KeyName { get; init; }

    public bool SystemComponent { get; init; }
    public bool IsUpdate { get; init; }

    // Store apps.
    public bool IsStore { get; init; }
    public string? PackageFullName { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? PackageName { get; init; }
    public bool IsFramework { get; init; }
    public bool NonRemovable { get; init; }
    public bool IsWindowsPackage { get; init; }
    public string? LogoFile { get; init; }

    /// <summary>A preinstalled extra Windows ships (News, Solitaire, Candy Crush...).</summary>
    public bool IsExtra { get; init; }

    public bool IsHidden => SystemComponent || IsUpdate || IsFramework || IsWindowsPackage;
    public bool CanUninstall => !NonRemovable;
    public bool HasUninstaller => IsStore || !string.IsNullOrWhiteSpace(UninstallString) || MsiCode != null;
    public string? KeyPath => KeyName == null ? null : InstalledApps.UninstallRoot + "\\" + KeyName;

    public string KindText =>
        IsStore ? (NonRemovable ? "Part of Windows" : IsFramework ? "App framework" : IsWindowsPackage ? "Windows app" : IsExtra ? "Preinstalled" : "Store app")
        : IsUpdate ? "Update" : SystemComponent ? "System component" : "";

    public bool HasKind => KindText.Length > 0;
    public string DateText => InstallDate?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "";

    public string SearchText => (Name + " " + Publisher + " " + PackageName).ToLowerInvariant();

    public long Size
    {
        get => _size;
        set { _size = value; Raise(); Raise(nameof(SizeText)); }
    }

    public string SizeText => Ui.Size(_size);

    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; Raise(); Raise(nameof(HasIcon)); }
    }

    public bool HasIcon => _icon != null;

    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Raise(); SelectionChanged?.Invoke(); }
    }

    /// <summary>Raised when any app's check box changes.</summary>
    public static event Action? SelectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Reads every installed app: classic programs (all users and this user, 64- and 32-bit) and Store apps.</summary>
internal static class InstalledApps
{
    public const string UninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static async Task<List<InstalledApp>> LoadAsync()
    {
        var programs = Task.Run(Programs);
        var store = Task.Run(StoreApps);
        await Task.WhenAll(programs, store);
        return programs.Result.Concat(store.Result).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool StillInstalled(InstalledApp app)
    {
        if (app.IsStore)
        {
            var (_, output) = Shell.PowerShell($"(Get-AppxPackage -AllUsers | Where-Object PackageFullName -eq {Shell.Quote(app.PackageFullName ?? "")} | Measure-Object).Count");
            return int.TryParse(output.Trim(), out var count) && count > 0;
        }
        if (app.KeyPath == null) return false;
        try
        {
            using var root = RegistryKey.OpenBaseKey(app.Hive, app.View);
            using var k = root.OpenSubKey(app.KeyPath);
            return k != null;
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- classic programs

    private static List<InstalledApp> Programs()
    {
        var list = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        (RegistryHive, RegistryView)[] places = [(Reg.Machine, RegistryView.Registry64), (Reg.Machine, RegistryView.Registry32), (Reg.User, RegistryView.Registry64)];
        foreach (var (hive, view) in places)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(UninstallRoot);
                if (key == null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    try
                    {
                        using var k = key.OpenSubKey(sub);
                        var app = k == null ? null : Read(k, sub, hive, view);
                        if (app != null && seen.Add(app.Name + "|" + app.Version + "|" + app.UninstallString)) list.Add(app);
                    }
                    catch { }
                }
            }
            catch { }
        }
        return list;
    }

    private static InstalledApp? Read(RegistryKey k, string sub, RegistryHive hive, RegistryView view)
    {
        var name = (k.GetValue("DisplayName") as string)?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        string? S(string n) => (k.GetValue(n) as string)?.Trim() is { Length: > 0 } v ? v : null;

        var release = S("ReleaseType") ?? "";
        bool msi = k.GetValue("WindowsInstaller") is int w && w == 1;
        var uninstall = S("UninstallString");
        var location = Paths.Clean(S("InstallLocation"));
        if (location.Length == 0 || !Directory.Exists(location) || Paths.IsProtected(location))
            location = Derive(S("DisplayIcon"), uninstall) ?? "";

        DateTime? date = null;
        if (S("InstallDate") is { } d && DateTime.TryParseExact(d, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) date = parsed;

        return new InstalledApp
        {
            Id = $"reg:{hive}:{view}:{sub}",
            Name = name,
            Publisher = S("Publisher") ?? "",
            Version = S("DisplayVersion") ?? "",
            InstallDate = date,
            InstallLocation = location.Length > 0 ? location : null,
            UninstallString = uninstall,
            QuietUninstallString = S("QuietUninstallString"),
            DisplayIcon = S("DisplayIcon"),
            IsMsi = msi,
            MsiCode = Regex.IsMatch(sub, @"^\{[0-9A-Fa-f\-]{36}\}$") ? sub : null,
            Hive = hive,
            View = view,
            KeyName = sub,
            SystemComponent = k.GetValue("SystemComponent") is int s && s == 1,
            IsUpdate = k.GetValue("ParentKeyName") != null || release is "Update" or "Hotfix" or "Security Update" or "Service Pack",
            Size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0,
        };
    }

    /// <summary>The program folder, guessed from the icon or uninstaller location when Windows doesn't record it.</summary>
    private static string? Derive(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            var text = Environment.ExpandEnvironmentVariables(c.Trim());
            string file;
            if (text.StartsWith('"')) file = text[1..Math.Max(1, text.IndexOf('"', 1))];
            else
            {
                int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                file = exe > 0 ? text[..(exe + 4)] : text.Split(',')[0];
            }
            if (file.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = Paths.Clean(Path.GetDirectoryName(file));
            if (dir.Length == 0 || !Directory.Exists(dir) || Paths.IsProtected(dir)) continue;
            if (dir.Contains("Package Cache", StringComparison.OrdinalIgnoreCase) || dir.Contains(@"\Temp", StringComparison.OrdinalIgnoreCase)
                || dir.Contains(@"\Installer", StringComparison.OrdinalIgnoreCase)) continue;
            return dir;
        }
        return null;
    }

    // ---------------------------------------------------------------- Store apps

    private static List<InstalledApp> StoreApps()
    {
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            $p = Get-AppxPackage -AllUsers
            if (-not $p) { $p = Get-AppxPackage }
            $names = @{}
            foreach ($s in Get-StartApps) { if ($s.AppID -match '^([^!]+)!') { if (-not $names.ContainsKey($matches[1])) { $names[$matches[1]] = $s.Name } } }
            @($p | Where-Object { -not $_.IsResourcePackage } | ForEach-Object {
              [pscustomobject]@{ N = $_.Name; F = $_.PackageFullName; P = $_.PackageFamilyName; V = [string]$_.Version; L = $_.InstallLocation;
                Fw = [bool]$_.IsFramework; Nr = [bool]$_.NonRemovable; S = [string]$_.SignatureKind; Pub = $_.Publisher; D = $names[$_.PackageFamilyName] }
            }) | ConvertTo-Json -Compress
            """;
        var list = new List<InstalledApp>();
        var (_, output) = Shell.PowerShell(script);
        int start = output.IndexOfAny(['[', '{']);
        if (start < 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(output[start..]);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in items)
            {
                string? G(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool Bo(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                var full = G("F");
                if (full == null || !seen.Add(full)) continue;
                var pkg = G("N") ?? full;
                var location = G("L");
                var (manifestName, manifestPublisher, logo) = Manifest(location);
                var signature = G("S") ?? "";
                list.Add(new InstalledApp
                {
                    Id = "appx:" + full,
                    Name = G("D") ?? manifestName ?? Pretty(pkg),
                    Publisher = manifestPublisher ?? PublisherName(G("Pub")),
                    Version = G("V") ?? "",
                    InstallLocation = location,
                    IsStore = true,
                    PackageFullName = full,
                    PackageFamilyName = G("P"),
                    PackageName = pkg,
                    IsFramework = Bo("Fw"),
                    NonRemovable = Bo("Nr"),
                    IsWindowsPackage = signature.Equals("System", StringComparison.OrdinalIgnoreCase),
                    IsExtra = Debloat.IsKnownExtra(pkg),
                    LogoFile = logo,
                });
            }
        }
        catch (Exception ex) { Log.Write("Store app list: " + ex.Message); }
        return list;
    }

    private static (string? Name, string? Publisher, string? Logo) Manifest(string? location)
    {
        if (string.IsNullOrEmpty(location)) return (null, null, null);
        try
        {
            var file = Path.Combine(location, "AppxManifest.xml");
            if (!File.Exists(file)) return (null, null, null);
            var xml = File.ReadAllText(file);
            string? Tag(string tag)
            {
                var m = Regex.Match(xml, $@"<{tag}>\s*([^<]+?)\s*</{tag}>");
                return m.Success && !m.Groups[1].Value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? m.Groups[1].Value : null;
            }
            var logo = Regex.Match(xml, @"<Logo>\s*([^<]+?)\s*</Logo>");
            return (Tag("DisplayName"), Tag("PublisherDisplayName"), logo.Success ? FindLogo(location, logo.Groups[1].Value) : null);
        }
        catch { return (null, null, null); }
    }

    /// <summary>Store logos are saved per scale ("StoreLogo.scale-100.png"); pick the closest to 100%.</summary>
    private static string? FindLogo(string location, string relative)
    {
        var path = Path.Combine(location, relative);
        if (File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return null;
        var stem = Path.GetFileNameWithoutExtension(path);
        var files = Directory.GetFiles(dir, stem + ".*" + Path.GetExtension(path));
        return files.OrderBy(f => f.Contains("scale-100") ? 0 : f.Contains("targetsize-32") ? 1 : f.Contains("scale-125") ? 2 : 3).FirstOrDefault();
    }

    private static string PublisherName(string? subject)
    {
        if (string.IsNullOrEmpty(subject)) return "";
        var m = Regex.Match(subject, @"CN=([^,]+)");
        return m.Success ? m.Groups[1].Value.Trim('"') : subject;
    }

    /// <summary>"Microsoft.WindowsCalculator" becomes "Windows Calculator".</summary>
    private static string Pretty(string package)
    {
        var name = package;
        foreach (var prefix in new[] { "Microsoft.Windows.", "Microsoft.", "Windows." })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { name = name[prefix.Length..]; break; }
        name = name.Replace('.', ' ').Replace('_', ' ');
        name = Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        return name.Trim();
    }

    // ---------------------------------------------------------------- icons and sizes, after the list is shown

    public static void FillDetails(IReadOnlyList<InstalledApp> apps, System.Windows.Threading.Dispatcher ui, CancellationToken stop)
    {
        Task.Run(() =>
        {
            foreach (var app in apps)
            {
                if (stop.IsCancellationRequested) return;
                var icon = app.IsStore ? (app.LogoFile != null ? NativeFiles.Picture(app.LogoFile) : null) : NativeFiles.Icon(app.DisplayIcon);
                if (icon != null) ui.InvokeAsync(() => app.Icon = icon);
            }
            foreach (var app in apps)
            {
                if (stop.IsCancellationRequested) return;
                if (app.Size > 0 || app.InstallLocation == null || !Directory.Exists(app.InstallLocation) || Paths.IsProtected(app.InstallLocation)) continue;
                var size = NativeFiles.FolderSize(app.InstallLocation, 50_000);
                if (size > 0) ui.InvokeAsync(() => app.Size = size);
            }
        }, stop);
    }
}
