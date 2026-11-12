using System.Runtime.CompilerServices;

namespace Laggy.Tests;

internal static class TestSetup
{
    /// <summary>Runs before any test: Laggy's data folder points at a temporary folder, never %ProgramData%\Laggy.</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Laggy-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("LAGGY_DATA_DIR", dir);
    }

    /// <summary>A new empty folder for one test.</summary>
    public static string TempFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Laggy-tests-" + Environment.ProcessId, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
