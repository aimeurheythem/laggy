using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>Holds the finest system timer (usually 0.5 ms) for as long as Laggy runs.</summary>
internal static class TimerResolution
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("ntdll.dll")] private static extern int NtSetTimerResolution(uint desired, [MarshalAs(UnmanagedType.U1)] bool set, out uint current);
    [DllImport("ntdll.dll")] private static extern int NtQueryTimerResolution(out uint coarsest, out uint finest, out uint current);
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref ThrottlingState info, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

    private static bool _held;
    public static bool Held => _held;

    /// <summary>Coarsest, finest and current timer interval in milliseconds.</summary>
    public static (double Coarsest, double Finest, double Current) Query()
    {
        if (NtQueryTimerResolution(out var c, out var f, out var cur) != 0) return (15.625, 0.5, 15.625);
        return (c / 10000.0, f / 10000.0, cur / 10000.0);
    }

    public static void Hold(bool on)
    {
        if (on == _held) return;
        if (on)
        {
            KeepWhenHidden();
            NtQueryTimerResolution(out _, out var finest, out _);
            NtSetTimerResolution(finest, true, out _);
        }
        else
        {
            NtSetTimerResolution(0, false, out _);
        }
        _held = on;
        Log.Write(on ? "Holding the finest timer resolution" : "Released timer resolution");
    }

    /// <summary>
    /// Windows 11 ignores timer requests from programs with no visible window (Laggy in the tray)
    /// unless they opt out. Also opts out of EcoQoS so the request isn't throttled.
    /// </summary>
    private static void KeepWhenHidden()
    {
        var state = new ThrottlingState { Version = 1, ControlMask = 0x4 | 0x1, StateMask = 0 };
        if (!SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref state, Marshal.SizeOf<ThrottlingState>()))
        {
            state.ControlMask = 0x1; // Windows 10 doesn't know the timer flag
            SetProcessInformation(GetCurrentProcess(), 4, ref state, Marshal.SizeOf<ThrottlingState>());
        }
    }
}

/// <summary>Reads and empties Windows' standby memory list (the cache that some games stutter on).</summary>
internal static class MemoryCleaner
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges { public int Count; public long Luid; public int Attributes; }

    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);
    [DllImport("ntdll.dll")] private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private const int SystemMemoryListInformation = 80;
    private static bool _privileged;

    private static void EnsurePrivilege()
    {
        if (_privileged) return;
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8 /* ADJUST_PRIVILEGES | QUERY */, out var token)) return;
        try
        {
            foreach (var name in new[] { "SeProfileSingleProcessPrivilege", "SeIncreaseQuotaPrivilege" })
            {
                if (!LookupPrivilegeValue(null, name, out var luid)) continue;
                var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0x2 /* SE_PRIVILEGE_ENABLED */ };
                AdjustTokenPrivileges(token, false, ref tp, Marshal.SizeOf<TokenPrivileges>(), IntPtr.Zero, IntPtr.Zero);
            }
            _privileged = true;
        }
        finally { CloseHandle(token); }
    }

    /// <summary>Free (truly unused), standby (cache) and modified memory in bytes; null without administrator rights.</summary>
    public static (long Free, long Standby, long Modified)? Query()
    {
        EnsurePrivilege();
        const int size = 22 * 8;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQuerySystemInformation(SystemMemoryListInformation, buffer, size, out _) != 0) return null;
            long page = Environment.SystemPageSize;
            long At(int i) => Marshal.ReadInt64(buffer, i * 8);
            long standby = 0;
            for (int i = 5; i < 13; i++) standby += At(i);
            return ((At(0) + At(1)) * page, standby * page, At(2) * page);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static bool PurgeStandby()
    {
        if (TweakEngine.ReadOnly) return false;
        EnsurePrivilege();
        int command = 4; // MemoryPurgeStandbyList
        return NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int)) == 0;
    }
}

/// <summary>The live helpers: timer resolution, the standby memory cleaner and the game launch watcher.</summary>
internal static class Booster
{
    private const long Mb = 1024 * 1024;
    private static Timer? _timer;
    private static readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>True while one of My Games runs.</summary>
    public static bool Playing => Running.Count > 0;

    public static int CleanCount { get; private set; }
    public static DateTime? LastClean { get; private set; }

    private static AppSettings S => AppSettings.Current;

    /// <summary>True when a helper needs Laggy to keep running (in the tray) after the window closes.</summary>
    public static bool NeedsBackground => S.HoldTimer || S.AutoClean || S.SmartBoost;

    /// <summary>Starts or stops each helper to match the settings.</summary>
    public static void Apply()
    {
        if (TweakEngine.ReadOnly) return;
        TimerResolution.Hold(S.HoldTimer);
        if (S.AutoClean || S.SmartBoost || S.Games.Count > 0) _timer ??= new Timer(Tick, null, 2000, 4000);
        else
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    public static void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        TimerResolution.Hold(false);
    }

    public static bool Clean(string reason)
    {
        bool ok = MemoryCleaner.PurgeStandby();
        if (ok)
        {
            CleanCount++;
            LastClean = DateTime.Now;
            Log.Write("Standby memory emptied (" + reason + ")");
        }
        return ok;
    }

    // ---------------------------------------------------------------- the memory cache

    /// <summary>After emptying, the cache is left alone this long, so Windows isn't made to read the same files again and again.</summary>
    internal static readonly TimeSpan EmptyPause = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Why the cache should be emptied now, or null: it grew past the chosen limit, or free memory is almost gone while
    /// there is still cache to give back.
    /// </summary>
    internal static string? EmptyReason(long free, long standby, long limit, TimeSpan sinceLast)
    {
        if (sinceLast < EmptyPause) return null;
        if (standby > limit) return $"the cache passed {limit / Mb} MB";
        return free < 512 * Mb && standby > 512 * Mb ? "free memory low" : null;
    }

    // ---------------------------------------------------------------- smart boost

    /// <summary>Memory use, in percent, that counts as high when it stays there for <see cref="HighTicks"/> checks.</summary>
    internal const int HighMemory = 75, HighTicks = 3;
    private static readonly TimeSpan SmartPause = TimeSpan.FromMinutes(10);
    private static DateTime _lastSmartMemory = DateTime.MinValue, _nextTempCheck = DateTime.Now.AddMinutes(2);
    private static int _highMemoryTicks;

    /// <summary>When smart boost last freed memory since Laggy started, how much, and why.</summary>
    public static (DateTime At, long Freed, string Why)? LastSmart { get; private set; }

    internal static bool SmartDue(int highTicks, TimeSpan sinceLast) => highTicks >= HighTicks && sinceLast > SmartPause;

    /// <summary>Frees memory once, for smart boost. Not while one of your games runs.</summary>
    public static void SmartBoostNow(string why)
    {
        if (TweakEngine.ReadOnly || Running.Count > 0) return;
        _lastSmartMemory = DateTime.Now;
        _highMemoryTicks = 0;
        long freed = PcHealth.FreeMemory();
        LastSmart = (DateTime.Now, freed, why);
        Log.Write($"Smart boost: freed {Ui.Size(freed)} of memory ({why})");
    }

    /// <summary>
    /// Frees memory when it stays high (at most every 10 minutes) and after a game closes, and deletes old temporary
    /// files once an hour when they pass 1 GB. Never while one of your games runs.
    /// </summary>
    private static void SmartBoost(bool gameClosed)
    {
        if (!S.SmartBoost || Running.Count > 0) return;
        _highMemoryTicks = SystemInfo.Memory().Load >= HighMemory ? _highMemoryTicks + 1 : 0;
        if (gameClosed) SmartBoostNow("a game closed");
        else if (SmartDue(_highMemoryTicks, DateTime.Now - _lastSmartMemory)) SmartBoostNow($"use stayed above {HighMemory}%");
        if (DateTime.Now < _nextTempCheck) return;
        _nextTempCheck = DateTime.Now.AddHours(1);
        if (Cleanup.TempSize() > 1L << 30) Log.Write($"Smart boost: deleted {Ui.Size(Cleanup.CleanTemp())} of temporary files");
    }

    private static int _ticking;

    private static void Tick(object? _)
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return; // the check before is still freeing memory
        try
        {
            bool playing = Running.Count > 0;
            // A game taken out of My Games while it runs is not watched any more.
            var names = S.Games.Select(g => Path.GetFileNameWithoutExtension(g)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Running.RemoveWhere(n => !names.Contains(n));
            foreach (var game in S.Games)
            {
                var name = Path.GetFileNameWithoutExtension(game);
                var procs = Process.GetProcessesByName(name);
                bool up = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (up && Running.Add(name))
                {
                    Log.Write(name + " started");
                    if (S.AutoClean) Clean(name + " started");
                }
                else if (!up) Running.Remove(name);
            }

            if (S.AutoClean && MemoryCleaner.Query() is { } m
                && EmptyReason(m.Free, m.Standby, S.CacheLimitMb * Mb, DateTime.Now - (LastClean ?? DateTime.MinValue)) is { } reason)
                Clean(reason);
            SmartBoost(gameClosed: playing && Running.Count == 0);
        }
        catch (Exception ex) { Log.Write("Booster: " + ex.Message); }
        finally { Volatile.Write(ref _ticking, 0); }
    }
}
