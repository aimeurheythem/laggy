using System.Diagnostics;

namespace Laggy.Net;

/// <summary>A game found running, by process name only.</summary>
public sealed record RunningGame(string Id, string Name, string Exe, int[] Pids, bool Verified);

public interface IGameDetector
{
    /// <summary>The first known game that is running, or null.</summary>
    RunningGame? Find();
}

/// <summary>
/// Finds games by process name in one system snapshot (<see cref="Process.GetProcesses()"/>). Anti-cheat safe: no
/// handle is ever opened to any process, so nothing reads or touches the game.
/// </summary>
public sealed class GameDetector(Func<NetConfig> config) : IGameDetector
{
    public RunningGame? Find()
    {
        var processes = Process.GetProcesses();
        try
        {
            var byName = processes.GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToArray(), StringComparer.OrdinalIgnoreCase);
            return Match(byName, config().Games, AppSettings.Current.Games);
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    /// <summary>Known games from the config first, then the exes the user picked in My Games.</summary>
    public static RunningGame? Match(IReadOnlyDictionary<string, int[]> running, IEnumerable<GameDef> games, IEnumerable<string> userGames)
    {
        foreach (var g in games)
            foreach (var exe in g.Exes)
                if (running.TryGetValue(Path.GetFileNameWithoutExtension(exe), out var pids))
                    return new RunningGame(g.Id, g.Name, exe, pids, g.Verified);
        foreach (var path in userGames)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (running.TryGetValue(name, out var pids))
                return new RunningGame("user:" + name.ToLowerInvariant(), name, Path.GetFileName(path), pids, true);
        }
        return null;
    }
}
