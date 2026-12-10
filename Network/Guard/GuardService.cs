namespace Laggy.Net;

/// <summary>One app in the Guard's live list.</summary>
public sealed record GuardApp(string Exe, double UpMbps, double DownMbps, GuardAppState State);

public enum GuardAppState { Game, NeverLimit, Limited, Watched }

/// <summary>What the Guard is doing right now, for the page and the tray.</summary>
public sealed class GuardStatus
{
    public bool Active { get; init; }
    public RunningGame? Game { get; init; }
    public GuardMode Mode { get; init; }
    public double LimitMbps { get; init; }
    public List<GuardApp> Apps { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>
/// Bandwidth Guard. While a game runs, every other app shares a limited part of the upload (Windows QoS policies), so
/// a backup or upload can't fill the line and lag the match. The game and the never-limit apps are never limited.
/// Everything is undone when the game exits, and on the next launch if Laggy was closed or crashed meanwhile.
/// </summary>
public sealed class GuardService(IGameDetector games, IQosStore qos, ITrafficMonitor monitor, Func<NetConfig> config)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private GuardJournal? _journal;
    private RunningGame? _game;
    private GuardMode _mode;
    private ulong _limitBps;
    private string _store = PowerShellQosStore.Temporary;
    private readonly HashSet<string> _capped = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private bool _monitoring;

    public GuardStatus Status { get; private set; } = new();
    /// <summary>Raised on a thread-pool thread whenever <see cref="Status"/> changes.</summary>
    public event Action? Changed;
    /// <summary>Tray messages: title and text.</summary>
    public event Action<string, string>? Notify;

    private static NetSettings S => NetSettings.Current;

    /// <summary>True while policies or other Guard changes are in place (or left over from a crash).</summary>
    public bool HasChanges => _journal != null || File.Exists(GuardJournal.FilePath);

    /// <summary>The never-limit list: config defaults the user kept, plus the user's own.</summary>
    public List<string> NeverLimit() =>
        config().NeverLimit.Select(n => n.Exe)
            .Where(e => !S.NeverLimitRemoved.Contains(e, StringComparer.OrdinalIgnoreCase))
            .Concat(S.NeverLimitAdded)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Measured upload in Mbps: the Guard check's free rate, else the latest full check. Null when never measured.</summary>
    internal static double? MeasuredUpload(SnapshotStore snapshots)
    {
        var check = GuardCheckResult.Load();
        var snap = snapshots.LatestFull();
        if (check is { Error: null, FreeMbps: > 0 } && (snap == null || check.Taken >= snap.Taken)) return check.FreeMbps;
        return snap?.Load?.Upload.Mbps is > 0 and var up ? up : check?.FreeMbps > 0 ? check.FreeMbps : null;
    }

    /// <summary>At launch: undo anything a crash left behind, then start watching for games if the Guard is on.</summary>
    public async Task StartAsync()
    {
        if (TweakEngine.ReadOnly) return;
        await RecoverAsync().ConfigureAwait(false);
        Apply();
    }

    /// <summary>Starts or stops the game watch to match the setting.</summary>
    public void Apply()
    {
        if (TweakEngine.ReadOnly) return;
        // StartAsync calls this from a pool thread while the UI switch may call it too: one timer at most.
        lock (_timerLock)
        {
            if (S.GuardEnabled)
            {
                _timer ??= new Timer(_ => _ = TickAsync(), null, 1000, 3000);
                return;
            }
            _timer?.Dispose();
            _timer = null;
        }
        _ = DeactivateAsync("Bandwidth Guard was turned off");
    }

    private readonly object _timerLock = new();

    internal async Task TickAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            var game = games.Find();
            if (game != null && _game == null) await ActivateLocked(game).ConfigureAwait(false);
            else if (game == null && _game != null) await DeactivateLocked($"{_game.Name} closed").ConfigureAwait(false);
            else if (_game != null) Watch();
        }
        catch (Exception ex) { Log.Write("Bandwidth Guard: " + ex); }
        finally { _gate.Release(); }
    }

    private async Task ActivateLocked(RunningGame game)
    {
        var check = GuardCheckResult.Load();
        var upload = MeasuredUpload(NetServices.Snapshots);
        _mode = check?.Mode ?? GuardMode.Unknown;
        if (upload == null || _mode == GuardMode.Unknown)
        {
            _game = game;
            Publish(error: upload == null
                ? "Bandwidth Guard needs your upload speed. Run a Full check or the Guard check once with no game open."
                : "Run the Guard check once (Bandwidth Guard tab) so Laggy knows which way of limiting works on this PC.");
            return;
        }
        _game = game;
        _store = check!.Store;
        _limitBps = GuardPlan.LimitBps(upload.Value, S.GuardLimitPercent);
        _capped.Clear();
        _warned.Clear();
        _journal = GuardJournal.Read() ?? new GuardJournal();
        _journal.Started = DateTime.Now;
        _journal.Game = game.Name;

        var free = GuardPlan.FreeExes(game, NeverLimit());
        var policies = GuardPlan.Start(_mode, _limitBps, free, _store, await ExistingDscpExesAsync().ConfigureAwait(false));
        _journal.Policies.AddRange(policies.Select(p => new GuardJournal.PolicyRef(p.Name, p.Store)));
        _journal.Save();
        var error = await qos.CreateAsync(policies).ConfigureAwait(false);

        var running = ProcessTable.Names().Values.Select(ProcessTable.Exe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hogs = new List<string>();
        try
        {
            if (S.GuardCapWindowsUpdate) { Hogs.CapDeliveryOptimization(_journal); hogs.Add("Windows Update downloads capped"); }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Write("Couldn't cap Delivery Optimization: " + ex.Message);
        }
        if (S.GuardPauseOneDrive && Hogs.PauseOneDrive(_journal, running)) hogs.Add("OneDrive paused");

        _monitoring = monitor.Start();
        if (_monitoring) monitor.Sample(nameof(GuardService)); // start the rate window now
        double limitMbps = _limitBps / 1e6;
        Log.Write($"Bandwidth Guard on for {game.Name}: {_mode}, other apps limited to {limitMbps:0.#} Mbps upload");
        Publish(error: error);
        Notify?.Invoke("Bandwidth Guard is on",
            error ?? $"{game.Name} started. Other apps share {limitMbps:0.#} Mbps of upload" + (hogs.Count > 0 ? "; " + string.Join(", ", hogs).ToLowerInvariant() : "") + ".");
    }

    /// <summary>
    /// Exes the DSCP tweak already has a policy for. That policy matches the app, so it already wins over the catch-all
    /// limit; a second Laggy_Guard_Free_ policy with the same condition would conflict.
    /// </summary>
    private async Task<HashSet<string>> ExistingDscpExesAsync()
    {
        var list = await qos.ListAsync(DscpChange.Prefix).ConfigureAwait(false);
        return list.Select(p => p.Name[DscpChange.Prefix.Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every 3 seconds during a match: the live list, warnings, and (per-app mode) caps for new uploaders.</summary>
    private void Watch()
    {
        if (!_monitoring || _game == null) return;
        var free = GuardPlan.FreeExes(_game, NeverLimit());
        var gameExe = Path.GetFileName(_game.Exe);
        double limitMbps = _limitBps / 1e6, heavy = GuardPlan.HeavyMbps(limitMbps);
        var apps = new List<GuardApp>();
        var newCaps = new List<QosPolicy>();
        foreach (var t in monitor.Sample(nameof(GuardService)).Take(12))
        {
            var state = t.Exe.Equals(gameExe, StringComparison.OrdinalIgnoreCase) || _game.Pids.Intersect(t.Pids).Any() ? GuardAppState.Game
                : free.Contains(t.Exe) ? GuardAppState.NeverLimit
                : _mode == GuardMode.CatchAll || _capped.Contains(t.Exe) ? GuardAppState.Limited
                : GuardAppState.Watched;
            if (state == GuardAppState.Watched && t.UpMbps >= heavy && _capped.Add(t.Exe))
            {
                newCaps.Add(GuardPlan.ForApp(t.Exe, _limitBps, _store));
                state = GuardAppState.Limited;
            }
            if (state == GuardAppState.NeverLimit && t.UpMbps >= heavy && _warned.Add(t.Exe))
                Notify?.Invoke("Heavy upload from a never-limit app",
                    $"{t.Exe} is uploading {t.UpMbps:0.#} Mbps during your match. Laggy doesn't limit it (it's on your never-limit list); stop its upload if the game lags.");
            if (t.UpMbps >= 0.05 || t.DownMbps >= 0.05) apps.Add(new GuardApp(t.Exe, t.UpMbps, t.DownMbps, state));
        }
        if (newCaps.Count > 0)
        {
            _journal!.Policies.AddRange(newCaps.Select(p => new GuardJournal.PolicyRef(p.Name, p.Store)));
            _journal.Save();
            _ = qos.CreateAsync(newCaps);
        }
        Publish(apps: apps, warnings: LauncherWarnings(apps));
    }

    /// <summary>Launchers have no official pause switch, so a downloading launcher gets a warning that says where to pause it.</summary>
    private List<string> LauncherWarnings(List<GuardApp> apps)
    {
        var list = new List<string>();
        foreach (var l in config().Launchers)
            if (apps.FirstOrDefault(a => a.Exe.Equals(l.Exe, StringComparison.OrdinalIgnoreCase)) is { DownMbps: >= 5 } app)
                list.Add($"{l.Name} is downloading {app.DownMbps:0} Mbps. Laggy can't pause it safely; {l.HowToPause ?? "pause the download in the launcher"}.");
        return list;
    }

    public async Task DeactivateAsync(string why)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await DeactivateLocked(why).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task DeactivateLocked(string why)
    {
        if (_monitoring) monitor.Stop();
        _monitoring = false;
        _game = null;
        if (_journal != null)
        {
            await Restore(_journal).ConfigureAwait(false);
            _journal = null;
            Log.Write("Bandwidth Guard off: " + why);
            Notify?.Invoke("Bandwidth Guard is off", why + ". Every app has its full speed again.");
        }
        Publish(apps: []);
    }

    private async Task Restore(GuardJournal journal)
    {
        bool removed = await qos.RemoveAsync(journal.Policies.Select(p => (p.Name, p.Store))).ConfigureAwait(false);
        Hogs.RestoreDeliveryOptimization(journal);
        Hogs.ResumeOneDrive(journal);
        if (removed) GuardJournal.Delete();
        else
        {
            // Keep the record: the next launch (or Undo everything) tries again.
            journal.Save();
            Log.Write("Bandwidth Guard: some policies couldn't be removed; they stay recorded in guard-active.json");
        }
    }

    /// <summary>Undo whatever an earlier run left: the journal, plus any Laggy_Guard policy still in Windows.</summary>
    public async Task RecoverAsync()
    {
        if (TweakEngine.ReadOnly) return;
        EtwTrafficMonitor.StopLeftover();
        var journal = GuardJournal.Read();
        // Policies are journaled before they exist, so a PC that never ran the Guard or its check has nothing to look for.
        if (journal == null && !S.GuardEnabled && !File.Exists(GuardCheckResult.FilePath)) return;
        var leftover = await qos.ListAsync(Edition.Prefix + "Guard").ConfigureAwait(false); // Laggy_Guard_* and Laggy_GuardCheck_*
        if (journal == null && leftover.Count == 0) return;
        journal ??= new GuardJournal();
        foreach (var (name, store) in leftover)
            if (!journal.Policies.Any(p => p.Name == name && p.Store == store)) journal.Policies.Add(new GuardJournal.PolicyRef(name, store));
        Log.Write($"Bandwidth Guard: restoring what an earlier run left ({journal.Policies.Count} policies)");
        await Restore(journal).ConfigureAwait(false);
        Notify?.Invoke("Bandwidth Guard restored", "Laggy closed during a match last time. The limits it had set are removed.");
    }

    /// <summary>Revert ALL: turn the Guard off and remove every Guard change, including leftovers.</summary>
    public async Task RevertAllAsync()
    {
        S.GuardEnabled = false;
        S.Save();
        _timer?.Dispose();
        _timer = null;
        await DeactivateAsync("everything was undone").ConfigureAwait(false);
        await RecoverAsync().ConfigureAwait(false);
    }

    /// <summary>At exit: put everything back before Laggy closes (blocks up to 20 seconds).</summary>
    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        if (_journal == null && !_monitoring) return;
        try { Task.Run(() => DeactivateAsync("Laggy closed")).Wait(TimeSpan.FromSeconds(20)); }
        catch (AggregateException ex) { Log.Write("Bandwidth Guard stop: " + ex.InnerException?.Message); }
    }

    private void Publish(List<GuardApp>? apps = null, List<string>? warnings = null, string? error = null)
    {
        Status = new GuardStatus
        {
            Active = _journal != null,
            Game = _game,
            Mode = _mode,
            LimitMbps = _limitBps / 1e6,
            Apps = apps ?? Status.Apps,
            Warnings = warnings ?? [],
            Error = error ?? (_monitoring || _game == null || _journal == null ? null : monitor.Error),
        };
        Changed?.Invoke();
    }
}
