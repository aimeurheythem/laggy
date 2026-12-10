using System.Net;

namespace Laggy.Net;

public enum MatchChange { None, Started, Ended, Switched }

/// <summary>
/// Tells when a match starts and ends from the game's packet counts per remote address (ETW, counts only; UDP, plus TCP
/// outside web ports for matches over a TCP relay). A match is a steady packet stream with one address; menus and
/// matchmaking send far fewer packets. A new match with a new server is a new match; a match whose stream moves to another
/// address (peer to peer falling back to a relay) stays the same match.
/// </summary>
public sealed class MatchDetector
{
    /// <summary>Packets a second (sent and received) that mark a match. Menus, keep-alives and short region probes stay below.</summary>
    public const double StartRate = 20;
    /// <summary>Below this the match is over (the server stopped sending).</summary>
    public const double EndRate = 3;
    /// <summary>Seconds of a steady stream before it counts as a match (short enough to show the server on the accept screen), and of quiet before it's over.</summary>
    public const double StartSeconds = 3, EndSeconds = 10;

    /// <summary>Seconds of quiet on the current address before a steady stream with another address takes over the match.</summary>
    public const double SwitchSeconds = 2;

    private Dictionary<IPAddress, long> _last = [];
    /// <summary>How long each address has had a steady stream, without a break. Every address keeps its own streak, so two
    /// streams side by side (a peer-to-peer opponent and a relay, or a server and a probe) don't keep resetting each other.</summary>
    private Dictionary<IPAddress, double> _busy = [];
    private double _quiet;

    /// <summary>The current match's other end (server, relay or peer-to-peer opponent), or null between matches.</summary>
    public IPAddress? Server { get; private set; }
    /// <summary>The server's packet rate at the last check.</summary>
    public double Rate { get; private set; }

    /// <param name="counts">Packets per address since the counting began (counts may reset to zero).</param>
    /// <param name="seconds">Time since the previous call.</param>
    public MatchChange Update(Dictionary<IPAddress, long> counts, double seconds)
    {
        var rates = counts.ToDictionary(c => c.Key, c =>
        {
            long d = c.Value - _last.GetValueOrDefault(c.Key);
            return (d < 0 ? c.Value : d) / seconds;
        });
        _last = counts;
        _busy = rates.Where(r => r.Value >= StartRate).ToDictionary(r => r.Key, r => _busy.GetValueOrDefault(r.Key) + seconds);

        IPAddress? Steady(IPAddress? except) => _busy.Where(b => b.Value >= StartSeconds && !b.Key.Equals(except))
            .OrderByDescending(b => rates[b.Key]).Select(b => b.Key).FirstOrDefault();

        if (Server == null)
        {
            if (Steady(null) is not { } top) return MatchChange.None;
            Server = top;
            Rate = rates[top];
            _quiet = 0;
            return MatchChange.Started;
        }

        Rate = rates.GetValueOrDefault(Server);
        _quiet = Rate < EndRate ? _quiet + seconds : 0;
        // The match moved: this address went quiet while another has a steady stream (a peer-to-peer match falling back
        // to a relay, or the game changing server). Same match, new address.
        if (_quiet >= SwitchSeconds && Steady(Server) is { } moved)
        {
            Server = moved;
            Rate = rates[moved];
            _quiet = 0;
            return MatchChange.Switched;
        }
        if (_quiet < EndSeconds) return MatchChange.None;
        Server = null;
        _quiet = 0;
        return MatchChange.Ended;
    }
}
