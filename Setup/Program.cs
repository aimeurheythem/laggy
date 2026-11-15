using System.Diagnostics;
using System.Windows;

namespace LaggySetup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool uninstall = args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase);
        // Apps & features starts the copy inside Laggy's folder: run from a temporary copy instead, so the folder can go.
        if (uninstall && !args.Contains("--temp") && Environment.ProcessPath is { } self
            && Installer.Existing() is { } installed
            && Path.GetDirectoryName(self)!.Equals(installed.Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            var temp = Path.Combine(Path.GetTempPath(), "LaggyUninstall.exe");
            try
            {
                File.Copy(self, temp, true);
                Process.Start(new ProcessStartInfo(temp, "--uninstall --temp") { UseShellExecute = true });
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new SetupWindow(uninstall));
    }
}
