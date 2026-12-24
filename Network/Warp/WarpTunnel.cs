using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>
/// Laggy's own Cloudflare WARP tunnel. It registers a free WARP account (<see cref="WarpAccount"/>), writes a WireGuard
/// config, and brings the tunnel up and down through the bundled, signed WireGuard engine (wireguard.exe, beside the app),
/// so the people Laggy is shared with install nothing. The tunnel and its Windows service are named with the edition
/// prefix (Laggy_WARP). Owner-approved exception to hard rule 1 (2026-12-23); see CLAUDE.md. Measured 2026-12-23: this
/// path reaches the Madrid game servers at about 18 ms, where the raw path is about 50 ms with 5-7 ms jitter.
/// </summary>
public static class WarpTunnel
{
    public const string TweakId = "net.warp";

    /// <summary>Tunnel name, conf file name, and (as WireGuardTunnel$Name) the Windows service name.</summary>
    public static string Name => Edition.Prefix + "WARP";
    private static string Svc => "WireGuardTunnel$" + Name;
    private static string Exe => Path.Combine(AppContext.BaseDirectory, "wireguard", "wireguard.exe");
    private static string ConfFile => Path.Combine(NetPaths.Warp, Name + ".conf");

    /// <summary>True when the bundled WireGuard engine shipped with this build.</summary>
    public static bool Available => File.Exists(Exe);

    /// <summary>True when the tunnel's Windows service is running.</summary>
    public static bool Up() =>
        Shell.Run(Shell.Sys("sc.exe"), $"query \"{Svc}\"").Output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);

    /// <summary>Registers the account if needed, writes the config, and starts the tunnel service.</summary>
    public static void Connect()
    {
        if (!Available)
            throw new InvalidOperationException("This build has no WireGuard engine bundled, so Laggy's WARP tunnel cannot start.");

        var account = WarpAccount.Load() ?? Save(WarpAccount.Register());
        // Drop the external Cloudflare WARP app if it is connected, so two tunnels don't fight. No-op when it isn't installed.
        Warp.Cmd("disconnect");
        // With no tunnel up, probe Cloudflare's entries over the direct path and lock onto the fastest IP:port. The tunnel
        // carries all traffic, so without an entry that answers it would cut the PC's internet: stop before installing it.
        string endpoint = WarpProbe.FastestEndpoint(account)
            ?? throw new InvalidOperationException("No Cloudflare WARP server answered from this connection, so the tunnel was not started. Your internet is unchanged.");
        File.WriteAllText(ConfFile, account.Config(endpoint));
        Shell.Check(Shell.Run(Exe, $"/installtunnelservice \"{ConfFile}\""));
    }

    /// <summary>Stops and removes the tunnel service.</summary>
    public static void Disconnect()
    {
        if (Available && (Up() || File.Exists(ConfFile)))
            Shell.Run(Exe, $"/uninstalltunnelservice {Name}");
    }

    private static WarpAccount Save(WarpAccount a)
    {
        a.Save();
        return a;
    }
}

/// <summary>Connects Laggy's WARP tunnel on apply, removes it on undo.</summary>
public sealed class WarpTunnelChange : IChange
{
    public bool IsApplied() => WarpTunnel.Up();

    public JsonNode? Capture() => null;

    public void Apply()
    {
        WarpTunnel.Connect();
        for (int i = 0; i < 10; i++)
        {
            if (WarpTunnel.Up()) return;
            Thread.Sleep(1000);
        }
        throw new InvalidOperationException("Laggy's WARP tunnel did not come up. Check the WireGuard service.");
    }

    public void Restore(JsonNode? saved) => WarpTunnel.Disconnect();
}
