using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Laggy.Community;

/// <summary>A picture or video ready to upload: the bytes to send, its size, and for videos a poster picture.</summary>
public sealed record PreparedMedia(string Type, byte[] Data, int W, int H, byte[]? Poster, string Name, ImageSource Preview);

/// <summary>
/// Gets pictures and videos ready for posting. Pictures are re-encoded as JPEG (at most 1600 px on the long side),
/// which also drops their EXIF data (camera, GPS position). Videos must be MP4s that Windows itself can play
/// (so everyone else's Laggy can play them too); they're sent as they are, with a poster frame taken from them.
/// </summary>
internal static class MediaPrep
{
    public const int MaxSide = 1600;
    public static readonly TimeSpan MaxVideoLength = TimeSpan.FromMinutes(3);

    public static Task<PreparedMedia> Image(string file) => Task.Run(() =>
    {
        var info = new FileInfo(file);
        if (info.Length > 30L * 1024 * 1024) throw new CommunityException("That picture is over 30 MB.");
        BitmapSource source;
        try
        {
            using var stream = File.OpenRead(file);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            source = Orient(frame, Orientation(frame));
        }
        catch (Exception ex) when (ex is not CommunityException)
        {
            throw new CommunityException($"Laggy can't read {Path.GetFileName(file)} as a picture.");
        }
        double scale = Math.Min(1.0, MaxSide / (double)Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale < 1) source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        if (source.Format != PixelFormats.Bgr24 && source.Format != PixelFormats.Bgr32)
            source = new FormatConvertedBitmap(Flatten(source), PixelFormats.Bgr24, null, 0);
        var jpeg = Jpeg(source, 85);
        source.Freeze();
        return new PreparedMedia("image", jpeg, source.PixelWidth, source.PixelHeight, null, Path.GetFileName(file), source);
    });

    /// <summary>Checks a video and takes its poster frame. Runs on the UI thread (MediaPlayer needs one).</summary>
    public static async Task<PreparedMedia> Video(string file)
    {
        var info = new FileInfo(file);
        if (!file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new CommunityException("Videos must be MP4 files.");
        if (info.Length > PostText.MaxVideoBytes)
            throw new CommunityException($"That video is {info.Length / 1024.0 / 1024:0} MB. Videos can be 50 MB at most: trim it or export it smaller.");

        var player = new MediaPlayer { IsMuted = true, ScrubbingEnabled = true, Volume = 0 };
        try
        {
            var opened = new TaskCompletionSource<bool>();
            player.MediaOpened += (_, _) => opened.TrySetResult(true);
            player.MediaFailed += (_, _) => opened.TrySetResult(false);
            player.Open(new Uri(file));
            if (await Task.WhenAny(opened.Task, Task.Delay(10000)) != opened.Task || !opened.Task.Result || player.NaturalVideoWidth == 0)
                throw new CommunityException(MediaTasks.PlaybackKnown() ? "Windows can't play this video, so other players couldn't either. Export it as MP4 (H.264)."
                    : "This PC's Windows is missing a part it needs to read videos. Turn on \"Repair video and sound playback\" in Tweaks, under Windows, then try again.");
            if (player.NaturalDuration.HasTimeSpan && player.NaturalDuration.TimeSpan > MaxVideoLength + TimeSpan.FromSeconds(1))
                throw new CommunityException("Videos can be 3 minutes at most. Trim it and try again.");

            int w = player.NaturalVideoWidth, h = player.NaturalVideoHeight;
            var at = player.NaturalDuration.HasTimeSpan ? TimeSpan.FromSeconds(Math.Min(1, player.NaturalDuration.TimeSpan.TotalSeconds / 2)) : TimeSpan.Zero;
            player.Play();
            player.Pause();
            player.Position = at;
            await Task.Delay(800); // the frame at the new position needs a moment to decode

            double scale = Math.Min(1.0, 960.0 / Math.Max(w, h));
            int pw = Math.Max(1, (int)(w * scale)), ph = Math.Max(1, (int)(h * scale));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, pw, ph));
                dc.DrawVideo(player, new Rect(0, 0, pw, ph));
            }
            var bitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            BitmapSource poster = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
            var posterJpeg = Jpeg(poster, 80);
            poster.Freeze();
            var data = await File.ReadAllBytesAsync(file);
            return new PreparedMedia("video", data, w, h, posterJpeg, Path.GetFileName(file), poster);
        }
        finally { player.Close(); }
    }

    private static byte[] Jpeg(BitmapSource source, int quality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(source)); // no metadata copied: EXIF and GPS are dropped
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>Transparent pictures (PNG) go on a dark background before turning into JPEG.</summary>
    private static BitmapSource Flatten(BitmapSource source)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(0, 0, source.PixelWidth, source.PixelHeight);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)), null, rect);
            dc.DrawImage(source, rect);
        }
        var bitmap = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    /// <summary>EXIF orientation (phone photos are often stored sideways with a "rotate me" flag).</summary>
    private static int Orientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata m && m.ContainsQuery("System.Photo.Orientation") &&
                m.GetQuery("System.Photo.Orientation") is ushort o)
                return o;
        }
        catch (Exception) { }
        return 1;
    }

    private static BitmapSource Orient(BitmapSource source, int orientation)
    {
        double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        return angle == 0 ? source : new TransformedBitmap(source, new RotateTransform(angle));
    }
}

/// <summary>
/// Pictures shown on the Community page, downloaded once and kept in memory (the last 80).
/// Only from the community's own storage, Discord's picture server and YouTube thumbnails.
/// </summary>
internal static class ImageCache
{
    private static readonly Dictionary<string, Task<BitmapImage?>> Loaded = [];
    private static readonly LinkedList<string> Order = new();
    private const int Keep = 80;

    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (SampleFeed.IsSampleFile(u) || u.Scheme == Uri.UriSchemeHttps &&
        (url.StartsWith(CommunityConfig.Url + "/storage/v1/object/public/media/", StringComparison.Ordinal) ||
         u.Host == "cdn.discordapp.com" || u.Host == "img.youtube.com"));

    public static Task<BitmapImage?> Get(string url, int decodeWidth)
    {
        var key = url + "|" + decodeWidth;
        if (Loaded.TryGetValue(key, out var task))
        {
            Order.Remove(key);
            Order.AddFirst(key);
            return task;
        }
        task = Load(url, decodeWidth);
        Loaded[key] = task;
        // A failed load is forgotten, so the next time the picture is drawn it's tried again.
        _ = task.ContinueWith(t =>
        {
            if (t.Result == null && Loaded.TryGetValue(key, out var same) && same == t)
            {
                Loaded.Remove(key);
                Order.Remove(key);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
        Order.AddFirst(key);
        while (Order.Count > Keep)
        {
            Loaded.Remove(Order.Last!.Value);
            Order.RemoveLast();
        }
        return task;
    }

    private static async Task<byte[]?> ReadSample(string file)
    {
        try { return await File.ReadAllBytesAsync(file); }
        catch (IOException) { return null; }
    }

    private static async Task<BitmapImage?> Load(string url, int decodeWidth)
    {
        if (!Allowed(url)) return null;
        var uri = new Uri(url);
        var bytes = uri.IsFile ? await ReadSample(uri.LocalPath) : await CommunityClient.Shared.Fetch(url);
        if (bytes == null) return null;
        return await Task.Run(() =>
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception) { return null; }
        });
    }
}
