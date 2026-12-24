using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Laggy;

public enum Category { Input, Gaming, Power, Network, Windows, Privacy, Services }

/// <summary>Recommended and Advanced tweaks are what the presets apply; the others are only ever turned on by hand.</summary>
public enum Level { Recommended, Advanced, Situational, Tradeoff }

/// <summary>An honest estimate of how much difference a tweak makes on a typical gaming PC.</summary>
public enum Impact { None, Low, Medium, High }

public enum After { Nothing, SignOut, Restart }

public sealed class Tweak
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required Category Category { get; init; }
    public required IChange[] Changes { get; init; }
    public Level Level { get; init; } = Level.Recommended;
    public Impact Impact { get; init; } = Impact.Low;
    public After After { get; init; }
    /// <summary>22000 for Windows 11-only tweaks.</summary>
    public int MinBuild { get; init; }
    public string? Warning { get; init; }
    /// <summary>Ask before turning on (security trade-offs, boot-level changes). Never part of a preset.</summary>
    public bool Confirm { get; init; }
    /// <summary>Returns why this PC can't use the tweak, or null.</summary>
    public Func<string?>? Unsupported { get; init; }
    /// <summary>Pushes the new setting to the running session so it works without signing out.</summary>
    public Action? Live { get; init; }

    public bool InPreset(bool competitive) =>
        !Confirm && (Level == Level.Recommended || (competitive && Level == Level.Advanced));

    public string? WhyUnavailable()
    {
        if (Environment.OSVersion.Version.Build < MinBuild) return "Windows 11 only";
        try { return Unsupported?.Invoke(); } catch { return null; }
    }
}

/// <summary>Applies and undoes tweaks, one at a time, with a backup of what was there before.</summary>
internal static class TweakEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Self-test and non-administrator runs: look, don't touch.</summary>
    public static bool ReadOnly { get; set; }

    public static bool IsApplied(Tweak t)
    {
        try { return t.Changes.All(c => c.IsApplied()); }
        catch { return false; }
    }

    /// <summary>Applies (<paramref name="on"/>) or undoes a tweak. Returns the first error, or null.</summary>
    public static async Task<string?> SetAsync(Tweak t, bool on)
    {
        if (ReadOnly) return "Laggy is not running as administrator.";
        await Gate.WaitAsync();
        try { return await Task.Run(() => on ? Apply(t) : Revert(t)); }
        finally { Gate.Release(); }
    }

    private static string? Apply(Tweak t)
    {
        var errors = new List<string>();
        if (!Backup.Has(t.Id))
        {
            var snaps = t.Changes.Select(c =>
            {
                try { return c.Capture(); }
                catch (Exception ex) { Log.Write($"Capture {t.Id}: {ex.Message}"); return null; }
            }).ToArray();
            Backup.Save(t.Id, snaps);
        }
        foreach (var c in t.Changes)
        {
            try { c.Apply(); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        Finish(t);
        Log.Write($"Applied {t.Id}" + (errors.Count > 0 ? " with errors: " + string.Join("; ", errors) : ""));
        return errors.FirstOrDefault();
    }

    private static string? Revert(Tweak t)
    {
        var errors = new List<string>();
        var saved = Backup.Get(t.Id);
        for (int i = 0; i < t.Changes.Length; i++)
        {
            try { t.Changes[i].Restore(saved != null && i < saved.Count ? saved[i]?.DeepClone() : null); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count == 0) Backup.Remove(t.Id);
        Finish(t);
        Log.Write($"Undid {t.Id}" + (saved == null ? " (no backup: Windows defaults)" : "") + (errors.Count > 0 ? " with errors: " + string.Join("; ", errors) : ""));
        return errors.FirstOrDefault();
    }

    private static void Finish(Tweak t)
    {
        Bcd.Invalidate();
        try { t.Live?.Invoke(); } catch (Exception ex) { Log.Write($"Live {t.Id}: {ex.Message}"); }
    }
}

/// <summary>What each setting was before Laggy changed it, kept until the tweak is undone.</summary>
internal static class Backup
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppPaths.Data, "backup.json");
    private static readonly JsonObject Data = Load();

    private static JsonObject Load()
    {
        try { return JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    public static bool Has(string id) { lock (Gate) return Data.ContainsKey(id); }

    public static JsonArray? Get(string id) { lock (Gate) return Data[id] as JsonArray; }

    public static string[] Ids { get { lock (Gate) return Data.Select(kv => kv.Key).ToArray(); } }

    public static void Save(string id, JsonNode?[] snaps)
    {
        lock (Gate)
        {
            Data[id] = new JsonArray(snaps);
            Flush();
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            Data.Remove(id);
            Flush();
        }
    }

    private static void Flush()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Write("Backup save failed: " + ex.Message); }
    }
}

/// <summary>Windows System Restore points (a full rollback, usable even when Windows won't start).</summary>
internal static class RestorePoint
{
    public static Task<bool> CreateAsync(string description) => Task.Run(() =>
    {
        try
        {
            // Windows allows one restore point per 24 hours unless this is 0.
            Reg.Set(Reg.Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", "SystemRestorePointCreationFrequency", 0);
        }
        catch { }
        var (_, output) = Shell.PowerShell(
            "try { Enable-ComputerRestore -Drive \"$env:SystemDrive\\\" -ErrorAction SilentlyContinue } catch {};" +
            $"Checkpoint-Computer -Description {Shell.Quote(description)} -RestorePointType MODIFY_SETTINGS -ErrorAction Stop; 'ZL-OK'");
        bool ok = output.Contains("ZL-OK");
        Log.Write(ok ? "Restore point created: " + description : "Restore point failed: " + Shell.FirstLine(output));
        return ok;
    });
}

/// <summary>User choices, saved as JSON next to the backup.</summary>
public sealed class AppSettings
{
    public bool HoldTimer { get; set; }
    public bool AutoClean { get; set; }
    public bool SmartBoost { get; set; }
    /// <summary>The memory cache is emptied when it grows past this many MB (the saved name is from when it meant free memory).</summary>
    [JsonPropertyName("CleanBelowMb")]
    public int CacheLimitMb { get; set; } = 1024;
    public bool RestorePointFirst { get; set; } = true;
    /// <summary>FPS counter in the top-right corner while Laggy runs.</summary>
    public bool FpsOverlay { get; set; } = true;
    public List<string> Games { get; set; } = [];
    /// <summary>Games the user removed from My Games: the automatic game scan never adds them back.</summary>
    public List<string> GamesRemoved { get; set; } = [];
    /// <summary>Home's Boosted / Normal choice: true starts games as they are.</summary>
    public bool NormalLaunch { get; set; }
    /// <summary>Games whose own bolt was clicked: they start the other way than <see cref="NormalLaunch"/> says.</summary>
    public List<string> BoostFlipped { get; set; } = [];
    /// <summary>Games kept first on Home.</summary>
    public List<string> PinnedGames { get; set; } = [];
    /// <summary>Newest reply to the user's Community posts already shown to them (for the "Replies to you" strip).</summary>
    public DateTimeOffset? CommunitySeen { get; set; }

    private static string FilePath => Path.Combine(AppPaths.Data, "settings.json");
    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
    }
}
