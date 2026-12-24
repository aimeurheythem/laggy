using System.Security.Cryptography;
using System.Text;

namespace Laggy.Community;

/// <summary>
/// Community videos, downloaded before they play: Windows' player in WPF refuses https links. The last ones are kept in
/// the data folder (at most <see cref="Keep"/> bytes), so playing one again starts at once.
/// </summary>
internal static class VideoCache
{
    private const long Keep = 300L * 1024 * 1024;
    private static string Folder => Path.Combine(AppPaths.Data, "community-videos");

    internal static string FileName(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32].ToLowerInvariant() + ".mp4";

    /// <summary>The video as a file on this PC, downloaded first when it isn't here yet.</summary>
    public static async Task<string> Get(string url, IProgress<double>? progress, CancellationToken cancel)
    {
        if (!ImageCache.Allowed(url)) throw new IOException("Not a community video.");
        if (new Uri(url) is { IsFile: true } sample) return sample.LocalPath;
        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, FileName(url));
        if (File.Exists(file))
        {
            Touch(file);
            return file;
        }
        // Its own name per download: the same video may be opened twice at once.
        var part = $"{file}.{Guid.NewGuid():N}.part";
        try
        {
            await CommunityClient.Shared.Download(url, part, PostText.MaxVideoBytes + 1024 * 1024, progress, cancel);
            if (!File.Exists(file)) File.Move(part, file);
        }
        finally { Delete(part); }
        await Task.Run(() => Trim(Folder, Keep, file), CancellationToken.None);
        return file;
    }

    /// <summary>Forgets a file the player couldn't open, so the next try downloads it again.</summary>
    public static void Forget(string file)
    {
        if (file.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) Delete(file);
    }

    /// <summary>Deletes the videos watched longest ago until the rest fits.</summary>
    internal static void Trim(string folder, long keep, string current)
    {
        long sum = 0;
        foreach (var f in new DirectoryInfo(folder).GetFiles().OrderByDescending(f => f.FullName == current).ThenByDescending(f => f.LastWriteTimeUtc))
        {
            sum += f.Length;
            // A ".part" of today may still be downloading.
            if (f.Extension == ".part" ? f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1) : sum > keep) Delete(f.FullName);
        }
    }

    private static void Touch(string file)
    {
        try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
