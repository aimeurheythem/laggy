using System.Text.Json;

namespace Laggy;

/// <summary>
/// The dock settings file, dock.json in Laggy's data folder. Laggy writes it and the taskbar plugin in Explorer
/// reads it. This one file is compiled into both projects, so the two sides always agree on its shape.
/// </summary>
internal sealed class DockSettings
{
    public const string FileName = "dock.json";
    public const int MinSize = 110, MaxSize = 145;

    public bool Enabled { get; set; }
    public bool Magnify { get; set; } = true;
    /// <summary>Largest icon size while magnified, in percent.</summary>
    public int Size { get; set; } = 130;

    public double MaxScale => Math.Clamp(Size, MinSize, MaxSize) / 100.0;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Reads the settings; defaults when the file is missing or broken, <paramref name="ifLocked"/> when it stays locked.</summary>
    public static DockSettings Read(string folder, DockSettings? ifLocked = null)
    {
        var file = Path.Combine(folder, FileName);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!File.Exists(file)) return new();
                return JsonSerializer.Deserialize<DockSettings>(File.ReadAllText(file)) ?? new();
            }
            catch (IOException) { Thread.Sleep(100); } // the other side is writing it
            catch { return new(); }
        }
        return ifLocked ?? new();
    }

    /// <summary>Writes the settings in one step, so the reader never sees half a file.</summary>
    public void Save(string folder) => WriteAtomic(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, Indented));

    /// <summary>Writes through a temporary file and a rename, so the other process never reads half a file.</summary>
    internal static void WriteAtomic(string file, string text)
    {
        File.WriteAllText(file + ".tmp", text);
        File.Move(file + ".tmp", file, overwrite: true);
    }

    public override string ToString() => $"Enabled={Enabled} Magnify={Magnify} Size={Size}";
}

/// <summary>
/// The FPS Laggy's counter shows, for the dock: dock-fps.txt in Laggy's data folder, holding just the number. Laggy
/// rewrites it about once a second while something draws frames and deletes it when nothing does. The dock shows it
/// even when a game in exclusive fullscreen hides the counter window, for example on a second screen.
/// </summary>
internal static class DockFps
{
    public const string FileName = "dock-fps.txt";
    /// <summary>A file older than this is stale (Laggy closed or crashed without deleting it).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(3);

    public static void Write(string folder, int fps) =>
        DockSettings.WriteAtomic(Path.Combine(folder, FileName), fps.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static void Clear(string folder)
    {
        try { File.Delete(Path.Combine(folder, FileName)); } catch { }
    }

    /// <summary>The current FPS, or null when there's none or it's stale.</summary>
    public static int? Read(string folder)
    {
        var file = Path.Combine(folder, FileName);
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || DateTime.UtcNow - info.LastWriteTimeUtc > MaxAge) return null;
            return int.TryParse(File.ReadAllText(file), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int fps) && fps > 0 ? fps : null;
        }
        catch { return null; } // being replaced right now; the next read gets it
    }
}
