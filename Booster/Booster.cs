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

    private static DateTime _lastSmartMemory = DateTime.MinValue, _lastSmartTemp = DateTime.Now;
    private static int _highMemoryTicks;

    /// <summary>
    /// Like PC Manager's smart boost: frees memory when it stays above 90% (at most every 10 minutes),
    /// and deletes old temporary files once an hour when they pass 1 GB. Never while one of your games runs.
    /// </summary>
    private static void SmartBoost()
    {
        if (!S.SmartBoost || Running.Count > 0) return;
        _highMemoryTicks = SystemInfo.Memory().Load >= 90 ? _highMemoryTicks + 1 : 0;
        if (_highMemoryTicks >= 3 && DateTime.Now - _lastSmartMemory > TimeSpan.FromMinutes(10))
        {
            _lastSmartMemory = DateTime.Now;
            _highMemoryTicks = 0;
            Log.Write($"Smart boost: freed {Ui.Size(PcHealth.FreeMemory())} of memory (usage was above 90%)");
        }
        if (DateTime.Now - _lastSmartTemp > TimeSpan.FromHours(1))
        {
            _lastSmartTemp = DateTime.Now;
            if (Cleanup.TempSize() > 1L << 30) Log.Write($"Smart boost: deleted {Ui.Size(Cleanup.CleanTemp())} of temporary files");
        }
    }

    private static void Tick(object? _)
    {
        try
        {
            if (S.AutoClean && MemoryCleaner.Query() is { } m && m.Free < S.CleanBelowMb * Mb && m.Standby > 512 * Mb)
                Clean("free memory low");

            SmartBoost();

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
        }
        catch (Exception ex) { Log.Write("Booster: " + ex.Message); }
    }
}
