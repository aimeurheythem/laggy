using System.Net;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Laggy.Net;

/// <summary>One app's traffic since the previous sample.</summary>
public sealed record AppTraffic(string Exe, int[] Pids, double UpMbps, double DownMbps);

/// <summary>Per-app network traffic, measured by Windows itself (ETW). Needs administrator rights.</summary>
public interface ITrafficMonitor : IDisposable
{
    bool Running { get; }
    /// <summary>Why the monitor couldn't start, or null.</summary>
    string? Error { get; }
    bool Start();
    void Stop();
    /// <summary>Upload and download per app since this <paramref name="owner"/>'s previous call, busiest first.</summary>
    List<AppTraffic> Sample(string owner);
    /// <summary>Public remote addresses the given processes exchanged UDP packets with, by packet count.</summary>
    Dictionary<IPAddress, long> UdpPeers(IReadOnlyCollection<int> pids);
    /// <summary>
    /// Public remote addresses the given processes exchanged TCP data with, by send/receive count, leaving out web ports
    /// 80 and 443 (logins, store, downloads). A match over a TCP relay shows here and not in <see cref="UdpPeers"/>.
    /// </summary>
    Dictionary<IPAddress, long> TcpPeers(IReadOnlyCollection<int> pids) => [];
    /// <summary>Starts timing every UDP packet to and from one address (the match server); null stops.</summary>
    void WatchPeer(IPAddress? peer);
    /// <summary>The watched address's packet rates and the longest gap between arrivals since the previous call.</summary>
    PacketFlow TakeFlow();
}

/// <summary>
/// A real-time ETW session "Laggy_NetMonitor" on the kernel TCP/IP and UDP/IP events. It only counts bytes per process
/// id and remote address: no packet contents, nothing is opened in any process, and the game is never touched.
/// </summary>
public sealed class EtwTrafficMonitor : ITrafficMonitor
{
    public const string SessionName = Edition.Prefix + "NetMonitor";

    private sealed class Counts
    {
        public long Sent, Received;
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, Counts> _byPid = [];
    private readonly Dictionary<(int Pid, IPAddress Peer), long> _udpPeers = [], _tcpPeers = [];
    private TraceEventSession? _session;
    private Thread? _thread;
    private volatile IPAddress? _watch;
    private PacketClock _clock = new();
    /// <summary>Each caller (the Guard, the live monitor) gets its own rate window.</summary>
    private readonly Dictionary<string, (DateTime At, Dictionary<int, (long Sent, long Received)> Seen)> _owners = [];
    private int _users;

    public bool Running => _session != null;
    public string? Error { get; private set; }

    /// <summary>Starts the session, or adds a user to the running one (the Guard and the live monitor share it).</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_session != null)
            {
                _users++;
                return true;
            }
        }
        Error = null;
        if (TweakEngine.ReadOnly)
        {
            Error = "Per-app traffic comes from Windows' event tracing (ETW), which needs Laggy to run as administrator.";
            return false;
        }
        try
        {
            StopLeftover();
            var session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 16 };
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            var kernel = session.Source.Kernel;
            kernel.TcpIpSend += d =>
            {
                Add(d.ProcessID, d.size, 0);
                if (AddTcp(d.ProcessID, d.daddr, d.dport, d.saddr, d.sport) is { } peer) Time(peer, d.TimeStampRelativeMSec, false);
            };
            kernel.TcpIpRecv += d =>
            {
                Add(d.ProcessID, 0, d.size);
                if (AddTcp(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport) is { } peer) Time(peer, d.TimeStampRelativeMSec, true);
            };
            kernel.TcpIpSendIPV6 += d => Add(d.ProcessID, d.size, 0);
            kernel.TcpIpRecvIPV6 += d => Add(d.ProcessID, 0, d.size);
            kernel.UdpIpSend += d =>
            {
                AddUdp(d.ProcessID, d.size, 0, d.daddr);
                Time(d.daddr, d.TimeStampRelativeMSec, false);
            };
            kernel.UdpIpRecv += d =>
            {
                AddUdp(d.ProcessID, 0, d.size, d.saddr);
                Time(d.saddr, d.TimeStampRelativeMSec, true);
            };
            kernel.UdpIpSendIPV6 += d => AddUdp(d.ProcessID, d.size, 0, d.daddr);
            kernel.UdpIpRecvIPV6 += d => AddUdp(d.ProcessID, 0, d.size, d.saddr);
            lock (_gate)
            {
                _session = session;
                _users = 1;
            }
            _thread = new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception ex) { Log.Write("Network monitor stopped: " + ex.Message); }
            }) { IsBackground = true, Name = "Laggy network monitor", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
            Log.Write("Network monitor started (ETW session " + SessionName + ")");
            return true;
        }
        catch (Exception ex)
        {
            Error = "Windows refused to start per-app traffic monitoring: " + ex.Message;
            Log.Write("Network monitor: " + Error);
            Close();
            return false;
        }
    }

    /// <summary>A session left running by a crash keeps using memory until it's stopped.</summary>
    public static void StopLeftover()
    {
        if (TweakEngine.ReadOnly) return;
        try
        {
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName))
            {
                using var old = new TraceEventSession(SessionName, TraceEventSessionOptions.Attach);
                old.Stop();
                Log.Write("Stopped a leftover " + SessionName + " session");
            }
        }
        catch (Exception ex) { Log.Write("Couldn't check for a leftover network monitor: " + ex.Message); }
    }

    /// <summary>Removes one user; the session stops when nobody needs it.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_session == null) return;
            if (--_users > 0) return;
        }
        Close();
    }

    private void Close()
    {
        TraceEventSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
            _users = 0;
            _byPid.Clear();
            _udpPeers.Clear();
            _tcpPeers.Clear();
            _owners.Clear();
        }
        if (session == null) return;
        try { session.Dispose(); } catch { }
        _thread?.Join(2000);
        _thread = null;
        Log.Write("Network monitor stopped");
    }

    private void Add(int pid, int sent, int received)
    {
        if (pid <= 0) return;
        lock (_gate)
        {
            if (!_byPid.TryGetValue(pid, out var c)) _byPid[pid] = c = new Counts();
            c.Sent += sent;
            c.Received += received;
        }
    }

    private void AddUdp(int pid, int sent, int received, IPAddress? peer)
    {
        Add(pid, sent, received);
        if (pid <= 0 || peer == null || Pinger.IsPrivate(peer)) return;
        lock (_gate)
        {
            // Bounded: a game talks to a handful of servers; start over if something floods the table.
            if (_udpPeers.Count > 4096) _udpPeers.Clear();
            _udpPeers[(pid, peer)] = _udpPeers.GetValueOrDefault((pid, peer)) + 1;
        }
    }

    /// <summary>
    /// Counts one TCP send or receive by its remote end: the public one of the two addresses (the event's own field order
    /// isn't relied on). Web ports are left out. Returns the remote address when it was counted.
    /// </summary>
    private IPAddress? AddTcp(int pid, IPAddress? a, int aPort, IPAddress? b, int bPort)
    {
        var (peer, port) = a != null && !Pinger.IsPrivate(a) ? (a, aPort) : (b, bPort);
        if (pid <= 0 || peer == null || Pinger.IsPrivate(peer) || port is 80 or 443) return null;
        lock (_gate)
        {
            if (_tcpPeers.Count > 4096) _tcpPeers.Clear();
            _tcpPeers[(pid, peer)] = _tcpPeers.GetValueOrDefault((pid, peer)) + 1;
        }
        return peer;
    }

    public List<AppTraffic> Sample(string owner)
    {
        var now = DateTime.UtcNow;
        var names = ProcessTable.Names();
        var perExe = new Dictionary<string, (List<int> Pids, long Up, long Down)>(StringComparer.OrdinalIgnoreCase);
        double seconds;
        lock (_gate)
        {
            bool fresh = !_owners.TryGetValue(owner, out var o);
            var (at, seen) = fresh ? (now, new Dictionary<int, (long Sent, long Received)>()) : o;
            seconds = Math.Max(0.2, (now - at).TotalSeconds);
            var next = new Dictionary<int, (long Sent, long Received)>(_byPid.Count);
            foreach (var (pid, c) in _byPid.ToList())
            {
                if (!names.TryGetValue(pid, out var name))
                {
                    _byPid.Remove(pid); // the process has exited
                    continue;
                }
                next[pid] = (c.Sent, c.Received);
                var last = seen.GetValueOrDefault(pid);
                long up = c.Sent - last.Sent, down = c.Received - last.Received;
                if (fresh) continue; // the first call only starts this owner's window
                if (up == 0 && down == 0) continue;
                var exe = ProcessTable.Exe(name);
                var e = perExe.GetValueOrDefault(exe, ([], 0, 0));
                e.Pids.Add(pid);
                perExe[exe] = (e.Pids, e.Up + up, e.Down + down);
            }
            _owners[owner] = (now, next);
        }
        return perExe.Select(kv => new AppTraffic(kv.Key, kv.Value.Pids.ToArray(), kv.Value.Up * 8 / seconds / 1e6, kv.Value.Down * 8 / seconds / 1e6))
            .OrderByDescending(a => a.UpMbps + a.DownMbps).ToList();
    }

    /// <summary>Packet timing for the watched address only, by the event's own timestamp so ETW's buffering doesn't blur the gaps.</summary>
    private void Time(IPAddress? peer, double ms, bool received)
    {
        var watch = _watch;
        if (watch == null || peer == null || !peer.Equals(watch)) return;
        lock (_gate)
        {
            if (received) _clock.Received(ms);
            else _clock.Sent(ms);
        }
    }

    public void WatchPeer(IPAddress? peer)
    {
        lock (_gate)
        {
            _watch = peer;
            _clock = new PacketClock();
        }
    }

    public PacketFlow TakeFlow()
    {
        lock (_gate) return _clock.Take();
    }

    public Dictionary<IPAddress, long> UdpPeers(IReadOnlyCollection<int> pids) => Peers(_udpPeers, pids);

    public Dictionary<IPAddress, long> TcpPeers(IReadOnlyCollection<int> pids) => Peers(_tcpPeers, pids);

    private Dictionary<IPAddress, long> Peers(Dictionary<(int Pid, IPAddress Peer), long> table, IReadOnlyCollection<int> pids)
    {
        var result = new Dictionary<IPAddress, long>();
        lock (_gate)
            foreach (var ((pid, peer), n) in table)
                if (pids.Contains(pid)) result[peer] = result.GetValueOrDefault(peer) + n;
        return result;
    }

    public void Dispose() => Close();
}
