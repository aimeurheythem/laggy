using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Laggy;

/// <summary>Undo everything or one change at a time, restore points, and recovery steps.</summary>
public sealed class RestorePage : PageBase
{
    private readonly StackPanel _changes = new();
    private static AppSettings S => AppSettings.Current;

    public override string Title => "Backup & Restore";
    public override string Subtitle => "Every change Laggy makes is recorded first, so any of it can be put back exactly.";

    protected override FrameworkElement Build()
    {
        Hub.Changed += Fill;
        var root = new StackPanel();

        var point = Ui.AsyncBtn("Create restore point", async () =>
        {
            if (TweakEngine.ReadOnly) return;
            Hub.ShowBanner("Creating a Windows restore point. This takes about 30 seconds.");
            bool ok = await RestorePoint.CreateAsync("Laggy manual restore point");
            Hub.ShowBanner(null);
            Dialog.Info(ok ? "Restore point created" : "No restore point was created",
                ok ? $"Created at {DateTime.Now:HH:mm}. You can roll back to it from Windows' System Restore."
                   : "System Protection may be turned off for drive C:. Turn it on in Control Panel > System > System protection.");
        });
        var auto = Ui.Switch(S.RestorePointFirst, on =>
        {
            S.RestorePointFirst = on;
            S.Save();
        });
        root.Children.Add(Ui.Group(
            Ui.Row("Undo everything Laggy changed",
                "Every setting goes back to exactly what it was before Laggy touched it. Settings Laggy never changed are left alone.",
                Ui.AsyncBtn("Undo everything", Hub.UndoAll, "BtnDanger"), ""),
            Ui.Row("Windows restore point",
                "A snapshot of system settings you can roll back to from Windows itself, even when it won't start normally.", point, ""),
            Ui.Row("Restore point before the first change",
                "Create one automatically before Laggy changes anything, once per session.", Ui.LabeledSwitch(auto), "")));

        root.Children.Add(Ui.Heading("Changes made by Laggy"));
        root.Children.Add(_changes);

        root.Children.Add(Ui.Heading("If Windows won't start"));
        var steps = new List<UIElement>();
        string[] text =
        [
            "Hold Shift and click Restart, or switch the PC off during start-up twice.",
            "Choose Troubleshoot, then Advanced options, then System Restore.",
            "Pick the restore point named \"Before Laggy changes\".",
        ];
        for (int i = 0; i < text.Length; i++)
        {
            var n = Ui.Display((i + 1).ToString(), 16, FontWeights.SemiBold, Theme.Accent);
            n.Width = 28;
            var row = Ui.Row(Ui.Line(n, Ui.Txt(text[i], 13.5)));
            row.MinHeight = 48;
            row.Padding = new Thickness(18, 12, 18, 12);
            steps.Add(row);
        }
        root.Children.Add(Ui.Group(steps));
        root.Children.Add(Ui.Note("Or choose Startup Settings > Safe Mode, open Laggy and click Undo everything."));

        var folder = Ui.Btn("Open Laggy's data folder", () => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.Data + "\"") { UseShellExecute = true }));
        root.Children.Add(Ui.Heading("Files"));
        root.Children.Add(Ui.Group(Ui.Row("Backups and log",
            "backup.json holds what each setting was before. Uninstall backups holds .reg files of removed registry entries; double-click one to put it back. log.txt lists every change with its time.",
            folder, "")));
        return root;
    }

    public override void Shown() => Fill();

    private void Fill()
    {
        _changes.Children.Clear();
        var vms = Backup.Ids.Select(Hub.Find).OfType<TweakVM>().OrderBy(v => v.Tweak.Category).ToList();
        if (vms.Count == 0)
        {
            _changes.Children.Add(Ui.Group(Ui.Row("Nothing changed yet", "Each change you make in Laggy appears here with its own Undo button.")));
            return;
        }
        _changes.Children.Add(Ui.Group(vms.Select(vm =>
        {
            var row = Ui.Row(vm.Title, TweakPage.Name(vm.Tweak.Category), Ui.AsyncBtn("Undo", () => Hub.Toggle(vm, false), "BtnSubtle"));
            row.MinHeight = 56;
            row.Padding = new Thickness(18, 10, 18, 10);
            return (UIElement)row;
        })));
    }
}
