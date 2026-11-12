using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Laggy.Net;

/// <summary>One reply to a TTL-limited ping: from the target itself (Success) or from a router on the way (TtlExpired).</summary>
public readonly record struct HopReply(IPStatus Status, IPAddress? From, double Ms)
{
    public bool Answered => Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded;
}

/// <summary>Latency probes: ICMP echo (no admin needed) and TCP connect timing for hosts that ignore ping.</summary>
public interface IPinger
{
    double? Icmp(IPAddress target, int timeoutMs = 1000);
    double? Tcp(IPAddress target, int port, int timeoutMs = 1000);
    Task<HopReply> TtlAsync(IPAddress target, int ttl, int timeoutMs);
    /// <summary>
    /// <paramref name="count"/> probes, one every <paramref name="intervalMs"/>, on a thread of their own so timing stays
    /// accurate. Uses TCP to <paramref name="tcpPort"/> when the target never answers ICMP. Stops early when cancelled.
    /// </summary>
    Task<PingStats> SeriesAsync(IPAddress target, int count, int intervalMs, int tcpPort, CancellationToken ct, Action<double?>? sample = null);
}

public sealed class Pinger : IPinger
{
    private static readonly byte[] Payload = new byte[32];

    public double? Icmp(IPAddress target, int timeoutMs = 1000)
    {
        try
        {
            using var ping = new Ping();
            var sw = Stopwatch.StartNew();
            var reply = ping.Send(target, timeoutMs, Payload);
            sw.Stop();
            return reply.Status == IPStatus.Success ? sw.Elapsed.TotalMilliseconds : null;
        }
        catch (PingException) { return null; }
        catch (NetworkInformationException) { return null; }
    }

    public double? Tcp(IPAddress target, int port, int timeoutMs = 1000)
    {
        try
        {
            using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            var sw = Stopwatch.StartNew();
            var connect = socket.ConnectAsync(target, port);
            try
            {
                if (!connect.Wait(timeoutMs))
                {
                    // The socket is closed below while the connect is still pending; observe its fault.
                    connect.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    return null;
                }
            }
            catch (AggregateException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                // A refusal is still a full round trip to the host.
            }
            return sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException or AggregateException or ObjectDisposedException) { return null; }
    }

    public async Task<HopReply> TtlAsync(IPAddress target, int ttl, int timeoutMs)
    {
        try
        {
            using var ping = new Ping();
            var sw = Stopwatch.StartNew();
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(timeoutMs), Payload, new PingOptions(ttl, true)).ConfigureAwait(false);
            sw.Stop();
            return new HopReply(reply.Status, reply.Address is { } a && !a.Equals(IPAddress.Any) ? a : null, sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex) when (ex is PingException or NetworkInformationException or InvalidOperationException)
        {
            return new HopReply(IPStatus.Unknown, null, double.NaN);
        }
    }

    public Task<PingStats> SeriesAsync(IPAddress target, int count, int intervalMs, int tcpPort, CancellationToken ct, Action<double?>? sample = null) =>
        Task.Factory.StartNew(() =>
        {
            // Some hosts never answer ping: decide once, up front, rather than mixing ICMP and TCP times.
            bool tcp = Icmp(target, 800) == null && Icmp(target, 800) == null && Tcp(target, tcpPort, 800) != null;
            var samples = new List<double?>(count);
            var start = Stopwatch.StartNew();
            for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
            {
                double? ms = tcp ? Tcp(target, tcpPort, 1000) : Icmp(target, 1000);
                samples.Add(ms);
                sample?.Invoke(ms);
                int wait = (int)((i + 1) * (long)intervalMs - start.ElapsedMilliseconds);
                if (wait > 0 && ct.WaitHandle.WaitOne(wait)) break;
            }
            return Stats.Compute(samples, tcp);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>The first address of a host name (IPv4 unless <paramref name="ipv6"/>), or null.</summary>
    public static async Task<IPAddress?> ResolveAsync(string host, bool ipv6 = false)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        try
        {
            var all = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            var family = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            return all.FirstOrDefault(a => a.AddressFamily == family) ?? (ipv6 ? null : all.FirstOrDefault());
        }
        catch (SocketException) { return null; }
    }

    /// <summary>Private, link-local, loopback and carrier-grade NAT addresses (not on the public internet).</summary>
    public static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || IsCarrierNat(ip);
    }

    /// <summary>100.64.0.0/10: addresses inside an ISP's own network.</summary>
    public static bool IsCarrierNat(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }
}
