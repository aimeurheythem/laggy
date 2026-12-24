using System.Text.Json.Serialization;

namespace Laggy.Community;

// Shapes of the JSON the database functions in supabase-setup.sql return (snake_case names).

/// <summary>A picture or video attached to a post. Path is inside the public "media" bucket.</summary>
public sealed record MediaItem
{
    public string Type { get; init; } = "image";
    public string Path { get; init; } = "";
    public int W { get; init; }
    public int H { get; init; }
    /// <summary>Videos only: a JPEG frame shown until the video plays.</summary>
    public string? Poster { get; init; }
    [JsonIgnore] public bool IsVideo => Type == "video";
}

public sealed record Post
{
    public long Id { get; init; }
    public string Kind { get; init; } = "post";
    public string Category { get; init; } = "general";
    public string? Title { get; init; }
    public string Body { get; init; } = "";
    public List<MediaItem> Media { get; init; } = [];
    public string? Setup { get; init; }
    public bool Hidden { get; init; }
    public string Author { get; init; } = "";
    public string? AuthorAvatar { get; init; }
    public bool Mine { get; init; }
    public int ReplyCount { get; init; }
    public int LikeCount { get; init; }
    public bool Liked { get; init; }
    public long? SolvedReplyId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EditedAt { get; init; }
    [JsonIgnore] public bool IsQuestion => Kind == "question";
}

public sealed record Comment
{
    public long Id { get; init; }
    public string Body { get; init; } = "";
    public string Author { get; init; } = "";
    public string? AuthorAvatar { get; init; }
    public bool Mine { get; init; }
    public bool Hidden { get; init; }
    public int Score { get; init; }
    public bool Liked { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EditedAt { get; init; }
}

public sealed record CommunityUser
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string? AvatarUrl { get; init; }
    public bool IsAdmin { get; init; }
    public bool Banned { get; init; }
}

/// <summary>Something another player did: a comment on the user's post, a reply, or a like.</summary>
public sealed record Notice
{
    /// <summary>"comment", "reply", "thread", "post_like" or "comment_like" (see <see cref="Notices.Verb"/>).</summary>
    public string Kind { get; init; } = "comment";
    public long? CommentId { get; init; }
    public long PostId { get; init; }
    public string PostText { get; init; } = "";
    public string Text { get; init; } = "";
    public string Author { get; init; } = "";
    public string? AuthorAvatar { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record QueueItem
{
    public string Kind { get; init; } = "thread";
    public long Id { get; init; }
    public long ThreadId { get; init; }
    public string Text { get; init; } = "";
    public int MediaCount { get; init; }
    public Guid AuthorId { get; init; }
    public string Author { get; init; } = "";
    public bool AuthorBanned { get; init; }
    public bool Hidden { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Reports { get; init; }
    public string? Reasons { get; init; }
}

/// <summary>A refusal from the server ("You can post 10 times per hour") or a network failure, worded for the user.</summary>
public class CommunityException(string message) : Exception(message);

/// <summary>The community's database doesn't have this function yet.</summary>
public sealed class MissingFunctionException(string message) : CommunityException(message);
