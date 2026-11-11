using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Laggy;

/// <summary>Windows calls the uninstaller needs: shortcuts, Recycle Bin, delete-at-restart, process paths and icons.</summary>
internal static class NativeFiles
{
    // ---------------------------------------------------------------- shortcuts

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    /// <summary>The file a .lnk points to, or null (advertised and broken shortcuts).</summary>
    public static string? ShortcutTarget(string lnk)
    {
        object? obj = null;
        try
        {
            obj = new CShellLink();
            ((IPersistFile)obj).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)obj).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            var target = sb.ToString();
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
        finally
        {
            if (obj != null) Marshal.ReleaseComObject(obj);
        }
    }

    // ---------------------------------------------------------------- deleting

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOp op);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileEx(string from, string? to, int flags);

    /// <summary>Moves a file or folder to the Recycle Bin, with no dialogs.</summary>
    public static bool Recycle(string path)
    {
        var op = new FileOp
        {
            Func = 3, // FO_DELETE
            From = path + "\0",
            Flags = 0x4 | 0x10 | 0x40 | 0x200 | 0x400, // silent, no confirmation, allow undo, no mkdir prompt, no error UI
        };
        return SHFileOperation(ref op) == 0 && !op.Aborted && !File.Exists(path) && !Directory.Exists(path);
    }

    /// <summary>Asks Windows to delete a file or empty folder during the next start.</summary>
    public static bool DeleteAtRestart(string path) => MoveFileEx(path, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);

    /// <summary>
    /// Deletes a folder for good. Links inside it (junctions, symlinks) are removed without following them.
    /// Locked files are scheduled for deletion at the next restart. Returns how many were scheduled.
    /// </summary>
    public static int DeleteTree(string dir)
    {
        int scheduled = 0;
        var info = new DirectoryInfo(dir);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            info.Delete();
            return 0;
        }
        foreach (var entry in info.EnumerateFileSystemInfos())
        {
            try
            {
                if (entry is DirectoryInfo d)
                {
                    scheduled += DeleteTree(d.FullName);
                    continue;
                }
                entry.Attributes = FileAttributes.Normal;
                entry.Delete();
            }
            catch
            {
                if (DeleteAtRestart(entry.FullName)) scheduled++;
            }
        }
        try
        {
            info.Attributes = FileAttributes.Directory;
            info.Delete();
        }
        catch
        {
            if (DeleteAtRestart(dir)) scheduled++;
        }
        return scheduled;
    }

    public static long FolderSize(string dir, int maxFiles = 200_000)
    {
        long total = 0;
        int count = 0;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0 && count < maxFiles)
        {
            var current = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (entry is FileInfo f) { total += f.Length; count++; }
                    else stack.Push(entry.FullName);
                }
            }
            catch { }
        }
        return total;
    }

    // ---------------------------------------------------------------- processes

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    /// <summary>Every running process with its parent.</summary>
    public static List<(uint Pid, uint Parent, string Exe)> Processes()
    {
        var list = new List<(uint, uint, string)>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == new IntPtr(-1)) return list;
        try
        {
            var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (Process32FirstW(snap, ref e))
                do list.Add((e.ProcessId, e.ParentProcessId, e.ExeFile));
                while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    public static string? ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Processes whose program file is inside one of <paramref name="dirs"/>.</summary>
    public static List<(uint Pid, string Path)> RunningFrom(IEnumerable<string> dirs)
    {
        var roots = dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(Paths.WithSlash).ToList();
        var result = new List<(uint, string)>();
        if (roots.Count == 0) return result;
        int self = Environment.ProcessId;
        foreach (var (pid, _, _) in Processes())
        {
            if (pid == 0 || pid == 4 || pid == self) continue;
            var path = ProcessPath(pid);
            if (path != null && roots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase))) result.Add((pid, path));
        }
        return result;
    }

    public static void Kill(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            p.Kill();
            p.WaitForExit(5000);
        }
        catch { }
    }

    // ---------------------------------------------------------------- icons

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>An icon from "path,index" (exe, dll or ico), frozen so any thread can hand it to the UI.</summary>
    public static ImageSource? Icon(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        var text = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
        int index = 0;
        int comma = text.LastIndexOf(',');
        if (comma > 2 && int.TryParse(text[(comma + 1)..].Trim(), out var i))
        {
            index = i;
            text = text[..comma].Trim().Trim('"');
        }
        if (!File.Exists(text)) return null;
        try
        {
            if (text.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return Picture(text);
            var large = new IntPtr[1];
            if (ExtractIconEx(text, index, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                source.Freeze();
                return source;
            }
            finally { DestroyIcon(large[0]); }
        }
        catch { return null; }
    }

    public static ImageSource? Picture(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }
}

/// <summary>Path helpers, and the folders that must never be deleted.</summary>
internal static class Paths
{
    public static string WithSlash(string path) => path.TrimEnd('\\') + "\\";

    public static string Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim());
        try { p = Path.GetFullPath(p); } catch { return ""; }
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    public static bool IsInside(string path, string dir) =>
        path.StartsWith(WithSlash(dir), StringComparison.OrdinalIgnoreCase) || path.Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string UsersRoot => Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users";

    /// <summary>Real user profile folders (not Public, Default and the like).</summary>
    public static IEnumerable<string> Profiles()
    {
        string[] skip = ["Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount"];
        IEnumerable<string> dirs;
        try { dirs = Directory.GetDirectories(UsersRoot); } catch { yield break; }
        foreach (var d in dirs)
        {
            if (skip.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) continue;
            if (!Directory.Exists(Path.Combine(d, "AppData"))) continue;
            yield return d;
        }
    }

    private static HashSet<string>? _critical;

    /// <summary>System and shared folders: never offered and never deleted, nor any folder above them.</summary>
    private static HashSet<string> Critical()
    {
        if (_critical != null) return _critical;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p)
        {
            if (!string.IsNullOrWhiteSpace(p)) set.Add(p.TrimEnd('\\'));
        }
        foreach (Environment.SpecialFolder f in Enum.GetValues<Environment.SpecialFolder>())
            Add(Environment.GetFolderPath(f));
        Add(UsersRoot);
        Add(Path.Combine(ProgramData, "Microsoft"));
        Add(Path.Combine(ProgramFiles, "WindowsApps"));
        Add(Path.Combine(ProgramFiles, "Common Files"));
        Add(Path.Combine(ProgramFilesX86, "Common Files"));
        Add(Path.Combine(ProgramFiles, "Windows Defender"));
        Add(Path.Combine(ProgramFiles, "Windows NT"));
        foreach (var profile in Profiles())
        {
            Add(profile);
            foreach (var sub in new[] { "AppData", @"AppData\Roaming", @"AppData\Local", @"AppData\LocalLow", @"AppData\Local\Programs", @"AppData\Local\Packages",
                         @"AppData\Local\Temp", @"AppData\Local\Microsoft", @"AppData\Roaming\Microsoft", @"AppData\LocalLow\Microsoft", @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs",
                         "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos", "Saved Games", "OneDrive", "Favorites", "Links", "Contacts", "Searches" })
                Add(Path.Combine(profile, sub));
        }
        return _critical = set;
    }

    /// <summary>True for drive roots, Windows itself, the system and shared folders, and every folder that contains one of them.</summary>
    public static bool IsProtected(string path)
    {
        var p = Clean(path);
        if (p.Length <= 3) return true;
        if (IsInside(p, Windows)) return true;
        if (IsInside(p, Path.Combine(ProgramFiles, "WindowsApps"))) return true;
        foreach (var c in Critical())
            if (IsInside(c, p)) return true; // p is a critical folder or one of its parents
        return false;
    }
}
