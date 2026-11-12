using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Laggy;

/// <summary>One tweak as the UI shows it: its switch, state text and messages.</summary>
public sealed class TweakVM : INotifyPropertyChanged
{
    private static readonly Brush BarOff = MakeBarOff();
    private bool _on, _busy, _error;
    private string? _status;

    public TweakVM(Tweak tweak)
    {
        Tweak = tweak;
        Reason = tweak.WhyUnavailable();
    }

    public Tweak Tweak { get; }
    public string Title => Tweak.Title;
    public string Description => Tweak.Description;
    public string? Warning => Tweak.Warning;
    public bool HasWarning => Tweak.Warning != null;
    /// <summary>Why this PC can't use the tweak (e.g. "Windows 11 only"), or null.</summary>
    public string? Reason { get; }
    public bool Available => Reason == null;
    public bool Unavailable => Reason != null;

    // The three-bar impact meter.
    public Brush Bar1 => Tweak.Impact >= Impact.Low ? Theme.Accent : BarOff;
    public Brush Bar2 => Tweak.Impact >= Impact.Medium ? Theme.Accent : BarOff;
    public Brush Bar3 => Tweak.Impact >= Impact.High ? Theme.Accent : BarOff;
    public string ImpactText => Tweak.Impact switch
    {
        Impact.High => "Big difference on most PCs",
        Impact.Medium => "Noticeable difference",
        _ => "Small difference",
    };

    public string? AfterText => Tweak.After switch
    {
        After.Restart => "Needs restart",
        After.SignOut => "Needs sign-out",
        _ => null,
    };
    public bool HasAfter => AfterText != null;

    /// <summary>Bound two-way to the switch: the user flipping it applies or undoes the tweak.</summary>
    public bool IsOn
    {
        get => _on;
        set
        {
            if (value == _on) return;
            _on = value;
            Raise();
            _ = Hub.Toggle(this, value);
        }
    }

    /// <summary>Sets the shown state from Windows' real state (never applies anything).</summary>
    public void SetState(bool on)
    {
        _on = on;
        Raise(nameof(IsOn));
        Raise(nameof(StateText));
    }

    public bool Busy
    {
        get => _busy;
        set
        {
            _busy = value;
            Raise();
            Raise(nameof(CanToggle));
            Raise(nameof(StateText));
        }
    }

    public bool CanToggle => !_busy && Reason == null;
    public string StateText => _busy ? "Working" : _on ? "On" : "Off";

    public string? Status => _status;
    public bool HasStatus => _status != null;
    public Brush StatusBrush => _error ? Theme.Critical : Theme.Sub;
    public string StatusGlyph => _error ? "\uEA39" : "\uE777";

    public void SetStatus(string? text, bool error = false)
    {
        _status = text;
        _error = error;
        Raise(nameof(Status));
        Raise(nameof(HasStatus));
        Raise(nameof(StatusBrush));
        Raise(nameof(StatusGlyph));
    }

    private static Brush MakeBarOff()
    {
        var b = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A));
        b.Freeze();
        return b;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Shared state of all tweaks and the operations every page uses (UI thread only).</summary>
internal static class Hub
{
    public static readonly List<TweakVM> All = Catalog.All.Select(t => new TweakVM(t)).ToList();
    public static readonly HashSet<string> PendingRestart = [];
    private static bool _restorePointDone;

    /// <summary>Raised after states were re-read from Windows.</summary>
    public static event Action? Changed;
    /// <summary>Progress text for the banner at the top of the window (null hides it).</summary>
    public static event Action<string?>? Banner;

    public static TweakVM? Find(string id) => All.FirstOrDefault(v => v.Tweak.Id == id);

    public static void ShowBanner(string? text) => Banner?.Invoke(text);

    public static async Task RefreshAsync()
    {
        var states = await Task.Run(() => All.Select(v => v.Reason == null && TweakEngine.IsApplied(v.Tweak)).ToArray());
        for (int i = 0; i < All.Count; i++)
            if (!All[i].Busy) All[i].SetState(states[i]);
        Changed?.Invoke();
    }

    public static async Task Toggle(TweakVM vm, bool on)
    {
        await Task.Yield(); // let the switch's binding finish before any dialog opens
        if (vm.Busy) return;
        if (on && vm.Tweak.Confirm &&
            !Dialog.Ask("Turn on \"" + vm.Title + "\"?", vm.Tweak.Description + "\n\n" + vm.Tweak.Warning, "Turn on", danger: vm.Tweak.Level == Level.Tradeoff))
        {
            vm.SetState(false);
            return;
        }
        await SafetyNet();
        await Run(vm, on);
        await RefreshAsync();
    }

    private static async Task<bool> Run(TweakVM vm, bool on)
    {
        vm.Busy = true;
        vm.SetStatus(null);
        var error = await TweakEngine.SetAsync(vm.Tweak, on);
        var actual = await Task.Run(() => TweakEngine.IsApplied(vm.Tweak));
        vm.Busy = false;
        vm.SetState(actual);

        bool failed = error != null || (on && !actual);
        if (failed)
            vm.SetStatus("Couldn't finish: " + (error ?? "Windows didn't accept the change."), error: true);
        else if (vm.Tweak.After != After.Nothing)
        {
            PendingRestart.Add(vm.Tweak.Id);
            vm.SetStatus(vm.Tweak.After == After.Restart ? "Restart your PC to finish." : "Sign out and back in to finish.");
        }
        return !failed;
    }

    /// <summary>A Windows restore point before the first change of the session (when enabled).</summary>
    public static async Task SafetyNet()
    {
        if (_restorePointDone || TweakEngine.ReadOnly || !AppSettings.Current.RestorePointFirst) return;
        _restorePointDone = true;
        ShowBanner("Creating a Windows restore point before the first change (once per session, about 30 seconds)…");
        await RestorePoint.CreateAsync("Before Laggy changes");
        ShowBanner(null);
    }

    /// <summary>Applies or undoes several tweaks in a row with progress in the banner, then shows a summary.</summary>
    public static async Task ApplyMany(IReadOnlyList<TweakVM> list, bool on)
    {
        if (list.Count == 0) return;
        if (on) await SafetyNet();
        int done = 0, failed = 0, restart = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var vm = list[i];
            ShowBanner($"{(on ? "Applying" : "Undoing")} {i + 1} of {list.Count}: {vm.Title}");
            if (await Run(vm, on))
            {
                done++;
                if (vm.Tweak.After != After.Nothing) restart++;
            }
            else failed++;
        }
        ShowBanner(null);
        await RefreshAsync();
        var summary = $"{done} change{(done == 1 ? "" : "s")} {(on ? "applied" : "undone")}.";
        if (restart > 0) summary += $"\n{restart} take effect after a restart.";
        if (failed > 0) summary += $"\n{failed} couldn't be finished: the red note on each card says why.";
        Dialog.Info(on ? "Done" : "Undone", summary);
    }

    public static async Task RunPreset(bool competitive)
    {
        var list = All.Where(v => v.Reason == null && !v.IsOn && v.Tweak.InPreset(competitive)).ToList();
        if (list.Count == 0)
        {
            Dialog.Info("Already done", "Every tweak in this preset is already on.");
            return;
        }
        var names = string.Join("\n", list.Take(10).Select(v => "•  " + v.Title));
        if (list.Count > 10) names += $"\n…and {list.Count - 10} more";
        if (!Dialog.Ask(competitive ? "Apply the Competitive preset?" : "Apply the Recommended preset?",
                $"Laggy will turn on {list.Count} tweaks:\n\n{names}\n\nA Windows restore point is created first, and every change can be undone from Backup & Restore.",
                $"Apply {list.Count} tweaks"))
            return;
        await ApplyMany(list, true);
    }

    public static async Task UndoAll()
    {
        var ids = Backup.Ids.ToHashSet();
        var list = All.Where(v => ids.Contains(v.Tweak.Id)).ToList();
        // A Guard check that was cut off can leave Laggy_GuardCheck_ policies even if the Guard was never on.
        bool guard = Net.NetServices.Guard.HasChanges || Net.NetSettings.Current.GuardEnabled || File.Exists(Net.GuardCheckResult.FilePath);
        if (list.Count == 0 && !guard)
        {
            Dialog.Info("Nothing to undo", "Laggy hasn't changed anything on this PC.");
            return;
        }
        var what = list.Count > 0 ? $"Laggy will put {list.Count} settings back exactly as they were before it changed them." : "";
        if (guard) what += (what.Length > 0 ? " " : "") + "Bandwidth Guard is turned off and every Laggy_ QoS policy is removed.";
        if (!Dialog.Ask("Undo everything?", what, "Undo everything", danger: true))
            return;
        await ApplyMany(list, false);
        if (guard) await Net.NetServices.Guard.RevertAllAsync();
        if (Net.NetSettings.Current.Profile != null)
        {
            Net.NetSettings.Current.Profile = null; // everything it changed was just undone
            Net.NetSettings.Current.Save();
        }
    }
}
