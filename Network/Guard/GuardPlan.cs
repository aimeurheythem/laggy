namespace Laggy.Net;

public enum GuardMode { Unknown, CatchAll, PerApp }

/// <summary>Which QoS policies the Guard creates. Pure logic, so it can be unit tested.</summary>
public static class GuardPlan
{
    public const string Prefix = Edition.Prefix + "Guard_";
    public const string AllName = Prefix + "All";

    /// <summary>
    /// Catch-all: one capped policy for every app, plus an uncapped policy for the game and each never-limit app (a
    /// policy naming an app wins over one that matches all apps). Per-app: nothing up front; apps are capped as they
    /// start uploading (see <see cref="ForApp"/>).
    /// </summary>
    public static List<QosPolicy> Start(GuardMode mode, ulong limitBps, IEnumerable<string> freeExes, string store, ISet<string>? skip = null)
    {
        var list = new List<QosPolicy>();
        if (mode != GuardMode.CatchAll) return list;
        list.Add(new QosPolicy(AllName, null, limitBps, store));
        foreach (var exe in freeExes.Select(e => e.ToLowerInvariant()).Distinct())
            if (skip == null || !skip.Contains(exe))
                list.Add(new QosPolicy(Prefix + "Free_" + PowerShellQosStore.Safe(exe), exe, PowerShellQosStore.Unlimited, store));
        return list;
    }

    /// <summary>Per-app mode: a capped policy for one app that uploads during the match.</summary>
    public static QosPolicy ForApp(string exe, ulong limitBps, string store) =>
        new(Prefix + "Cap_" + PowerShellQosStore.Safe(exe.ToLowerInvariant()), exe.ToLowerInvariant(), limitBps, store);

    /// <summary>The upload limit for other apps: a share of the measured upload, never below 1 Mbps.</summary>
    public static ulong LimitBps(double uploadMbps, int percent) =>
        (ulong)Math.Max(1_000_000, uploadMbps * 1e6 * Math.Clamp(percent, 50, 95) / 100.0);

    /// <summary>Apps the Guard never limits: the game's exes plus the never-limit list, as lower-case exe names.</summary>
    public static HashSet<string> FreeExes(RunningGame game, IEnumerable<string> neverLimit)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(game.Exe).ToLowerInvariant() };
        foreach (var e in neverLimit) set.Add(Path.GetFileName(e).ToLowerInvariant());
        return set;
    }

    /// <summary>Uploads at this rate or more count as heavy (worth a warning for a never-limit app, a cap in per-app mode).</summary>
    public static double HeavyMbps(double limitMbps) => Math.Max(1, limitMbps * 0.25);
}
