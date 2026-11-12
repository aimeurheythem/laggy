using Xunit.Abstractions;

namespace Laggy.Tests;

public class GameScannerTests(ITestOutputHelper output)
{
    [Fact]
    public void Steam_library_paths_and_manifest_are_read()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0" { "path"    "C:\\Program Files (x86)\\Steam"  "apps" { "228980" "1" } }
                "1" { "path"    "E:\\SteamLibrary" }
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"E:\SteamLibrary"], GameScanner.LibraryPaths(vdf));
        var (name, dir) = GameScanner.Manifest("\"AppState\"\n{\n\t\"appid\"\t\t\"1665460\"\n\t\"name\"\t\t\"eFootball\"\n\t\"installdir\"\t\t\"eFootball\"\n}");
        Assert.Equal("eFootball", name);
        Assert.Equal("eFootball", dir);
    }

    [Fact]
    public void Picks_the_unreal_shipping_exe_over_starter_and_helpers()
    {
        var root = Path.Combine(Path.GetTempPath(), "laggy-scan-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Exe(string rel, int kb)
            {
                var p = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllBytes(p, new byte[kb * 1024]);
            }
            Exe("MyShooter.exe", 300);                                         // small starter
            Exe(@"MyShooter\Binaries\Win64\MyShooter-Win64-Shipping.exe", 4000);
            Exe(@"Engine\Extras\Redist\en-us\UE4PrereqSetup_x64.exe", 9000);   // helper, bigger
            Exe(@"MyShooter\Binaries\Win64\CrashReportClient.exe", 8000);      // helper
            Assert.EndsWith(@"Binaries\Win64\MyShooter-Win64-Shipping.exe", GameScanner.PickExe(root, "My Shooter"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Picks_the_unity_game_exe_over_a_bigger_starter()
    {
        var root = Path.Combine(Path.GetTempPath(), "laggy-scan-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "FallGuys_client_Data"));
            File.WriteAllBytes(Path.Combine(root, "RunFallGuys.exe"), new byte[13 * 1024 * 1024]);
            File.WriteAllBytes(Path.Combine(root, "FallGuys_client.exe"), new byte[1024 * 1024]);
            Assert.EndsWith("FallGuys_client.exe", GameScanner.PickExe(root, "Fall Guys"));
            Assert.Equal("eFootball", GameScanner.Clean("eFootball™"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Epic_manifest_skips_non_games_and_incomplete_installs()
    {
        Assert.Null(GameScanner.EpicManifest("""{"DisplayName":"Unreal Engine","InstallLocation":"C:\\UE","LaunchExecutable":"x.exe","AppCategories":["engines"]}"""));
        Assert.Null(GameScanner.EpicManifest("""{"DisplayName":"G","InstallLocation":"C:\\G","LaunchExecutable":"g.exe","AppCategories":["games"],"bIsIncompleteInstall":true}"""));
        var g = GameScanner.EpicManifest("""{"DisplayName":"Fortnite","InstallLocation":"C:\\Nope\\Fortnite","LaunchExecutable":"FortniteGame/Binaries/Win64/FortniteLauncher.exe","AppCategories":["public","games"]}""");
        Assert.Equal(@"C:\Nope\Fortnite\FortniteGame\Binaries\Win64\FortniteLauncher.exe", g!.Exe);
    }

    /// <summary>Lists what this PC has (read-only); passes with no launchers installed.</summary>
    [Fact]
    public void Scan_this_pc()
    {
        foreach (var g in GameScanner.Scan()) output.WriteLine($"{g.Store,-8} {g.Name,-40} {g.Exe}");
    }
}
