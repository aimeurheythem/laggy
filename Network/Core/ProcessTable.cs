using System.Diagnostics;

namespace Laggy.Net;

/// <summary>
/// Process names by id, from one system snapshot. No handle is opened to any process (anti-cheat safe): the names
/// come from the same list Task Manager reads.
/// </summary>
internal static class ProcessTable
{
    private static readonly object Gate = new();
    private static IReadOnlyDictionary<int, string> _last = new Dictionary<int, string>();
    private static long _lastAt; // 0 = never read (TickCount64 minus long.MinValue would overflow)
    /// <summary>The Guard, Live and the game check all ask every 2 to 3 seconds; one snapshot serves them all.</summary>
    private const int MaxAgeMs = 1500;

    public static IReadOnlyDictionary<int, string> Names()
    {
        lock (Gate)
        {
            if (_lastAt != 0 && Environment.TickCount64 - _lastAt < MaxAgeMs) return _last;
            var processes = Process.GetProcesses();
            try
            {
                var map = new Dictionary<int, string>(processes.Length);
                foreach (var p in processes) map[p.Id] = p.ProcessName;
                _last = map;
                _lastAt = Environment.TickCount64;
                return map;
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        }
    }

    /// <summary>"OneDrive" becomes "onedrive.exe", the form QoS policies and the never-limit list use.</summary>
    public static string Exe(string processName) => processName.ToLowerInvariant() + ".exe";
}
