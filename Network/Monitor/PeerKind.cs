namespace Laggy.Net;

/// <summary>What the other end of a match is: a game server, a relay (Amazon Global Accelerator), or another player (peer to peer).</summary>
public enum PeerKind { Server, Relay, Player }

/// <summary>
/// Tells a match's other end apart. eFootball's Quick Match and Friend Match run peer to peer, so the "server" Laggy sees
/// can be the opponent's home connection; blocking it, or the relay the game falls back to, cuts that match.
/// </summary>
public static class Peers
{
    /// <summary>
    /// Words in a GeoIP organisation name that mean a data centre, not a home or mobile line. A heuristic: an unknown
    /// hosting company counts as a player, which only means Laggy won't block it.
    /// </summary>
    private static readonly string[] Hosting =
    [
        "google", "amazon", "microsoft", "azure", "valve", "akamai", "cloudflare", "tencent", "alibaba", "oracle", "ovh",
        "hetzner", "i3d", "gcore", "g-core", "riot", "blizzard", "epic games", "linode", "digitalocean", "vultr",
        "leaseweb", "konami", "equinix", "zenlayer", "datacamp", "choopa",
    ];

    /// <summary>The organisation in a place text like "Blida, DZ (Telecom Algeria)", or null.</summary>
    internal static string? Org(string? place)
    {
        if (place == null) return null;
        int open = place.LastIndexOf('('), close = place.LastIndexOf(')');
        return open >= 0 && close > open + 1 ? place[(open + 1)..close] : null;
    }

    /// <param name="isRelay">Whether the address is in Amazon's GLOBAL ranges (Global Accelerator); defaults to the saved Amazon list.</param>
    public static PeerKind Of(string address, string? place, Func<string, bool>? isRelay = null)
    {
        if ((isRelay ?? AwsGlobal)(address)) return PeerKind.Relay;
        // No place known yet: treated as a server, as before.
        if (Org(place) is not { } org) return PeerKind.Server;
        return Hosting.Any(h => org.Contains(h, StringComparison.OrdinalIgnoreCase)) ? PeerKind.Server : PeerKind.Player;
    }

    private static List<(uint First, uint Last)>? _global;
    private static object? _globalFrom;

    /// <summary>True when the address is in Amazon's GLOBAL ranges from the list the region lock saved (false without that list).</summary>
    internal static bool AwsGlobal(string address)
    {
        var saved = RegionLock.Aws.Saved();
        if (saved == null || RegionLock.Cidr(address + "/32") is not { } ip) return false;
        if (!ReferenceEquals(saved, _globalFrom))
        {
            _global = saved.Where(p => p.Scope == "global").Select(p => RegionLock.Cidr(p.Prefix)).OfType<(uint, uint)>().ToList();
            _globalFrom = saved;
        }
        return _global!.Any(r => ip.First >= r.First && ip.First <= r.Last);
    }

    public static string Label(PeerKind kind) => kind switch
    {
        PeerKind.Player => "Opponent (peer to peer)",
        PeerKind.Relay => "Relay (Amazon Global Accelerator)",
        _ => "Game server",
    };
}
