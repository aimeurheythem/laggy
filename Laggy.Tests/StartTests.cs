using System.Text;
using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class StartTests
{
    [Fact]
    public void Leftover_policies_are_removed_once_each_and_the_command_always_fits()
    {
        var one = Enumerable.Repeat(("Laggy_Guard_Free_obs64.exe", PowerShellQosStore.Temporary), 906);
        Assert.Single(PowerShellQosStore.RemovalScripts(one));
        Assert.Equal(1, PowerShellQosStore.RemovalScripts(one)[0].Split("obs64").Length - 1);

        var many = Enumerable.Range(0, 906).Select(i => ($"Laggy_Guard_Free_some-long-program-name-{i}.exe", PowerShellQosStore.Temporary));
        var scripts = PowerShellQosStore.RemovalScripts(many);
        Assert.Equal(906, scripts.Sum(s => s.Split("some-long").Length - 1));
        Assert.All(scripts, s => Assert.True(Convert.ToBase64String(Encoding.Unicode.GetBytes(s)).Length < 32_000));
    }

    [Fact]
    public void A_policy_that_is_already_gone_counts_as_removed()
    {
        var script = Assert.Single(PowerShellQosStore.RemovalScripts([("Laggy_Test_NoSuchPolicy", PowerShellQosStore.Temporary)]));
        var (code, output) = Shell.PowerShell(script, 30_000);
        Assert.True(code == 0, output);
    }

    [Fact]
    public void Every_saved_match_is_read_newest_first_and_damaged_files_are_counted()
    {
        Directory.CreateDirectory(NetPaths.Sessions);
        var before = new SessionStore().All();
        var made = Enumerable.Range(0, 260).Select(i => Path.Combine(NetPaths.Sessions, $"30000101-{i:000000}-startcase.json")).ToList();
        try
        {
            foreach (var (path, i) in made.Select((p, i) => (p, i)))
                File.WriteAllText(path, i == 7 ? "{ broken" : $$"""{"gameId":"startcase","game":"Start case","start":"3000-01-01T00:00:00","end":"3000-01-01T00:0{{i % 9 + 1}}:00"}""");
            var (all, damaged) = new SessionStore().All();
            Assert.Equal(before.Damaged + 1, damaged);
            Assert.Equal(made.Where((_, i) => i != 7).Reverse().Select(p => (string?)Path.GetFileName(p)), all.Where(s => s.GameId == "startcase").Select(s => s.File));
        }
        finally { foreach (var path in made) File.Delete(path); }
    }
}
