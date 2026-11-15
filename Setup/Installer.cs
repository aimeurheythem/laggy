using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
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
        StopLaggy();

        progress.Report((0.02, "Copying files"));
        Directory.CreateDirectory(folder);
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
        var file = Path.Combine(Path.GetTempPath(), "laggy-startup-task.xml");
        File.WriteAllText(file, updated, System.Text.Encoding.Unicode);
        try { Run("schtasks.exe", $"/Create /TN \"{AppName}\" /XML \"{file}\" /F"); }
        finally { TryDelete(file); }
    }

    public static void Uninstall(bool deleteData, IProgress<(double Part, string Step)> progress)
    {
        // Only ever a folder named Laggy: never the folder this setup happens to run from (Downloads, %TEMP%).
        var folder = Path.GetFullPath(Existing()?.Folder ?? DefaultFolder);
        bool ours = Path.GetFileName(folder.TrimEnd('\\')).Equals(AppName, StringComparison.OrdinalIgnoreCase);
        progress.Report((0, "Closing Laggy"));
        StopLaggy();
        progress.Report((0.2, "Removing the start-with-Windows task"));
        Run("schtasks.exe", $"/Delete /TN \"{AppName}\" /F");
        progress.Report((0.35, "Removing shortcuts"));
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        progress.Report((0.5, "Removing files"));
        if (ours) DeleteFolder(folder);
        if (deleteData) DeleteFolder(DataFolder);
        progress.Report((0.95, "Removing Laggy from Apps"));
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        // The temporary copy Apps & features runs (Program.Main) goes after the next restart.
        if (Environment.ProcessPath is { } self && Path.GetDirectoryName(self)!.TrimEnd('\\').Equals(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            DeleteAtReboot(self);
        progress.Report((1, "Done"));
    }

    public static void Launch(string folder) =>
        Process.Start(new ProcessStartInfo(Path.Combine(folder, "Laggy.exe")) { UseShellExecute = true, WorkingDirectory = folder });

    /// <summary>Laggy runs as administrator like this setup, so it can be closed. Its next start restores anything a match left on.</summary>
    private static void StopLaggy()
    {
        foreach (var p in Process.GetProcessesByName("Laggy"))
        {
            try
            {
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

    /// <summary>Runs a Windows tool with no input (a prompt gets end-of-input at once) and at most 30 seconds to finish.</summary>
    private static (int Code, string Output) Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30_000))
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
