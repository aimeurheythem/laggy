namespace Laggy.Net;

/// <summary>Summary of a series of pings. Times in milliseconds; NaN when nothing came back.</summary>
public sealed record PingStats(int Sent, int Received, double Avg, double Min, double Max, double Median, double P95, double Jitter, bool Tcp = false)
{
    public static readonly PingStats None = new(0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);

    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
    public bool Answered => Received > 0;
}

public static class Stats
{
    /// <summary>The p-th percentile (0 to 100) of sorted values, interpolating between neighbours.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return double.NaN;
        if (sorted.Count == 1) return sorted[0];
        double rank = Math.Clamp(p, 0, 100) / 100 * (sorted.Count - 1);
        int low = (int)Math.Floor(rank);
        int high = Math.Min(low + 1, sorted.Count - 1);
        return sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
    }

    /// <summary>Mean absolute difference between consecutive values (RFC 3550 style jitter).</summary>
    public static double Jitter(IReadOnlyList<double> inOrder)
    {
        if (inOrder.Count < 2) return inOrder.Count == 1 ? 0 : double.NaN;
        double sum = 0;
        for (int i = 1; i < inOrder.Count; i++) sum += Math.Abs(inOrder[i] - inOrder[i - 1]);
        return sum / (inOrder.Count - 1);
    }

    /// <summary>Stats of a series in the order it was taken; null entries are lost pings.</summary>
    public static PingStats Compute(IReadOnlyList<double?> samples, bool tcp = false)
    {
        var got = samples.Where(s => s.HasValue).Select(s => s!.Value).ToList();
        if (got.Count == 0) return PingStats.None with { Sent = samples.Count, Tcp = tcp };
        var sorted = got.OrderBy(v => v).ToList();
        return new PingStats(samples.Count, got.Count, got.Average(), sorted[0], sorted[^1],
            Percentile(sorted, 50), Percentile(sorted, 95), Jitter(got), tcp);
    }

    /// <summary>"12 ms", "0.4 ms" or "–" when there is no value.</summary>
    public static string Ms(double ms) =>
        double.IsNaN(ms) ? "–" : ms < 10 ? $"{ms:0.0} ms" : $"{ms:0} ms";
}
