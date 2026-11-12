using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Laggy.Net;

public sealed record GeoInfo(string? City, string? Region, string? Country, string? Org)
{
    public string Text => string.Join(", ", new[] { City, Country }.Where(s => !string.IsNullOrWhiteSpace(s))) +
                          (string.IsNullOrWhiteSpace(Org) ? "" : $" ({Org})");
}

public interface IGeoIp
{
    Task<GeoInfo?> LookupAsync(IPAddress ip);
}

/// <summary>
/// Where an address is, from ipinfo.io (free, no key). Only the game server's address is sent. Results are cached in
/// Network\geoip-cache.json so each server is looked up once.
/// </summary>
public sealed class IpInfoGeoIp(GeoIpDef def) : IGeoIp
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly object _gate = new();
    private Dictionary<string, GeoInfo>? _cache;

    private static string CacheFile => Path.Combine(NetPaths.Root, "geoip-cache.json");

    public async Task<GeoInfo?> LookupAsync(IPAddress ip)
    {
        if (Pinger.IsPrivate(ip)) return null;
        var key = ip.ToString();
        lock (_gate)
        {
            _cache ??= NetJson.Read<Dictionary<string, GeoInfo>>(CacheFile) ?? [];
            if (_cache.TryGetValue(key, out var hit)) return hit;
        }
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(string.Format(def.Url, key)).ConfigureAwait(false));
            var root = doc.RootElement;
            string? S(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            // "AS32590 Valve Corporation" becomes "Valve Corporation".
            var org = S("org");
            if (org != null && org.StartsWith("AS", StringComparison.Ordinal) && org.IndexOf(' ') is > 0 and var space) org = org[(space + 1)..];
            var info = new GeoInfo(S("city"), S("region"), S("country"), org);
            lock (_gate)
            {
                _cache![key] = info;
                if (_cache.Count > 500) _cache.Remove(_cache.Keys.First());
                NetJson.Write(CacheFile, _cache);
            }
            return info;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }
}
