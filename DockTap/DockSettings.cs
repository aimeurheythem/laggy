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
    public void Save(string folder)
    {
        var file = Path.Combine(folder, FileName);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this, Indented));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    public override string ToString() => $"Enabled={Enabled} Magnify={Magnify} Size={Size}";
}
