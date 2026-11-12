using System.Text;

namespace Laggy.Net;

/// <summary>
/// --nettest &lt;output file&gt; [quick|full]: runs the diagnostics without the window, read-only, and writes a text report.
/// Used to check the measurements from a script; nothing in Windows is changed.
/// </summary>
internal static class NetTest
{
    public static async Task RunAsync(string outFile, string what)
    {
        var sb = new StringBuilder();
        void Line(string s) => sb.AppendLine(s);
        try
        {
            Line($"Laggy nettest {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({what})");
            Line($"Config: {NetConfigStore.FilePath} version {NetServices.Config.Version}" + (NetConfigStore.LoadError != null ? " ERROR " + NetConfigStore.LoadError : ""));
            if (what is "quick" or "full")
            {
                var progress = new Progress<string>(_ => { });
                var snap = await NetServices.Diagnoser().RunAsync(what == "full", progress, CancellationToken.None);
                Write(sb, snap);
                NetServices.Snapshots.Save(snap);
                Line("Snapshot: " + Path.Combine(NetPaths.Snapshots, snap.File ?? "?"));
            }
            Line("NETTEST OK");
        }
        catch (Exception ex)
        {
            Line("NETTEST FAIL " + ex);
        }
        File.WriteAllText(outFile, sb.ToString());
    }

    public static void Write(StringBuilder sb, Snapshot s)
    {
        var a = s.Adapter;
        sb.AppendLine($"Adapter: {a.Kind} | {a.Description} | {a.LinkText} | gateway {a.GatewayV4} | IPv6 {(a.HasIPv6 ? "yes" : "no")} | DNS {string.Join(", ", a.DnsServers)}");
        if (a.Vpn != null) sb.AppendLine($"VPN: {a.Vpn} (route: {a.VpnIsRoute})");
        if (a.Proxy != null) sb.AppendLine("Proxy: " + a.Proxy);
        if (a.HasVirtualSwitch) sb.AppendLine("Hyper-V virtual switch present");
        if (s.Error != null) sb.AppendLine("ERROR " + s.Error);
        foreach (var p in s.Pings)
        {
            var t = p.Stats;
            sb.AppendLine($"Ping {p.Name,-18} {p.Address,-16} {(t.Tcp ? "TCP " : "ICMP")} sent {t.Sent} recv {t.Received} loss {t.LossPercent:0.#}% " +
                $"avg {t.Avg:0.00} min {t.Min:0.00} med {t.Median:0.00} p95 {t.P95:0.00} max {t.Max:0.00} jitter {t.Jitter:0.00}");
        }
        if (s.Route is { } r)
        {
            sb.AppendLine($"Route to {r.Target}: reached {r.Reached}, {r.Rounds} rounds");
            foreach (var h in r.Hops)
                sb.AppendLine($"  {h.Ttl,2} {h.Address ?? "*",-16} {(h.IsPrivate ? "private" : "public "),-7} AS{h.Asn?.ToString() ?? "?",-6} {h.AsName ?? "",-28} loss {h.LossPercent,5:0.#}% med {h.Median,7:0.0} p95 {h.P95,7:0.0}");
            if (r.Verdict is { } v) sb.AppendLine($"Verdict: {v.Where} | {v.Headline} | {v.Detail}");
        }
        if (s.Load is { } l)
        {
            sb.AppendLine($"Load test: grade {l.Grade} (upload worse: {l.UploadWorse})" + (l.Error != null ? " ERROR " + l.Error : ""));
            foreach (var t in l.IdleTargets) sb.AppendLine($"  idle     {t.Name,-8} med {t.Stats.Median:0.0} p95 {t.Stats.P95:0.0} loss {t.Stats.LossPercent:0.#}%");
            foreach (var (name, phase) in new[] { ("download", l.Download), ("upload", l.Upload) })
            {
                sb.AppendLine($"  {name,-8} {phase.Mbps:0.0} Mbps, graded on {phase.PingTarget}: rise {phase.RiseMs:0.0} grade {phase.Grade}");
                foreach (var t in phase.Targets) sb.AppendLine($"           {t.Name,-8} med {t.Stats.Median:0.0} p95 {t.Stats.P95:0.0} max {t.Stats.Max:0.0} loss {t.Stats.LossPercent:0.#}%");
            }
        }
    }
}
