using System.Runtime.InteropServices;

namespace Laggy;

public sealed record DisplayInfo(string Device, string Name, int Width, int Height, int Hz, int MaxHz);

/// <summary>Hardware and Windows facts for the dashboard and the health check.</summary>
internal static class SystemInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, SaverFlag; public int LifeTime, FullLifeTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string device, ref DevMode mode, IntPtr hwnd, uint flags, IntPtr param);

    public static string Cpu =>
        (Reg.Get(Reg.Machine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string)?.Trim() ?? "Unknown processor";

    /// <summary>"Intel(R) Core(TM) i5-6600 CPU @ 3.30GHz" becomes "Intel Core i5-6600".</summary>
    public static string CpuShort
    {
        get
        {
            var s = System.Text.RegularExpressions.Regex.Replace(Cpu, @"\((R|TM|tm|r)\)|\bCPU\b|@.*$|\b\d+-Core Processor\b|\bProcessor\b", "");
            return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        }
    }

    public static string WindowsShort
    {
        get
        {
            var version = Reg.Get(Reg.Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion") as string ?? "";
            return $"Windows {(IsWindows11 ? "11" : "10")} {version}".Trim();
        }
    }

    public static int Cores => Environment.ProcessorCount;

    public static double RamGb
    {
        get
        {
            var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref s) ? s.TotalPhys / 1073741824.0 : 0;
        }
    }

    /// <summary>Memory in use (percent, as Task Manager shows it), total and available bytes.</summary>
    public static (int Load, long Total, long Available) Memory()
    {
        var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref s) ? ((int)s.Load, (long)s.TotalPhys, (long)s.AvailPhys) : (0, 0, 0);
    }

    public static bool HasBattery => GetSystemPowerStatus(out var s) && s.BatteryFlag != 128 && s.BatteryFlag != 255;

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    public static string Windows
    {
        get
        {
            const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            var edition = (Reg.Get(Reg.Machine, k, "EditionID") as string) ?? "";
            edition = edition switch { "Professional" => "Pro", "Core" => "Home", "CoreSingleLanguage" => "Home", _ => edition };
            var version = Reg.Get(Reg.Machine, k, "DisplayVersion") as string ?? Reg.Get(Reg.Machine, k, "ReleaseId") as string ?? "";
            var ubr = Reg.Get(Reg.Machine, k, "UBR") is int u ? "." + u : "";
            return $"Windows {(IsWindows11 ? "11" : "10")} {edition} {version} (build {Environment.OSVersion.Version.Build}{ubr})".Replace("  ", " ");
        }
    }

    private static DisplayDevice NewDevice() => new() { cb = Marshal.SizeOf<DisplayDevice>() };
    private static DevMode NewMode() => new() { dmSize = (short)Marshal.SizeOf<DevMode>() };

    /// <summary>Graphics cards Windows is using (no remote or basic display drivers).</summary>
    public static string[] Gpus()
    {
        var list = new List<string>();
        var dd = NewDevice();
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            var name = dd.DeviceString?.Trim() ?? "";
            if ((dd.StateFlags & 0x8) == 0 /* not a mirroring driver */ && name.Length > 0 && !list.Contains(name)
                && !name.Contains("Basic", StringComparison.OrdinalIgnoreCase) && !name.Contains("Remote", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
                list.Add(name);
            dd = NewDevice();
        }
        return list.ToArray();
    }

    /// <summary>Each screen on the desktop, with its current and best refresh rate at the current resolution.</summary>
    public static List<DisplayInfo> Displays()
    {
        var list = new List<DisplayInfo>();
        var dd = NewDevice();
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            var device = dd.DeviceName;
            bool attached = (dd.StateFlags & 0x1) != 0;
            dd = NewDevice();
            if (!attached) continue;

            var cur = NewMode();
            if (!EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref cur)) continue;
            int max = cur.dmDisplayFrequency;
            var mode = NewMode();
            for (int n = 0; EnumDisplaySettings(device, n, ref mode); n++)
            {
                if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight
                    && mode.dmBitsPerPel == cur.dmBitsPerPel && (mode.dmDisplayFlags & 0x2) == 0 /* not interlaced */)
                    max = Math.Max(max, mode.dmDisplayFrequency);
                mode = NewMode();
            }

            var monitor = NewDevice();
            var name = EnumDisplayDevices(device, 0, ref monitor, 0) && !string.IsNullOrWhiteSpace(monitor.DeviceString)
                ? monitor.DeviceString.Trim() : device.TrimStart('\\', '.');
            list.Add(new(device, $"Screen {list.Count + 1} ({name})", cur.dmPelsWidth, cur.dmPelsHeight, cur.dmDisplayFrequency, max));
        }
        return list;
    }

    /// <summary>Switches a screen's refresh rate at its current resolution and saves it.</summary>
    public static bool SetRefresh(string device, int hz)
    {
        var mode = NewMode();
        if (!EnumDisplaySettings(device, -1, ref mode)) return false;
        mode.dmDisplayFrequency = hz;
        mode.dmFields = 0x400000 | 0x80000 | 0x100000 | 0x40000; // frequency, width, height, bits per pixel
        return ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0x1 /* CDS_UPDATEREGISTRY */, IntPtr.Zero) == 0;
    }
}
