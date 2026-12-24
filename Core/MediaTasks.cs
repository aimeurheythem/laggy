using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Laggy;

/// <summary>
/// The tasks Windows' media scheduler (MMCSS) knows, such as "Playback" and "Pro Audio". Some stripped-down editions of
/// Windows ship without them. Then no app that uses Windows' own player can play video or sound: it fails with
/// "The specified task name is invalid" (0x8007060E, or 0xC00D11B1 from Windows Media Player).
/// The values are Microsoft's, from the Microsoft-Windows-MMCSS component of Windows 11 (10.0.26100).
/// </summary>
internal static class MediaTasks
{
    public const string TweakId = "win.mediatasks";
    private const string Root = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\";

    internal sealed record Def(string Name, string Category, bool Background, int Priority, int? BackgroundPriority = null);

    internal static readonly Def[] All =
    [
        new("Audio", "Medium", true, 6), new("Capture", "Medium", true, 5), new("DisplayPostProcessing", "High", true, 8, 8), new("Distribution", "Medium", true, 4),
        new("Games", "Medium", false, 2), new("Playback", "Medium", false, 3, 4), new("Pro Audio", "High", false, 1), new("Window Manager", "Medium", true, 5),
    ];

    /// <summary>The tasks this Windows doesn't have.</summary>
    public static string[] Missing() => All.Where(t => !Reg.KeyExists(Reg.Machine, Root + t.Name)).Select(t => t.Name).ToArray();

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

    /// <summary>Asks Windows for the task every player needs. False only when Windows doesn't know it.</summary>
    public static bool PlaybackKnown()
    {
        uint index = 0;
        var handle = AvSetMmThreadCharacteristicsW("Playback", ref index);
        if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() != 1550; // ERROR_INVALID_TASK_NAME
        AvRevertMmThreadCharacteristics(handle);
        return true;
    }

    /// <summary>Adds the missing tasks. The ones that are there stay as they are, and undoing removes only what was added.</summary>
    internal sealed class Change : IChange
    {
        public bool IsApplied() => Missing().Length == 0;
        public JsonNode? Capture() => new JsonArray(Missing().Select(n => (JsonNode?)n).ToArray());

        public void Apply()
        {
            var missing = Missing();
            foreach (var t in All.Where(t => missing.Contains(t.Name)))
            {
                var key = Root + t.Name;
                Reg.Set(Reg.Machine, key, "Affinity", 0);
                Reg.Set(Reg.Machine, key, "Background Only", t.Background ? "True" : "False");
                if (t.BackgroundPriority is { } b) Reg.Set(Reg.Machine, key, "BackgroundPriority", b);
                Reg.Set(Reg.Machine, key, "Clock Rate", 10000);
                Reg.Set(Reg.Machine, key, "GPU Priority", 8);
                Reg.Set(Reg.Machine, key, "Priority", t.Priority);
                Reg.Set(Reg.Machine, key, "Scheduling Category", t.Category);
                Reg.Set(Reg.Machine, key, "SFIO Priority", "Normal");
            }
        }

        public void Restore(JsonNode? saved)
        {
            if (saved is not JsonArray added) return; // Windows' default is to have them all
            foreach (var name in added.Select(n => n?.GetValue<string>()).Where(n => All.Any(t => t.Name == n)))
            {
                foreach (var value in Reg.ValueNames(Reg.Machine, Root + name)) Reg.Delete(Reg.Machine, Root + name, value);
                Reg.DeleteKeyIfEmpty(Reg.Machine, Root + name);
            }
        }
    }
}
