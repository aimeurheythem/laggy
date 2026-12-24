using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>
/// The start of the program. When Laggy already runs (usually in the tray), opening it again only has to wake that copy,
/// so this happens before anything of WPF is loaded.
/// </summary>
internal static class Program
{
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    [STAThread]
    private static int Main(string[] args) => args.Length == 0 && WakeRunning() ? 0 : Run();

    private static bool WakeRunning()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting($@"Global\{Edition.AppId}.Show", out var show)) return false;
            using (show)
            {
                AllowSetForegroundWindow(-1); // the click went to this copy; the running one may take the front
                return show.Set();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; } // the normal start sorts it out
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // keeps WPF out of the quick path
    private static int Run()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
