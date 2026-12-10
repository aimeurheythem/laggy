using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Laggy;

/// <summary>Frame rate of one process over the last second, plus the slowest frames of the last 5 seconds.</summary>
public sealed record FpsReading(int Pid, string Name, double Fps, double FrameMs, double Low1Fps);

/// <summary>
/// Counts frames the way PresentMon does: Windows' own event tracing reports every Present call that DirectX 9 to 12
/// makes, with the process id. Nothing is injected, hooked or opened in the game (anti-cheat safe), and it works for
/// every game at once. Needs administrator rights (ETW). Vulkan and OpenGL games don't report through these providers.
/// </summary>
public sealed class FpsMonitor : IDisposable
{
    public const string SessionName = Edition.Prefix + "FpsMonitor";
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");   // Microsoft-Windows-DXGI
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");   // Microsoft-Windows-D3D9
    private const int DxgiPresentStart = 42, DxgiPresentStop = 43, D3D9PresentStart = 1, D3D9PresentStop = 2;
    private const double KeepMs = 5000;

    private readonly object _gate = new();
    private readonly Dictionary<int, Queue<double>> _frames = [];
    /// <summary>Open Present calls per thread. DirectX can call Present inside Present (D3D9 on DXGI, Present inside Present1); only the outer call is a frame.</summary>
    private readonly Dictionary<int, int> _depth = [];
    private TraceEventSession? _session;
    private Thread? _thread;
    private double _now;          // newest frame of any process (ETW delivers in bursts, so windows are measured against this)
    private long _lastArrival;    // when that frame reached Laggy, to notice when nothing draws any more

    public string? Error { get; private set; }
    public bool Running => _session != null;

    public bool Start()
    {
        if (_session != null) return true;
        if (TweakEngine.ReadOnly)
        {
            Error = "The FPS counter reads Windows' event tracing, which needs Laggy to run as administrator.";
            return false;
        }
        try
        {
            StopLeftover();
            var session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 8 };
            session.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue);
            session.EnableProvider(D3D9, TraceEventLevel.Informational, ulong.MaxValue);
            session.Source.AllEvents += OnEvent;
            _session = session;
            _thread = new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception ex) { Log.Write("FPS counter stopped: " + ex.Message); }
            }) { IsBackground = true, Name = "Laggy FPS counter", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
            Log.Write("FPS counter started (ETW session " + SessionName + ")");
            return true;
        }
        catch (Exception ex)
        {
            Error = "Windows refused to start the FPS counter: " + ex.Message;
            Log.Write(Error);
            Stop();
            return false;
        }
    }

    private void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        bool start, stop;
        if (e.ProviderGuid == Dxgi) { start = id == DxgiPresentStart; stop = id == DxgiPresentStop; }
        else if (e.ProviderGuid == D3D9) { start = id == D3D9PresentStart; stop = id == D3D9PresentStop; }
        else return;
        if (!start && !stop) return;
        double t = e.TimeStampRelativeMSec;
        lock (_gate)
        {
            _depth.TryGetValue(e.ThreadID, out int depth);
            if (stop)
            {
                if (depth <= 1) _depth.Remove(e.ThreadID);
                else _depth[e.ThreadID] = depth - 1;
                return;
            }
            // A Start that never got its Stop (lost event) would block the thread forever: give up after 4 levels.
            _depth[e.ThreadID] = depth >= 4 ? 1 : depth + 1;
            if (depth > 0 && depth < 4) return; // nested call inside a frame that is already counted
            _now = Math.Max(_now, t);
            _lastArrival = Environment.TickCount64;
            if (!_frames.TryGetValue(e.ProcessID, out var q)) _frames[e.ProcessID] = q = new Queue<double>();
            q.Enqueue(t);
            while (q.Count > 0 && t - q.Peek() > KeepMs) q.Dequeue();
        }
    }

    /// <summary>
    /// The reading for the game: one of <paramref name="preferPids"/> when it draws frames, else the app in the
    /// foreground. Null when neither drew a frame in the last second.
    /// </summary>
    public FpsReading? Read(IReadOnlyCollection<int>? preferPids, IReadOnlyDictionary<int, string> names)
    {
        lock (_gate)
        {
            if (Environment.TickCount64 - _lastArrival > 2500) return null;
            // Drop processes that stopped drawing (closed apps, minimized windows).
            foreach (var pid in _frames.Where(kv => kv.Value.Count == 0 || _now - kv.Value.Last() > KeepMs).Select(kv => kv.Key).ToList())
                _frames.Remove(pid);

            int target = -1;
            if (preferPids is { Count: > 0 })
                target = preferPids.Where(_frames.ContainsKey).OrderByDescending(p => _frames[p].Count).DefaultIfEmpty(-1).First();
            if (target < 0 && ForegroundPid() is int fg && _frames.ContainsKey(fg)) target = fg;
            if (target < 0 || !_frames.TryGetValue(target, out var q)) return null;

            var times = q.ToArray();
            if (times.Length < 2 || _now - times[^1] > 1000) return null;
            // Frames that started within the last second, measured against the newest event of any process.
            int inLastSecond = times.Count(t => _now - t <= 1000);
            var gaps = new double[times.Length - 1];
            for (int i = 1; i < times.Length; i++) gaps[i - 1] = times[i] - times[i - 1];
            var recent = gaps.Skip(Math.Max(0, gaps.Length - Math.Max(1, inLastSecond))).ToArray();
            double avgMs = recent.Average();
            Array.Sort(gaps);
            double worst = gaps[Math.Min(gaps.Length - 1, (int)Math.Floor(gaps.Length * 0.99))];
            return new FpsReading(target, names.TryGetValue(target, out var n) ? n : "", inLastSecond, avgMs, worst > 0 ? 1000 / worst : 0);
        }
    }

    public void Stop()
    {
        var s = _session;
        _session = null;
        try { s?.Dispose(); } catch { }
        lock (_gate)
        {
            _frames.Clear();
            _depth.Clear();
        }
    }

    public void Dispose() => Stop();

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
            }
        }
        catch { }
    }

    /// <summary>The process that owns the foreground window. Reads only the window's owner id; no process handle.</summary>
    private static int? ForegroundPid()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == 0 ? null : (int)pid;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
