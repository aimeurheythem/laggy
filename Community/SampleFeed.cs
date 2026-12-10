namespace Laggy.Community;

/// <summary>
/// Example posts that show how the feed looks, for the dev build only. They appear only when a
/// "community-samples" folder with pictures sits next to Laggy.exe, are never sent to the server,
/// and are labelled as samples on the page. Their ids are negative so nothing confuses them with real posts.
/// </summary>
internal static class SampleFeed
{
    private static readonly Lazy<string?> Dir = new(() =>
    {
        if (!Edition.Dev) return null;
        var dir = Path.Combine(AppContext.BaseDirectory, "community-samples");
        return Directory.Exists(dir) ? Path.GetFullPath(dir) + Path.DirectorySeparatorChar : null;
    });

    /// <summary>The samples folder (with a trailing separator), or null when samples are off.</summary>
    public static string? Folder => Dir.Value;

    public static bool Enabled => Folder != null;

    /// <summary>"sample/name.jpg" paths map to files in the samples folder; the file name alone is used, so no path can leave it.</summary>
    public static string? FileUrl(string path) =>
        Folder != null && path.StartsWith("sample/", StringComparison.Ordinal)
            ? new Uri(Path.Combine(Folder, Path.GetFileName(path))).AbsoluteUri
            : null;

    public static bool IsSampleFile(Uri u) =>
        u.IsFile && Folder != null && Path.GetFullPath(u.LocalPath).StartsWith(Folder, StringComparison.OrdinalIgnoreCase);

    private static bool Has(string name) => Folder != null && File.Exists(Path.Combine(Folder, name));

    public static List<Post> Posts()
    {
        var now = DateTimeOffset.UtcNow;
        var posts = new List<Post>
        {
            new()
            {
                Id = -1, Kind = "question", Category = "network", Author = "Yanis_K",
                Title = "Ping jumps to 200 every few minutes in CS2",
                Body = "Normal ping is 35-40 on Paris servers, then every 3 or 4 minutes it spikes to 200 for a few seconds and I rubber-band. Wired connection, nobody else on the network. Already tried flushing DNS and a different cable. Any idea?",
                Setup = "Windows 11 24H2 · Ryzen 5 5600 · RX 6700 XT · 16 GB RAM · Ethernet 1 Gbps",
                ReplyCount = 3, LikeCount = 14, SolvedReplyId = -11, CreatedAt = now.AddMinutes(-25),
            },
            new()
            {
                Id = -2, Category = "fps", Author = "nadia.gg",
                Body = "Turned on the 0.5 ms timer hold in Laggy. Sleep wake-up went from 15.6 ms to under 2 ms and frame pacing feels way smoother in ranked. Screenshot of the dashboard below.",
                Media = Has("dashboard.png") ? [new MediaItem { Path = "sample/dashboard.png", W = 1240, H = 820 }] : [],
                ReplyCount = 2, LikeCount = 87, Liked = true, CreatedAt = now.AddHours(-2),
            },
            new()
            {
                Id = -3, Category = "games", Author = "Rayan Benali",
                Body = "Last night's CS2 session. First time in weeks with zero rubber-banding after I moved my PC off Wi-Fi.",
                Media = new[] { "cs2-1.jpg", "cs2-2.jpg", "cs2-3.jpg" }.Where(Has).Select(f => new MediaItem { Path = "sample/" + f, W = 480, H = 270 }).ToList(),
                ReplyCount = 0, LikeCount = 31, CreatedAt = now.AddHours(-5),
            },
            new()
            {
                Id = -4, Category = "fps", Author = "Lina M.",
                Body = "Short clip: smooth again after closing the overlay apps I didn't need. Watch the corners, no more micro-stutter.",
                Media = Has("clip.mp4") ? [new MediaItem { Type = "video", Path = "sample/clip.mp4", W = 1280, H = 720, Poster = Has("clip.jpg") ? "sample/clip.jpg" : null }] : [],
                ReplyCount = 0, LikeCount = 152, CreatedAt = now.AddDays(-1),
            },
            new()
            {
                Id = -5, Category = "games", Author = "Karim_10",
                Body = "Anyone else on eFootball getting matched to far servers since the update? My ping doubled. Which region do you lock to?",
                ReplyCount = 0, LikeCount = 2, CreatedAt = now.AddDays(-2),
            },
        };
        return posts;
    }

    public static List<Comment> Comments(long postId)
    {
        var now = DateTimeOffset.UtcNow;
        return postId switch
        {
            -1 =>
            [
                new() { Id = -10, Author = "Theo", Body = "Same here last month. Check Task Manager when it spikes, for me it was OneDrive syncing.", Score = 3, CreatedAt = now.AddMinutes(-20) },
                new() { Id = -11, Author = "nadia.gg", Body = "Run the Bandwidth Guard in Network Optimizer while you play. It showed Windows Update downloading in the background every few minutes. Pausing updates fixed it.", Score = 9, CreatedAt = now.AddMinutes(-15) },
                new() { Id = -12, Author = "Yanis_K", Body = "That was it, Windows Update. Thanks!", Score = 1, CreatedAt = now.AddMinutes(-5) },
            ],
            -2 =>
            [
                new() { Id = -20, Author = "Karim_10", Body = "Does it work on Windows 10 too?", Score = 0, CreatedAt = now.AddMinutes(-90) },
                new() { Id = -21, Author = "nadia.gg", Body = "Yes, same page on Windows 10.", Score = 2, CreatedAt = now.AddMinutes(-80) },
            ],
            _ => [],
        };
    }
}
