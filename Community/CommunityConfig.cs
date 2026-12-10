namespace Laggy.Community;

/// <summary>
/// Where the community forum lives: a Supabase project set up with Community/supabase-setup.sql
/// (steps in Community/SETUP.md). Both values come from Supabase: Project Settings > API.
/// The anon key is public by design and ships inside the app; the database functions decide what each caller may do.
/// </summary>
internal static class CommunityConfig
{
    public const string Url = "https://ludhahorkezieahuypju.supabase.co";
    public const string AnonKey = "sb_publishable_C6k_p8bwSMyPrxGshLsgOg_8SGwTynz";

    public static bool Ready => Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && AnonKey.Length > 20;

    public static readonly (string Id, string Label)[] Categories =
    [
        ("network", "Lag & Network"),
        ("fps", "FPS & Performance"),
        ("settings", "Settings & Tweaks"),
        ("games", "Games"),
        ("general", "General"),
    ];

    public static string CategoryLabel(string id) =>
        Categories.FirstOrDefault(c => c.Id == id).Label ?? "General";
}
