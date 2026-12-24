using System.Text.Json;
using System.Text.Json.Nodes;
using Laggy.Community;
using Xunit;

namespace Laggy.Tests;

public class AutoBoostTests
{
    private const long Mb = 1024 * 1024;
    private static readonly TimeSpan Long = TimeSpan.FromHours(1);

    [Theory]
    [InlineData(11000, 1200, true)]  // plenty free, but the cache passed the 1 GB limit
    [InlineData(11000, 1000, false)] // under the limit
    [InlineData(300, 700, true)]     // memory almost gone, and there is cache to give back
    [InlineData(300, 400, false)]    // memory almost gone, but nothing worth emptying
    public void Cache_is_emptied_when_it_passes_the_limit(long free, long cache, bool empty) =>
        Assert.Equal(empty, Booster.EmptyReason(free * Mb, cache * Mb, 1024 * Mb, Long) != null);

    [Fact]
    public void Cache_is_left_alone_just_after_emptying() =>
        Assert.Null(Booster.EmptyReason(11000 * Mb, 4000 * Mb, 1024 * Mb, Booster.EmptyPause / 2));

    [Fact]
    public void Smart_boost_waits_for_steady_high_use_and_a_pause()
    {
        Assert.True(Booster.SmartDue(Booster.HighTicks, Long));
        Assert.False(Booster.SmartDue(Booster.HighTicks - 1, Long));
        Assert.False(Booster.SmartDue(Booster.HighTicks, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void The_cache_limit_keeps_the_saved_choice_of_older_versions() =>
        Assert.Equal(2048, JsonSerializer.Deserialize<AppSettings>("""{"CleanBelowMb":2048}""")!.CacheLimitMb);

    [Fact]
    public void Media_tasks_are_the_ones_Windows_ships()
    {
        Assert.Equal(["Audio", "Capture", "DisplayPostProcessing", "Distribution", "Games", "Playback", "Pro Audio", "Window Manager"], MediaTasks.All.Select(t => t.Name));
        var saved = Assert.IsType<JsonArray>(new MediaTasks.Change().Capture());
        Assert.Equal(MediaTasks.Missing(), saved.Select(n => n!.GetValue<string>()));
        Assert.False(Catalog.All.Single(t => t.Id == MediaTasks.TweakId).InPreset(competitive: true));
    }

    [Fact]
    public void Old_videos_are_trimmed_but_never_the_current_one()
    {
        var dir = Directory.CreateTempSubdirectory("laggy-videos-").FullName;
        try
        {
            string File_(string name, int hours)
            {
                var f = Path.Combine(dir, name);
                File.WriteAllBytes(f, new byte[100]);
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-hours));
                return f;
            }
            var (current, recent, old, fresh, dead) = (File_("a.mp4", 90), File_("b.mp4", 1), File_("c.mp4", 50), File_("d.mp4.x.part", 0), File_("e.mp4.x.part", 30));
            VideoCache.Trim(dir, 320, current);
            Assert.True(File.Exists(current) && File.Exists(recent) && File.Exists(fresh));
            Assert.False(File.Exists(old) || File.Exists(dead));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Only_community_videos_are_downloaded() =>
        await Assert.ThrowsAsync<IOException>(() => VideoCache.Get("https://example.com/video.mp4", null, default));

    [Fact]
    public void Notifications_read_every_kind_and_the_older_answer()
    {
        var list = JsonSerializer.Deserialize<List<Notice>>("""
            [{"kind":"post_like","comment_id":null,"post_id":4,"post_text":"test video","text":"","author":"A","author_avatar":null,"created_at":"2026-12-24T10:00:00+00:00"},
             {"comment_id":9,"post_id":4,"post_text":"test video","text":"hi","author":"B","author_avatar":null,"created_at":"2026-12-24T09:00:00+00:00"}]
            """, CommunityClient.Json)!;
        Assert.Equal("liked your post", Notices.Verb(list[0].Kind));
        Assert.Equal("commented on your post", Notices.Verb(list[1].Kind));
        Assert.Null(list[0].CommentId);
    }
}
