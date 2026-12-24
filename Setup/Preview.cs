#if PREVIEW
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LaggySetup;

/// <summary>Saves a picture of every page to a folder, with made-up jobs instead of the real ones. Not in the shipped file.</summary>
internal sealed partial class SetupWindow
{
    private string _out = "";

    public SetupWindow(string folder) : this(false)
    {
        _out = Directory.CreateDirectory(folder).FullName;
        ContentRendered += async (_, _) =>
        {
            try { await Run(); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(_out, "error.txt"), ex.ToString()); }
            Application.Current.Shutdown();
        };
    }

    private async Task Run()
    {
        var log = new List<string> { "font " + (Outfit.GetTypefaces().Count > 2 ? "ok" : "missing") };
        InstallPage((_folder, "2.0.0")); await Shot("1-update");
        InstallPage((_folder, Installer.Version)); await Shot("2-same-version");
        _folder = @"D:\Games and tools\Utilities for the gaming PC\A folder with a long name\Laggy";
        InstallPage(null); await Shot("3-install-long-path");
        using var hold = new ManualResetEventSlim();
        string[] steps = ["Closing Laggy", "Copying files", "Adding shortcuts", "Registering Laggy"];
        Work("Updating Laggy", steps, p => { p.Report((0, steps[0])); p.Report((0.43, steps[1])); hold.Wait(); p.Report((1, "Done")); }, s => DonePage(true, s), () => { });
        await Shot("4-working");
        Close(); // must stay open while it works
        log.Add("stays open while working: " + (IsVisible && !_close.IsEnabled));
        hold.Set(); await Shot("5-done");
        var back = false;
        Work("Updating Laggy", steps, p => { p.Report((0.61, steps[1])); Thread.Sleep(300); throw new IOException(@"The process cannot access the file 'C:\Program Files\Laggy\Laggy.dll' because it is being used by another process."); }, _ => { }, () => back = true);
        await Shot("6-problem");
        _commands.Children[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        log.Add("Back works: " + back);
        Problem("This setup file has no Laggy inside. Build it again with build-installer.ps1.", null); await Shot("7-empty-file");
        File.WriteAllLines(Path.Combine(_out, "log.txt"), log);

        var remove = new SetupWindow(true) { _out = _out };
        remove.Show(); await remove.Shot("8-remove");
        ((System.Windows.Controls.CheckBox)((System.Windows.Controls.StackPanel)((System.Windows.Controls.Border)remove._page.Children[2]).Child).Children[2]).IsChecked = true;
        await remove.Shot("8b-remove-data");
        string[] gone = ["Closing Laggy", "Putting back Laggy's changes to Windows", "Removing the start-with-Windows task", "Removing shortcuts", "Removing files", "Removing Laggy from Apps"];
        using var hold2 = new ManualResetEventSlim();
        remove.Work("Removing Laggy", gone, p => { p.Report((0.05, gone[1])); hold2.Wait(); p.Report((1, "Done")); }, remove.RemovedPage, () => { });
        await remove.Shot("9-removing");
        hold2.Set(); await remove.Shot("a-removed");
        remove.Problem($"Laggy couldn't put back every change it made to Windows, so nothing was removed. Open Laggy, go to Backup & Restore and choose Undo everything, then try again, or go back and turn off \"Put back every change\" to keep them. Details are in {Path.Combine(Installer.DataFolder, "log.txt")}.", () => { }, () => { });
        await remove.Shot("b-remove-problem");
    }

    private async Task Shot(string name)
    {
        await Task.Delay(900); // the needle has landed
        const double scale = 1.5;
        var bitmap = new RenderTargetBitmap((int)(ActualWidth * scale), (int)(ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(this);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(_out, name + ".png"));
        png.Save(file);
    }
}
#endif
