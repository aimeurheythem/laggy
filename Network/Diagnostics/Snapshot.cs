using System.Text.Json.Serialization;

namespace Laggy.Net;

public sealed class TargetResult
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public bool Router { get; set; }
    public PingStats Stats { get; set; } = PingStats.None;
}

/// <summary>One diagnostics run, saved as JSON so later runs can be compared with it.</summary>
public sealed class Snapshot
{
    public DateTime Taken { get; set; }
    public int Hour { get; set; }
    public string TimeOfDay { get; set; } = "";
    /// <summary>Quick (pings and route) or Full (adds speed and bufferbloat).</summary>
    public string Kind { get; set; } = "Quick";
    public AdapterReport Adapter { get; set; } = new();
    public List<TargetResult> Pings { get; set; } = [];
    public RouteResult? Route { get; set; }
    public BufferbloatResult? Load { get; set; }
    /// <summary>Why the run couldn't measure anything (no connection), or null.</summary>
    public string? Error { get; set; }

    [JsonIgnore] public string? File { get; set; }
    [JsonIgnore] public bool IsFull => Kind == "Full" && Load is { Error: null };

    public static string PartOfDay(int hour) => hour switch
    {
        >= 5 and < 12 => "morning",
        >= 12 and < 17 => "afternoon",
        >= 17 and < 22 => "evening",
        _ => "night",
    };

    public string Label => $"{Taken:ddd d MMM, HH:mm} ({TimeOfDay})";
}

/// <summary>Saved snapshots, newest first. The first full check becomes the baseline unless the user picks another.</summary>
internal sealed class SnapshotStore
{
    public string Save(Snapshot s)
    {
        var name = s.Taken.ToString("yyyyMMdd-HHmmss") + ".json";
        NetJson.Write(Path.Combine(NetPaths.Snapshots, name), s);
        s.File = name;
        var settings = NetSettings.Current;
        if (s.IsFull && (settings.BaselineFile == null || !File.Exists(Path.Combine(NetPaths.Snapshots, settings.BaselineFile))))
        {
            settings.BaselineFile = name;
            settings.Save();
        }
        return name;
    }

    public List<Snapshot> List(int max = 30)
    {
        var list = new List<Snapshot>();
        try
        {
            foreach (var path in Directory.GetFiles(NetPaths.Snapshots, "*.json").OrderByDescending(p => p).Take(max))
                if (NetJson.Read<Snapshot>(path) is { } s)
                {
                    s.File = Path.GetFileName(path);
                    list.Add(s);
                }
        }
        catch (IOException) { }
        return list;
    }

    /// <summary>The newest full check with a load result, reading files newest first only until one is found.</summary>
    public Snapshot? LatestFull()
    {
        try
        {
            foreach (var path in Directory.GetFiles(NetPaths.Snapshots, "*.json").OrderByDescending(p => p))
                if (NetJson.Read<Snapshot>(path) is { IsFull: true } s)
                {
                    s.File = Path.GetFileName(path);
                    return s;
                }
        }
        catch (IOException) { }
        return null;
    }

    public Snapshot? Baseline()
    {
        var file = NetSettings.Current.BaselineFile;
        if (file == null) return null;
        var s = NetJson.Read<Snapshot>(Path.Combine(NetPaths.Snapshots, file));
        if (s != null) s.File = file;
        return s;
    }

    public void SetBaseline(string file)
    {
        NetSettings.Current.BaselineFile = file;
        NetSettings.Current.Save();
        Log.Write("Network baseline set to " + file);
    }
}

/// <summary>Plain-language differences between two snapshots. Only measured values; nothing is estimated.</summary>
public static class SnapshotCompare
{
    /// <summary>One measured difference. Meaningful is false when the change is within normal run-to-run noise.</summary>
    public sealed record Line(string What, string Before, string After, double Change, bool Better, bool Meaningful);

    public static List<Line> Compare(Snapshot now, Snapshot before)
    {
        var lines = new List<Line>();
        foreach (var t in now.Pings.Where(p => p.Stats.Answered))
        {
            var old = before.Pings.FirstOrDefault(p => p.Name == t.Name && p.Stats.Answered);
            if (old == null) continue;
            var name = t.Router ? "your router" : t.Name;
            Add(lines, "Ping to " + name, old.Stats.Median, t.Stats.Median);
            Add(lines, "Jitter to " + name, old.Stats.Jitter, t.Stats.Jitter);
            if (old.Stats.LossPercent > 0 || t.Stats.LossPercent > 0)
                lines.Add(new Line("Loss to " + name, $"{old.Stats.LossPercent:0.#}%", $"{t.Stats.LossPercent:0.#}%",
                    t.Stats.LossPercent - old.Stats.LossPercent, t.Stats.LossPercent <= old.Stats.LossPercent,
                    Math.Abs(t.Stats.LossPercent - old.Stats.LossPercent) >= 1));
        }
        if (now.Load is { Error: null } l && before.Load is { Error: null } b)
        {
            // Same target on both sides only: a nearby server and an international one aren't comparable.
            foreach (var (label, nowPhase, oldPhase) in new[] { ("downloading", l.Download, b.Download), ("uploading", l.Upload, b.Upload) })
                foreach (var t in nowPhase.Targets)
                    if (oldPhase.Targets.FirstOrDefault(o => o.Name == t.Name) is { } o && o.Stats.Answered && t.Stats.Answered)
                        Add(lines, $"Ping to {t.Name} while {label} (95%)", o.Stats.P95, t.Stats.P95);
            lines.Add(new Line("Download speed", $"{b.Download.Mbps:0} Mbps", $"{l.Download.Mbps:0} Mbps", l.Download.Mbps - b.Download.Mbps, l.Download.Mbps >= b.Download.Mbps, Math.Abs(l.Download.Mbps - b.Download.Mbps) > b.Download.Mbps * 0.05));
            lines.Add(new Line("Upload speed", $"{b.Upload.Mbps:0} Mbps", $"{l.Upload.Mbps:0} Mbps", l.Upload.Mbps - b.Upload.Mbps, l.Upload.Mbps >= b.Upload.Mbps, Math.Abs(l.Upload.Mbps - b.Upload.Mbps) > b.Upload.Mbps * 0.05));
        }
        return lines;
    }

    private static void Add(List<Line> lines, string what, double before, double after)
    {
        if (double.IsNaN(before) || double.IsNaN(after)) return;
        lines.Add(new Line(what, Stats.Ms(before), Stats.Ms(after), after - before, after <= before, Meaningful(before, after)));
    }

    /// <summary>True when a latency change is bigger than normal run-to-run noise: max(1 ms, 5%).</summary>
    public static bool Meaningful(double before, double after) =>
        !double.IsNaN(before) && !double.IsNaN(after) && Math.Abs(after - before) > Math.Max(1, before * 0.05);
}
