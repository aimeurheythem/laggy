using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class TcpMatchBlockTests
{
    private static GameDef Ef(string? ports) => new()
    {
        Id = "efootball", Exes = ["eFootball.exe"],
        TcpBlock = ports == null ? null : new TcpBlockDef { Ports = ports },
    };

    [Fact]
    public void Targets_are_the_my_games_paths_of_games_with_ports()
    {
        var t = TcpMatchBlock.Targets([Ef("30000-35000"), new GameDef { Id = "cs2", Exes = ["cs2.exe"] }],
            [@"E:\Steam\eFootball\Binaries\Win64\EFOOTBALL.exe", @"C:\Games\cs2.exe"]);
        Assert.Equal([(@"E:\Steam\eFootball\Binaries\Win64\EFOOTBALL.exe", "30000-35000")], t);
    }

    [Theory]
    [InlineData("30000-35000", true)]
    [InlineData("80,443,30000-35000", true)]
    [InlineData("", false)]
    [InlineData("30000 action=allow", false)]
    [InlineData("1-2\" dir=in", false)]
    public void Only_plain_port_lists_are_supported(string ports, bool ok) =>
        Assert.Equal(ok, TcpMatchBlock.Supported(Ef(ports)));

    /// <summary>Match reports (2026-12-13/14) showed eFootball matches over TCP port 5736, outside 30000-35000.</summary>
    [Fact]
    public void Built_in_efootball_entry_blocks_tcp_port_5736()
    {
        var ef = NetConfigStore.Parse(NetConfigStore.Embedded()).Games.Single(g => g.Id == "efootball");
        Assert.True(TcpMatchBlock.Supported(ef));
        Assert.Contains("5736", ef.TcpBlock!.Ports.Split(','));
    }

    [Fact]
    public void Command_blocks_outgoing_tcp_for_that_exe_only()
    {
        var c = TcpMatchBlockChange.Command(@"E:\x\eFootball.exe", "30000-35000", TcpMatchBlockChange.Describe([(@"E:\x\eFootball.exe", "30000-35000")]));
        Assert.EndsWith("description=\"Laggy no TCP matches: 30000-35000 E:\\x\\eFootball.exe\"", c);
        Assert.Contains("name=\"" + Edition.Prefix + "NoTcpMatch\" dir=out action=block protocol=TCP remoteport=30000-35000 program=\"E:\\x\\eFootball.exe\"", c);
    }
}
