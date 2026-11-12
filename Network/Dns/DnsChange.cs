using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>The DNS server picked on the DNS tab: what Laggy sets on the active adapters.</summary>
public sealed class DnsChoice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> V4 { get; set; } = [];
    public List<string> V6 { get; set; } = [];
}

/// <summary>
/// Sets the chosen DNS servers (IPv4, and IPv6 where the adapter has IPv6) on every connected adapter with a gateway,
/// through netsh. The backup is each adapter's own list per family; an empty list means "from DHCP" and is put back
/// as DHCP. The DNS cache is flushed after each change.
/// </summary>
public sealed class DnsChange(Func<DnsChoice?> choice) : IChange
{
    private const string V4Key = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
    private const string V6Key = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";

    internal sealed record Adapter(string Guid, string Alias, bool HasV6);

    /// <summary>Up, not loopback or tunnel, with a default gateway: the adapters the internet goes through.</summary>
    internal static List<Adapter> Active()
    {
        var list = new List<Adapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            if (!props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any))) continue;
            bool v6 = props.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal);
            list.Add(new Adapter(nic.Id, nic.Name, v6));
        }
        return list;
    }

    /// <summary>The adapter's static DNS list for one family ("NameServer"; empty when it comes from DHCP).</summary>
    internal static List<string> Static(string guid, bool v6) =>
        Split(Reg.Get(Reg.Machine, (v6 ? V6Key : V4Key) + guid, "NameServer") as string);

    internal static List<string> Split(string? value) =>
        (value ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => IPAddress.TryParse(s, out _)).ToList();

    public bool IsApplied()
    {
        var c = choice();
        if (c == null || c.V4.Count == 0) return false;
        var adapters = Active();
        return adapters.Count > 0 && adapters.All(a =>
            Static(a.Guid, false).SequenceEqual(c.V4) && (!a.HasV6 || c.V6.Count == 0 || Static(a.Guid, true).SequenceEqual(c.V6)));
    }

    public JsonNode? Capture()
    {
        var o = new JsonObject();
        foreach (var a in Active())
            o[a.Guid] = new JsonObject
            {
                ["alias"] = a.Alias,
                ["v4"] = new JsonArray(Static(a.Guid, false).Select(s => (JsonNode?)s).ToArray()),
                ["v6"] = new JsonArray(Static(a.Guid, true).Select(s => (JsonNode?)s).ToArray()),
            };
        return o;
    }

    public void Apply()
    {
        var c = choice() ?? throw new InvalidOperationException("Run the DNS benchmark on the Network Optimizer page and pick a server first.");
        var adapters = Active();
        if (adapters.Count == 0) throw new InvalidOperationException("No connected network adapter found.");
        foreach (var a in adapters)
        {
            foreach (var cmd in Commands(a.Alias, false, c.V4)) Shell.Check(Shell.Run(Shell.Sys("netsh.exe"), cmd));
            if (a.HasV6 && c.V6.Count > 0)
                foreach (var cmd in Commands(a.Alias, true, c.V6)) Shell.Check(Shell.Run(Shell.Sys("netsh.exe"), cmd));
        }
        Flush();
    }

    public void Restore(JsonNode? saved)
    {
        var current = Active().ToDictionary(a => a.Guid, a => a.Alias);
        var errors = new List<string>();
        if (saved is JsonObject o)
        {
            foreach (var (guid, node) in o)
            {
                if (node is not JsonObject n) continue;
                // An adapter renamed since is found by its id; one that's gone is skipped.
                var alias = current.GetValueOrDefault(guid) ?? AliasOf(guid);
                if (alias == null) continue;
                foreach (var (family, v6) in new[] { ("v4", false), ("v6", true) })
                {
                    var list = (n[family] as JsonArray)?.Select(x => x?.GetValue<string>()).OfType<string>().ToList() ?? [];
                    foreach (var cmd in Commands(alias, v6, list)) Run(cmd, errors);
                }
            }
        }
        else
        {
            // No backup: back to DHCP, Windows' default.
            foreach (var alias in current.Values)
                foreach (var v6 in new[] { false, true })
                    foreach (var cmd in Commands(alias, v6, [])) Run(cmd, errors);
        }
        Flush();
        // Every adapter and family is tried; the first failure is reported (an adapter without IPv6 fails on ipv6).
        if (errors.Count > 0) throw new InvalidOperationException(errors[0]);
    }

    private static void Run(string cmd, List<string> errors)
    {
        var r = Shell.Run(Shell.Sys("netsh.exe"), cmd);
        if (r.Code != 0) errors.Add(Shell.FirstLine(r.Output));
    }

    private static string? AliasOf(string guid) =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id.Equals(guid, StringComparison.OrdinalIgnoreCase))?.Name;

    /// <summary>netsh commands that set an adapter's DNS for one family: DHCP when the list is empty, else the servers in order.</summary>
    internal static List<string> Commands(string alias, bool v6, IReadOnlyList<string> servers)
    {
        var name = "\"" + alias.Replace("\"", "") + "\"";
        var family = v6 ? "ipv6" : "ipv4";
        if (servers.Count == 0) return [$"interface {family} set dnsservers name={name} source=dhcp"];
        var list = new List<string> { $"interface {family} set dnsservers name={name} source=static address={servers[0]} register=primary validate=no" };
        for (int i = 1; i < servers.Count; i++)
            list.Add($"interface {family} add dnsservers name={name} address={servers[i]} index={i + 1} validate=no");
        return list;
    }

    private static void Flush() => Shell.Run(Shell.Sys("ipconfig.exe"), "/flushdns");
}
