using System.Diagnostics;
using System.Net;
using System.Text.Json.Serialization;

namespace Laggy.Net;

/// <summary>A target pinged once per second during a match.</summary>
public sealed class LiveTarget(string name, IPAddress address)
{
    public string Name { get; } = name;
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
    public List<SessionTarget> Targets { get; set; } = [];
    public List<Spike> Spikes { get; set; } = [];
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

    public List<MatchSession> List(int max = 50)
    {
        var list = new List<MatchSession>();
        try
        {
            foreach (var path in Directory.GetFiles(NetPaths.Sessions, "*.json").OrderByDescending(p => p).Take(max))
                if (NetJson.Read<MatchSession>(path) is { } s)
                {
                    s.File = Path.GetFileName(path);
                    list.Add(s);
                }
        }
        catch (IOException) { }
        return list;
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

    public static Dictionary<string, List<LearnedServer>> All()
    {
        lock (Gate) return NetJson.Read<Dictionary<string, List<LearnedServer>>>(FilePath) ?? [];
    }

    public static void Add(string gameId, string address, string? place)
    {
        lock (Gate)
        {
            var all = NetJson.Read<Dictionary<string, List<LearnedServer>>>(FilePath) ?? [];
            var list = all.TryGetValue(gameId, out var l) ? l : all[gameId] = [];
            var s = list.FirstOrDefault(x => x.Address == address);
            if (s == null) list.Add(s = new LearnedServer { Address = address });
            s.Place = place ?? s.Place;
            s.LastSeen = DateTime.Now;
            s.Matches++;
            // Keep the 20 most recent per game.
            all[gameId] = list.OrderByDescending(x => x.LastSeen).Take(20).ToList();
            NetJson.Write(FilePath, all);
        }
    }
}

/// <summary>
/// Watches matches: pings your router, your ISP's first router and the game server once per second, flags spikes and
/// names their likely cause. The server comes from ETW (which remote address the game exchanges UDP with); nothing is
/// read from or sent to the game. Light: three pings per second and a traffic sample every two seconds.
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
    private string? _heavyApp;
    private double _uploadMbps = 20;
    private int _spikeRun;

    public event Action? Changed;
    internal SessionStore Sessions { get; } = new();

    public RunningGame? Game => _game;
    public string? ServerPlace => _session?.ServerPlace;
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
            if (game != null && _game == null) StartMatch(game);
            else if (game == null && _game != null) StopMatch();
        }
        catch (Exception ex) { Log.Write("Live monitor: " + ex); }
        finally { Monitor.Exit(_life); }
    }

    private void StartMatch(RunningGame game)
    {
        var adapter = adapters.Read();
        if (!adapter.Connected) return;
        var now = DateTime.Now;
        lock (_gate)
        {
            _game = game;
            _session = new MatchSession { Start = now, Hour = now.Hour, TimeOfDay = Snapshot.PartOfDay(now.Hour), Game = game.Name, GameId = game.Id };
            _router = adapter.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var gwIp) ? new LiveTarget("Your router", gwIp) { Port = 80 } : null;
            _isp = FirstIspHop() is { } hop ? new LiveTarget("Your ISP", hop) : null;
            _server = null;
            _internet = IPAddress.TryParse(config().RouteTarget, out var far) ? new LiveTarget("Internet (" + far + ")", far) : null;
            _spikeRun = 0;
            _heavyApp = null;
        }
        _uploadMbps = GuardService.MeasuredUpload(NetServices.Snapshots) ?? 20;
        _etw = traffic.Start();
        ServerNote = _etw ? null : traffic.Error;
        if (_etw) traffic.Sample(nameof(LiveMonitor));
        Log.Write($"Live monitor: watching {game.Name}");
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
        foreach (var t in Targets) t.Tcp = pinger.Icmp(t.Address, 800) == null && pinger.Icmp(t.Address, 800) == null && pinger.Tcp(t.Address, t.Port, 800) != null;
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
        if (_etw && second % 2 == 0)
            _heavyApp = SpikeRules.HeavyApp(traffic.Sample(nameof(LiveMonitor)), game.Pids.ToHashSet(), _uploadMbps);
        if (_etw && (second == 10 || second % 15 == 0)) FindServer(game);

        var targets = Targets;
        var replies = targets.AsParallel().Select(x => x.Tcp ? pinger.Tcp(x.Address, x.Port, 1000) : pinger.Icmp(x.Address, 1000)).ToArray();
        bool routerSpike = false, ispSpike = false, mainSpike = false;
        LiveTarget? main = null;
        lock (_gate)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var x = targets[i];
                var ms = replies[i];
                bool spike = SpikeRules.IsSpike(ms, x.History);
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
        }
        Tray.SetStatus(main?.Last is { } last ? $"{game.Name} {last:0} ms" : game.Name);
        Changed?.Invoke();
    }

    private void FindServer(RunningGame game)
    {
        var server = SpikeRules.Server(traffic.UdpPeers(game.Pids));
        if (server == null || server.Equals(_server?.Address)) return;
        var target = new LiveTarget("Game server", server);
        target.Tcp = false;
        lock (_gate)
        {
            _server = target;
            if (_session != null)
            {
                _session.Server = server.ToString();
                _session.ServerPlace = null;
            }
        }
        Log.Write($"Live monitor: {game.Name} server is {server}");
        _ = Task.Run(async () =>
        {
            var info = await geo.LookupAsync(server).ConfigureAwait(false);
            lock (_gate)
                if (_session != null && _session.Server == server.ToString()) _session.ServerPlace = info?.Text;
            LearnedServers.Add(game.Id, server.ToString(), info?.Text);
            Changed?.Invoke();
        });
    }

    /// <summary>Ends the match: saves the session (if it lasted a minute) and clears the tray text.</summary>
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
        lock (_gate)
        {
            done = _session;
            if (done != null)
            {
                done.End = DateTime.Now;
                done.Targets = new[] { _router, _isp, _server, _internet }.OfType<LiveTarget>()
                    .Where(x => x.All.Count > 0)
                    .Select(x => new SessionTarget { Name = x.Name, Address = x.Address.ToString(), Stats = Stats.Compute(x.All, x.Tcp) }).ToList();
            }
            _session = null;
            _game = null;
        }
        if (_etw) traffic.Stop(); // under _life, so the shared ETW session is released once
        _etw = false;
        Tray.SetStatus(null);
        if (done != null && done.Length.TotalSeconds >= 60)
        {
            Sessions.Save(done);
            Log.Write($"Live monitor: {done.Game} session saved ({done.Length.TotalMinutes:0} min, {done.Spikes.Count} spikes)");
        }
        Changed?.Invoke();
    }

    public void Stop()
    {
        _watch?.Dispose();
        _watch = null;
        StopMatch();
    }
}
