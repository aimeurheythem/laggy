using System.Diagnostics;

namespace Laggy.Net;

/// <summary>
/// Process names by id, from one system snapshot. No handle is opened to any process (anti-cheat safe): the names
/// come from the same list Task Manager reads.
/// </summary>
internal static class ProcessTable
{
    public static Dictionary<int, string> Names()
    {
        var processes = Process.GetProcesses();
        try
        {
            var map = new Dictionary<int, string>(processes.Length);
            foreach (var p in processes) map[p.Id] = p.ProcessName;
            return map;
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    /// <summary>"OneDrive" becomes "onedrive.exe", the form QoS policies and the never-limit list use.</summary>
    public static string Exe(string processName) => processName.ToLowerInvariant() + ".exe";
}
