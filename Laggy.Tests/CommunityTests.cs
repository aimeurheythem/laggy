using System.Net;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Laggy.Community;

namespace Laggy.Tests;

public class CommunityTests
{
    private static SetupFacts Facts(params string[] tweaks) =>
        new("Windows 11 Pro 24H2 (build 26100.2605)", "AMD Ryzen 5 5600X", ["NVIDIA GeForce RTX 3060"], 15.9, "Wired", "1.7.0", tweaks);

    /// <summary>
    /// A second copy of Laggy.dll in its own load context starts from nothing, like Laggy after a restart. The shared
    /// client reads the saved sign-in while its class is still initializing, so everything it needs must be ready by then.
    /// </summary>
    [Fact]
    public void A_saved_sign_in_survives_a_restart()
    {
        var file = Path.Combine(AppPaths.Data, "community-session.bin");
        File.WriteAllBytes(file, ProtectedData.Protect(Encoding.UTF8.GetBytes("saved-token"),
            Encoding.UTF8.GetBytes(Edition.AppId + ".community"), DataProtectionScope.CurrentUser));
        var restarted = new AssemblyLoadContext("restarted Laggy", isCollectible: true);
        try
        {
            var client = restarted.LoadFromAssemblyPath(typeof(CommunityClient).Assembly.Location).GetType(typeof(CommunityClient).FullName!)!;
            var shared = client.GetProperty("Shared")!.GetValue(null);
            Assert.Equal(true, client.GetProperty("SignedIn")!.GetValue(shared));
        }
        finally
        {
            File.Delete(file);
            restarted.Unload();
        }
    }

    [Fact]
    public void Setup_card_lists_the_facts_and_tweaks()
    {
        var text = SetupCard.Format(Facts("Game Mode on", "Mouse acceleration off"));
        Assert.Equal(
            "Windows: Windows 11 Pro 24H2 (build 26100.2605)\nCPU: AMD Ryzen 5 5600X\nGPU: NVIDIA GeForce RTX 3060\nRAM: 16 GB\n" +
            "Connection: Wired\nLaggy: 1.7.0\nLaggy tweaks on: Game Mode on, Mouse acceleration off", text);
    }

    [Fact]
    public void Setup_card_without_tweaks_says_none()
    {
        Assert.EndsWith("Laggy tweaks on: none", SetupCard.Format(Facts()));
    }

    [Fact]
    public void Setup_card_stays_under_the_database_limit_and_counts_the_rest()
    {
        var many = Enumerable.Range(1, 200).Select(i => $"A fairly long tweak name number {i}").ToArray();
        var text = SetupCard.Format(Facts(many));
        Assert.True(text.Length <= SetupCard.MaxLength);
        Assert.Matches(@" and \d+ more$", text);
        Assert.StartsWith("Windows: ", text);
    }

    [Fact]
    public void Links_are_found_once_without_trailing_punctuation()
    {
        var links = PostText.Links("Try https://example.com/fix. Also www.example.org, and https://example.com/fix again (https://a.test/x).");
        Assert.Equal(["https://example.com/fix", "https://www.example.org/", "https://a.test/x"], links);
    }

    [Fact]
    public void Only_web_links_count()
    {
        Assert.Empty(PostText.Links("file:///C:/Windows javascript:alert(1) ftp://host/x"));
    }

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(5, "5 min ago")]
    [InlineData(180, "3 h ago")]
    [InlineData(60 * 30, "yesterday")]
    [InlineData(60 * 24 * 4, "4 days ago")]
    public void Ago_reads_naturally(double minutes, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, PostText.Ago(now.AddMinutes(-minutes), now));
    }

    [Fact]
    public void Post_lengths_match_the_database_checks()
    {
        // Questions need a title of 5 to 120 characters.
        Assert.NotNull(PostText.PostProblem(true, "Lag", "Ping spikes every few minutes.", 0));
        Assert.NotNull(PostText.PostProblem(true, new string('a', 121), "", 0));
        Assert.Null(PostText.PostProblem(true, "  Ping spikes  ", "", 0));
        // Posts need text, a picture or a video.
        Assert.NotNull(PostText.PostProblem(false, "", "   ", 0));
        Assert.Null(PostText.PostProblem(false, "", "", 1));
        Assert.Null(PostText.PostProblem(false, "", "gg", 0));
        Assert.NotNull(PostText.PostProblem(false, "", new string('a', PostText.BodyMax + 1), 0));
        Assert.NotNull(PostText.CommentProblem(" "));
        Assert.Null(PostText.CommentProblem("ok"));
        Assert.NotNull(PostText.CommentProblem(new string('a', PostText.CommentMax + 1)));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=42", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?feature=share&v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com.evil.test/watch?v=dQw4w9WgXcQ", null)]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/watch?v=short", null)]
    public void YouTube_links_give_their_video_id(string url, string? id) => Assert.Equal(id, PostText.YouTubeId(url));

    [Theory]
    [InlineData(0, "0")]
    [InlineData(999, "999")]
    [InlineData(1200, "1.2K")]
    [InlineData(1000, "1K")]
    [InlineData(25300, "25K")]
    public void Counts_are_short(int n, string text) => Assert.Equal(text, PostText.Count(n));

    [Fact]
    public void Pkce_challenge_matches_the_rfc_example()
    {
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        var v = Pkce.NewVerifier();
        Assert.Equal(43, v.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", v);
    }

    [Fact]
    public void Callback_request_line_is_parsed()
    {
        var (path, query) = CommunityClient.ParseRequestLine("GET /callback?code=ab%2Fc&state=1 HTTP/1.1");
        Assert.Equal("/callback", path);
        Assert.Equal("ab/c", query["code"]);
        Assert.Equal("", CommunityClient.ParseRequestLine("POST /callback?code=x HTTP/1.1").Path);
        Assert.Equal("", CommunityClient.ParseRequestLine(null).Path);
        var (_, error) = CommunityClient.ParseRequestLine("GET /callback?error=access_denied&error_description=The+user+denied HTTP/1.1");
        Assert.Equal("The user denied", error["error_description"]);
    }

    [Fact]
    public void Server_refusals_are_shown_in_plain_words()
    {
        Assert.Equal("You can start 5 posts per hour. Try again later.",
            CommunityClient.ServerMessage("""{"code":"P0001","message":"You can start 5 posts per hour. Try again later."}""", HttpStatusCode.BadRequest));
        Assert.Equal("The post is too short or too long.",
            CommunityClient.ServerMessage("""{"code":"23514","message":"new row violates check constraint"}""", HttpStatusCode.BadRequest));
        // Internal database errors are not shown as they are.
        var other = CommunityClient.ServerMessage("""{"code":"42501","message":"permission denied for function admin_queue"}""", HttpStatusCode.Forbidden);
        Assert.DoesNotContain("permission", other);
        Assert.Contains("403", CommunityClient.ServerMessage("not json", HttpStatusCode.Forbidden));
    }

    [Fact]
    public void Server_json_maps_to_the_models()
    {
        const string json = """
            [{"id":7,"kind":"question","category":"fps","title":"Stutter in CS2","body":"Drops every 10 s",
              "media":[{"type":"video","path":"u/v.mp4","w":1280,"h":720,"poster":"u/p.jpg"}],"setup":null,"hidden":false,
              "author":"Rayan","author_avatar":"https://cdn.discordapp.com/avatars/1/a.png","mine":false,
              "reply_count":4,"like_count":12,"liked":true,"solved_reply_id":12,
              "created_at":"2026-12-10T11:58:03.123456+00:00","edited_at":null}]
            """;
        var p = JsonSerializer.Deserialize<List<Post>>(json, CommunityClient.Json)!.Single();
        Assert.Equal(7, p.Id);
        Assert.True(p.IsQuestion);
        Assert.Equal(12, p.SolvedReplyId);
        Assert.Equal(12, p.LikeCount);
        Assert.True(p.Liked);
        Assert.Equal(4, p.ReplyCount);
        Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", p.AuthorAvatar);
        Assert.True(p.Media[0].IsVideo);
        Assert.Equal("u/p.jpg", p.Media[0].Poster);
        Assert.Equal(1280, p.Media[0].W);

        var c = JsonSerializer.Deserialize<List<Comment>>(
            """[{"id":12,"body":"Turn off the overlay","author":"Lina","author_avatar":null,"mine":true,"hidden":false,"score":3,"liked":false,"created_at":"2026-12-10T12:01:00+00:00","edited_at":null}]""",
            CommunityClient.Json)!.Single();
        Assert.Equal(3, c.Score);
        Assert.True(c.Mine);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 12, 1, 0, TimeSpan.Zero), c.CreatedAt);

        var n = JsonSerializer.Deserialize<List<Notice>>(
            """[{"comment_id":3,"post_id":7,"post_text":"Stutter in CS2","text":"Same here","author":"Lina","author_avatar":null,"created_at":"2026-12-10T12:01:00+00:00"}]""",
            CommunityClient.Json)!.Single();
        Assert.Equal(7, n.PostId);
        Assert.Equal("Stutter in CS2", n.PostText);

        // Signed out, SQL answers null for "mine": read as false, not a failed feed.
        var anon = JsonSerializer.Deserialize<List<Post>>("""[{"id":1,"mine":null,"liked":false,"hidden":false,"created_at":"2026-12-10T19:04:36+00:00"}]""", CommunityClient.Json)!.Single();
        Assert.False(anon.Mine);

        var me = JsonSerializer.Deserialize<CommunityUser>("""{"id":"2f1d8d0e-4a1b-4d8e-9b9a-0c6b8f3e1a22","name":"Rayan","avatar_url":null,"is_admin":true,"banned":false}""", CommunityClient.Json)!;
        Assert.True(me.IsAdmin);
    }
}
