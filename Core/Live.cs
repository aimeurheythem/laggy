using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>
/// Pushes settings that Windows normally only reads at sign-in into the running session, reading the
/// values back from the registry so it works the same after applying and after undoing.
/// </summary>
internal static class Live
{
    private const uint SpifUpdate = 0x1 | 0x2; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE

    [StructLayout(LayoutKind.Sequential)] private struct FlagsInfo { public uint Size, Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct FilterKeys { public uint Size, Flags, Wait, Delay, Repeat, Bounce; }
    [StructLayout(LayoutKind.Sequential)] private struct AnimationInfo { public uint Size; public int MinAnimate; }

    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint ini);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, int[] pv, uint ini);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref FlagsInfo pv, uint ini);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref FilterKeys pv, uint ini);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref AnimationInfo pv, uint ini);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string? lParam, uint flags, uint timeout, out IntPtr result);

    private static int Num(string path, string name, int fallback) =>
        int.TryParse((Reg.Get(Reg.User, path, name) as string)?.Trim(), out var v) ? v : fallback;

    public static void Mouse()
    {
        const string k = @"Control Panel\Mouse";
        int[] values = [Num(k, "MouseThreshold1", 6), Num(k, "MouseThreshold2", 10), Num(k, "MouseSpeed", 1)];
        SystemParametersInfo(0x0004 /* SPI_SETMOUSE */, 0, values, SpifUpdate);
    }

    public static void Keyboard()
    {
        const string k = @"Control Panel\Keyboard";
        SystemParametersInfo(0x0017 /* SPI_SETKEYBOARDDELAY */, (uint)Num(k, "KeyboardDelay", 1), IntPtr.Zero, SpifUpdate);
        SystemParametersInfo(0x000B /* SPI_SETKEYBOARDSPEED */, (uint)Num(k, "KeyboardSpeed", 31), IntPtr.Zero, SpifUpdate);
    }

    public static void Menus()
    {
        SystemParametersInfo(0x006B /* SPI_SETMENUSHOWDELAY */, (uint)Num(@"Control Panel\Desktop", "MenuShowDelay", 400), IntPtr.Zero, SpifUpdate);
    }

    public static void Accessibility()
    {
        const string a = @"Control Panel\Accessibility\";
        const uint hotkey = 0x4; // the shortcut bit; every other bit stays as Windows has it right now
        uint Merge(uint live, string key, int fallback) => (live & ~hotkey) | ((uint)Num(a + key, "Flags", fallback) & hotkey);
        var sticky = new FlagsInfo { Size = 8 };
        if (SystemParametersInfo(0x003A, 8, ref sticky, 0))
        {
            sticky.Flags = Merge(sticky.Flags, "StickyKeys", 510);
            SystemParametersInfo(0x003B, 8, ref sticky, SpifUpdate);
        }
        var toggle = new FlagsInfo { Size = 8 };
        if (SystemParametersInfo(0x0034, 8, ref toggle, 0))
        {
            toggle.Flags = Merge(toggle.Flags, "ToggleKeys", 62);
            SystemParametersInfo(0x0035, 8, ref toggle, SpifUpdate);
        }
        var filter = new FilterKeys { Size = 24 };
        if (SystemParametersInfo(0x0032, 24, ref filter, 0))
        {
            filter.Flags = Merge(filter.Flags, "Keyboard Response", 126);
            SystemParametersInfo(0x0033, 24, ref filter, SpifUpdate);
        }
    }

    public static void Visual()
    {
        bool animate = (Reg.Get(Reg.User, @"Control Panel\Desktop\WindowMetrics", "MinAnimate") as string)?.Trim() != "0";
        var info = new AnimationInfo { Size = 8, MinAnimate = animate ? 1 : 0 };
        SystemParametersInfo(0x0049 /* SPI_SETANIMATION */, 8, ref info, SpifUpdate);
        // Menu, combo box, list box, selection fade, tooltip and client-area animations.
        foreach (uint action in new uint[] { 0x1003, 0x1005, 0x1007, 0x1015, 0x1017, 0x1043 })
            SystemParametersInfo(action, 0, animate ? 1 : 0, SpifUpdate);
        Broadcast(null);
    }

    public static void Theme() => Broadcast("ImmersiveColorSet");

    private static void Broadcast(string? area) =>
        SendMessageTimeout(0xFFFF /* HWND_BROADCAST */, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, area, 0x2 /* SMTO_ABORTIFHUNG */, 2000, out _);
}
