using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace Laggy.Net;

/// <summary>Result of the Guard check: does a QoS limit really cap upload on this PC, and does an app policy escape it?</summary>
public sealed class GuardCheckResult
{
    public DateTime Taken { get; set; }
    public string Store { get; set; } = PowerShellQosStore.Temporary;
    public GuardMode Mode { get; set; }
    public double FreeMbps { get; set; }
    public double LimitMbps { get; set; }
    public double CappedMbps { get; set; }
    public double EscapedMbps { get; set; }
    public bool CapWorks { get; set; }
    public bool EscapeWorks { get; set; }
    /// <summary>Ping to the far target while uploading, without and with the limit: the proof.</summary>
    public PingStats PingFree { get; set; } = PingStats.None;
    public PingStats PingCapped { get; set; } = PingStats.None;
    public PingStats PingIdle { get; set; } = PingStats.None;
    public string? Error { get; set; }

    public static string FilePath => Path.Combine(NetPaths.Root, "guard-check.json");
    public static GuardCheckResult? Load() => NetJson.Read<GuardCheckResult>(FilePath);
    public void Save() => NetJson.Write(FilePath, this);

    /// <summary>Catch-all needs both checks; per-app needs only that a cap works.</summary>
    public static GuardMode ModeFor(bool capWorks, bool escapeWorks) =>
        capWorks && escapeWorks ? GuardMode.CatchAll : capWorks ? GuardMode.PerApp : GuardMode.Unknown;

    /// <summary>The cap works when the capped rate stays near the limit and clearly below the free rate.</summary>
    public static bool Capped(double free, double limit, double capped) => capped <= limit * 1.15 && capped < free * 0.92;

    /// <summary>The escape works when the app with its own uncapped policy goes clearly past the limit.</summary>
    public static bool Escaped(double limit, double escaped) => escaped > limit * 1.2;
}

/// <summary>
/// About 40 seconds, no game running: uploads with curl.exe (part of Windows) while measuring the adapter's real send rate
/// and ping. 1) no limit, 2) a temporary catch-all limit, 3) the limit plus an uncapped policy for curl.exe. Every test
/// policy is in the journal before it's created and removed at the end.
/// </summary>
public sealed class GuardCheck(IQosStore qos, IPinger pinger, IAdapterProbe adapters, NetConfig config)
{
    private const int PhaseSeconds = 8;
    private const string TestAll = Edition.Prefix + "GuardCheck_All";
    private const string TestCurl = Edition.Prefix + "GuardCheck_Curl";

    public async Task<GuardCheckResult> RunAsync(int limitPercent, Func<string?> gameRunning, IProgress<string>? progress, CancellationToken outer)
    {
        var r = new GuardCheckResult { Taken = DateTime.Now };
        if (TweakEngine.ReadOnly) { r.Error = "The Guard check creates QoS policies, which needs Laggy to run as administrator."; return r; }
        if (gameRunning() is { } game) { r.Error = $"{game} is running. The Guard check uploads at full speed, so it only runs with no game open."; return r; }
        var curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
        if (!File.Exists(curl)) { r.Error = "curl.exe isn't in " + Environment.SystemDirectory + ", so Laggy can't run the check."; return r; }
        var adapter = adapters.Read();
        if (!adapter.Connected || adapter.Id == null) { r.Error = "No network connection."; return r; }
        var far = await Pinger.ResolveAsync(config.SpeedTest.PingHosts.LastOrDefault() ?? config.RouteTarget).ConfigureAwait(false);
        if (far == null) { r.Error = "Couldn't reach the ping target. Is the internet connected?"; return r; }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        string? stoppedFor = null;
        var watch = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                if (gameRunning() is { } g) { stoppedFor = g; cts.Cancel(); break; }
                try { await Task.Delay(1000, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        });
        var file = Path.Combine(NetPaths.Root, "guard-check-upload.bin");
        var journal = GuardJournal.Read() ?? new GuardJournal { Started = DateTime.Now, Game = "Guard check" };
        var stores = new[] { PowerShellQosStore.Temporary, PowerShellQosStore.Saved };
        try
        {
            WriteRandom(file, 25_000_000);
            progress?.Report("Measuring ping with the connection idle");
            r.PingIdle = await pinger.SeriesAsync(far, 15, 200, 443, cts.Token).ConfigureAwait(false);

            progress?.Report($"Uploading with no limit ({PhaseSeconds} s)");
            (r.FreeMbps, r.PingFree) = await Phase(curl, file, adapter.Id, far, cts.Token).ConfigureAwait(false);
            if (r.FreeMbps < 2) { r.Error = $"The test upload only reached {r.FreeMbps:0.0} Mbps, too little to test a limit."; return r; }
            r.LimitMbps = r.FreeMbps * Math.Clamp(limitPercent, 50, 95) / 100.0;
            ulong limit = (ulong)(r.LimitMbps * 1e6);

            string? storeError = null;
            foreach (var store in stores)
            {
                r.Store = store;
                try { await Create(journal, [new QosPolicy(TestAll, null, limit, store)]).ConfigureAwait(false); }
                catch (IOException ex)
                {
                    storeError = ex.Message;
                    await Remove(journal).ConfigureAwait(false);
                    continue;
                }
                progress?.Report($"Uploading with a {r.LimitMbps:0.#} Mbps limit for all apps ({PhaseSeconds} s)");
                (r.CappedMbps, r.PingCapped) = await Phase(curl, file, adapter.Id, far, cts.Token).ConfigureAwait(false);
                r.CapWorks = GuardCheckResult.Capped(r.FreeMbps, r.LimitMbps, r.CappedMbps);
                if (r.CapWorks) break;
                await Remove(journal).ConfigureAwait(false);
            }
            if (r.CapWorks)
            {
                await Create(journal, [new QosPolicy(TestCurl, "curl.exe", PowerShellQosStore.Unlimited, r.Store)]).ConfigureAwait(false);
                progress?.Report($"Uploading with the limit, curl.exe allowed full speed ({PhaseSeconds} s)");
                (r.EscapedMbps, _) = await Phase(curl, file, adapter.Id, far, cts.Token).ConfigureAwait(false);
                r.EscapeWorks = GuardCheckResult.Escaped(r.LimitMbps, r.EscapedMbps);
            }
            r.Mode = GuardCheckResult.ModeFor(r.CapWorks, r.EscapeWorks);
            if (r.Mode == GuardMode.Unknown)
                r.Error = storeError ?? "Windows didn't limit the upload in either policy store, so Bandwidth Guard can't work on this PC.";
            Log.Write($"Guard check: free {r.FreeMbps:0.0} Mbps, limit {r.LimitMbps:0.0}, capped {r.CappedMbps:0.0}, escaped {r.EscapedMbps:0.0} ({r.Store}) => {r.Mode}");
            r.Save();
        }
        catch (OperationCanceledException)
        {
            r.Error = stoppedFor != null ? $"Stopped because {stoppedFor} started." : "Stopped.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            r.Error = "The check couldn't run: " + ex.Message;
        }
        finally
        {
            cts.Cancel();
            try { await watch.ConfigureAwait(false); } catch { }
            await Remove(journal).ConfigureAwait(false);
            if (journal.Policies.Count == 0 && !journal.DoCapped && journal.OneDriveStopped == null) GuardJournal.Delete();
            try { File.Delete(file); } catch (IOException) { }
        }
        return r;
    }

    private async Task Create(GuardJournal journal, List<QosPolicy> policies)
    {
        journal.Policies.AddRange(policies.Select(p => new GuardJournal.PolicyRef(p.Name, p.Store)));
        journal.Save();
        if (await qos.CreateAsync(policies).ConfigureAwait(false) is { } error) throw new IOException(error);
    }

    private async Task Remove(GuardJournal journal)
    {
        var mine = journal.Policies.Where(p => p.Name.StartsWith(Edition.Prefix + "GuardCheck_", StringComparison.Ordinal)).ToList();
        if (mine.Count == 0) return;
        if (!await qos.RemoveAsync(mine.Select(p => (p.Name, p.Store))).ConfigureAwait(false)) return; // stays journaled
        journal.Policies.RemoveAll(mine.Contains);
        journal.Save();
    }

    /// <summary>4 curl uploads in a loop; the adapter's send counter gives the real rate (after a 1-second ramp-up).</summary>
    private async Task<(double Mbps, PingStats Ping)> Phase(string curl, string file, string adapterId, IPAddress far, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var uploads = Enumerable.Range(0, 4).Select(_ => Task.Run(() => UploadLoop(curl, file, stop.Token))).ToArray();
        var ping = pinger.SeriesAsync(far, PhaseSeconds * 5, 200, 443, stop.Token);
        try
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            long start = Sent(adapterId);
            var sw = Stopwatch.StartNew();
            await Task.Delay((PhaseSeconds - 1) * 1000, ct).ConfigureAwait(false);
            long end = Sent(adapterId);
            return ((end - start) * 8 / sw.Elapsed.TotalSeconds / 1e6, await ping.ConfigureAwait(false));
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(uploads).ConfigureAwait(false);
            try { await ping.ConfigureAwait(false); } catch { }
        }
    }

    private void UploadLoop(string curl, string file, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Process? p = null;
            try
            {
                var psi = new ProcessStartInfo(curl) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-s", "-o", "NUL", "-X", "POST", "--data-binary", "@" + file, "--max-time", "20", config.SpeedTest.UpUrl })
                    psi.ArgumentList.Add(a);
                p = Process.Start(psi);
                if (p == null) return;
                while (!p.WaitForExit(200))
                    if (ct.IsCancellationRequested) { p.Kill(); break; }
                if (p.HasExited && p.ExitCode != 0 && !ct.IsCancellationRequested) ct.WaitHandle.WaitOne(500);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return; }
            finally { p?.Dispose(); }
        }
    }

    private static long Sent(string adapterId) =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == adapterId)?.GetIPStatistics().BytesSent ?? 0;

    private static void WriteRandom(string path, int bytes)
    {
        var buffer = new byte[1 << 20];
        Random.Shared.NextBytes(buffer);
        using var f = File.Create(path);
        for (int written = 0; written < bytes; written += buffer.Length) f.Write(buffer, 0, Math.Min(buffer.Length, bytes - written));
    }
}
