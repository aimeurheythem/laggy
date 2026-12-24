using System.Net;

namespace Laggy.Net;

/// <summary>One second of a match: ping to each target (null = no reply), the game's packets with the server, the longest gap, and FPS when the overlay runs.</summary>
public sealed record ReportSecond(double T, double? Router, double? Isp, double? Server, double? Internet,
    double In, double Out, double GapMs, string? HeavyApp, double? Fps = null, double? Low1Fps = null);

/// <summary>Something the live monitor saw happen, in order.</summary>
public sealed record ReportEvent(DateTime At, string What);

/// <summary>An address the game talked to while it was open (counts only, from ETW).</summary>
public sealed class ReportPeer
{
    public string Address { get; set; } = "";
    /// <summary>Server, Relay or Player (see <see cref="Peers.Of"/>), from the saved lists only.</summary>
    public string Kind { get; set; } = "";
    /// <summary>The cloud region from Google's or Amazon's saved range list ("google europe-west8"), or null.</summary>
    public string? Cloud { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public long UdpPackets { get; set; }
    public long TcpPackets { get; set; }
    /// <summary>Highest packets a second in any one second.</summary>
    public double PeakRate { get; set; }
}

/// <summary>A match with its per-second timeline. Matches under a minute are kept too: they are often failed connects.</summary>
public sealed class ReportMatch
{
    public MatchSession Summary { get; set; } = new();
    public List<ReportSecond> Seconds { get; set; } = [];
}

/// <summary>
/// Everything the live monitor saw while a game was open, saved to Network\match-reports so the whole session can be read
/// back and studied later: which Laggy network switches were on, every address the game talked to (with its cloud region),
/// each match start, move and end, and every match second by second. Counts and pings only; nothing is sent anywhere.
/// </summary>
public sealed class MatchReport
{
    public string Laggy { get; set; } = "";
    public string Game { get; set; } = "";
    public string GameId { get; set; } = "";
    public DateTime Opened { get; set; }
    public DateTime? Closed { get; set; }
    public double? UploadMbps { get; set; }
    /// <summary>Ids of the network tweaks that were on when the game opened (net.regionlock, net.nodetour...).</summary>
    public List<string> SwitchesOn { get; set; } = [];
    public List<ReportEvent> Events { get; set; } = [];
    public List<ReportMatch> Matches { get; set; } = [];
    public List<ReportPeer> Peers { get; set; } = [];
}

/// <summary>Fills a <see cref="MatchReport"/> from the live monitor's loop and writes it after each match and when the game closes.</summary>
internal sealed class MatchRecorder
{
    /// <summary>Reports kept; older ones are deleted.</summary>
    internal const int Keep = 100;
    /// <summary>Addresses written, busiest first: menus and ads can touch hundreds.</summary>
    internal const int MaxPeers = 60;

    private readonly object _gate = new();
    private readonly MatchReport _report;
    private readonly Dictionary<string, (long Udp, long Tcp)> _last = [];
    private readonly Dictionary<string, ReportPeer> _peers = [];
    private ReportMatch? _match;
    private readonly string _file;

    public MatchRecorder(RunningGame game, double? uploadMbps, DateTime now)
    {
        _report = new MatchReport
        {
            Laggy = Edition.DisplayName + " " + typeof(MatchRecorder).Assembly.GetName().Version, Game = game.Name, GameId = game.Id,
            Opened = now, UploadMbps = uploadMbps,
        };
        _file = Path.Combine(NetPaths.Reports, $"{now:yyyyMMdd-HHmmss}-{PowerShellQosStore.Safe(game.Id)}.json");
    }

    internal MatchReport Report => _report;

    public void SwitchesOn(IEnumerable<string> ids)
    {
        lock (_gate) _report.SwitchesOn = [.. ids];
    }

    public void Event(string what, DateTime now)
    {
        lock (_gate) _report.Events.Add(new ReportEvent(now, what));
    }

    /// <summary>The game's cumulative packet counts per address (counts may restart from zero, like the detector's).</summary>
    public void Traffic(Dictionary<IPAddress, long> udp, Dictionary<IPAddress, long> tcp, DateTime now)
    {
        lock (_gate)
        {
            foreach (var a in udp.Keys.Concat(tcp.Keys).Distinct())
            {
                string key = a.ToString();
                long u = udp.GetValueOrDefault(a), c = tcp.GetValueOrDefault(a);
                var (lu, lc) = _last.GetValueOrDefault(key);
                long du = u < lu ? u : u - lu, dc = c < lc ? c : c - lc;
                _last[key] = (u, c);
                if (du + dc == 0) continue;
                if (!_peers.TryGetValue(key, out var p)) _peers[key] = p = new ReportPeer { Address = key, FirstSeen = now };
                p.LastSeen = now;
                p.UdpPackets += du;
                p.TcpPackets += dc;
                p.PeakRate = Math.Max(p.PeakRate, du + dc);
            }
        }
    }

    public void MatchStarted(MatchSession session)
    {
        lock (_gate)
        {
            _match = new ReportMatch { Summary = session };
            _report.Matches.Add(_match);
        }
    }

    public void Second(ReportSecond s)
    {
        lock (_gate) _match?.Seconds.Add(s);
    }

    /// <summary>The match is over (its summary is final now): written to disk off the monitor's loop, so a crash later loses nothing.</summary>
    public void MatchEnded()
    {
        lock (_gate) _match = null;
        Task.Run(Write);
    }

    public void Close(DateTime now)
    {
        lock (_gate)
        {
            _match = null;
            _report.Closed = now;
        }
        Write();
    }

    /// <summary>Labels the busiest addresses from the saved range lists (offline) and writes the report, then trims old ones.</summary>
    public void Write()
    {
        try
        {
            var google = RegionLock.Google.Saved();
            var aws = RegionLock.Aws.Saved();
            lock (_gate)
            {
                _report.Peers = [.. _peers.Values.OrderByDescending(p => p.UdpPackets + p.TcpPackets).Take(MaxPeers)];
                foreach (var p in _report.Peers)
                {
                    p.Kind = Net.Peers.Of(p.Address, null).ToString();
                    p.Cloud ??= Cloud(p.Address, "google", google) ?? Cloud(p.Address, "amazon", aws);
                }
                NetJson.Write(_file, _report);
            }
            foreach (var old in Directory.GetFiles(NetPaths.Reports, "*.json").OrderByDescending(f => f).Skip(Keep))
                File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Match report: " + ex.Message); }
    }

    /// <summary>Per owner: the saved list it was parsed from and its ranges.</summary>
    private static readonly Dictionary<string, (object From, List<(string Scope, uint First, uint Last)> Ranges)> Parsed = [];

    /// <summary>
    /// The region of the narrowest prefix holding the address ("amazon eu-south-1"); a Global Accelerator range wins over
    /// the plain GLOBAL entry for the same prefix. The parsed list is kept for as long as the saved list doesn't change.
    /// </summary>
    internal static string? Cloud(string address, string owner, IReadOnlyList<(string Scope, string Prefix)>? prefixes)
    {
        if (prefixes == null || RegionLock.Cidr(address + "/32") is not { } ip) return null;
        List<(string Scope, uint First, uint Last)> ranges;
        lock (Parsed)
        {
            if (Parsed.TryGetValue(owner, out var cached) && ReferenceEquals(cached.From, prefixes)) ranges = cached.Ranges;
            else
            {
                ranges = [];
                foreach (var (scope, prefix) in prefixes)
                    if (RegionLock.Cidr(prefix) is { } r) ranges.Add((scope, r.First, r.Last));
                Parsed[owner] = (prefixes, ranges);
            }
        }
        string? best = null;
        ulong size = ulong.MaxValue;
        foreach (var (scope, first, last) in ranges)
        {
            if (ip.First < first || ip.First > last) continue;
            ulong s = (ulong)last - first;
            if (s > size || (s == size && scope != RegionLock.RelayScope)) continue;
            size = s;
            best = scope == RegionLock.RelayScope ? "global accelerator" : scope;
        }
        return best == null ? null : owner + " " + best;
    }
}
