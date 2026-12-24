using System.Diagnostics;
using System.Windows.Threading;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// The Dashboard's Boost and play button: one click gets a game ready and starts it. The first time, it turns on the game's
/// profile tweaks (restore point first, undone by Undo profile on the Optimize tab; for eFootball that includes the region
/// lock and No detours). Every time, it turns on Bandwidth Guard, the live match check, the timer hold and the game
/// overlay for this session, starts the game through Steam, swaps Laggy's window for the small match window (<see cref="MatchWindow"/>), and turns those four
/// back to how they were when the game closes. Nothing is blocked and nothing touches the game process: it is only
/// found by name, like everywhere else in Laggy.
/// </summary>
internal static class GameLaunch
{
    private static NetSettings N => NetSettings.Current;
    private static AppSettings A => AppSettings.Current;
    private static DispatcherTimer? _watch;
    private static bool _busy, _checking;

    /// <summary>Raised on the UI thread when a session starts or ends, so the Dashboard card can update.</summary>
    public static event Action? Changed;

    public static bool Active => N.Launched != null;

    /// <summary>The game the Launch button starts: eFootball, when its config entry has a valid launch link.</summary>
    public static GameDef? Game => NetServices.Config.Game("efootball") is { } g && LaunchRules.IsLaunchLink(g.Launch) ? g : null;

    /// <summary>Why the button can't be used right now, or null.</summary>
    public static string? Blocked =>
        TweakEngine.ReadOnly ? "Launching the game changes Windows settings, so Laggy needs to run as administrator."
        : Game == null ? "eFootball has no valid Steam launch link in network-config.json."
        : null;

    /// <summary>The profile tweaks still off on this PC (empty once the first launch turned them on).</summary>
    public static IReadOnlyList<TweakVM> ProfileToTurnOn() =>
        Game is not { } g ? [] :
        Profiles.For(NetServices.Config, g.Id).Tweaks.Select(Hub.Find).OfType<TweakVM>()
            .Where(v => v is { Available: true, IsOn: false } && !v.Tweak.Confirm).ToList();

    public static async Task LaunchAsync()
    {
        if (_busy || Blocked != null || Game is not { } game) return;
        _busy = true;
        try
        {
            var profile = Profiles.For(NetServices.Config, game.Id);
            var turnOn = ProfileToTurnOn();
            if (turnOn.Count > 0)
            {
                if (NetServices.Games.Find() is { } running)
                {
                    Dialog.Info("Close the game first", $"{running.Name} is running. The first launch turns on network settings that drop the connection for a few seconds.");
                    return;
                }
                var list = string.Join("\n", turnOn.Select(v => "•  " + v.Title));
                if (!Dialog.Ask($"Get {game.Name} ready?",
                        $"The first launch turns on these settings for good:\n\n{list}\n\n" +
                        "A restore point is made first, and Undo profile on the Optimize tab turns them back off.\n\n" +
                        "Every launch also turns on Bandwidth Guard, the live match check, the timer hold and the game overlay while the game runs.",
                        "Boost and play"))
                    return;
                await Hub.SafetyNet();
                var state = N.Profile ?? new ProfileState { Game = game.Id, AppliedAt = DateTime.Now, GuardWasEnabled = N.GuardEnabled, PreviousLimitPercent = N.GuardLimitPercent };
                foreach (var vm in turnOn)
                {
                    await Hub.Toggle(vm, true);
                    if (vm.IsOn && !state.TweaksTurnedOn.Contains(vm.Tweak.Id)) state.TweaksTurnedOn.Add(vm.Tweak.Id);
                }
                N.Profile = state;
                Log.Write($"Launch: {game.Name} profile, {state.TweaksTurnedOn.Count} tweak(s) on");
            }

            _closeUntil = DateTime.MinValue; // launching again cancels an earlier Stop's "close it if it still turns up"
            // This session's boost; an earlier session that never ended keeps what it recorded.
            if (N.Launched == null)
            {
                var session = new LaunchSession { Game = game.Id, Started = DateTime.Now, PreviousLimitPercent = N.GuardLimitPercent };
                if (profile.Guard && !N.GuardEnabled)
                {
                    N.GuardEnabled = true;
                    N.GuardLimitPercent = Math.Clamp(profile.LimitPercent, 50, 95);
                    session.GuardTurnedOn = true;
                }
                if (!N.LiveEnabled)
                {
                    N.LiveEnabled = true;
                    session.LiveTurnedOn = true;
                }
                if (!A.HoldTimer)
                {
                    A.HoldTimer = true;
                    session.TimerTurnedOn = true;
                    A.Save();
                }
                if (!A.FpsOverlay)
                {
                    A.FpsOverlay = true;
                    session.OverlayTurnedOn = true;
                    A.Save();
                }
                N.Launched = session;
            }
            N.Save();
            NetServices.Guard.Apply();
            NetServices.Live.Apply();
            Booster.Apply();
            FpsOverlay.Apply();

            // explorer.exe hands the link to the signed-in user's shell, so Steam and the game don't start as administrator.
            Process.Start(new ProcessStartInfo("explorer.exe", game.Launch!) { UseShellExecute = false })?.Dispose();
            Log.Write($"Launch: starting {game.Name} ({game.Launch})");
            Watch();
            // Out of the way: the main window closes to the tray (Live keeps Laggy running there) and the small match
            // window takes over, with the server, the live graph and the match's numbers.
            System.Windows.Application.Current.MainWindow?.Close();
            MatchWindow.Open();
        }
        catch (Exception ex)
        {
            Log.Write("Launch failed: " + ex);
            Dialog.Info("Couldn't start the game", ex.Message);
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The Stop button. Before the game appears: the session boost goes back off at once, and a game that still turns up
    /// within the start window is asked to close. While it runs: after a yes, the game is asked to close the way Alt+F4
    /// does (<see cref="GameWindows"/>, no handle to its process), and the session ends when it has closed.
    /// </summary>
    public static async Task StopAsync()
    {
        if (_busy || N.Launched is not { } session) return;
        _busy = true;
        try
        {
            var running = await Task.Run(() => NetServices.Games.Find());
            if (running?.Id == session.Game)
            {
                if (!Dialog.Ask($"Close {running.Name}?",
                        $"Laggy asks {running.Name} to close, the same as pressing Alt+F4. If you're in a match, you leave it. " +
                        "The game may ask you to confirm.",
                        "Close the game"))
                    return;
                session.StopRequested = true;
                N.Save();
                int asked = GameWindows.Close(running.Pids);
                _closeAsked = asked > 0; // still loading, no window yet: the watcher asks once one shows up
                Log.Write($"Launch: Stop, asked {running.Name} to close ({asked} window(s))");
                Watch();
            }
            else
            {
                _closeUntil = LaunchRules.CloseUntil(session);
                End(session, "Launch: stopped before the game started, session boost off");
                Watch();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Launch stop failed: " + ex);
            Dialog.Info("Couldn't stop the game", ex.Message);
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Until when a stopped launch's game is still closed if it turns up (MinValue when none).</summary>
    private static DateTime _closeUntil = DateTime.MinValue;

    /// <summary>Whether Stop reached a game window yet (a game still loading may have none).</summary>
    private static bool _closeAsked;

    /// <summary>Called at startup: a session left by a Laggy that closed mid-game still ends when the game does.</summary>
    public static void Resume()
    {
        if (N.Launched == null || TweakEngine.ReadOnly) return;
        Watch();
        MatchWindow.Open();
    }

    private static void Watch()
    {
        if (_watch != null) return;
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _watch.Tick += async (_, _) =>
        {
            if (_checking) return;
            var session = N.Launched;
            if (session == null && DateTime.Now > _closeUntil)
            {
                _watch?.Stop();
                _watch = null;
                return;
            }
            _checking = true;
            try
            {
                // One process-name snapshot every 5 seconds, off the UI thread.
                string id = session?.Game ?? Game?.Id ?? "efootball";
                var found = await Task.Run(() => NetServices.Games.Find());
                bool running = found?.Id == id;
                if (session == null)
                {
                    // A stopped launch whose game turned up anyway: ask it to close.
                    if (running && GameWindows.Close(found!.Pids) > 0)
                    {
                        _closeUntil = DateTime.MinValue;
                        Log.Write($"Launch: {found.Name} started after Stop, asked it to close");
                        Tray.Notify(found.Name, "You stopped the launch, so Laggy asked the game to close.");
                    }
                    return;
                }
                if (session.StopRequested && running && !_closeAsked && GameWindows.Close(found!.Pids) > 0)
                {
                    _closeAsked = true;
                    Log.Write($"Launch: {found.Name} has a window now, asked it to close");
                }
                switch (LaunchRules.Next(session, running, DateTime.Now))
                {
                    case LaunchStep.Running when !session.SeenRunning:
                        session.SeenRunning = true;
                        N.Save();
                        Changed?.Invoke();
                        break;
                    case LaunchStep.End:
                        End(session, session.StopRequested ? "Launch: game closed after Stop, session boost off"
                            : session.SeenRunning ? "Launch: game closed, session boost off"
                            : "Launch: the game didn't start within 5 minutes, session boost off");
                        if (!session.SeenRunning && !session.StopRequested)
                            Tray.Notify(session.Game == "efootball" ? "eFootball" : "Laggy", "The game didn't start, so the session boost is off again.");
                        break;
                }
            }
            catch (Exception ex) { Log.Write("Launch watch: " + ex.Message); }
            finally { _checking = false; }
        };
        _watch.Start();
    }

    /// <summary>Puts back what this session turned on. Profile tweaks stay: they are the permanent part.</summary>
    private static void End(LaunchSession session, string log)
    {
        if (session.GuardTurnedOn)
        {
            N.GuardEnabled = false;
            N.GuardLimitPercent = session.PreviousLimitPercent;
        }
        if (session.LiveTurnedOn) N.LiveEnabled = false;
        if (session.TimerTurnedOn)
        {
            A.HoldTimer = false;
            A.Save();
        }
        if (session.OverlayTurnedOn)
        {
            A.FpsOverlay = false;
            A.Save();
        }
        N.Launched = null;
        N.Save();
        NetServices.Guard.Apply();
        NetServices.Live.Apply();
        Booster.Apply();
        FpsOverlay.Apply();
        Log.Write(log);
        Changed?.Invoke();
        MatchWindow.CloseIfOpen();
    }
}
