using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>
/// Routes the PC's traffic through Cloudflare WARP by driving its command-line client (warp-cli.exe).
/// Owner-approved exception to hard rule 1 (2026-12-23): WARP's tunnel is the only entry found that reaches
/// eFootball's Google Madrid match servers at about 18 ms from this line at evening peak, where the raw path
/// is about 50 ms with 5-7 ms jitter. Measured 2026-12-23 on 34.175.54.15 / .250.31 / .33.185, 50 pings each:
/// raw avg ~50 ms / jitter 5-7 ms / p95 52-57; WARP avg ~18 ms / jitter 0.3-1.1 ms / p95 18-19, 0% loss.
/// Laggy only connects and disconnects an app the user installed; it installs nothing and intercepts no
/// packets itself. Turning the switch off puts the connection back the way it was.
/// </summary>
public static class Warp
{
    public const string TweakId = "net.warp";

    /// <summary>warp-cli.exe under Program Files, or null when Cloudflare WARP is not installed.</summary>
    public static string? Cli
    {
        get
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Cloudflare", "Cloudflare WARP", "warp-cli.exe");
            return File.Exists(path) ? path : null;
        }
    }

    public static bool Installed => Cli != null;

    /// <summary>Runs warp-cli with the terms already accepted; empty result when WARP is not installed.</summary>
    internal static (int Code, string Output) Cmd(string args) =>
        Cli is { } cli ? Shell.Run(cli, "--accept-tos " + args, 30_000) : (-1, "Cloudflare WARP is not installed");

    /// <summary>
    /// True only when the daemon reports the tunnel up. The status line is "Status update: Connected" or
    /// "...: Disconnected"; "update: disconnected" does not contain "update: connected", so this stays exact.
    /// </summary>
    public static bool Connected() =>
        Installed && Cmd("status").Output.Contains("update: connected", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Connects WARP on apply, and on undo disconnects it unless it was already connected before.</summary>
public sealed class WarpChange : IChange
{
    public bool IsApplied() => Warp.Connected();

    public JsonNode? Capture() => JsonValue.Create(Warp.Connected());

    public void Apply()
    {
        if (!Warp.Installed)
            throw new InvalidOperationException(
                "Cloudflare WARP is not installed. Install it with: winget install Cloudflare.Warp");

        Warp.Cmd("connect");
        if (WaitConnected()) return;

        // Fresh machine with no registration: register once, then connect again.
        Warp.Cmd("registration new");
        Warp.Cmd("connect");
        if (!WaitConnected())
            throw new InvalidOperationException("Cloudflare WARP did not connect. Open the WARP app and check its state.");
    }

    public void Restore(JsonNode? saved)
    {
        bool wasConnected = saved?.GetValue<bool>() ?? false;
        if (!wasConnected) Warp.Cmd("disconnect");
    }

    /// <summary>Polls status for up to ~8 seconds, since connect returns before the tunnel is fully up.</summary>
    private static bool WaitConnected()
    {
        for (int i = 0; i < 8; i++)
        {
            if (Warp.Connected()) return true;
            Thread.Sleep(1000);
        }
        return false;
    }
}
