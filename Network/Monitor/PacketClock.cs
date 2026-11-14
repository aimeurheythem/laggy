namespace Laggy.Net;

/// <summary>The game's real packets with the match server, from Windows' event tracing: rates over the last 5 seconds and the longest silence since the previous read.</summary>
public readonly record struct PacketFlow(double InPerSec, double OutPerSec, double MaxGapMs, int Arrived);

/// <summary>
/// Turns packet timestamps (milliseconds, Windows' own event times) into rates and gaps. A gap is the time between two
/// packets arriving from the server; a long one is a stall the player feels. Not thread-safe: the caller locks.
/// </summary>
public sealed class PacketClock
{
    public const double WindowMs = 5000;

    private readonly Queue<double> _in = new(), _out = new();
    private double _first = double.NaN, _last = double.NaN, _maxGap;
    private int _arrived;

    public void Received(double ms)
    {
        if (double.IsNaN(_first)) _first = ms;
        if (!double.IsNaN(_last) && ms > _last) _maxGap = Math.Max(_maxGap, ms - _last);
        _last = Math.Max(ms, double.IsNaN(_last) ? ms : _last);
        _arrived++;
        Push(_in, ms);
    }

    public void Sent(double ms) => Push(_out, ms);

    private static void Push(Queue<double> q, double ms)
    {
        q.Enqueue(ms);
        while (q.Count > 0 && q.Peek() < ms - WindowMs) q.Dequeue();
        if (q.Count > 20_000) q.Dequeue(); // bounded, whatever happens
    }

    /// <summary>Rates over the last 5 seconds (less right after the start) and the longest gap since the previous call.</summary>
    public PacketFlow Take()
    {
        double span = double.IsNaN(_first) ? WindowMs : Math.Clamp(_last - _first, 1000, WindowMs);
        var flow = new PacketFlow(_in.Count * 1000 / span, _out.Count * 1000 / span, _maxGap, _arrived);
        _maxGap = 0;
        _arrived = 0;
        return flow;
    }

    /// <summary>A gap worth calling a stall: four missed packets at the current rate, and never under 150 ms.</summary>
    public static double StallThreshold(double inPerSec) => Math.Max(150, inPerSec > 0 ? 4000 / inPerSec : 150);
}
