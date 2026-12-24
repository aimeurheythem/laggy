using System.Text.RegularExpressions;

namespace Laggy.Net;

/// <summary>What one game launch from Laggy turned on for a game session, so it goes back off when the game closes.</summary>
public sealed class LaunchSession
{
    public string Game { get; set; } = "";
    public DateTime Started { get; set; }
    /// <summary>Set once the game's process was seen: from then on, the game closing ends the session.</summary>
    public bool SeenRunning { get; set; }
    public bool GuardTurnedOn { get; set; }
    public int PreviousLimitPercent { get; set; }
    public bool LiveTurnedOn { get; set; }
    public bool TimerTurnedOn { get; set; }
    /// <summary>The game overlay (FPS, server and its ping) was off and this session turned it on.</summary>
    public bool OverlayTurnedOn { get; set; }
    /// <summary>Stop was clicked while the game ran: Laggy asked it to close, and the session ends when it does.</summary>
    public bool StopRequested { get; set; }
}

public enum LaunchStep { Wait, Running, End }

public static class LaunchRules
{
    /// <summary>How long the game may take to appear after the launch before the session is given up.</summary>
    public static readonly TimeSpan StartWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The config is user-editable and the link is handed to Windows to open, so only a plain Steam game link passes:
    /// steam://rungameid/ and digits. Anything else could start any program.
    /// </summary>
    public static bool IsLaunchLink(string? link) => link != null && Regex.IsMatch(link, @"^steam://rungameid/\d{1,10}$");

    /// <summary>What the watcher does on one check: keep waiting, note the game runs, or end the session.</summary>
    public static LaunchStep Next(LaunchSession session, bool running, DateTime now) =>
        running ? LaunchStep.Running
        : session.SeenRunning || now - session.Started > StartWindow ? LaunchStep.End
        : LaunchStep.Wait;

    /// <summary>
    /// After Stop is clicked before the game appeared, until when a game that still turns up gets closed: the rest of
    /// the launch's start window (Steam may be updating or slow to start it).
    /// </summary>
    public static DateTime CloseUntil(LaunchSession session) => session.Started + StartWindow;
}
