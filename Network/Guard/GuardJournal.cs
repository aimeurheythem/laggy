using Microsoft.Win32;
using System.Diagnostics;

namespace Laggy.Net;

/// <summary>
/// Everything the Guard changed, written to Network\guard-active.json BEFORE each change. If Laggy crashes or is
/// closed during a match, the next launch reads it and puts everything back (hard rule 3).
/// </summary>
public sealed class GuardJournal
{
    public DateTime Started { get; set; }
    public string? Game { get; set; }
    public List<PolicyRef> Policies { get; set; } = [];
    /// <summary>Delivery Optimization values before the Guard capped them (null = the value didn't exist).</summary>
    public bool DoCapped { get; set; }
    public int? DoBackground { get; set; }
    public int? DoForeground { get; set; }
    /// <summary>OneDrive was stopped and must be started again.</summary>
    public string? OneDriveStopped { get; set; }

    public sealed record PolicyRef(string Name, string Store);

    public static string FilePath => Path.Combine(NetPaths.Root, "guard-active.json");
    public static GuardJournal? Read() => File.Exists(FilePath) ? NetJson.Read<GuardJournal>(FilePath) : null;
    public void Save() => NetJson.Write(FilePath, this);
    public static void Delete()
    {
        try { File.Delete(FilePath); } catch (IOException) { }
    }
}

/// <summary>Apps that download or upload in the background, paused or capped only through their official switches.</summary>
public static class Hogs
{
    private const string DoKey = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
    private const string DoBackground = "DOPercentageMaxBackgroundBandwidth";
    private const string DoForeground = "DOPercentageMaxForegroundBandwidth";
    /// <summary>Windows Update may use at most this share of the measured bandwidth during a match.</summary>
    public const int DoCapPercent = 10;

    /// <summary>Caps Windows Update downloads with Delivery Optimization's own policy. Saves the old values in the journal first.</summary>
    public static void CapDeliveryOptimization(GuardJournal journal)
    {
        if (TweakEngine.ReadOnly || journal.DoCapped) return;
        journal.DoBackground = Reg.Get(RegistryHive.LocalMachine, DoKey, DoBackground) as int?;
        journal.DoForeground = Reg.Get(RegistryHive.LocalMachine, DoKey, DoForeground) as int?;
        journal.DoCapped = true;
        journal.Save();
        Reg.Set(RegistryHive.LocalMachine, DoKey, DoBackground, DoCapPercent, RegistryValueKind.DWord);
        Reg.Set(RegistryHive.LocalMachine, DoKey, DoForeground, DoCapPercent, RegistryValueKind.DWord);
        Log.Write($"Delivery Optimization capped at {DoCapPercent}% during the match (was {journal.DoBackground?.ToString() ?? "not set"} / {journal.DoForeground?.ToString() ?? "not set"})");
    }

    public static void RestoreDeliveryOptimization(GuardJournal journal)
    {
        if (!journal.DoCapped || TweakEngine.ReadOnly) return;
        try
        {
            Put(DoBackground, journal.DoBackground);
            Put(DoForeground, journal.DoForeground);
            Reg.DeleteKeyIfEmpty(RegistryHive.LocalMachine, DoKey); // only empty when Laggy's values were all it held
            journal.DoCapped = false;
            journal.Save();
            Log.Write("Delivery Optimization limits put back");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Write("Couldn't put back Delivery Optimization limits: " + ex.Message);
        }
    }

    private static void Put(string name, int? value)
    {
        if (value is int v) Reg.Set(RegistryHive.LocalMachine, DoKey, name, v, RegistryValueKind.DWord);
        else Reg.Delete(RegistryHive.LocalMachine, DoKey, name);
    }

    /// <summary>OneDrive's own exe, per-user install first.</summary>
    public static string? OneDrivePath()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft OneDrive\OneDrive.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Stops OneDrive with its own /shutdown switch when it is running. Records it in the journal first.</summary>
    public static bool PauseOneDrive(GuardJournal journal, IReadOnlyCollection<string> runningExes)
    {
        if (!runningExes.Contains("onedrive.exe") || OneDrivePath() is not { } exe) return false;
        journal.OneDriveStopped = exe;
        journal.Save();
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "/shutdown") { UseShellExecute = false, CreateNoWindow = true });
            Log.Write("OneDrive paused for the match (OneDrive.exe /shutdown)");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            journal.OneDriveStopped = null;
            journal.Save();
            Log.Write("Couldn't pause OneDrive: " + ex.Message);
            return false;
        }
    }

    /// <summary>Starts OneDrive again through Explorer, so it runs as the normal user and not as administrator.</summary>
    public static void ResumeOneDrive(GuardJournal journal)
    {
        if (journal.OneDriveStopped is not { } exe) return;
        try
        {
            if (File.Exists(exe))
                using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false })) { }
            Log.Write("OneDrive started again");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write("Couldn't start OneDrive again: " + ex.Message);
        }
        journal.OneDriveStopped = null;
        journal.Save();
    }
}
