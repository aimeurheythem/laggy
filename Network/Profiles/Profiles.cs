namespace Laggy.Net;

/// <summary>What "Optimize for &lt;game&gt;" changed, so "Undo profile" puts back exactly that.</summary>
public sealed class ProfileState
{
    public string Game { get; set; } = "";
    public DateTime AppliedAt { get; set; }
    /// <summary>Tweaks that were off and the profile turned on (tweaks already on are left alone by Undo).</summary>
    public List<string> TweaksTurnedOn { get; set; } = [];
    public bool GuardWasEnabled { get; set; }
    public int PreviousLimitPercent { get; set; }
}

/// <summary>What a profile will do on this PC right now.</summary>
public sealed record ProfilePlan(ProfileDef Profile, string GameName, IReadOnlyList<string> TurnOn, IReadOnlyList<string> AlreadyOn,
    IReadOnlyList<string> Missing, bool EnableGuard, int LimitPercent)
{
    public bool NothingToDo => TurnOn.Count == 0 && !EnableGuard;
}

public static class Profiles
{
    public const string Generic = "generic";

    /// <summary>The profile for a game id, or the generic one.</summary>
    public static ProfileDef For(NetConfig config, string gameId) =>
        config.Profiles.FirstOrDefault(p => p.Game.Equals(gameId, StringComparison.OrdinalIgnoreCase))
        ?? config.Profiles.FirstOrDefault(p => p.Game == Generic)
        ?? new ProfileDef { Game = Generic };

    /// <param name="exists">Whether a tweak id is in Laggy's catalog and usable on this PC.</param>
    /// <param name="isOn">Whether a tweak is on now.</param>
    public static ProfilePlan Plan(NetConfig config, string gameId, Func<string, bool> exists, Func<string, bool> isOn, bool guardEnabled, int guardLimit)
    {
        var p = For(config, gameId);
        var name = gameId == Generic ? "any game" : config.Game(gameId)?.Name ?? gameId;
        var usable = p.Tweaks.Where(exists).ToList();
        int limit = Math.Clamp(p.LimitPercent, 50, 95);
        return new ProfilePlan(p, name,
            usable.Where(t => !isOn(t)).ToList(),
            usable.Where(isOn).ToList(),
            p.Tweaks.Where(t => !exists(t)).ToList(),
            p.Guard && (!guardEnabled || guardLimit != limit),
            limit);
    }
}
