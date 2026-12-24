using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Laggy.Net;

/// <summary>The adapter Windows uses for the internet, and anything on the path that adds lag (Wi-Fi, VPN, proxy).</summary>
public sealed class AdapterReport
{
    public bool Connected { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Ethernet, Wi-Fi or Other.</summary>
    public string Kind { get; set; } = "Other";
    public long LinkBps { get; set; }
    public string? GatewayV4 { get; set; }
    public string? GatewayV6 { get; set; }
    /// <summary>The adapter has a public (global) IPv6 address.</summary>
    public bool HasIPv6 { get; set; }
    public List<string> DnsServers { get; set; } = [];
    /// <summary>The adapter's real IPv4 DNS servers (not IPv4 addresses written into the IPv6 list).</summary>
    public List<string> DnsV4 { get; set; } = [];
    /// <summary>DNS entries that point at this PC (127.x), in either list: a VPN, filter or DNS app.</summary>
    public List<string> LocalDns { get; set; } = [];
    public string? Vpn { get; set; }
    /// <summary>True when internet traffic goes through the VPN, not just when one is connected.</summary>
    public bool VpnIsRoute { get; set; }
    public string? Proxy { get; set; }
    /// <summary>Hyper-V virtual switch present (WSL, Docker, virtual machines).</summary>
    public bool HasVirtualSwitch { get; set; }
    public int InterfaceIndex { get; set; }
    public string? Id { get; set; }

    public bool IsWifi => Kind == "Wi-Fi";
    public string LinkText => LinkBps <= 0 ? "unknown speed" : LinkBps >= 1_000_000_000 ? $"{LinkBps / 1e9:0.#} Gbps" : $"{LinkBps / 1e6:0} Mbps";
}

/// <summary>The adapter a destination is reached through, and whether it's a tunnel or not the normal internet adapter.</summary>
public sealed record RoutePath(string Name, string Description, bool Vpn, bool SameAsInternet)
{
    /// <summary>The game's traffic doesn't take the normal connection: a VPN or tunnel adds its own detour.</summary>
    public bool Tunnel => Vpn || !SameAsInternet;

    public override string ToString() => $"{Name} ({Description})" + (Tunnel ? ", a tunnel, not the normal connection" : "");
}

public interface IAdapterProbe
{
    AdapterReport Read();
}

public sealed class AdapterProbe : IAdapterProbe
{
    [DllImport("iphlpapi.dll")] private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

    private static readonly string[] VpnWords =
        ["vpn", "wireguard", "wintun", "openvpn", "tap-windows", "tap-win32", "tap-nordvpn", "nordlynx", "proton", "expressvpn", "surfshark",
         "anyconnect", "pangp", "fortinet", "forticlient", "globalprotect", "cloudflare warp", "tailscale", "zerotier", "hamachi", "radmin"];

    public AdapterReport Read()
    {
        var report = new AdapterReport();
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return report; }

        report.HasVirtualSwitch = all.Any(n => n.Description.Contains("Hyper-V Virtual Ethernet", StringComparison.OrdinalIgnoreCase));
        var up = all.Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();

        // The interface Windows would use to reach the internet (lowest route metric).
        NetworkInterface? best = null;
        if (GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse("8.8.8.8").GetAddressBytes(), 0), out var index) == 0)
            best = up.FirstOrDefault(n => IndexOf(n) == (int)index);
        best ??= up.FirstOrDefault(n => Gateway(n, AddressFamily.InterNetwork) != null);

        var vpn = up.FirstOrDefault(IsVpn);
        if (vpn != null)
        {
            report.Vpn = vpn.Description.Length > 0 ? vpn.Description : vpn.Name;
            report.VpnIsRoute = best != null && best.Id == vpn.Id;
        }
        report.Proxy = ReadProxy();
        if (best == null) return report;

        var props = best.GetIPProperties();
        report.Connected = true;
        report.Id = best.Id;
        report.InterfaceIndex = IndexOf(best);
        report.Name = best.Name;
        report.Description = best.Description;
        report.Kind = best.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
            _ => "Other",
        };
        report.LinkBps = best.Speed;
        report.GatewayV4 = Gateway(best, AddressFamily.InterNetwork)?.ToString();
        report.GatewayV6 = Gateway(best, AddressFamily.InterNetworkV6)?.ToString();
        report.HasIPv6 = props.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6
            && !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal && !u.Address.IsIPv6UniqueLocal && !u.Address.IsIPv6Teredo);
        report.DnsServers = props.DnsAddresses.Select(a => (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString()).Distinct().ToList();
        report.DnsV4 = props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).Distinct().ToList();
        report.LocalDns = props.DnsAddresses.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Where(IPAddress.IsLoopback)
            .Select(a => a.ToString()).Distinct().ToList();
        return report;
    }

    private static int IndexOf(NetworkInterface n)
    {
        try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? -1; }
        catch (NetworkInformationException) { return -1; }
    }

    private static IPAddress? Gateway(NetworkInterface n, AddressFamily family)
    {
        try
        {
            return n.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == family && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any));
        }
        catch (NetworkInformationException) { return null; }
    }

    private static bool IsVpn(NetworkInterface n) =>
        n.NetworkInterfaceType is NetworkInterfaceType.Ppp || IsVpnText(n.Name + " " + n.Description);

    /// <summary>True when an adapter's name or description reads like a VPN or tunnel (Mudfish's is "TAP-Win32 Adapter V9").</summary>
    internal static bool IsVpnText(string text) => VpnWords.Any(text.ToLowerInvariant().Contains);

    /// <summary>
    /// The adapter Windows sends traffic for this address through. A tunnel app (Mudfish, ExitLag and the like) can route
    /// only the game's servers (Mudfish routed 34.128.0.0/10 to its TAP adapter) while the internet test address still goes
    /// out directly, so the internet route alone doesn't show it. Null when Windows has no route.
    /// </summary>
    public static RoutePath? PathTo(IPAddress destination)
    {
        if (destination.AddressFamily != AddressFamily.InterNetwork) return null;
        try
        {
            if (GetBestInterface(BitConverter.ToUInt32(destination.GetAddressBytes(), 0), out var index) != 0) return null;
            uint internet = GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse("8.8.8.8").GetAddressBytes(), 0), out var i) == 0 ? i : uint.MaxValue;
            var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => IndexOf(x) == (int)index);
            return new RoutePath(n?.Name ?? $"interface {index}", n?.Description ?? "", n != null && IsVpn(n), index == internet);
        }
        catch (NetworkInformationException) { return null; }
    }

    /// <summary>The proxy set in Windows' internet settings, or null.</summary>
    private static string? ReadProxy()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        try
        {
            if (Reg.Get(Reg.User, key, "ProxyEnable") is int on && on == 1)
                return Reg.Get(Reg.User, key, "ProxyServer") as string ?? "a proxy server";
            if (Reg.Get(Reg.User, key, "AutoConfigURL") is string pac && pac.Length > 0)
                return "automatic proxy script (" + pac + ")";
        }
        catch { }
        return null;
    }
}
