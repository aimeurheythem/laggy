using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Laggy;

/// <summary>All running copies of one program, with their combined memory and processor use.</summary>
public sealed class ProcessGroup : INotifyPropertyChanged
{
    private long _memory;
    private double _cpu;
    private int _count;
    private ImageSource? _icon;

    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Path { get; init; }
    /// <summary>Why Laggy won't end it (a part of Windows, or Laggy itself), or null.</summary>
    public string? Protected { get; init; }
    public bool CanEnd => Protected == null;
    public bool IsProtected => Protected != null;
    public List<int> Pids { get; set; } = [];

    public long Memory
    {
        get => _memory;
        set { if (_memory == value) return; _memory = value; Raise(); Raise(nameof(MemoryText)); }
    }

    public double Cpu
    {
        get => _cpu;
        set { if (Math.Abs(_cpu - value) < 0.05) return; _cpu = value; Raise(); Raise(nameof(CpuText)); }
    }

    public int Count
    {
        get => _count;
        set { if (_count == value) return; _count = value; Raise(); Raise(nameof(CountText)); }
    }

    public string MemoryText => Ui.Size(_memory);
    public string CpuText => _cpu < 0.1 ? "0%" : $"{_cpu:0.#}%";
    public string CountText => _count > 1 ? $"{_count} processes" : "";

    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; Raise(); Raise(nameof(HasIcon)); }
    }

    public bool HasIcon => _icon != null;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Samples running processes, grouped by program, with processor use between two samples.</summary>
internal sealed class ProcessMonitor
{
    /// <summary>Ending these would crash or log out Windows.</summary>
    private static readonly HashSet<string> WindowsParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso", "svchost",
        "MemCompression", "Memory Compression", "dwm", "fontdrvhost", "sihost", "WUDFHost", "spoolsv", "SecurityHealthService",
        "MsMpEng", "NisSrv", "conhost", "dllhost", "taskhostw", "RuntimeBroker", "ctfmon", "StartMenuExperienceHost", "ShellExperienceHost",
    };

    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _last = [];
    private readonly Dictionary<int, string?> _paths = [];
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    public sealed record Sample(string Key, string Name, string? Path, string? Protected, List<int> Pids, long Memory, double Cpu);

    public List<Sample> Take()
    {
        var now = DateTime.UtcNow;
        int cores = Environment.ProcessorCount;
        int self = Environment.ProcessId;
        var seen = new HashSet<int>();
        var groups = new Dictionary<string, (string Name, string? Path, string? Protected, List<int> Pids, long Memory, double Cpu)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                int pid = p.Id;
                if (pid == 0) continue;
                seen.Add(pid);
                string processName = p.ProcessName;
                if (!_paths.TryGetValue(pid, out var path)) _paths[pid] = path = NativeFiles.ProcessPath((uint)pid);

                long memory = 0;
                try { memory = p.WorkingSet64; } catch { }
                double cpu = 0;
                try
                {
                    var total = p.TotalProcessorTime;
                    if (_last.TryGetValue(pid, out var prev))
                    {
                        double elapsed = (now - prev.At).TotalMilliseconds;
                        if (elapsed > 0) cpu = (total - prev.Cpu).TotalMilliseconds / elapsed / cores * 100;
                    }
                    _last[pid] = (total, now);
                }
                catch { }

                string? protectedWhy = pid == self ? "This is Laggy" : pid == 4 || WindowsParts.Contains(processName) ? "Windows needs this to keep running" : null;
                string key = processName.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? "svchost" : path ?? processName;
                string name = processName.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? "Service Host (Windows services)" : FriendlyName(path, processName);

                if (!groups.TryGetValue(key, out var g)) g = (name, path, protectedWhy, [], 0, 0);
                g.Pids.Add(pid);
                g.Memory += memory;
                g.Cpu += Math.Max(0, cpu);
                if (protectedWhy != null) g.Protected = protectedWhy;
                groups[key] = g;
            }
        }
        foreach (var gone in _last.Keys.Where(k => !seen.Contains(k)).ToList()) _last.Remove(gone);
        foreach (var gone in _paths.Keys.Where(k => !seen.Contains(k)).ToList()) _paths.Remove(gone);

        return groups.Select(kv => new Sample(kv.Key, kv.Value.Name, kv.Value.Path, kv.Value.Protected, kv.Value.Pids, kv.Value.Memory, Math.Min(100, kv.Value.Cpu))).ToList();
    }

    private static string FriendlyName(string? path, string processName)
    {
        if (path == null) return processName;
        lock (Names)
        {
            if (Names.TryGetValue(path, out var cached)) return cached;
            string name = processName;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(info.ProductName)) name = info.ProductName.Trim();
            }
            catch { }
            return Names[path] = name;
        }
    }

    /// <summary>Ends every process of a program. Returns how many could not be ended.</summary>
    public static int End(IEnumerable<int> pids)
    {
        int failed = 0;
        foreach (var pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
            catch { failed++; }
        }
        return failed;
    }
}
