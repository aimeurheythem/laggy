using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace Laggy.Net;

/// <summary>Ping while the connection is full in one direction, and the speed reached.</summary>
public sealed class LoadPhase
{
    /// <summary>Every target's ping during this phase.</summary>
    public List<TargetResult> Targets { get; set; } = [];
    /// <summary>The target whose ping rose most (what the grade is based on).</summary>
    public string PingTarget { get; set; } = "";
    public PingStats Ping { get; set; } = PingStats.None;
    public double Mbps { get; set; }
    /// <summary>95th-percentile ping under load minus the idle median.</summary>
    public double RiseMs { get; set; }
    /// <summary>Extra pings lost under load (worst target), in percent.</summary>
    public double LossPercent { get; set; }
    public string Grade { get; set; } = "";
}

public sealed class BufferbloatResult
{
    public List<TargetResult> IdleTargets { get; set; } = [];
    /// <summary>Idle ping of the first target, for display.</summary>
    public PingStats Idle { get; set; } = PingStats.None;
    public LoadPhase Download { get; set; } = new();
    public LoadPhase Upload { get; set; } = new();
    /// <summary>The worse of the download and upload grades.</summary>
    public string Grade { get; set; } = "";
    public bool UploadWorse { get; set; }
    /// <summary>Why the test stopped early, or null when it finished.</summary>
    public string? Error { get; set; }
}

/// <summary>Bufferbloat grading on the rise of the 95th-percentile ping under load (spikes are what you feel in a match).</summary>
public static class Bufferbloat
{
    public static readonly string[] Order = ["A+", "A", "B", "C", "D", "F"];

    public static string GradeFor(double riseMs) =>
        double.IsNaN(riseMs) ? "" : riseMs < 5 ? "A+" : riseMs < 30 ? "A" : riseMs < 60 ? "B" : riseMs < 200 ? "C" : riseMs < 400 ? "D" : "F";

    public static double Rise(PingStats idle, PingStats loaded) =>
        !idle.Answered || !loaded.Answered ? double.NaN : Math.Max(0, loaded.P95 - idle.Median);

    /// <summary>
    /// Pings lost under load cap the grade: a line that drops packets when full instead of queueing them shows little
    /// delay but still loses game packets. Under 1% doesn't count; 1-3% is at best B, 3-10% C, 10% or more D.
    /// </summary>
    public static string LossCap(double lossPercent) =>
        lossPercent >= 10 ? "D" : lossPercent >= 3 ? "C" : lossPercent >= 1 ? "B" : "A+";

    /// <summary>Position in A+ .. F (0 best); unknown grades sort last.</summary>
    public static int Rank(string grade) => Array.IndexOf(Order, grade) is var i && i >= 0 ? i : Order.Length;

    public static string Worse(string a, string b) => Rank(a) >= Rank(b) ? a : b;

    /// <summary>Grades each phase on the target whose ping rose most, then the whole test on the worse phase.</summary>
    public static void Grade(BufferbloatResult r)
    {
        r.Idle = r.IdleTargets.FirstOrDefault()?.Stats ?? PingStats.None;
        foreach (var phase in new[] { r.Download, r.Upload })
        {
            phase.RiseMs = double.NaN;
            phase.LossPercent = 0;
            foreach (var t in phase.Targets)
            {
                var idle = r.IdleTargets.FirstOrDefault(i => i.Address == t.Address)?.Stats ?? PingStats.None;
                // Loss that was already there when idle isn't caused by the load.
                phase.LossPercent = Math.Max(phase.LossPercent, Math.Max(0, t.Stats.LossPercent - idle.LossPercent));
                double rise = Rise(idle, t.Stats);
                if (double.IsNaN(rise) || (!double.IsNaN(phase.RiseMs) && rise <= phase.RiseMs)) continue;
                phase.RiseMs = rise;
                phase.Ping = t.Stats;
                phase.PingTarget = t.Name;
            }
            phase.Grade = double.IsNaN(phase.RiseMs) ? "" : Worse(GradeFor(phase.RiseMs), LossCap(phase.LossPercent));
        }
        r.UploadWorse = Rank(r.Upload.Grade) > Rank(r.Download.Grade)
            || (r.Upload.Grade == r.Download.Grade && r.Upload.RiseMs > r.Download.RiseMs);
        r.Grade = r.UploadWorse ? r.Upload.Grade : r.Download.Grade;
    }
}

public interface ILoadTester
{
    /// <summary>
    /// Idle ping, then ping while downloading, then while uploading. <paramref name="gameRunning"/> is checked every
    /// second; the test stops at once when it returns a game's name.
    /// </summary>
    Task<BufferbloatResult> RunAsync(Func<string?> gameRunning, IProgress<string>? progress, CancellationToken ct);
}

/// <summary>Speed and bufferbloat against Cloudflare's public speed test, several parallel streams.</summary>
public sealed class CloudflareLoadTester(SpeedTestDef def, IPinger pinger) : ILoadTester
{
    private const int PingIntervalMs = 200;

    private sealed class Counter
    {
        private long _value;
        public void Add(long n) => Interlocked.Add(ref _value, n);
        public long Value => Interlocked.Read(ref _value);
    }

    public async Task<BufferbloatResult> RunAsync(Func<string?> gameRunning, IProgress<string>? progress, CancellationToken outer)
    {
        var result = new BufferbloatResult();
        if (gameRunning() is string already)
        {
            result.Error = $"{already} is running. Speed and bufferbloat tests never run during a game.";
            return result;
        }
        // A nearby and a far target: bloat on the line shows on both, bloat on international links only on the far one.
        var targets = new List<TargetResult>();
        foreach (var host in def.PingHosts)
            if (await Pinger.ResolveAsync(host).ConfigureAwait(false) is { } ip)
                targets.Add(new TargetResult { Name = host, Address = ip.ToString() });
        if (targets.Count == 0)
        {
            result.Error = "Couldn't find the ping targets. Is the internet connected?";
            return result;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        string? stoppedFor = null;
        var watch = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                if (gameRunning() is string game)
                {
                    stoppedFor = game;
                    cts.Cancel();
                    break;
                }
                try { await Task.Delay(1000, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        });

        try
        {
            progress?.Report("Measuring ping with the connection idle (5 s)");
            result.IdleTargets = await PingAll(targets, 25, cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            progress?.Report($"Downloading at full speed while measuring ping ({def.Seconds} s)");
            result.Download = await Phase(true, targets, cts.Token).ConfigureAwait(false);
            progress?.Report($"Uploading at full speed while measuring ping ({def.Seconds} s)");
            result.Upload = await Phase(false, targets, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result.Error = stoppedFor != null ? $"Stopped because {stoppedFor} started. Heavy tests never run during a game." : "Stopped.";
        }
        catch (HttpRequestException ex)
        {
            result.Error = "Couldn't reach the speed test server: " + ex.Message;
        }
        finally
        {
            cts.Cancel();
            try { await watch.ConfigureAwait(false); } catch { }
        }
        Bufferbloat.Grade(result);
        return result;
    }

    private async Task<List<TargetResult>> PingAll(List<TargetResult> targets, int count, CancellationToken ct)
    {
        var stats = await Task.WhenAll(targets.Select(t => pinger.SeriesAsync(IPAddress.Parse(t.Address), count, PingIntervalMs, 443, ct))).ConfigureAwait(false);
        return targets.Select((t, i) => new TargetResult { Name = t.Name, Address = t.Address, Stats = stats[i] }).ToList();
    }

    private async Task<LoadPhase> Phase(bool download, List<TargetResult> targets, CancellationToken ct)
    {
        var bytes = new Counter();
        using var http = NewClient();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ping = PingAll(targets, def.Seconds * 1000 / PingIntervalMs, stop.Token);
        var errors = new List<Exception>();
        var workers = Enumerable.Range(0, Math.Max(1, def.Streams)).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (download) await Download(http, bytes, stop.Token).ConfigureAwait(false);
                    else await Upload(http, bytes, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
            {
                lock (errors) errors.Add(ex);
            }
        })).ToArray();

        // Skip the first second (TCP is still ramping up), then measure the steady rate.
        long warm, end;
        double t0, t1;
        List<TargetResult> stats;
        try
        {
            var sw = Stopwatch.StartNew();
            await Task.Delay(1000, ct).ConfigureAwait(false);
            warm = bytes.Value;
            t0 = sw.Elapsed.TotalSeconds;
            await Task.Delay(Math.Max(1000, (def.Seconds - 1) * 1000), ct).ConfigureAwait(false);
            end = bytes.Value;
            t1 = sw.Elapsed.TotalSeconds;
        }
        finally
        {
            // Also on cancel: stop and wait for the streams before the client is disposed.
            stop.Cancel();
            await Task.WhenAll(workers).ConfigureAwait(false);
            stats = await ping.ConfigureAwait(false);
        }
        if (errors.Count == workers.Length && end == 0) throw new HttpRequestException(errors[0].Message, errors[0]);
        return new LoadPhase { Targets = stats, Mbps = (end - warm) * 8 / Math.Max(0.1, t1 - t0) / 1e6 };
    }

    private async Task Download(HttpClient http, Counter bytes, CancellationToken ct)
    {
        using var response = await http.GetAsync(string.Format(def.DownUrl, 25_000_000), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) bytes.Add(n);
    }

    private async Task Upload(HttpClient http, Counter bytes, CancellationToken ct)
    {
        using var content = new CountingContent(25_000_000, bytes);
        using var response = await http.PostAsync(def.UpUrl, content, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static HttpClient NewClient()
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 16,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
        };
        // HTTP/1.1 so each stream is its own TCP connection, like a real parallel speed test.
        var http = new HttpClient(handler)
        {
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Laggy-speedtest/1.0");
        return http;
    }

    /// <summary>Random bytes (so nothing on the way can compress them), counted as they are sent.</summary>
    private sealed class CountingContent(long total, Counter bytes) : HttpContent
    {
        private static readonly byte[] Chunk = MakeChunk();

        private static byte[] MakeChunk()
        {
            var b = new byte[64 * 1024];
            Random.Shared.NextBytes(b);
            return b;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            long left = total;
            while (left > 0)
            {
                int n = (int)Math.Min(Chunk.Length, left);
                await stream.WriteAsync(Chunk.AsMemory(0, n), ct).ConfigureAwait(false);
                bytes.Add(n);
                left -= n;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = total;
            return true;
        }
    }
}
