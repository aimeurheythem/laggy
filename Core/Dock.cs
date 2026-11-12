using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>
/// The Mac dock theme for the Windows 11 taskbar. Laggy loads its taskbar plugin (Dock\Laggy.DockTap.comhost.dll)
/// into Explorer with Windows' XAML diagnostics API; the plugin restyles Explorer's own taskbar and follows
/// dock.json, which this class writes. Turning the dock off puts the taskbar back at once, without a restart.
/// </summary>
internal static class Dock
{
    private const string PluginFile = "Laggy.DockTap.comhost.dll";
    private static readonly Guid PluginClsid = new("920408B8-CED1-443C-BB70-8A48C102A6FC");
    private static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "Dock");

    public static DockSettings Current { get; } = DockSettings.Read(AppPaths.Data);

    /// <summary>Why the dock can't run on this PC, or null. Checked once: neither answer changes while Laggy runs.</summary>
    public static string? WhyUnavailable { get; } =
        !SystemInfo.IsWindows11 ? "The dock needs the Windows 11 taskbar." :
        !File.Exists(Path.Combine(Bundled, PluginFile)) ? "The taskbar plugin is missing from Laggy's folder. Reinstall Laggy." : null;

    public static bool Supported => WhyUnavailable == null;

    /// <summary>Saves the settings (the plugin in Explorer picks them up within a moment) and loads the plugin if needed.</summary>
    public static void Save()
    {
        try { Current.Save(AppPaths.Data); }
        catch (Exception ex) { Log.Write("Dock settings save failed: " + ex.Message); }
        Apply();
    }

    // ---- Keeping the plugin loaded in Explorer ----

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int InitializeXamlDiagnosticsEx(string endPoint, uint pid, string? diagnosticsDll, string tapDll, Guid tapClsid, string? initData);

    private static readonly object Gate = new();
    private static uint _loadedInto;
    private static Timer? _timer;

    /// <summary>
    /// Matches the settings, like <see cref="Booster.Apply"/>: while the dock is on, a timer loads the plugin
    /// right away, after sign-in and each time Explorer restarts. With the dock off nothing runs.
    /// </summary>
    public static void Apply()
    {
        if (Current.Enabled && Supported) _timer ??= new Timer(Tick, null, 0, Timeout.Infinite);
        else
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private static void Tick(object? state)
    {
        EnsureLoaded();
        // One-shot and re-armed, so a slow load never overlaps the next check.
        try { _timer?.Change(4000, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    /// <summary>True when Explorer's taskbar has the plugin. It stays loaded until Explorer restarts, which changes the process.</summary>
    public static bool IsLoaded => _loadedInto != 0 && TaskbarProcess() == _loadedInto;

    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            uint pid = TaskbarProcess();
            if (pid == 0 || pid == _loadedInto) return;
            if (HasPlugin(pid))
            {
                _loadedInto = pid;
                return;
            }
            try
            {
                int hr = RunLoader(pid, Stage());
                if (hr >= 0)
                {
                    _loadedInto = pid;
                    Log.Write("Dock: taskbar plugin loaded into Explorer");
                }
                else Log.Write($"Dock: Explorer refused the taskbar plugin (0x{hr:X8})");
            }
            catch (Exception ex) { Log.Write("Dock: " + ex.Message); }
        }
    }

    /// <summary>
    /// The --dock-load side: loads the plugin into the running Explorer. Returns the HRESULT, used as exit code.
    /// </summary>
    public static int LoadInto(string dll)
    {
        uint pid = TaskbarProcess();
        if (pid == 0) return unchecked((int)0x80070490); // no taskbar (Explorer is restarting)
        return HasPlugin(pid) ? 0 : Inject(pid, dll);
    }

    // ---- Starting the loader with Explorer's rights ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoEx
    {
        public int cb;
        public IntPtr reserved, desktop, title;
        public int x, y, xSize, ySize, xChars, yChars, fillAttribute, flags;
        public short showWindow, reserved2;
        public IntPtr reserved3, stdInput, stdOutput, stdError;
        public IntPtr attributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr process, thread; public int processId, threadId; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, ref IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, string? env, string? dir, ref StartupInfoEx si, out ProcessInformation pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);

    /// <summary>
    /// Laggy runs as administrator, Explorer does not, and XAML diagnostics only connects processes of the same level.
    /// So Laggy starts a copy of itself as a child of Explorer: the child gets Explorer's own rights, and
    /// __COMPAT_LAYER=RunAsInvoker keeps Laggy's manifest from asking for administrator again. Returns the child's HRESULT.
    /// </summary>
    private static int RunLoader(uint explorerPid, string dll)
    {
        IntPtr explorer = OpenProcess(0x0080 /* PROCESS_CREATE_PROCESS */, false, explorerPid);
        if (explorer == IntPtr.Zero) return Marshal.GetHRForLastWin32Error();
        IntPtr size = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) return Marshal.GetHRForLastWin32Error();
            IntPtr parent = explorer;
            if (!UpdateProcThreadAttribute(list, 0, 0x00020000 /* PARENT_PROCESS */, ref parent, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                return Marshal.GetHRForLastWin32Error();

            var env = new System.Text.StringBuilder();
            foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
                if (!string.Equals((string)v.Key, "__COMPAT_LAYER", StringComparison.OrdinalIgnoreCase)) env.Append(v.Key).Append('=').Append(v.Value).Append('\0');
            env.Append("__COMPAT_LAYER=RunAsInvoker\0");

            var si = new StartupInfoEx { cb = Marshal.SizeOf<StartupInfoEx>(), attributeList = list };
            var cmd = new System.Text.StringBuilder($"\"{Environment.ProcessPath}\" --dock-load \"{dll}\"");
            const uint flags = 0x00080000 /* EXTENDED_STARTUPINFO_PRESENT */ | 0x00000400 /* UNICODE_ENVIRONMENT */ | 0x08000000 /* NO_WINDOW */;
            if (!CreateProcess(Environment.ProcessPath, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, env.ToString(), AppContext.BaseDirectory, ref si, out var pi))
                return Marshal.GetHRForLastWin32Error();
            try
            {
                if (WaitForSingleObject(pi.process, 40000) != 0) return unchecked((int)0x800705B4); // timeout
                GetExitCodeProcess(pi.process, out int code);
                return code;
            }
            finally
            {
                CloseHandle(pi.process);
                CloseHandle(pi.thread);
            }
        }
        finally
        {
            if (list != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
            }
            CloseHandle(explorer);
        }
    }

    private static uint TaskbarProcess()
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(tray, out uint pid);
        return pid;
    }

    /// <summary>A copy of Laggy started earlier may have loaded the plugin into this Explorer already.</summary>
    private static bool HasPlugin(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            foreach (ProcessModule m in p.Modules)
                if (string.Equals(m.ModuleName, PluginFile, StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Explorer keeps the plugin loaded until it restarts, so it runs from a copy in the data folder, one folder
    /// per build. Updating or uninstalling Laggy then never fails on a file in use.
    /// </summary>
    private static string Stage()
    {
        var files = Directory.GetFiles(Bundled);
        long stamp = files.Max(f => File.GetLastWriteTimeUtc(f).Ticks);
        var root = Path.Combine(AppPaths.Data, "Dock");
        var dir = Path.Combine(root, stamp.ToString("x"));
        if (!File.Exists(Path.Combine(dir, PluginFile)))
        {
            Directory.CreateDirectory(dir);
            foreach (var f in files) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
            // Older copies that Explorer no longer holds.
            foreach (var old in Directory.GetDirectories(root))
                if (!string.Equals(old, dir, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(old, true); } catch { }
        }
        return Path.Combine(dir, PluginFile);
    }

    private static int Inject(uint pid, string dll)
    {
        var xaml = LoadLibraryEx("Windows.UI.Xaml.dll", IntPtr.Zero, 0x800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */);
        if (xaml == IntPtr.Zero) return Marshal.GetHRForLastWin32Error();
        var proc = GetProcAddress(xaml, "InitializeXamlDiagnosticsEx");
        if (proc == IntPtr.Zero) return unchecked((int)0x8007007F);
        var init = Marshal.GetDelegateForFunctionPointer<InitializeXamlDiagnosticsEx>(proc);

        int hr = unchecked((int)0x80004005);
        for (int attempt = 1; attempt <= 10 && hr < 0; attempt++)
        {
            // XAML diagnostics starts once per thread, so each attempt gets a new thread and connection name.
            var t = new Thread(() => hr = init($"VisualDiagConnection{attempt}", pid, null, dll, PluginClsid, null));
            t.Start();
            t.Join();
            if (hr < 0) Thread.Sleep(500);
        }
        return hr;
    }
}
