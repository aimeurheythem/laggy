using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using DnsClient;

namespace Laggy.Net;

/// <summary>The network (AS number and owner) an address belongs to; tells your ISP's routers apart from the rest.</summary>
public sealed record AsnInfo(int Asn, string? Name);

public interface IAsnLookup
{
    Task<AsnInfo?> LookupAsync(IPAddress ip);
}

/// <summary>Team Cymru's IP-to-ASN service, asked over DNS (fast, no key, no HTTP).</summary>
public sealed class CymruAsnLookup(AsnDef def) : IAsnLookup
{
    private readonly LookupClient _dns = new(new LookupClientOptions { UseCache = true, Timeout = TimeSpan.FromSeconds(2), Retries = 1 });
    private readonly ConcurrentDictionary<string, Task<AsnInfo?>> _cache = new();
    private readonly ConcurrentDictionary<int, Task<string?>> _names = new();

    public Task<AsnInfo?> LookupAsync(IPAddress ip) => _cache.GetOrAdd(ip.ToString(), _ => Find(ip));

    private async Task<AsnInfo?> Find(IPAddress ip)
    {
        try
        {
            var name = ip.AddressFamily == AddressFamily.InterNetworkV6 ? Nibbles(ip) + "." + def.Origin6Zone : Reverse(ip) + "." + def.OriginZone;
            var origin = await Txt(name).ConfigureAwait(false);
            // "16509 | 18.132.0.0/14 | US | arin | 2019-10-07" (several AS numbers may be listed first)
            var first = origin?.Split('|')[0].Trim().Split(' ')[0];
            if (!int.TryParse(first, out var asn)) return null;
            var owner = await _names.GetOrAdd(asn, n => Owner(n)).ConfigureAwait(false);
            return new AsnInfo(asn, owner);
        }
        catch (Exception ex) when (ex is DnsResponseException or SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    private async Task<string?> Owner(int asn)
    {
        try
        {
            // "16509 | US | arin | 2005-09-29 | AMAZON-02, US"
            var text = await Txt($"AS{asn}.{def.NameZone}").ConfigureAwait(false);
            var parts = text?.Split('|');
            return parts is { Length: >= 5 } ? CleanName(parts[4]) : null;
        }
        catch (Exception ex) when (ex is DnsResponseException or SocketException or OperationCanceledException) { return null; }
    }

    /// <summary>"GOOGLE - Google LLC, US" becomes "Google LLC, US": Cymru puts the network handle before the organisation.</summary>
    internal static string CleanName(string raw)
    {
        var name = raw.Trim();
        int dash = name.IndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 && dash + 3 < name.Length ? name[(dash + 3)..].Trim() : name;
    }

    private async Task<string?> Txt(string name)
    {
        var result = await _dns.QueryAsync(name, QueryType.TXT).ConfigureAwait(false);
        return result.Answers.TxtRecords().SelectMany(r => r.Text).FirstOrDefault();
    }

    public static string Reverse(IPAddress ip) => string.Join('.', ip.GetAddressBytes().Reverse());

    public static string Nibbles(IPAddress ip) =>
        string.Join('.', ip.GetAddressBytes().SelectMany(b => new[] { b >> 4, b & 0xF }).Reverse().Select(n => n.ToString("x")));
}
