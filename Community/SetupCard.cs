using System.Net.NetworkInformation;

namespace Laggy.Community;

/// <summary>Facts about this PC that help others answer a question. No IP, PC name, user name, ISP, location or serials.</summary>
public sealed record SetupFacts(string Windows, string Cpu, IReadOnlyList<string> Gpus, double RamGb, string Connection,
    string LaggyVersion, IReadOnlyList<string> TweaksOn);

/// <summary>The "Attach my setup" text: built only when the user ticks the box, and shown to them before it is sent.</summary>
internal static class SetupCard
{
    public const int MaxLength = 1500;

    public static SetupFacts Read() => new(
        SystemInfo.Windows,
        SystemInfo.CpuShort,
        SafeGpus(),
        SystemInfo.RamGb,
        ConnectionKinds(),
        AppVersion(),
        Hub.All.Where(v => v.IsOn).Select(v => v.Title).ToList());

    public static string Format(SetupFacts f)
    {
        var lines = new List<string>
        {
            "Windows: " + f.Windows,
            "CPU: " + f.Cpu,
            "GPU: " + (f.Gpus.Count == 0 ? "unknown" : string.Join(", ", f.Gpus)),
            $"RAM: {Math.Round(f.RamGb):0} GB",
            "Connection: " + f.Connection,
            "Laggy: " + f.LaggyVersion,
        };
        var head = string.Join("\n", lines);
        if (f.TweaksOn.Count == 0) return head + "\nLaggy tweaks on: none";

        // Keep the whole card under the database limit: list tweaks until it would overflow, then count the rest.
        var shown = new List<string>();
        for (int i = 0; i < f.TweaksOn.Count; i++)
        {
            var rest = f.TweaksOn.Count - i - 1;
            var candidate = head + "\nLaggy tweaks on: " + string.Join(", ", shown.Append(f.TweaksOn[i])) + (rest > 0 ? $" and {rest} more" : "");
            if (candidate.Length > MaxLength) break;
            shown.Add(f.TweaksOn[i]);
        }
        int left = f.TweaksOn.Count - shown.Count;
        var tweaks = shown.Count == 0 ? $"{left} tweaks" : string.Join(", ", shown) + (left > 0 ? $" and {left} more" : "");
        var text = head + "\nLaggy tweaks on: " + tweaks;
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }

    private static IReadOnlyList<string> SafeGpus()
    {
        try { return SystemInfo.Gpus(); }
        catch { return []; }
    }

    /// <summary>"Wired", "Wi-Fi", or both when both are connected. Only the kind of link, never names or addresses.</summary>
    private static string ConnectionKinds()
    {
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.GetIPProperties().GatewayAddresses.Count > 0)
                .ToList();
            bool wifi = up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            bool wired = up.Any(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx);
            return wired && wifi ? "Wired and Wi-Fi" : wired ? "Wired" : wifi ? "Wi-Fi" : "Unknown";
        }
        catch { return "Unknown"; }
    }

    public static string AppVersion()
    {
        var v = typeof(SetupCard).Assembly.GetName().Version;
        return v == null ? "unknown" : $"{v.Major}.{v.Minor}.{v.Build}";
    }
}
