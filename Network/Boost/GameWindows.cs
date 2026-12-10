using System.Runtime.InteropServices;

namespace Laggy.Net;

/// <summary>
/// Closes a game the way Alt+F4 or its own X button does: a WM_CLOSE message to its visible top-level windows. The game
/// decides what to do with it (close, or ask first). Windows are matched to the game by the process ids from a
/// <c>Process.GetProcesses()</c> snapshot and <c>GetWindowThreadProcessId</c>, so no handle to the game process is ever
/// opened and nothing in it is read or changed (hard rule 1, owner-approved 2026-12-10).
/// </summary>
public static class GameWindows
{
    private const uint WmClose = 0x0010;
    private const uint GwOwner = 4;

    /// <summary>Asks every visible top-level window of these processes to close; returns how many were asked.</summary>
    public static int Close(IReadOnlyCollection<int> pids)
    {
        var set = pids.ToHashSet();
        int asked = 0;
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetWindow(window, GwOwner) == IntPtr.Zero)
            {
                GetWindowThreadProcessId(window, out uint pid);
                if (set.Contains((int)pid) && PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero)) asked++;
            }
            return true;
        }, IntPtr.Zero);
        return asked;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr param);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
