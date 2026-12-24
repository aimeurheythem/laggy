using System.Diagnostics;

namespace Laggy;

/// <summary>How long Laggy takes to open, from the start of the process: one line in the log per start, so a slow start can be looked into.</summary>
internal static class StartClock
{
    private static readonly DateTime Began = Process.GetCurrentProcess().StartTime;
    private static readonly List<string> Marks = [];
    private static bool _done;

    /// <summary>Notes that a step is finished. The last one writes the line.</summary>
    public static void Mark(string step, bool last = false)
    {
        lock (Marks)
        {
            if (_done) return;
            Marks.Add($"{step} {(DateTime.Now - Began).TotalMilliseconds:0} ms");
            if (!last) return;
            _done = true;
            Log.Write("Start: " + string.Join(", ", Marks));
        }
        Finished?.Invoke();
    }

    /// <summary>Raised once, after the last step.</summary>
    public static event Action? Finished;
}
