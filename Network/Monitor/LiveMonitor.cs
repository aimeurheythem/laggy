using System.Diagnostics;
using System.Net;
using System.Text.Json.Serialization;

namespace Laggy.Net;

/// <summary>A target pinged once per second during a match.</summary>
public sealed class LiveTarget(string name, IPAddress address)
{
    public string Name { get; set; } = name;
    public IPAddress Address { get; } = address;
    public RollingStats History { get; } = new();
    public List<double?> All { get; } = [];
    /// <summary>The last two minutes for the graph: seconds since the match started, and the reply (null = lost).</summary>
    public Queue<(double T, double? Ms)> Recent { get; } = new();
    public double? Last { get; set; }
    public bool Tcp { get; set; }
    public int Port { get; set; } = 443;
}

/// <summary>A copy of one live target for display.</summary>
public sealed record TargetView(string Name, IPAddress Address, bool Tcp, double? Last, List<(double T, double? Ms)> Recent, List<double?> All);

/// <summary>The game's real packets with the server this match: current rates, typical rate, and every stall (a long gap with no packets arriving).</summary>
public sealed record PacketView(double InPerSec, double OutPerSec, double MedianInPerSec, double LongestGapMs, IReadOnlyList<(DateTime At, double GapMs)> Stalls);

public sealed class SessionTarget
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public PingStats Stats { get; set; } = PingStats.None;
}

/// <summary>One match: when, which server, ping per target, and every spike with its likely cause.</summary>
public sealed class MatchSession
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public int Hour { get; set; }
    public string TimeOfDay { get; set; } = "";
    public string Game { get; set; } = "";
    public string GameId { get; set; } = "";
    public string? Server { get; set; }
    public string? ServerPlace { get; set; }
    /// <summary>What the other end was: "Game server", "Opponent (peer to peer)" or "Relay (...)". Null in older sessions.</summary>
    public string? Path { get; set; }
    /// <summary>True when the match ran over TCP (a TCP relay), not UDP.</summary>
    public bool Tcp { get; set; }
    /// <summary>How often the match's stream moved to another address (peer to peer falling back to a relay, say).</summary>
    public int Switches { get; set; }
    /// <summary>The adapter the server was reached through, at match start.</summary>
    public string? RouteVia { get; set; }
    /// <summary>True when that adapter was a VPN or tunnel (Mudfish and the like), not the normal connection.</summary>
    public bool Tunnel { get; set; }
    public List<SessionTarget> Targets { get; set; } = [];
    public List<Spike> Spikes { get; set; } = [];
    /// <summary>Game packets from the server: typical rate, stalls (long gaps with nothing arriving), longest gap. Null when not measured.</summary>
    public double? PacketsPerSecond { get; set; }
    public int Stalls { get; set; }
    public double? LongestGapMs { get; set; }
    [JsonIgnore] public string? File { get; set; }
    [JsonIgnore] public TimeSpan Length => End - Start;
    public int Count(SpikeCause c) => Spikes.Count(s => s.Cause == c);
}

internal sealed class SessionStore
{
    public void Save(MatchSession s)
    {
        var name = $"{s.Start:yyyyMMdd-HHmmss}-{PowerShellQosStore.Safe(s.GameId)}.json";
        NetJson.Write(Path.Combine(NetPaths.Sessions, name), s);
        s.File = name;
    }

    /// <summary>Files already read. A saved match never changes, so each one is read once per run.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, MatchSession? Session)> Seen = new(StringComparer.OrdinalIgnoreCase);

    public List<MatchSession> List(int max = 50) => Read(max).Sessions;

    /// <summary>Every saved match, newest first, and how many files are too damaged to read.</summary>
    public (List<MatchSession> Sessions, int Damaged) All() => Read(int.MaxValue);

    private static (List<MatchSession> Sessions, int Damaged) Read(int max)
    {
        var list = new List<MatchSession>();
        int damaged = 0;
        try
        {
            var files = Directory.GetFiles(NetPaths.Sessions, "*.json").OrderByDescending(p => p).Take(max).ToList();
            foreach (var session in files.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(One))
                if (session != null) list.Add(session);
                else damaged++;
        }
        catch (Exception ex) when (ex is IOException or AggregateException) { }
        return (list, damaged);

        static MatchSession? One(string path)
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (Seen.TryGetValue(path, out var known) && known.Written == written) return known.Session;
            var s = NetJson.Read<MatchSession>(path);
            if (s != null) s.File = Path.GetFileName(path);
            Seen[path] = (written, s);
            return s;
        }
    }
}

/// <summary>Game servers seen during matches, per game, so the Regions tab can test them too.</summary>
public sealed class LearnedServer
{
    public string Address { get; set; } = "";
    public string? Place { get; set; }
    public DateTime LastSeen { get; set; }
    public int Matches { get; set; }
}

internal static class LearnedServers
{
    private static string FilePath => Path.Combine(NetPaths.Root, "learned-servers.json");
    private static readonly object Gate = new();
    private static Dictionary<string, List<LearnedServer>>? _cache;

    private static Dictionary<string, List<LearnedServer>> Load() =>
        _cache ??= NetJson.Read<Dictionary<string, List<LearnedServer>>>(FilePath) ?? [];

    /// <summary>Every game's servers. Read many times per redraw, so it comes from memory; treat it as read-only.</summary>
    public static Dictionary<string, List<LearnedServer>> All()
    {
        lock (Gate) return Load();
    }

    public static void Add(string gameId, string address, string? place)
    {
        lock (Gate)
        {
            var all = new Dictionary<string, List<LearnedServer>>(Load());
            List<LearnedServer> list = all.TryGetValue(gameId, out var l) ? [.. l] : []; // a copy: readers may be enumerating the cached list
            var s = list.FirstOrDefault(x => x.Address == address);
            if (s == null) list.Add(s = new LearnedServer { Address = address });
            s.Place = place ?? s.Place;
            s.LastSeen = DateTime.Now;
            s.Matches++;
            // Keep the 20 most recent per game.
            all[gameId] = list.OrderByDescending(x => x.LastSeen).Take(20).ToList();
            NetJson.Write(FilePath, all);
            _cache = all;
        }
    }
}

/// <summary>
/// Watches matches: while a game runs, each match is found from ETW packet counts (a steady UDP stream with one server)
/// and gets its own session, graph and server. During a match it pings your router, your ISP's first router and the game
/// server once per second, flags spikes and names their likely cause; between matches it only counts packets. Nothing is
/// read from or sent to the game. Without ETW (no administrator rights) the whole time the game runs is one match.
/// </summary>
public sealed class LiveMonitor(IGameDetector games, IPinger pinger, ITrafficMonitor traffic, IAdapterProbe adapters, IGeoIp geo, Func<NetConfig> config)
{
    private readonly object _gate = new();
    private Timer? _watch;
    private Thread? _loop;
    private volatile bool _run;
    private RunningGame? _game;
    private MatchSession? _session;
    private LiveTarget? _router, _isp, _server, _internet;
    private bool _etw;
    private volatile bool _inMatch;
    private DateTime? _endedAt;
    private double _t0;
    private IPAddress? _gateway, _ispHop;
    private readonly HashSet<IPAddress> _tcpOnly = [];
    private MatchDetector _detector = new();
    private string? _heavyApp;
    private double _uploadMbps = 20;
    private readonly List<double> _rates = [];
    private readonly List<(DateTime At, double GapMs)> _stalls = [];
    private PacketFlow _flow;
    private double _longestGap, _medianRate;
    private int _spikeRun;
    private MatchRecorder? _rec;
    private double? _fps, _low1Fps;
    private long _fpsAt;

    /// <summary>The FPS overlay's latest reading, recorded in the match report while it is fresh (under 2 seconds old).</summary>
    public void NoteFps(double fps, double low1Fps)
    {
        lock (_gate)
        {
            _fps = Math.Round(fps);
            _low1Fps = Math.Round(low1Fps);
            _fpsAt = Environment.TickCount64;
        }
    }

    public event Action? Changed;
    /// <summary>A watched game closed (its id). Raised on the monitor's thread, after the session is saved.</summary>
    public event Action<string>? MatchEnded;
    internal SessionStore Sessions { get; } = new();

    public RunningGame? Game => _game;
    /// <summary>True while a match is being watched; false between matches (the graph then shows the last match, stopped).</summary>
    public bool InMatch => _inMatch;
    /// <summary>When the last match of this game session ended, or null.</summary>
    public DateTime? MatchEndedAt => _endedAt;
    /// <summary>When the match being watched started, or null between matches.</summary>
    public DateTime? MatchStart => _inMatch ? _session?.Start : null;
    /// <summary>The FPS overlay's latest reading and its 1% low, when under 2 seconds old.</summary>
    public (double Fps, double Low1)? Fps
    {
        get { lock (_gate) return _fps is { } f && Environment.TickCount64 - _fpsAt < 2000 ? (f, _low1Fps ?? f) : null; }
    }
    public string? ServerPlace => _session?.ServerPlace;
    public string? ServerAddress => _session?.Server;
    /// <summary>What the match's other end is ("Game server", "Opponent (peer to peer)", "Relay (...)"), and whether it runs over TCP.</summary>
    public string? ServerPath => _session?.Path;
    public bool ServerTcp => _session?.Tcp == true;
    /// <summary>Why the game server can't be found (no administrator rights), or null.</summary>
    public string? ServerNote { get; private set; }

    public IReadOnlyList<LiveTarget> Targets
    {
        get { lock (_gate) return new[] { _router, _isp, ServerUsable ? _server : _internet }.OfType<LiveTarget>().ToList(); }
    }

    /// <summary>Many game servers ignore ping. A server that didn't answer any of its first 10 pings gives way to the internet target.</summary>
    private bool ServerUsable => _server != null && (_server.All.Count < 10 || _server.History.Count > 0);

    /// <summary>True when the game server was found but doesn't answer ping.</summary>
    public bool ServerSilent
    {
        get { lock (_gate) return _server != null && !ServerUsable; }
    }

    /// <summary>Copies of each target's data, taken under the lock, for the UI thread.</summary>
    public IReadOnlyList<TargetView> Views
    {
        get
        {
            lock (_gate)
                return new[] { _router, _isp, ServerUsable ? _server : _internet }.OfType<LiveTarget>()
                    .Select(t => new TargetView(t.Name, t.Address, t.Tcp, t.Last, t.Recent.ToList(), t.All.ToList())).ToList();
        }
    }

    /// <summary>The game's packets with the server, or null until the server is found (and ETW runs).</summary>
    public PacketView? Packets
    {
        get
        {
            lock (_gate)
                return _server == null || !_etw || _rates.Count == 0 ? null
                    : new PacketView(_flow.InPerSec, _flow.OutPerSec, _medianRate, _longestGap, _stalls.ToList());
        }
    }

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s[s.Count / 2];
    }

    public IReadOnlyList<Spike> Spikes
    {
        get { lock (_gate) return _session?.Spikes.ToList() ?? []; }
    }

    private static NetSettings S => NetSettings.Current;

    /// <summary>Starts or stops watching for games to match the setting.</summary>
    public void Apply()
    {
        if (S.LiveEnabled) _watch ??= new Timer(_ => Tick(), null, 1500, 3000);
        else
        {
            _watch?.Dispose();
            _watch = null;
            StopMatch();
        }
    }

    /// <summary>Serializes starting and stopping a match (watch timer, settings switch, app exit).</summary>
    private readonly object _life = new();

    private void Tick()
    {
        if (!Monitor.TryEnter(_life)) return;
        try
        {
            if (!S.LiveEnabled) return;
            var game = games.Find();
            if (game != null && _game == null) StartWatching(game);
            else if (game == null && _game != null) StopMatch();
            // The game can restart itself within a few seconds (eFootball does at launch): follow its new process ids,
            // or the match traffic of the new process is never counted.
            else if (game != null && _game != null && game.Id == _game.Id && !game.Pids.Order().SequenceEqual(_game.Pids.Order()))
            {
                lock (_gate) _game = game;
                Log.Write($"Live monitor: {game.Name} restarted, following its new process");
                _rec?.Event("game restarted", DateTime.Now);
            }
        }
        catch (Exception ex) { Log.Write("Live monitor: " + ex); }
        finally { Monitor.Exit(_life); }
    }

    /// <summary>The game opened: start ETW and the loop. The first match begins when its packets do.</summary>
    private void StartWatching(RunningGame game)
    {
        var adapter = adapters.Read();
        if (!adapter.Connected) return;
        _gateway = adapter.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var gwIp) ? gwIp : null;
        _ispHop = FirstIspHop();
        lock (_gate)
        {
            _game = game;
            _session = null;
            _router = _isp = _server = _internet = null;
            _inMatch = false;
            _endedAt = null;
            _heavyApp = null;
            ResetPackets();
        }
        _detector = new MatchDetector();
        var measured = GuardService.MeasuredUpload(NetServices.Snapshots);
        _uploadMbps = measured ?? 20;
        var rec = _rec = new MatchRecorder(game, measured, DateTime.Now);
        // Which network switches are on: netsh and registry reads, once, off the monitor's thread.
        _ = Task.Run(() => rec.SwitchesOn(Catalog.All.Where(t => t.Id.StartsWith("net.", StringComparison.Ordinal) && TweakEngine.IsApplied(t)).Select(t => t.Id)));
        _etw = traffic.Start();
        ServerNote = _etw ? null : traffic.Error;
        if (_etw) traffic.Sample(nameof(LiveMonitor));
        Log.Write($"Live monitor: watching {game.Name}");
        rec.Event(_etw ? "watching" : "watching without ETW (no packet counts): " + ServerNote, DateTime.Now);
        rec.Event($"connection: {adapter.Kind} {adapter.Name} ({adapter.Description}), {adapter.LinkText}"
            + (adapter.Vpn != null ? $", VPN adapter up: {adapter.Vpn}" + (adapter.VpnIsRoute ? " (carries all internet traffic)" : "") : "")
            + (adapter.Proxy != null ? $", proxy {adapter.Proxy}" : "")
            + $", DNS {string.Join(" ", adapter.DnsServers)}, Bandwidth Guard {(S.GuardEnabled ? "on" : "off")}", DateTime.Now);
        _run = true;
        _loop = new Thread(Loop) { IsBackground = true, Name = "Laggy live monitor", Priority = ThreadPriority.BelowNormal };
        _loop.Start();
        Changed?.Invoke();
    }

    /// <summary>The first public router on the way out, from the latest route test; else found now with a few TTL pings.</summary>
    private IPAddress? FirstIspHop()
    {
        var snap = NetServices.Snapshots.List(5).FirstOrDefault(s => s.Route != null);
        if (snap?.Route?.Hops.FirstOrDefault(h => h.Answered && !h.IsPrivate)?.Address is { } a && IPAddress.TryParse(a, out var ip)) return ip;
        if (!IPAddress.TryParse(config().RouteTarget, out var target)) return null;
        for (int ttl = 1; ttl <= 8; ttl++)
        {
            var r = pinger.TtlAsync(target, ttl, 1000).GetAwaiter().GetResult();
            if (r.From != null && !Pinger.IsPrivate(r.From)) return r.From;
        }
        return null;
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        long second = 0;
        // Targets that ignore ping get a TCP connect instead; checked once per game session.
        _tcpOnly.Clear();
        foreach (var (address, port) in new[] { (_gateway, 80), (_ispHop, 443), (InternetAddress(), 443) })
            if (address != null && pinger.Icmp(address, 800) == null && pinger.Icmp(address, 800) == null && pinger.Tcp(address, port, 800) != null)
                _tcpOnly.Add(address);
        if (!_etw) BeginMatch(null, clock.Elapsed.TotalSeconds);
        while (_run)
        {
            second++;
            try { Step(clock.Elapsed.TotalSeconds, second); }
            catch (Exception ex) { Log.Write("Live monitor step: " + ex.Message); }
            long wait = second * 1000 - clock.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
        }
    }

    private void Step(double t, long second)
    {
        var game = _game;
        if (game == null) return;
        if (_etw)
        {
            if (second % 2 == 0) _heavyApp = SpikeRules.HeavyApp(traffic.Sample(nameof(LiveMonitor)), game.Pids.ToHashSet(), _uploadMbps);
            // Every second, so a new match's server shows within about 3 seconds, while the accept screen is still up.
            // UDP and TCP together: when firewall rules or the network push a match onto a TCP relay, it's still a match.
            var udp = traffic.UdpPeers(game.Pids);
            var tcp = traffic.TcpPeers(game.Pids);
            var counts = new Dictionary<IPAddress, long>(udp);
            foreach (var (a, n) in tcp) counts[a] = counts.GetValueOrDefault(a) + n;
            _rec?.Traffic(udp, tcp, DateTime.Now);
            switch (_detector.Update(counts, 1))
            {
                case MatchChange.Started: BeginMatch(_detector.Server, t, IsTcp(_detector.Server, udp, tcp)); break;
                case MatchChange.Switched: SwitchServer(_detector.Server!, IsTcp(_detector.Server, udp, tcp)); break;
                case MatchChange.Ended: EndMatch(); break;
            }
        }
        if (!_inMatch) return; // between matches: no pings, the graph stays as the last match left it
        if (_etw) CountPackets();
        t -= _t0;

        var targets = Targets;
        // The internet target is pinged every second too, even when the game server answers, so a report can tell a slow
        // route to the server from a slow line (one more ping a second; hard rule 8 allows one per target).
        var internet = _internet != null && !targets.Contains(_internet) ? _internet : null;
        var all = internet == null ? targets : [.. targets, internet];
        var replies = all.AsParallel().AsOrdered().Select(x => x.Tcp ? pinger.Tcp(x.Address, x.Port, 1000) : pinger.Icmp(x.Address, 1000)).ToArray();
        bool routerSpike = false, ispSpike = false, mainSpike = false;
        LiveTarget? main = null;
        lock (_gate)
        {
            // Game packets seen by ETW this second: on time, late, or not known yet.
            bool? stalled = _etw && _rates.Count > 5 ? _flow.MaxGapMs > PacketClock.StallThreshold(_medianRate) : null;
            for (int i = 0; i < targets.Count; i++)
            {
                var x = targets[i];
                var ms = replies[i];
                bool spike = SpikeRules.IsSpike(ms, x.History);
                if (spike && ms == null && x == _server && !SpikeRules.LostPingIsLag(stalled)) spike = false;
                if (x == _router) routerSpike = spike;
                else if (x == _isp) ispSpike = spike;
                else { mainSpike = spike; main = x; }
                if (ms is { } v) x.History.Add(v);
                x.Last = ms;
                x.All.Add(ms);
                x.Recent.Enqueue((t, ms));
                while (x.Recent.Count > 0 && x.Recent.Peek().T < t - 120) x.Recent.Dequeue();
            }
            // One spike per run of bad seconds, so a 5-second freeze counts once.
            if (mainSpike && main != null && _spikeRun++ == 0)
            {
                var (cause, app) = SpikeRules.Classify(routerSpike, _heavyApp, ispSpike);
                _session?.Spikes.Add(new Spike(DateTime.Now, main.Name, main.Last, main.History.Median, cause, app));
            }
            else if (!mainSpike) _spikeRun = 0;
            if (internet != null)
            {
                var ms = replies[^1];
                if (ms is { } v) internet.History.Add(v);
                internet.Last = ms;
                internet.All.Add(ms);
                internet.Recent.Enqueue((t, ms));
                while (internet.Recent.Count > 0 && internet.Recent.Peek().T < t - 120) internet.Recent.Dequeue();
            }
            bool fresh = Environment.TickCount64 - _fpsAt < 2000;
            _rec?.Second(new ReportSecond(Math.Round(t, 1), _router?.Last, _isp?.Last, _server?.Last, _internet?.Last,
                _flow.InPerSec, _flow.OutPerSec, Math.Round(_flow.MaxGapMs, 1), _heavyApp, fresh ? _fps : null, fresh ? _low1Fps : null));
        }
        Tray.SetStatus(main?.Last is { } last ? $"{game.Name} {last:0} ms" : game.Name);
        Changed?.Invoke();
    }

    private void ResetPackets()
    {
        _rates.Clear();
        _stalls.Clear();
        _flow = default;
        _longestGap = _medianRate = 0;
    }

    /// <summary>Once a second: the server's packet rate and any stall since the last second. Seconds with no packet at all (menus, match over) don't count.</summary>
    private void CountPackets()
    {
        if (_server == null) return;
        var f = traffic.TakeFlow();
        lock (_gate)
        {
            _flow = f;
            if (f.Arrived == 0) return;
            _rates.Add(f.InPerSec);
            if (_rates.Count > 7200) _rates.RemoveAt(0);
            // The typical rate barely moves in a match: re-sorting every 10 seconds is enough.
            if (_rates.Count <= 10 || _rates.Count % 10 == 0) _medianRate = Median(_rates);
            // The first seconds fill the 5-second window; judge gaps once the normal rate is known.
            if (_rates.Count <= 5) return;
            _longestGap = Math.Max(_longestGap, f.MaxGapMs);
            if (f.MaxGapMs > PacketClock.StallThreshold(_medianRate)) _stalls.Add((DateTime.Now, f.MaxGapMs));
        }
    }

    private static bool IsTcp(IPAddress? a, Dictionary<IPAddress, long> udp, Dictionary<IPAddress, long> tcp) =>
        a != null && tcp.GetValueOrDefault(a) > udp.GetValueOrDefault(a);

    private IPAddress? InternetAddress() => IPAddress.TryParse(config().RouteTarget, out var far) ? far : null;

    private LiveTarget? NewTarget(string name, IPAddress? address, int port = 443) =>
        address == null ? null : new LiveTarget(name, address) { Port = port, Tcp = _tcpOnly.Contains(address) };

    /// <summary>A match started (its server, or null without ETW): a new session and a fresh graph that starts at 0.</summary>
    private void BeginMatch(IPAddress? server, double t, bool tcp = false)
    {
        var game = _game;
        if (game == null) return;
        var now = DateTime.Now;
        lock (_gate)
        {
            _session = new MatchSession
            {
                Start = now, Hour = now.Hour, TimeOfDay = Snapshot.PartOfDay(now.Hour), Game = game.Name, GameId = game.Id,
                Server = server?.ToString(), Tcp = tcp,
                Path = server == null ? null : Peers.Label(Peers.Of(server.ToString(), null)),
            };
            _router = NewTarget("Your router", _gateway, 80);
            _isp = NewTarget("Your ISP", _ispHop);
            _internet = InternetAddress() is { } far ? NewTarget("Internet (" + far + ")", far) : null;
            _server = server == null ? null : new LiveTarget(_session.Path!, server);
            _t0 = t;
            _spikeRun = 0;
            _heavyApp = null;
            _endedAt = null;
            ResetPackets();
            _inMatch = true;
            _rec?.MatchStarted(_session);
        }
        Changed?.Invoke();
        if (server == null) return;
        traffic.WatchPeer(server);
        CheckRoute(game, server);
        Log.Write($"Live monitor: {game.Name} match started, {Describe(server, tcp)} ({_detector.Rate:0} packets a second)");
        _rec?.Event($"match started, {Describe(server, tcp)} ({_detector.Rate:0} packets a second)", now);
        Learn(game, server);
    }

    /// <summary>Which adapter the server is reached through: a tunnel (Mudfish routed Google's servers through its own) adds its detour to every packet.</summary>
    private void CheckRoute(RunningGame game, IPAddress server) => _ = Task.Run(() =>
    {
        if (AdapterProbe.PathTo(server) is not { } path) return;
        lock (_gate)
        {
            if (_session?.Server != server.ToString()) return;
            _session.RouteVia = path.ToString();
            _session.Tunnel = path.Tunnel;
        }
        _rec?.Event($"route to {server}: {path}", DateTime.Now);
        if (path.Tunnel) Log.Write($"Live monitor: {game.Name} match traffic goes through {path}");
    });

    private static string Describe(IPAddress server, bool tcp) => $"server {server}" + (tcp ? " over TCP" + TcpPorts(server) : "");

    /// <summary>
    /// The server ports of this PC's TCP connections to a match server, from Windows' connection table (what netstat
    /// shows; no access to the game), so a match pushed onto a TCP relay shows which port the relay uses.
    /// </summary>
    private static string TcpPorts(IPAddress server)
    {
        try
        {
            var ports = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Where(c => (c.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? c.RemoteEndPoint.Address.MapToIPv4() : c.RemoteEndPoint.Address).Equals(server))
                .Select(c => c.RemoteEndPoint.Port).Distinct().Order().ToList();
            return ports.Count == 0 ? "" : (ports.Count == 1 ? " port " : " ports ") + string.Join(", ", ports);
        }
        catch (Exception) { return ""; }
    }

    /// <summary>The match's stream moved to another address: same session and graph, new server target.</summary>
    private void SwitchServer(IPAddress server, bool tcp)
    {
        var game = _game;
        if (game == null || !_inMatch) return;
        lock (_gate)
        {
            if (_session == null) return;
            _session.Server = server.ToString();
            _session.ServerPlace = null;
            _session.Path = Peers.Label(Peers.Of(server.ToString(), null));
            _session.Tcp |= tcp;
            _session.Switches++;
            // Stalls and rates so far stay with the match; only the per-address clock restarts (WatchPeer below).
            _server = new LiveTarget(_session.Path, server);
        }
        traffic.WatchPeer(server);
        CheckRoute(game, server);
        Log.Write($"Live monitor: {game.Name} match moved to {Describe(server, tcp)} ({_detector.Rate:0} packets a second)");
        _rec?.Event($"match moved to {Describe(server, tcp)} ({_detector.Rate:0} packets a second)", DateTime.Now);
        Changed?.Invoke();
        Learn(game, server);
    }

    /// <summary>Looks the address up, labels it (server, relay or peer-to-peer opponent) and remembers it for the Servers tab.</summary>
    private void Learn(RunningGame game, IPAddress server) => _ = Task.Run(async () =>
    {
        var info = await geo.LookupAsync(server).ConfigureAwait(false);
        bool current;
        string label = Peers.Label(Peers.Of(server.ToString(), info?.Text));
        lock (_gate)
        {
            current = _session != null && _session.Server == server.ToString();
            if (current)
            {
                _session!.ServerPlace = info?.Text;
                _session.Path = label;
                if (_server != null && _server.Address.Equals(server)) _server.Name = label;
            }
        }
        LearnedServers.Add(game.Id, server.ToString(), info?.Text);
        if (current)
        {
            Log.Write($"Live monitor: {game.Name} match is on {label}" + (info?.Text is { } p ? $", {p}" : ""));
            _rec?.Event($"{server} is {label}" + (info?.Text is { } where ? $", {where}" : ""), DateTime.Now);
            // Shown right away, so the server is known while the game's accept screen is still up.
            Tray.Notify($"{game.Name}: {label}", info?.Text is { } place ? $"{place}\n{server}" : server.ToString());
        }
        Changed?.Invoke();
    });

    /// <summary>The match's packets stopped: save it and keep its graph on screen, stopped, until the next match.</summary>
    private void EndMatch()
    {
        MatchSession? done;
        string? gameId;
        lock (_gate)
        {
            if (!_inMatch) return;
            _inMatch = false;
            _endedAt = DateTime.Now;
            gameId = _game?.Id;
            done = Finish();
        }
        traffic.WatchPeer(null);
        Log.Write($"Live monitor: {done?.Game} match over");
        Save(done);
        _rec?.Event("match over" + (done != null ? $" after {done.Length.TotalSeconds:0} s" : ""), DateTime.Now);
        _rec?.MatchEnded();
        Tray.SetStatus(_game?.Name);
        Changed?.Invoke();
        if (gameId != null) MatchEnded?.Invoke(gameId);
    }

    /// <summary>Closes the current session with its totals. Caller holds _gate.</summary>
    private MatchSession? Finish()
    {
        var done = _session;
        if (done == null) return null;
        done.End = DateTime.Now;
        done.Targets = new[] { _router, _isp, _server, _internet }.OfType<LiveTarget>()
            .Where(x => x.All.Count > 0)
            .Select(x => new SessionTarget { Name = x.Name, Address = x.Address.ToString(), Stats = Stats.Compute(x.All, x.Tcp) }).ToList();
        if (_rates.Count > 5)
        {
            done.PacketsPerSecond = Median(_rates);
            done.Stalls = _stalls.Count;
            done.LongestGapMs = _longestGap;
        }
        return done;
    }

    /// <summary>Saves a match that lasted at least a minute.</summary>
    private void Save(MatchSession? done)
    {
        if (done == null || done.Length.TotalSeconds < 60) return;
        Sessions.Save(done);
        Log.Write($"Live monitor: {done.Game} session saved ({done.Length.TotalMinutes:0} min, {done.Spikes.Count} spikes" +
                  (done.PacketsPerSecond is { } pps ? $", game packets {pps:0}/s, {done.Stalls} stalls, longest gap {done.LongestGapMs:0} ms)" : ")"));
    }

    /// <summary>The game closed: ends the match if one runs (saved if it lasted a minute) and clears the tray text.</summary>
    public void StopMatch()
    {
        lock (_life) StopMatchLocked();
    }

    private void StopMatchLocked()
    {
        if (_game == null && _loop == null) return;
        _run = false;
        _loop?.Join(3000);
        _loop = null;
        MatchSession? done;
        string? gameId;
        lock (_gate)
        {
            gameId = _game?.Id;
            done = _inMatch ? Finish() : null;
            _inMatch = false;
            _endedAt = null;
            _session = null;
            _router = _isp = _server = _internet = null;
            _game = null;
        }
        traffic.WatchPeer(null);
        if (_etw) traffic.Stop(); // under _life, so the shared ETW session is released once
        _etw = false;
        Tray.SetStatus(null);
        Save(done);
        _rec?.Event("game closed" + (done != null ? $", match ended after {done.Length.TotalSeconds:0} s" : ""), DateTime.Now);
        _rec?.Close(DateTime.Now);
        _rec = null;
        Changed?.Invoke();
        if (gameId != null) MatchEnded?.Invoke(gameId);
    }

    public void Stop()
    {
        _watch?.Dispose();
        _watch = null;
        StopMatch();
    }
}
