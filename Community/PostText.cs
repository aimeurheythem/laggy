using System.Globalization;
using System.Text.RegularExpressions;

namespace Laggy.Community;

/// <summary>Text rules shared by the page and the tests: lengths (the same as the database checks), links and times.</summary>
internal static partial class PostText
{
    public const int TitleMin = 5, TitleMax = 120, BodyMax = 5000, CommentMax = 2000, ReasonMax = 300, MaxImages = 4;
    public const long MaxVideoBytes = 50L * 1024 * 1024;

    /// <summary>Why a new or edited post can't be sent yet, or null when it can.</summary>
    public static string? PostProblem(bool question, string title, string body, int mediaCount)
    {
        int t = title.Trim().Length, b = body.Trim().Length;
        if (question && t < TitleMin) return $"Give your question a title of at least {TitleMin} characters.";
        if (question && t > TitleMax) return $"Keep the title under {TitleMax} characters.";
        if (b > BodyMax) return $"Keep the post under {BodyMax} characters.";
        if (!question && b == 0 && mediaCount == 0) return "Write something or add a picture or video.";
        return null;
    }

    public static string? CommentProblem(string body)
    {
        int b = body.Trim().Length;
        if (b == 0) return "Write a comment first.";
        if (b > CommentMax) return $"Keep the comment under {CommentMax} characters.";
        return null;
    }

    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    /// <summary>Web links written in a post, each once, with trailing punctuation removed. Only http and https.</summary>
    public static List<string> Links(string text)
    {
        var list = new List<string>();
        foreach (Match m in LinkPattern().Matches(text))
        {
            var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');
            if (url.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
                && !list.Contains(u.AbsoluteUri))
                list.Add(u.AbsoluteUri);
        }
        return list;
    }

    /// <summary>"just now", "5 min ago", "3 h ago", "2 days ago", then the date.</summary>
    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var d = now - when;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} days ago";
        return when.ToLocalTime().ToString(when.Year == now.Year ? "d MMM" : "d MMM yyyy");
    }

    public static string Ago(DateTimeOffset when) => Ago(when, DateTimeOffset.Now);

    public static string Comments(int n) => n == 1 ? "1 comment" : $"{n} comments";

    /// <summary>The YouTube video id in a youtube.com/watch, youtu.be or youtube.com/shorts link, else null.</summary>
    public static string? YouTubeId(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        string? id = null;
        if (host == "youtu.be") id = u.AbsolutePath.Trim('/');
        else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com")
        {
            if (u.AbsolutePath == "/watch")
                foreach (var pair in u.Query.TrimStart('?').Split('&'))
                    if (pair.StartsWith("v=", StringComparison.Ordinal)) id = pair[2..];
            if (u.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal)) id = u.AbsolutePath[8..].Trim('/');
        }
        return id != null && YouTubeIdPattern().IsMatch(id) ? id : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeIdPattern();

    /// <summary>"1.2K" style counts for likes and comments.</summary>
    public static string Count(int n) => n < 1000 ? n.ToString(CultureInfo.InvariantCulture)
        : n < 10000 ? (n / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K" : (n / 1000).ToString(CultureInfo.InvariantCulture) + "K";
}
