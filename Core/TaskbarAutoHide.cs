using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>
/// Windows' own "Automatically hide the taskbar" setting (Settings > Personalization > Taskbar > Taskbar behaviors).
/// Changed through the shell's app bar API, so it applies at once to every taskbar and Windows saves it itself.
/// </summary>
internal static class TaskbarAutoHide
{
    private const uint GetState = 0x4, SetState = 0xA; // ABM_GETSTATE, ABM_SETSTATE
    private const int AutoHide = 0x1;                   // ABS_AUTOHIDE

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint callbackMessage, edge;
        public int left, top, right, bottom;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);

    public static bool IsOn
    {
        get
        {
            var data = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
            return ((long)SHAppBarMessage(GetState, ref data) & AutoHide) != 0;
        }
    }

    public static void Set(bool on)
    {
        var data = new AppBarData
        {
            cbSize = Marshal.SizeOf<AppBarData>(),
            hWnd = FindWindow("Shell_TrayWnd", null),
            lParam = on ? AutoHide : 0,
        };
        SHAppBarMessage(SetState, ref data);
        Log.Write("Taskbar auto-hide " + (on ? "on" : "off"));
    }
}
