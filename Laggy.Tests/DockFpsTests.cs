namespace Laggy.Tests;

public class DockFpsTests
{
    [Fact]
    public void Dock_reads_what_Laggy_writes_and_nothing_once_cleared_or_stale()
    {
        var dir = TestSetup.TempFolder();
        Assert.Null(DockFps.Read(dir));

        DockFps.Write(dir, 604);
        Assert.Equal(604, DockFps.Read(dir));

        File.SetLastWriteTimeUtc(Path.Combine(dir, DockFps.FileName), DateTime.UtcNow - DockFps.MaxAge - TimeSpan.FromSeconds(1));
        Assert.Null(DockFps.Read(dir));   // Laggy closed without clearing it

        DockFps.Write(dir, 300);
        DockFps.Clear(dir);
        Assert.Null(DockFps.Read(dir));

        File.WriteAllText(Path.Combine(dir, DockFps.FileName), "garbage");
        Assert.Null(DockFps.Read(dir));
    }
}
