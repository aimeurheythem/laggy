using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace LaggySetup;

/// <summary>
/// Installs Laggy from the embedded payload.zip into one folder, adds Start menu (and optional desktop) shortcuts and an
/// Apps &amp; features entry, and removes all of that again. Laggy's own data in %ProgramData%\Laggy (settings, logs and the
/// backups that undo its Windows changes) is never touched unless the user asks for it on uninstall.
/// </summary>
internal static class Installer
{
    public const string AppName = "Laggy";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Laggy";
    private const string UninstallerName = "Uninstall Laggy.exe";
    /// <summary>Every file setup put in the install folder, one relative path per line. Uninstall deletes only these.</summary>
    private const string FileListName = "installed-files.txt";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppName);

    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName + ".lnk");
    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), AppName + ".lnk");

    public static string Version =>
        typeof(Installer).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    /// <summary>The folder and version of an existing install, from its Apps &amp; features entry.</summary>
    public static (string Folder, string? Version)? Existing()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string folder || folder.Length == 0) return null;
        return (folder, key.GetValue("DisplayVersion") as string);
    }

    public static bool HasPayload => typeof(Installer).Assembly.GetManifestResourceInfo("payload.zip") != null;

    public static void Install(string folder, bool desktopShortcut, IProgress<(double Part, string Step)> progress)
    {
        folder = Path.GetFullPath(folder);
        progress.Report((0, "Closing Laggy"));
        StopLaggy(folder);
        if (Existing()?.Folder is { } old && !Path.GetFullPath(old).TrimEnd('\\').Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            StopLaggy(old); // an update into a new folder: the copy from the old one would keep the single-instance lock

        progress.Report((0.02, "Copying files"));
        Directory.CreateDirectory(folder);
        // Laggy.exe runs as administrator, also from the start-with-Windows task: only administrators may change its files,
        // wherever it's installed (a new folder on a second drive lets every user change it by default).
        new DirectoryInfo(folder).SetAccessControl(AdminOnly(usersRead: true));
        var installed = new List<string>(ReadFileList(folder)) { UninstallerName, FileListName }; // the old list too: files an older version left
        using (var zipStream = typeof(Installer).Assembly.GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("This setup file has no Laggy inside. Build it again with build-installer.ps1."))
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Read))
        {
            var files = zip.Entries.Where(e => e.Name.Length > 0).ToList();
            var root = folder.TrimEnd('\\') + '\\';
            for (int i = 0; i < files.Count; i++)
            {
                var entry = files[i];
                var target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the install folder
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                MakeRoom(target);
                entry.ExtractToFile(target, true);
                installed.Add(Path.GetRelativePath(folder, target));
                progress.Report((0.02 + 0.83 * (i + 1) / files.Count, "Copying files"));
            }
        }

        progress.Report((0.88, "Adding shortcuts"));
        var exe = Path.Combine(folder, "Laggy.exe");
        var uninstaller = Path.Combine(folder, UninstallerName);
        if (Environment.ProcessPath is { } self && !self.Equals(uninstaller, StringComparison.OrdinalIgnoreCase))
        {
            MakeRoom(uninstaller);
            File.Copy(self, uninstaller, true);
        }
        File.WriteAllLines(Path.Combine(folder, FileListName), installed.Distinct(StringComparer.OrdinalIgnoreCase));
        Shortcut(StartMenuLink, exe, folder);
        if (desktopShortcut) Shortcut(DesktopLink, exe, folder);
        else TryDelete(DesktopLink);

        progress.Report((0.95, "Registering Laggy"));
        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", AppName);
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", AppName);
            key.SetValue("DisplayIcon", exe + ",0");
            key.SetValue("InstallLocation", folder);
            key.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall");
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            key.SetValue("EstimatedSize", (int)(FolderSize(folder) / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        // Laggy's start-with-Windows task points at the exe that created it: move it to the installed one.
        MoveStartupTask(exe);
        progress.Report((1, "Done"));
    }

    /// <summary>
    /// Points the task at the installed exe by re-creating it from its own XML. "schtasks /Change" asks for the
    /// user's password on a task like this one and waits for it forever; "/Create /XML" with the same settings doesn't.
    /// </summary>
    private static void MoveStartupTask(string exe)
    {
        var (code, xml) = Run("schtasks.exe", $"/Query /TN \"{AppName}\" /XML");
        if (code != 0 || !xml.Contains("<Command>")) return;
        var updated = System.Text.RegularExpressions.Regex.Replace(xml, "<Command>.*?</Command>",
            "<Command>" + System.Security.SecurityElement.Escape(exe) + "</Command>", System.Text.RegularExpressions.RegexOptions.Singleline);
        // In a folder only administrators can write to: from %TEMP%, another program could swap the file before schtasks reads it.
        var dir = PrivateFolder();
        var file = Path.Combine(dir, "laggy-startup-task.xml");
        File.WriteAllText(file, updated, System.Text.Encoding.Unicode);
        try { Run("schtasks.exe", $"/Create /TN \"{AppName}\" /XML \"{file}\" /F"); }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Uninstall(bool undoChanges, bool deleteData, IProgress<(double Part, string Step)> progress)
    {
        var folder = Path.GetFullPath(Existing()?.Folder ?? DefaultFolder);
        progress.Report((0, "Closing Laggy"));
        StopLaggy(folder);
        // Laggy was just closed, maybe in the middle of Game Mode, and won't start again to put that back: let it do so now,
        // and, when asked, undo every other Windows change it made too (its firewall rules, QoS policies, tweaks).
        var exe = Path.Combine(folder, "Laggy.exe");
        if (File.Exists(exe))
        {
            progress.Report((0.05, undoChanges ? "Putting back Laggy's changes to Windows" : "Ending Game Mode"));
            if (Run(exe, undoChanges ? "--undo-all" : "--undo-guard", 180_000).Code != 0)
                throw new InvalidOperationException("Laggy couldn't put back every change it made to Windows, so nothing was removed. "
                    + $"Open Laggy, go to Backup & Restore and choose Undo everything, then try again, or go back and turn off \"Put back every change\" to keep them. Details are in {Path.Combine(DataFolder, "log.txt")}.");
        }
        progress.Report((0.2, "Removing the start-with-Windows task"));
        Run("schtasks.exe", $"/Delete /TN \"{AppName}\" /F");
        progress.Report((0.35, "Removing shortcuts"));
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        progress.Report((0.5, "Removing files"));
        DeleteInstalled(folder);
        if (deleteData) DeleteFolder(DataFolder);
        progress.Report((0.95, "Removing Laggy from Apps"));
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        // The temporary copy Apps & features runs (Program.Main) goes after the next restart, with its folder.
        if (Environment.ProcessPath is { } self && Path.GetDirectoryName(self) is { } selfDir
            && Path.GetFileName(selfDir).StartsWith(PrivatePrefix, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(selfDir)!.Equals(PrivateParent, StringComparison.OrdinalIgnoreCase))
        {
            DeleteAtReboot(self);
            DeleteAtReboot(selfDir);
        }
        progress.Report((1, "Done"));
    }

    public static void Launch(string folder) =>
        Process.Start(new ProcessStartInfo(Path.Combine(folder, "Laggy.exe")) { UseShellExecute = true, WorkingDirectory = folder });

    /// <summary>
    /// Closes the Laggy that runs from the install folder (as administrator, like this setup). Its next start restores
    /// anything a match left on. A dev build running from elsewhere (also Laggy.exe) is left alone.
    /// </summary>
    private static void StopLaggy(string folder)
    {
        var root = folder.TrimEnd('\\') + '\\';
        foreach (var p in Process.GetProcessesByName("Laggy"))
        {
            try
            {
                if (p.MainModule?.FileName is not { } path || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill();
                p.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
    }

    /// <summary>
    /// Clears the way for a new file. A file still in use (the taskbar dock's DLL is loaded by Explorer) can't be
    /// overwritten but can be renamed: the old copy is moved aside and deleted at the next restart.
    /// </summary>
    private static void MakeRoom(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var aside = path + "." + DateTime.Now.Ticks + ".old";
            File.Move(path, aside);
            DeleteAtReboot(aside);
        }
    }

    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DeleteAtReboot(file); // in use (this uninstaller, the dock DLL): gone after a restart
            }
        }
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(folder))
        {
            try { Directory.Delete(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DeleteAtReboot(dir); }
        }
    }

    /// <summary>
    /// The install folder's relative file list: the one written at install, or, for an install without one, what this
    /// setup's payload holds. Never a guess from the folder itself, which may hold the user's own files.
    /// </summary>
    private static IEnumerable<string> ReadFileList(string folder)
    {
        var list = Path.Combine(folder, FileListName);
        try
        {
            if (File.Exists(list)) return File.ReadAllLines(list).Where(l => l.Length > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [];
    }

    private static IEnumerable<string> PayloadFiles()
    {
        using var stream = typeof(Installer).Assembly.GetManifestResourceStream("payload.zip");
        if (stream == null) return [];
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        return [.. zip.Entries.Where(e => e.Name.Length > 0).Select(e => e.FullName.Replace('/', '\\')), UninstallerName];
    }

    /// <summary>
    /// Deletes only the files setup installed, then the folders left empty by that, deepest first, the install folder
    /// last. A folder that still holds anything else (the user's own files) stays.
    /// </summary>
    private static void DeleteInstalled(string folder)
    {
        var root = folder.TrimEnd('\\') + '\\';
        var names = ReadFileList(folder).ToList();
        if (names.Count == 0) names = [.. PayloadFiles()];
        var files = names.Select(n => Path.GetFullPath(Path.Combine(folder, n)))
            .Where(f => f.StartsWith(root, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // in use: gone after a restart
        foreach (var file in files)
        {
            // Old copies MakeRoom moved aside are already set to go at the next restart.
            if (Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir))
                foreach (var old in Directory.EnumerateFiles(dir, Path.GetFileName(file) + ".*.old")) pending.Add(old);
            if (!File.Exists(file)) continue;
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DeleteAtReboot(file); // in use (this uninstaller, the dock DLL)
                pending.Add(file);
            }
        }
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            for (var d = Path.GetDirectoryName(file); d != null && d.Length >= folder.TrimEnd('\\').Length; d = Path.GetDirectoryName(d))
                dirs.Add(d.TrimEnd('\\'));
        foreach (var dir in dirs.OrderByDescending(d => d.Length))
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                if (Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(f => !pending.Contains(f))) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // can't look inside: keep it
            try { Directory.Delete(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DeleteAtReboot(dir); }
        }
    }

    private const string PrivatePrefix = "LaggySetup-";

    /// <summary>
    /// Windows' own temp folder: users can create entries there but can't rename or delete anyone else's (unlike %TEMP%, or
    /// a %ProgramData% folder a user could create before Laggy ever ran).
    /// </summary>
    private static string PrivateParent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

    /// <summary>
    /// A new folder under Windows' temp folder that only administrators and SYSTEM can open, with a name nobody can guess.
    /// For files this elevated setup runs or hands to Windows: in %TEMP%, any program of the user could swap them first.
    /// </summary>
    internal static string PrivateFolder()
    {
        var dir = new DirectoryInfo(Path.Combine(PrivateParent, PrivatePrefix + Guid.NewGuid().ToString("N")));
        dir.Create(AdminOnly(usersRead: false));
        return dir.FullName;
    }

    /// <summary>A folder ACL, not inherited from the parent: SYSTEM and administrators full control, users read-only or nothing.</summary>
    private static DirectorySecurity AdminOnly(bool usersRead)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        void Allow(WellKnownSidType sid, FileSystemRights rights) =>
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Allow(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
        Allow(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
        if (usersRead) Allow(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
        return security;
    }

    private static void Shortcut(string link, string target, string folder)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is missing, so shortcuts can't be made.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic s = shell.CreateShortcut(link);
            s.TargetPath = target;
            s.WorkingDirectory = folder;
            s.IconLocation = target + ",0";
            s.Description = "Gaming and latency tuner for Windows";
            s.Save();
            Marshal.FinalReleaseComObject(s);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static long FolderSize(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    /// <summary>Runs a Windows tool (or a full path) with no input (a prompt gets end-of-input at once) and a time limit, 30 seconds unless given.</summary>
    private static (int Code, string Output) Run(string exe, string args, int timeoutMs = 30_000)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return (-1, "");
        }
        return (p.ExitCode, output.Result + error.Result);
    }

    private const int MoveFileDelayUntilReboot = 0x4;

    private static void DeleteAtReboot(string path) => MoveFileEx(path, null, MoveFileDelayUntilReboot);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? replacement, int flags);
}
