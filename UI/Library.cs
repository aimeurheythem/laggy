using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Laggy.Net;
using Microsoft.Win32;

namespace Laggy;

/// <summary>The colours of one game's card, taken from its art: the card's top and bottom, the pills, and the text.</summary>
public sealed record GamePalette(SolidColorBrush Top, SolidColorBrush Bottom, SolidColorBrush Soft, SolidColorBrush Pill,
    SolidColorBrush Deep, SolidColorBrush End, SolidColorBrush Ink, SolidColorBrush Mute)
{
    /// <summary>Eight hex colours in the order of the record.</summary>
    public static GamePalette Of(string hex)
    {
        var c = hex.Split(' ').Select(h => Theme.B("#" + h)).ToArray();
        return new(c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7]);
    }

    /// <summary>A light card with dark pills, all in the art's main hue, for games without a hand-picked palette.</summary>
    public static GamePalette From(Color main)
    {
        var (h, s, _) = Hsl(main);
        s = Math.Min(s, 0.6);
        SolidColorBrush B(double sat, double light) => Frozen(FromHsl(h, sat, light));
        return new(B(s * 0.7, 0.81), B(s * 0.6, 0.78), B(s * 0.6, 0.47), B(s * 0.75, 0.35), B(s * 0.75, 0.26), B(s * 0.75, 0.17), B(s * 0.5, 0.11), B(s * 0.4, 0.31));
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    internal static (double H, double S, double L) Hsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 0.001) return (0, 0, l);
        double s = d / (1 - Math.Abs(2 * l - 1));
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return ((h * 60 + 360) % 360, s, l);
    }

    internal static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = ((int)(h / 60) % 6) switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>One game of My Games with everything its card shows. Every number is read from Steam or measured by Laggy; null when there is none.</summary>
public sealed class Game
{
    public required string Exe { get; init; }
    public required string Name { get; init; }
    public int? AppId { get; init; }
    public bool Installed { get; init; }
    public required GamePalette Palette { get; init; }
    /// <summary>The id in the network config ("efootball", "cs2"), or null for a game Laggy doesn't measure.</summary>
    public string? NetId { get; init; }
    public double? Hours { get; init; }
    public DateTime? LastPlayed { get; init; }
    public double? Ping { get; init; }
    public string? City { get; init; }
    public double? Fps { get; init; }
    public required Brush AvatarBrush { get; init; }
    /// <summary>The picture on the small card, already cut to its shape; null when Steam has no art for the game.</summary>
    public BitmapSource? Small { get; init; }
    internal GameLook Look { get; init; } = GameLook.Default;

    /// <summary>eFootball is the game with the whole session boost (<see cref="GameLaunch"/>).</summary>
    public bool HasSession => NetId == "efootball" && GameLaunch.Game != null;

    public bool Matches(string text) =>
        Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || Path.GetFileNameWithoutExtension(Exe).Contains(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>"1,893 h played", or when it was last played.</summary>
    public string Played =>
        Hours is >= 1 ? $"{Hours:#,0} h played" : LastPlayed is { } d ? "Played " + d.ToString("d MMM") : !Installed ? "File not found" : AppId == null ? "Not from Steam" : "Not played yet";

    /// <summary>"33 ms to Madrid" from the last measured match, otherwise how long ago the game was played.</summary>
    public string Line
    {
        get
        {
            if (Ping is { } ms) return City != null ? $"{ms:0} ms to {City}" : $"{ms:0} ms in your last match";
            if (LastPlayed is not { } d) return AppId == null ? "Not measured yet" : "Ready for a first match"; // only Steam says when a game was played
            int days = (int)(DateTime.Today - d.Date).TotalDays;
            return days <= 0 ? "Played today" : days == 1 ? "Played yesterday" : $"{days} days since you played";
        }
    }
}

/// <summary>Matches of one game on one server on one day.</summary>
public sealed record HistoryRow(string GameId, string GameName, string? Country, string Place, int Matches, double? Ping, DateTime Day);

/// <summary>The FPS Laggy measured in the last recorded match of a game.</summary>
public sealed record FpsSession(string GameName, double Fps, double? Low, double[] Points);

/// <summary>
/// The games behind Home and Game Booster: names, art and hours from the player's own Steam files, pings and FPS from
/// Laggy's own match records. Read on a background thread; <see cref="Changed"/> is raised on the UI thread.
/// </summary>
public static class Library
{
    public static IReadOnlyList<Game> Games { get; private set; } = [];
    public static IReadOnlyList<HistoryRow> History { get; private set; } = [];
    public static FpsSession? LastFps { get; private set; }
    public static Game? Selected { get; private set; }
    /// <summary>True once the games were read for the first time.</summary>
    public static bool Loaded { get; private set; }

    /// <summary>The list, the chosen game, its boost, its pin or its state changed.</summary>
    public static event Action? Changed;

    private static AppSettings S => AppSettings.Current;
    private static int _version;
    private static DateTime _readAt;
    private static HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private static string? _starting;
    private static bool _session;
    private static DateTime _stopFrom; // just after a start, a click on the same button doesn't stop the game: it may be a double click

    // ---------------------------------------------------------------- choices

    /// <summary>The Boosted / Normal choice at the top of the window. Choosing again sets every game to it.</summary>
    public static bool NormalLaunch
    {
        get => S.NormalLaunch;
        set
        {
            S.NormalLaunch = value;
            S.BoostFlipped = [];
            S.Save();
            Changed?.Invoke();
        }
    }

    /// <summary>Whether this game starts with the boost: the choice for all games, unless its own bolt was clicked.</summary>
    public static bool Boosted(Game game) => !S.NormalLaunch ^ S.BoostFlipped.Contains(game.Exe, StringComparer.OrdinalIgnoreCase);

    public static void FlipBoost(Game game)
    {
        S.BoostFlipped = Toggle(S.BoostFlipped, game.Exe);
        S.Save();
        Changed?.Invoke();
    }

    public static bool Pinned(Game game) => S.PinnedGames.Contains(game.Exe, StringComparer.OrdinalIgnoreCase);

    public static void FlipPin(Game game)
    {
        S.PinnedGames = Toggle(S.PinnedGames, game.Exe);
        S.Save();
        Games = Sorted(Games);
        Changed?.Invoke();
    }

    private static List<string> Toggle(List<string> list, string exe) =>
        list.Contains(exe, StringComparer.OrdinalIgnoreCase) ? list.Where(e => !e.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList() : [.. list, exe];

    public static void Select(Game game)
    {
        Selected = game;
        Changed?.Invoke();
    }

    /// <summary>Pinned games first, then the ones played last.</summary>
    private static List<Game> Sorted(IEnumerable<Game> games) =>
        games.OrderByDescending(Pinned).ThenByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    // ---------------------------------------------------------------- starting a game

    public static bool Running(Game game) => _running.Contains(Path.GetFileNameWithoutExtension(game.Exe));
    public static bool Starting(Game game) => game.Exe.Equals(_starting, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Starts a game. Boosted: eFootball gets its session (<see cref="GameLaunch"/>); any other game gets Laggy's memory
    /// boost first. Normal: only the start. Games open through explorer.exe, so they never run as administrator.
    /// </summary>
    public static async Task PlayAsync(Game game)
    {
        if (_starting != null || !game.Installed) return;
        bool boosted = Boosted(game) && !TweakEngine.ReadOnly;
        if (game.HasSession && (GameLaunch.Active || (boosted && GameLaunch.Blocked == null)))
        {
            if (GameLaunch.Active)
            {
                if (DateTime.Now >= _stopFrom) await GameLaunch.StopAsync();
            }
            else await GameLaunch.LaunchAsync();
            return;
        }
        _starting = game.Exe;
        Changed?.Invoke();
        try
        {
            if (boosted) await PcHealth.BoostAsync();
            var target = game.AppId is { } id ? $"steam://rungameid/{id}" : $"\"{game.Exe}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = false })?.Dispose();
            Log.Write($"Play: starting {game.Name} ({(boosted ? "boosted" : "normal")})");
            await Task.Delay(8000); // Steam takes a few seconds; until then the button shows it was pressed
        }
        catch (Exception ex)
        {
            Log.Write("Play failed: " + ex.Message);
            Dialog.Info("Couldn't start the game", ex.Message);
        }
        finally
        {
            _starting = null;
            await CheckRunningAsync();
            Changed?.Invoke();
        }
    }

    /// <summary>One look at the running programs' names, off the UI thread.</summary>
    public static async Task CheckRunningAsync()
    {
        var names = Games.Select(g => Path.GetFileNameWithoutExtension(g.Exe)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = await Task.Run(() =>
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
                using (p)
                    if (names.Contains(p.ProcessName)) found.Add(p.ProcessName);
            return found;
        });
        if (now.SetEquals(_running)) return;
        _running = now;
        Changed?.Invoke();
    }

    /// <summary>For the eFootball session, whose state lives in <see cref="GameLaunch"/>.</summary>
    internal static void SessionChanged()
    {
        if (!_session && GameLaunch.Active) _stopFrom = DateTime.Now.AddSeconds(1.2);
        _session = GameLaunch.Active;
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- reading

    /// <summary>Reads again when the last read is older than half a minute (a match may have ended since).</summary>
    public static void Refresh()
    {
        if (!Loaded && _reading is { IsCompleted: false }) return;
        if (!Loaded || DateTime.Now - _readAt > TimeSpan.FromSeconds(30)) Reload();
    }

    private static Task<(List<Game>, List<HistoryRow>, FpsSession?)>? _reading;
    private static string? _signature;

    /// <summary>Starts the first read, for a window that is about to be built.</summary>
    public static void Preload()
    {
        if (!Loaded && _reading == null) Reload();
    }

    /// <summary>Waits a moment for the first read, so the window doesn't open empty and fill up later.</summary>
    public static void WaitForFirst(TimeSpan limit)
    {
        if (Loaded || _reading is not { } read) return;
        try
        {
            if (read.Wait(limit)) Take(read.Result, null);
        }
        catch (AggregateException) { } // Reload writes it to the log
    }

    /// <summary>Puts what was read on screen. Nothing is drawn again when it is all the same as before.</summary>
    private static void Take((List<Game> Games, List<HistoryRow> History, FpsSession? Fps) read, string? select)
    {
        var signature = string.Join('\n', read.Games.Select(g => $"{g.Exe}|{g.Name}|{g.Installed}|{g.Hours}|{g.LastPlayed}|{g.Ping}|{g.City}|{g.Fps}|{g.Small != null}")
            .Concat(read.History.Select(h => h.ToString())).Append($"{read.Fps?.GameName}|{read.Fps?.Fps}|{read.Fps?.Low}|{DateTime.Today:d}"));
        if (Loaded && select == null && signature == _signature) return;
        _signature = signature;
        Games = Sorted(read.Games);
        History = read.History;
        LastFps = read.Fps;
        var chosen = select ?? Selected?.Exe;
        Selected = Games.FirstOrDefault(g => g.Exe.Equals(chosen, StringComparison.OrdinalIgnoreCase))
            ?? Games.FirstOrDefault(g => g.HasSession) ?? Games.FirstOrDefault();
        Loaded = true;
        Changed?.Invoke();
    }

    /// <param name="select">The exe of the game to show big afterwards (one just added).</param>
    public static async void Reload(string? select = null)
    {
        int version = ++_version;
        _readAt = DateTime.Now;
        var exes = S.Games.ToList();
        try
        {
            var reading = _reading = Task.Run(() => Read(exes));
            var read = await reading;
            if (version != _version) return; // a newer read is on its way
            Take(read, select);
            _ = Application.Current.Dispatcher.InvokeAsync(() => StartClock.Mark("games shown", last: true), System.Windows.Threading.DispatcherPriority.ContextIdle);
            await CheckRunningAsync();
        }
        catch (Exception ex) { Log.Write("Library: " + ex.Message); }
    }

    private static (List<Game>, List<HistoryRow>, FpsSession?) Read(List<string> exes)
    {
        var defs = NetServices.Config.Games;
        // Side by side: the match files, the FPS reports and Steam's hours don't need each other.
        var reports = Task.Run(() => defs.Select(d => (d.Id, Fps: FpsReports.Latest(d.Id, ShortName(null, d.Name)))).Where(f => f.Fps != null).ToDictionary(f => f.Id, f => f.Fps!));
        var hours = Task.Run(SteamPlay);
        var sessions = new SessionStore().All().Sessions;
        var steam = hours.Result;
        var fps = reports.Result;

        var games = exes.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(Of).ToList();
        StartClock.Mark("games read");
        Game Of(string exe)
        {
            var (id, steamName) = SteamApp(exe);
            var def = defs.FirstOrDefault(d => d.Exes.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase));
            var last = def == null ? null : sessions.FirstOrDefault(s => s.GameId == def.Id && ServerPing(s) != null);
            var play = id is { } i && steam.TryGetValue(i, out var p) ? p : default;
            var look = GameLook.Of(id);
            var art = ArtOf(exe, id, look);
            return new Game
            {
                Exe = exe,
                Name = ShortName(id, steamName ?? ProductName(exe)),
                AppId = id,
                Installed = File.Exists(exe),
                NetId = def?.Id,
                Look = look,
                Palette = art.Palette,
                Hours = play.Minutes / 60.0,
                LastPlayed = play.Last ?? sessions.FirstOrDefault(s => s.GameId == def?.Id)?.Start,
                Ping = last == null ? null : ServerPing(last),
                City = last == null ? null : Place(last.ServerPlace).City,
                Fps = def != null && fps.TryGetValue(def.Id, out var g) ? g.Fps : null,
                AvatarBrush = art.Avatar,
                Small = art.Small,
            };
        }

        var history = sessions
            .GroupBy(s => (s.Start.Date, s.GameId, s.ServerPlace))
            .Select(g => new HistoryRow(g.Key.GameId, ShortName(null, g.First().Game), Place(g.Key.ServerPlace).Country,
                g.Key.ServerPlace ?? g.First().Path ?? "Unknown server", g.Count(),
                g.Select(ServerPing).OfType<double>().DefaultIfEmpty(double.NaN).Average() is var ms && !double.IsNaN(ms) ? ms : null, g.Key.Date))
            .ToList();
        return (games, history, fps.Count == 0 ? null : fps.GetValueOrDefault(sessions.FirstOrDefault(s => fps.ContainsKey(s.GameId))?.GameId ?? "") ?? fps.Values.First());
    }

    private sealed record Art(GamePalette Palette, Brush Avatar, BitmapSource? Small);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Art> Arts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A game's colours and pictures, cut once per run. A game without Steam art is looked at again: Steam may have fetched it since.</summary>
    private static Art ArtOf(string exe, int? id, GameLook look)
    {
        if (Arts.TryGetValue(exe, out var known)) return known;
        var capsule = id is { } a ? GameArt.Capsule(a) : null;
        var hero = id is { } b ? GameArt.Hero(b) : null;
        var icon = capsule == null && hero == null ? IconOf(exe) : null;
        var art = new Art(look.Palette ?? GamePalette.From(Main(capsule ?? hero ?? icon)), look.Avatar(capsule, hero, icon), look.SmallArt(capsule, hero));
        if (capsule != null && hero != null) Arts[exe] = art;
        return art;
    }

    /// <summary>The typical ping to the machine the match ran on, or null when it didn't answer.</summary>
    internal static double? ServerPing(MatchSession s) =>
        s.Targets.FirstOrDefault(t => t.Address == s.Server) is { Stats.Answered: true } t ? t.Stats.Median : null;

    /// <summary>"Madrid, ES (Google LLC)" is the city Madrid in the country ES.</summary>
    internal static (string? City, string? Country) Place(string? place) =>
        place != null && Regex.Match(place, @"^\s*([^,(]*),\s*(?:[^,(]*,\s*)?([A-Z]{2})\b") is { Success: true } m
            ? (m.Groups[1].Value.Trim() is { Length: > 0 } city ? city : null, m.Groups[2].Value) : (null, null);

    /// <summary>The flag of a two-letter country code, or null when there is no picture for it.</summary>
    internal static ImageSource? Flag(string? country)
    {
        if (country is not { Length: 2 }) return null;
        try
        {
            var image = new BitmapImage(new Uri($"pack://application:,,,/Laggy;component/Assets/Flags/{country.ToLowerInvariant()}.png"));
            image.Freeze();
            return image;
        }
        catch (IOException) { return null; }
    }

    private static readonly Dictionary<int, string> Short = new()
    {
        [1665460] = "eFootball", [730] = "CS2", [2483190] = "Forza 6", [4262460] = "Rob Run", [578080] = "PUBG",
        [1659040] = "Hitman", [1938090] = "COD", [814380] = "Sekiro",
    };

    private static string ShortName(int? id, string name) =>
        id is { } i && Short.TryGetValue(i, out var s) ? s : name == "Counter-Strike 2" ? "CS2" : GameScanner.Clean(name);

    /// <summary>The short name of a recorded match's game.</summary>
    internal static string NameOf(MatchSession s) => ShortName(null, s.Game);

    internal static string ProductName(string exe)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            var name = !string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName : info.FileDescription;
            if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { }
        // No name in the file: "FallGuys\FallGuys_client_game.exe" is Fall Guys, after its folder.
        var file = Path.GetFileNameWithoutExtension(exe);
        var folder = Path.GetFileName(Path.GetDirectoryName(exe)) ?? "";
        return folder.Length > 2 && file.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? Regex.Replace(folder, "(?<=[a-z])(?=[A-Z])", " ") : file;
    }

    internal static BitmapSource? IconOf(string exe)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractIcon(exe, 0, 256) ?? System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if (icon == null) return null;
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>The picture's average colour, leaning on its colourful pixels.</summary>
    private static Color Main(BitmapSource? image)
    {
        if (image == null) return Color.FromRgb(0x7A, 0x6C, 0xC8);
        var small = new FormatConvertedBitmap(new TransformedBitmap(image, new ScaleTransform(24.0 / image.PixelWidth, 24.0 / image.PixelHeight)), PixelFormats.Bgra32, null, 0);
        var px = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(px, small.PixelWidth * 4, 0);
        double r = 0, g = 0, b = 0, sum = 0.001;
        for (int i = 0; i < px.Length; i += 4)
        {
            double max = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])), min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
            double w = (max - min + 4) * px[i + 3];
            b += px[i] * w;
            g += px[i + 1] * w;
            r += px[i + 2] * w;
            sum += w;
        }
        return Color.FromRgb((byte)(r / sum), (byte)(g / sum), (byte)(b / sum));
    }

    // ---------------------------------------------------------------- Steam's own files

    /// <summary>The Steam app id and name of a game in ...\steamapps\common\Folder\..., from the library's appmanifest files.</summary>
    internal static (int? Id, string? Name) SteamApp(string exe)
    {
        int at = exe.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return default;
        var apps = exe[..(at + @"\steamapps".Length)];
        var folder = exe[(at + @"\steamapps\common\".Length)..].Split('\\')[0];
        try
        {
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var (name, dir) = GameScanner.Manifest(File.ReadAllText(acf));
                if (folder.Equals(dir, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(Path.GetFileNameWithoutExtension(acf)["appmanifest_".Length..], out var id)) return (id, name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return default;
    }

    /// <summary>Hours and the last day played of every Steam game, from the account that played last on this PC.</summary>
    private static Dictionary<int, (int? Minutes, DateTime? Last)> SteamPlay()
    {
        var best = new Dictionary<int, (int? Minutes, DateTime? Last)>();
        try
        {
            if (GameArt.SteamFolder() is not { } steam || Path.Combine(steam, "userdata") is var users && !Directory.Exists(users)) return best;
            var newest = DateTime.MinValue;
            foreach (var user in Directory.EnumerateDirectories(users))
            {
                var file = Path.Combine(user, "config", "localconfig.vdf");
                if (!File.Exists(file)) continue;
                var games = PlayTimes(File.ReadAllText(file));
                var last = games.Values.Select(g => g.Last ?? DateTime.MinValue).DefaultIfEmpty(DateTime.MinValue).Max();
                if (last <= newest) continue;
                newest = last;
                best = games;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Steam hours: " + ex.Message); }
        return best;
    }

    /// <summary>Playtime (minutes) and last start per app id in a localconfig.vdf.</summary>
    internal static Dictionary<int, (int? Minutes, DateTime? Last)> PlayTimes(string vdf)
    {
        var found = new Dictionary<int, (int?, DateTime?)>();
        foreach (Match m in Regex.Matches(vdf, "\"(\\d{1,10})\"\\s*\\{([^{}]*\"LastPlayed\"[^{}]*)"))
        {
            if (!int.TryParse(m.Groups[1].Value, out var id)) continue;
            string? Value(string key) => Regex.Match(m.Groups[2].Value, $"\"{key}\"\\s+\"(\\d+)\"") is { Success: true } v ? v.Groups[1].Value : null;
            DateTime? last = long.TryParse(Value("LastPlayed"), out var unix) && unix > 86400 * 365 ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : null;
            found[id] = (int.TryParse(Value("Playtime"), out var min) ? min : null, last);
        }
        return found;
    }
}

/// <summary>FPS from the match reports. A report can be a few MB, so each game's newest one is read once and remembered.</summary>
internal static class FpsReports
{
    private static readonly Dictionary<string, (string File, DateTime Written, FpsSession? Session)> Cache = [];

    public static FpsSession? Latest(string gameId, string name)
    {
        try
        {
            var files = Directory.GetFiles(NetPaths.Reports, $"*-{PowerShellQosStore.Safe(gameId)}.json").OrderByDescending(f => f).Take(5).ToList();
            if (files.Count == 0) return null;
            var written = File.GetLastWriteTimeUtc(files[0]);
            lock (Cache)
                if (Cache.TryGetValue(gameId, out var c) && c.File == files[0] && c.Written == written) return c.Session;
            var session = files.Select(f => Of(NetJson.Read<MatchReport>(f), name)).FirstOrDefault(s => s != null);
            lock (Cache) Cache[gameId] = (files[0], written, session);
            return session;
        }
        catch (IOException) { return null; }
    }

    /// <summary>The last match with at least half a minute of FPS: the typical FPS, the typical 1% low and the line to draw.</summary>
    internal static FpsSession? Of(MatchReport? report, string name)
    {
        var match = report?.Matches.LastOrDefault(m => m.Seconds.Count(s => s.Fps is > 0) >= 30);
        if (match == null) return null;
        var fps = match.Seconds.Select(s => s.Fps).OfType<double>().Where(f => f > 0).ToList();
        var low = match.Seconds.Select(s => s.Low1Fps).OfType<double>().Where(f => f > 0).Order().ToList();
        int n = Math.Min(44, fps.Count);
        var points = Enumerable.Range(0, n).Select(i => fps.Skip(i * fps.Count / n).Take(Math.Max(1, fps.Count / n)).Average()).ToArray();
        return new FpsSession(name, Stats.Percentile(fps.Order().ToList(), 50), low.Count == 0 ? null : Stats.Percentile(low, 50), points);
    }
}
