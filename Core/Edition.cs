namespace Laggy;

/// <summary>
/// The dev build runs beside the installed Laggy without touching it. Every build is the dev build except the one
/// build-installer.ps1 makes (-p:LaggyInstaller=true). The dev build has its own data folder (backup, settings, log),
/// single-instance names, start-with-Windows task, ETW sessions and names for the Windows objects it creates (QoS
/// policies, firewall rules), and it says DEV in its window and tray. Windows settings themselves are shared: a tweak
/// turned on in one copy is on for the other too.
/// </summary>
internal static class Edition
{
#if DEV
    public const bool Dev = true;
#else
    public const bool Dev = false;
#endif

    /// <summary>"Laggy" or "Laggy-Dev": the data folder, the single-instance names and the start-with-Windows task.</summary>
    public const string AppId = Dev ? "Laggy-Dev" : "Laggy";

    /// <summary>
    /// Start of every Windows object name Laggy creates (hard rule 4): "Laggy_", or "Laggy_Dev_" so the installed copy's
    /// leftover checks (Laggy_Guard*, Laggy_NetMonitor) never match the dev copy's objects, and the other way round.
    /// </summary>
    public const string Prefix = Dev ? "Laggy_Dev_" : "Laggy_";

    /// <summary>The name in the window title and the tray.</summary>
    public const string DisplayName = Dev ? "Laggy DEV" : "Laggy";
}
