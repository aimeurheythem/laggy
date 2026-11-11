using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Laggy;

/// <summary>One kind of junk Deep cleanup can remove, with its size on this PC.</summary>
public sealed class CleanupItem : INotifyPropertyChanged
{
    private long _size = -1;
    private bool _selected;

    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string? Warning { get; init; }
    public required Func<long> Measure { get; init; }
    /// <summary>Removes the files and returns how many bytes were freed.</summary>
    public required Func<long> Clean { get; init; }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Raise(); }
    }

    /// <summary>Bytes, or -1 while not measured yet.</summary>
    public long Size
    {
        get => _size;
        set { _size = value; Raise(); Raise(nameof(SizeText)); }
    }

    public string SizeText => _size < 0 ? "Measuring…" : _size == 0 ? "Nothing to clean" : Ui.Size(_size);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Deep cleanup (temporary files, update caches, crash dumps...), the Recycle Bin and the large files finder.</summary>
internal static class Cleanup
{
    /// <summary>Temporary files touched in the last hours may belong to a running installer; they're left alone.</summary>
    public static readonly TimeSpan TempAge = TimeSpan.FromHours(4);

    private static string Win => Paths.Windows;

    public static IEnumerable<string> TempDirs()
    {
        foreach (var profile in Paths.Profiles()) yield return Path.Combine(profile, @"AppData\Local\Temp");
        yield return Path.Combine(Win, "Temp");
    }

    private static bool OldEnough(FileInfo f) => DateTime.Now - f.LastWriteTime > TempAge;

    public static long TempSize() => SizeOf(TempDirs(), OldEnough);
    public static long CleanTemp() => DeleteIn(TempDirs(), OldEnough);

    public static List<CleanupItem> Items() =>
    [
        new()
        {
            Id = "temp", Selected = true, Title = "Temporary files",
            Description = "Files programs left in the temporary folders of every user and of Windows. Files changed in the last 4 hours are kept, in case an installer still needs them.",
            Measure = TempSize, Clean = CleanTemp,
        },
        new()
        {
            Id = "update", Selected = true, Title = "Windows Update downloads",
            Description = "Update files Windows has already installed. Windows downloads again anything it still needs.",
            Measure = () => SizeOf([Path.Combine(Win, @"SoftwareDistribution\Download")]),
            Clean = () =>
            {
                // The update service holds these files; it starts again by itself when needed.
                Shell.Run(Shell.Sys("sc.exe"), "stop wuauserv", 30_000);
                Thread.Sleep(1500);
                return DeleteIn([Path.Combine(Win, @"SoftwareDistribution\Download")]);
            },
        },
        new()
        {
            Id = "delivery", Selected = true, Title = "Delivery Optimization cache",
            Description = "Update pieces Windows keeps to share with other PCs.",
            Measure = () => SizeOf(DeliveryDirs()),
            Clean = () =>
            {
                long before = SizeOf(DeliveryDirs());
                Shell.PowerShell("Delete-DeliveryOptimizationCache -Force -ErrorAction SilentlyContinue");
                return Math.Max(0, before - SizeOf(DeliveryDirs()));
            },
        },
        new()
        {
            Id = "dumps", Selected = true, Title = "Error reports and crash dumps",
            Description = "Reports and memory dumps Windows saved after programs or Windows itself crashed.",
            Measure = () => SizeOf(DumpDirs()) + DumpFile(),
            Clean = () =>
            {
                long freed = DeleteIn(DumpDirs());
                var dump = Path.Combine(Win, "MEMORY.DMP");
                long size = DumpFile();
                try { if (size > 0) { File.Delete(dump); freed += size; } } catch { }
                return freed;
            },
        },
        new()
        {
            Id = "thumbs", Selected = true, Title = "Thumbnail cache",
            Description = "Picture and video previews File Explorer saved. It makes them again as you browse.",
            Measure = () => SizeOf(ThumbDirs(), pattern: "thumbcache_*.db"),
            Clean = () => DeleteIn(ThumbDirs(), pattern: "thumbcache_*.db", removeEmptyDirs: false),
        },
        new()
        {
            Id = "browser", Selected = false, Title = "Browser caches",
            Description = "Saved copies of web pages in Edge, Chrome, Brave, Opera and Firefox. Logins, history and bookmarks are kept; pages load a little slower the first time afterwards.",
            Measure = () => SizeOf(BrowserCacheDirs()),
            Clean = () => DeleteIn(BrowserCacheDirs()),
        },
        new()
        {
            Id = "recycle", Selected = false, Title = "Recycle Bin",
            Description = "Files you deleted earlier.",
            Warning = "Emptying it deletes those files for good.",
            Measure = RecycleBinSize,
            Clean = () =>
            {
                long size = RecycleBinSize();
                return SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) == 0 ? size : 0;
            },
        },
    ];

    private static IEnumerable<string> DeliveryDirs()
    {
        yield return Path.Combine(Win, @"SoftwareDistribution\DeliveryOptimization");
        yield return Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");
    }

    private static IEnumerable<string> DumpDirs()
    {
        var wer = Path.Combine(Paths.ProgramData, @"Microsoft\Windows\WER");
        yield return Path.Combine(wer, "ReportArchive");
        yield return Path.Combine(wer, "ReportQueue");
        yield return Path.Combine(wer, "Temp");
        yield return Path.Combine(Win, "Minidump");
        yield return Path.Combine(Win, "LiveKernelReports");
        foreach (var profile in Paths.Profiles()) yield return Path.Combine(profile, @"AppData\Local\CrashDumps");
    }

    private static long DumpFile()
    {
        try { var f = new FileInfo(Path.Combine(Win, "MEMORY.DMP")); return f.Exists ? f.Length : 0; }
        catch { return 0; }
    }

    private static IEnumerable<string> ThumbDirs() =>
        Paths.Profiles().Select(p => Path.Combine(p, @"AppData\Local\Microsoft\Windows\Explorer"));

    private static IEnumerable<string> BrowserCacheDirs()
    {
        string[] chromium = [@"Microsoft\Edge\User Data", @"Google\Chrome\User Data", @"BraveSoftware\Brave-Browser\User Data", @"Opera Software\Opera Stable"];
        foreach (var profile in Paths.Profiles())
        {
            var local = Path.Combine(profile, @"AppData\Local");
            foreach (var browser in chromium)
            {
                var root = Path.Combine(local, browser);
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> userDirs;
                try { userDirs = Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "Preferences"))).Append(root).ToList(); }
                catch { continue; }
                foreach (var user in userDirs)
                    foreach (var cache in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache" })
                        yield return Path.Combine(user, cache);
            }
            var firefox = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            string[] ffProfiles;
            try { ffProfiles = Directory.Exists(firefox) ? Directory.GetDirectories(firefox) : []; } catch { ffProfiles = []; }
            foreach (var p in ffProfiles) yield return Path.Combine(p, "cache2");
        }
    }

    // ---------------------------------------------------------------- files

    /// <summary>Total size of the files in these folders (links are not followed).</summary>
    public static long SizeOf(IEnumerable<string> dirs, Func<FileInfo, bool>? keep = null, string pattern = "*")
    {
        long total = 0;
        foreach (var f in Files(dirs, pattern))
            if (keep == null || keep(f)) total += f.Length;
        return total;
    }

    /// <summary>Deletes the files in these folders that can be deleted (files in use are skipped), then the folders left empty.</summary>
    public static long DeleteIn(IEnumerable<string> dirs, Func<FileInfo, bool>? keep = null, string pattern = "*", bool removeEmptyDirs = true)
    {
        long freed = 0;
        var list = dirs.Where(Directory.Exists).ToList();
        foreach (var f in Files(list, pattern))
        {
            if (keep != null && !keep(f)) continue;
            try
            {
                long size = f.Length;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                freed += size;
            }
            catch { }
        }
        if (removeEmptyDirs)
            foreach (var root in list)
                RemoveEmpty(root, isRoot: true);
        return freed;
    }

    private static void RemoveEmpty(string dir, bool isRoot)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var sub in info.GetDirectories()) RemoveEmpty(sub.FullName, false);
            if (!isRoot && !info.EnumerateFileSystemInfos().Any() && DateTime.Now - info.LastWriteTime > TempAge) info.Delete();
        }
        catch { }
    }

    private static IEnumerable<FileInfo> Files(IEnumerable<string> dirs, string pattern)
    {
        foreach (var root in dirs)
        {
            if (!Directory.Exists(root)) continue;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                FileInfo[] files;
                DirectoryInfo[] subs;
                try
                {
                    files = dir.GetFiles(pattern);
                    subs = dir.GetDirectories();
                }
                catch { continue; }
                foreach (var f in files) yield return f;
                foreach (var s in subs)
                    if (!s.Attributes.HasFlag(FileAttributes.ReparsePoint)) stack.Push(s);
            }
        }
    }

    // ---------------------------------------------------------------- Recycle Bin

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct RecycleInfo { public int Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref RecycleInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    public static long RecycleBinSize()
    {
        var info = new RecycleInfo { Size = Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.Bytes : 0;
    }

    // ---------------------------------------------------------------- large files

    public sealed record LargeFile(string Path, long Size, DateTime Modified);

    /// <summary>Folders that hold Windows or programs rather than your files; not searched.</summary>
    private static bool Skip(string dir)
    {
        var name = System.IO.Path.GetFileName(dir);
        string[] skip = ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery", "$WinREAgent", "Windows.old", "$SysReset", "AppData"];
        return skip.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    public static Task<List<LargeFile>> FindLargeAsync(string root, long minBytes, Action<string> progress, CancellationToken stop) => Task.Run(() =>
    {
        var found = new List<LargeFile>();
        var stack = new Stack<string>();
        stack.Push(root);
        int folders = 0;
        while (stack.Count > 0 && !stop.IsCancellationRequested)
        {
            var dir = stack.Pop();
            if (++folders % 200 == 0) progress($"Searched {folders:N0} folders, found {found.Count} large files…");
            try
            {
                var info = new DirectoryInfo(dir);
                foreach (var entry in info.EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (entry is FileInfo f)
                    {
                        if (f.Length >= minBytes && !f.Attributes.HasFlag(FileAttributes.System)) found.Add(new(f.FullName, f.Length, f.LastWriteTime));
                    }
                    else if (!Skip(entry.FullName)) stack.Push(entry.FullName);
                }
            }
            catch { }
        }
        return found.OrderByDescending(f => f.Size).Take(200).ToList();
    }, stop);

    public static IEnumerable<string> FixedDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);
}
