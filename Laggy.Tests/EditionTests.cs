namespace Laggy.Tests;

public class EditionTests
{
    // The installed Laggy (built by build-installer.ps1) cleans up leftovers by these names at every launch. The dev
    // build runs beside it, so none of the dev build's names may match them, or each copy would remove the other's.
    [Fact]
    public void Dev_names_never_match_the_installed_copys_leftover_checks()
    {
        if (!Edition.Dev) return;
        string[] installed = ["Laggy_Guard", "Laggy_GuardCheck_", "Laggy_DSCP_", "Laggy_NetMonitor", "Laggy_FpsMonitor", "Laggy_RegionLock", "Laggy_ServerLock", "Laggy_NoTcpMatch", "Laggy_NoDetour"];
        string[] dev = [Net.GuardPlan.Prefix, Net.DscpChange.Prefix, Net.EtwTrafficMonitor.SessionName, FpsMonitor.SessionName, Net.RegionLock.RuleName, Net.ServerLock.RuleName, Net.TcpMatchBlock.RuleName, Net.NoDetour.RuleName];
        foreach (var name in dev)
        {
            Assert.StartsWith("Laggy_", name); // hard rule 4 still holds
            Assert.DoesNotContain(installed, i => name.StartsWith(i, StringComparison.Ordinal));
        }
        Assert.Equal("Laggy-Dev", Edition.AppId);
    }
}
