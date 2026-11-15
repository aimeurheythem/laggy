using System.Net;

namespace Laggy.Net;

public enum MatchChange { None, Started, Ended }

/// <summary>
/// Tells when a match starts and ends from the game's UDP packet counts per remote address (ETW, counts only). A match
/// is a steady packet stream with one server; menus and matchmaking send far fewer packets. The server of each match is
/// the address of that stream, so a new match with a new server is seen as a new match.
/// </summary>
public sealed class MatchDetector
{
    /// <summary>Packets a second (sent and received) that mark a match. Menus, keep-alives and short region probes stay below.</summary>
    public const double StartRate = 20;
    /// <summary>Below this the match is over (the server stopped sending).</summary>
    public const double EndRate = 3;
    /// <summary>Seconds of a steady stream before it counts as a match (short enough to show the server on the accept screen), and of quiet before it's over.</summary>
    public const double StartSeconds = 3, EndSeconds = 10;

    private Dictionary<IPAddress, long> _last = [];
    private IPAddress? _candidate;
    private double _busy, _quiet;

    /// <summary>The current match's server, or null between matches.</summary>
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

        if (Server == null)
        {
            var top = rates.Where(r => r.Value >= StartRate).OrderByDescending(r => r.Value).Select(r => r.Key).FirstOrDefault();
            if (top == null)
            {
                _candidate = null;
                _busy = 0;
                return MatchChange.None;
            }
            _busy = top.Equals(_candidate) ? _busy + seconds : seconds;
            _candidate = top;
            if (_busy < StartSeconds) return MatchChange.None;
            Server = top;
            Rate = rates[top];
            _candidate = null;
            _busy = _quiet = 0;
            return MatchChange.Started;
        }

        Rate = rates.GetValueOrDefault(Server);
        _quiet = Rate < EndRate ? _quiet + seconds : 0;
        if (_quiet < EndSeconds) return MatchChange.None;
        Server = null;
        _quiet = 0;
        return MatchChange.Ended;
    }
}
