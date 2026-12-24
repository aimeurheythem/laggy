using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Laggy.Community;

namespace Laggy;

/// <summary>What a post card needs from the page around it.</summary>
public interface ICommunityHost
{
    /// <summary>True when signed in and allowed to post; otherwise offers sign-in (or says why not) and returns false.</summary>
    bool CanPost();
    CommunityUser? User { get; }
    ScrollViewer Scroller { get; }
    void ShowLightbox(IReadOnlyList<string> urls, int index);
    void EditPost(Post post);
    void OpenPost(long id);
    /// <summary>The post was deleted or hidden: take it off the screen.</summary>
    void Removed(PostCard card);
}

/// <summary>
/// One post in the feed: author, text, pictures or video, link previews, the attached PC setup, like and comment
/// counts, and (opened on demand) its comments with a box to write one.
/// </summary>
public sealed class PostCard : Border
{
    private static CommunityClient Api => CommunityClient.Shared;
    private const int Clamp = 420;

    private Post _post;
    private readonly ICommunityHost _host;
    private readonly StackPanel _root = new();
    private readonly StackPanel _comments = new();
    private readonly TextBlock _likeCount = Kit.Text("", 13, Theme.Sub);
    private readonly TextBlock _commentCount = Kit.Text("", 13, Theme.Sub);
    private Grid? _countsRow;
    private readonly Border _likeIcon = new();
    private Button _likeButton = null!;
    private bool _commentsOpen;
    private bool _liking;

    public long PostId => _post.Id;

    public PostCard(Post post, ICommunityHost host, bool openComments)
    {
        _post = post;
        _host = host;
        Background = Kit.Card;
        BorderBrush = Kit.CardStroke;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(22);
        Margin = new Thickness(0, 0, 0, 14);
        Child = _root;
        Build();
        if (openComments) _ = OpenComments(focus: false);
    }

    private void Build()
    {
        _root.Children.Clear();
        var p = _post;
        if (p.Hidden)
            _root.Children.Add(new Border
            {
                Background = Theme.CautionSoft,
                CornerRadius = new CornerRadius(11, 11, 0, 0),
                Padding = new Thickness(16, 8, 16, 8),
                Child = Kit.Text("Hidden after reports. Only you and the moderators can see it.", 12.5, Theme.Caution),
            });
        _root.Children.Add(Header());

        if (p.IsQuestion && !string.IsNullOrWhiteSpace(p.Title))
        {
            var title = Kit.Text(p.Title!, 17, Theme.Fg, FontWeights.SemiBold);
            title.Margin = new Thickness(16, 12, 16, 0);
            _root.Children.Add(title);
        }
        if (p.Body.Trim().Length > 0) _root.Children.Add(Body(p.Body));
        var media = Media();
        if (media != null) _root.Children.Add(media);
        var links = Links();
        if (links != null) _root.Children.Add(links);
        if (p.Setup != null) _root.Children.Add(SetupBlock(p.Setup));
        _root.Children.Add(Counts());
        _root.Children.Add(new Border { Height = 1, Background = Theme.LayerStroke, Margin = new Thickness(16, 0, 16, 0) });
        _root.Children.Add(Actions());
        _comments.Visibility = _commentsOpen ? Visibility.Visible : Visibility.Collapsed;
        _root.Children.Add(_comments);
    }

    // ---------------------------------------------------------------- header

    private Grid Header()
    {
        var p = _post;
        var grid = new Grid { Margin = new Thickness(16, 14, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Kit.Avatar(p.Author, p.AuthorAvatar, 40));

        var who = new StackPanel { Margin = new Thickness(12, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new WrapPanel();
        nameLine.Children.Add(new TextBlock { Text = p.Author, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Margin = new Thickness(0, 0, 8, 0) });
        if (p.IsQuestion)
            nameLine.Children.Add(p.SolvedReplyId != null
                ? Kit.Chip("Solved", Theme.Good, Theme.GoodSoft, Kit.GCheck)
                : Kit.Chip("Question", Theme.Accent, Theme.AccentSoft));
        who.Children.Add(nameLine);
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        meta.Children.Add(new TextBlock { Text = PostText.Ago(p.CreatedAt) + (p.EditedAt != null ? ", edited" : ""), FontSize = 12.5, Foreground = Theme.Dim, ToolTip = p.CreatedAt.ToLocalTime().ToString("f") });
        meta.Children.Add(new TextBlock { Text = "  in  ", FontSize = 12.5, Foreground = Theme.Dim });
        meta.Children.Add(Kit.Glyph(Kit.CategoryGlyph(p.Category), 11, Theme.Dim));
        meta.Children.Add(new TextBlock { Text = " " + CommunityConfig.CategoryLabel(p.Category), FontSize = 12.5, Foreground = Theme.Dim });
        who.Children.Add(meta);
        Grid.SetColumn(who, 1);
        grid.Children.Add(who);

        Button? more = null;
        more = Kit.IconButton(Kit.GMore, "More", () => Kit.Menu(more!, MenuItems()), 15);
        more.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(more, 2);
        grid.Children.Add(more);
        return grid;
    }

    private IEnumerable<Kit.MenuEntry?> MenuItems()
    {
        var p = _post;
        bool admin = _host.User?.IsAdmin == true;
        yield return new("Copy text", () => Copy(((p.Title ?? "") + "\n" + p.Body).Trim()), Kit.GCopy);
        if (p.Mine)
        {
            yield return new("Edit post", () => _host.EditPost(p), Kit.GEdit);
            yield return new("Delete post", () => _ = Delete(), Kit.GDelete, Danger: true);
        }
        else
        {
            yield return null;
            yield return new("Report post");
            foreach (var reason in Reasons)
                yield return new(reason, () => _ = Report("thread", p.Id, reason, null), Kit.GFlag);
        }
        if (admin && !p.Mine)
        {
            yield return null;
            yield return new("Moderator");
            yield return new(p.Hidden ? "Show to everyone" : "Hide from everyone", () => _ = SetHidden(!p.Hidden), p.Hidden ? Kit.GView : Kit.GHide);
            yield return new("Delete for everyone", () => _ = Delete(), Kit.GDelete, Danger: true);
        }
    }

    internal static readonly string[] Reasons = ["Spam", "Abuse or hate", "Scam or malware link", "Nudity or gore", "Off topic"];

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (Exception ex) { Log.Write("Community: clipboard: " + ex.Message); }
    }

    // ---------------------------------------------------------------- body

    /// <summary>The post text, selectable. Long posts show the first part with "See more".</summary>
    private UIElement Body(string body)
    {
        body = body.Trim();
        bool clamp = body.Length > Clamp + 80;
        var box = ReadOnlyText(clamp ? body[..Clamp].TrimEnd() + "…" : body, 14.5);
        box.Margin = new Thickness(14, _post.IsQuestion ? 6 : 10, 16, 0);
        if (!clamp) return box;
        var panel = new StackPanel();
        panel.Children.Add(box);
        var more = new TextBlock { Text = "See more", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Sub, Cursor = Cursors.Hand, Margin = new Thickness(16, 2, 16, 0) };
        more.MouseLeftButtonUp += (_, _) =>
        {
            box.Text = body;
            panel.Children.Remove(more);
        };
        panel.Children.Add(more);
        return panel;
    }

    internal TextBox ReadOnlyText(string text, double size)
    {
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.Fg,
            FontSize = size,
            SelectionBrush = Theme.Accent,
            CaretBrush = Brushes.Transparent,
            FocusVisualStyle = null,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        TextOptions.SetTextFormattingMode(box, TextFormattingMode.Ideal);
        Kit.PassWheel(box, _host.Scroller);
        return box;
    }

    // ---------------------------------------------------------------- media

    private FrameworkElement? Media()
    {
        var items = _post.Media;
        if (items.Count == 0) return null;
        var holder = new Border { Margin = new Thickness(0, 12, 0, 0), BorderBrush = Theme.LayerStroke, BorderThickness = new Thickness(0, 1, 0, 1) };
        if (items[0].IsVideo)
        {
            var v = items[0];
            var video = new VideoBox(v, Height(v, 380, 560));
            FitHeight(holder, video, v, 380, 560);
            holder.Child = video;
            return holder;
        }
        var urls = items.Select(m => CommunityClient.MediaUrl(m.Path)).ToList();
        void Open(int i) => _host.ShowLightbox(urls, i);
        const double gap = 2;
        switch (items.Count)
        {
            case 1:
                var picture = Kit.Picture(urls[0], 1200, Stretch.Uniform, Height(items[0], 420, 600), () => Open(0));
                FitHeight(holder, picture, items[0], 420, 600);
                holder.Child = picture;
                break;
            case 2:
            {
                var g = Columns(2);
                for (int i = 0; i < 2; i++) Place(g, Kit.Picture(urls[i], 700, Stretch.UniformToFill, 320, Opener(i)), 0, i * 2);
                holder.Child = g;
                break;
            }
            case 3:
            {
                var g = Columns(2);
                g.RowDefinitions.Add(new RowDefinition());
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
                g.RowDefinitions.Add(new RowDefinition());
                var big = Kit.Picture(urls[0], 900, Stretch.UniformToFill, 420, Opener(0));
                Place(g, big, 0, 0);
                Grid.SetRowSpan(big, 3);
                Place(g, Kit.Picture(urls[1], 600, Stretch.UniformToFill, 209, Opener(1)), 0, 2);
                Place(g, Kit.Picture(urls[2], 600, Stretch.UniformToFill, 209, Opener(2)), 2, 2);
                holder.Child = g;
                break;
            }
            default:
            {
                var g = Columns(2);
                g.RowDefinitions.Add(new RowDefinition());
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
                g.RowDefinitions.Add(new RowDefinition());
                for (int i = 0; i < 4; i++) Place(g, Kit.Picture(urls[i], 600, Stretch.UniformToFill, 240, Opener(i)), i / 2 * 2, i % 2 * 2);
                holder.Child = g;
                break;
            }
        }
        return holder;

        Action Opener(int i) => () => Open(i);

        static Grid Columns(int n)
        {
            var g = new Grid();
            for (int i = 0; i < n; i++)
            {
                if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
            }
            return g;
        }

        static void Place(Grid g, UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }
    }

    /// <summary>A height that keeps the media's shape at the card's usual width, within limits.</summary>
    /// <summary>One picture or video: as tall as its shape needs at the card's real width, so it fills the width without side bars.</summary>
    private static void FitHeight(FrameworkElement holder, FrameworkElement media, MediaItem m, double fallback, double max) =>
        holder.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0 || m.W <= 0 || m.H <= 0) return;
            media.Height = Math.Round(Math.Clamp(e.NewSize.Width * m.H / m.W, 220, max));
        };

    private static double Height(MediaItem m, double fallback, double max)
    {
        if (m.W <= 0 || m.H <= 0) return fallback;
        return Math.Clamp(640.0 * m.H / m.W, 220, max);
    }

    // ---------------------------------------------------------------- links

    private FrameworkElement? Links()
    {
        var links = PostText.Links((_post.Title ?? "") + " " + _post.Body);
        if (links.Count == 0) return null;
        var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 0) };
        foreach (var url in links.Take(3))
        {
            var yt = PostText.YouTubeId(url);
            panel.Children.Add(yt != null && _post.Media.Count == 0 && panel.Children.Count == 0 ? YouTubeCard(url, yt) : LinkRow(url));
        }
        return panel;
    }

    private Border YouTubeCard(string url, string id)
    {
        var thumb = Kit.Picture($"https://img.youtube.com/vi/{id}/hqdefault.jpg", 800, Stretch.UniformToFill, 300, null);
        var play = new Border
        {
            Width = 64,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x2B, 0x23, 0x33)),
            Child = Kit.Glyph(Kit.GPlay, 20, Brushes.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        ((TextBlock)play.Child).HorizontalAlignment = HorizontalAlignment.Center;
        var top = new Grid();
        top.Children.Add(thumb);
        top.Children.Add(play);
        var foot = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };
        foot.Children.Add(Kit.Text("YOUTUBE.COM", 11, Theme.Dim, FontWeights.SemiBold));
        foot.Children.Add(new TextBlock { Text = url, FontSize = 13, Foreground = Theme.Sub, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(foot);
        var card = new Border
        {
            CornerRadius = new CornerRadius(18),
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            Background = Theme.Group,
            ClipToBounds = true,
            Child = stack,
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 8),
            ToolTip = "Opens in your browser",
        };
        card.MouseLeftButtonUp += (_, _) => CommunityClient.OpenInBrowser(url);
        return card;
    }

    private static Button LinkRow(string url)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.Children.Add(new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Theme.Control,
            Child = new TextBlock { Text = Kit.GLink, FontFamily = Theme.Icons, FontSize = 14, Foreground = Theme.Sub, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = host, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = url, FontSize = 12.5, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        line.Children.Add(text);
        var b = new Button
        {
            Style = Ui.S("Ghost"),
            Content = line,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Theme.Group,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8),
            ToolTip = url,
        };
        b.Click += (_, _) =>
        {
            if (Dialog.Ask("Open this link?", url + "\n\nAnyone can post a link here and Laggy didn't check this site. Never download tools or enter passwords from links strangers post.", "Open link"))
                CommunityClient.OpenInBrowser(url);
        };
        return b;
    }

    // ---------------------------------------------------------------- setup

    private UIElement SetupBlock(string setup)
    {
        var details = new Border
        {
            Background = Theme.Group,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 6, 0, 0),
            Child = ReadOnlyText(setup, 13),
            Visibility = Visibility.Collapsed,
        };
        var toggle = Kit.GhostButton(Kit.GPc, "PC setup attached", () => { });
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Margin = new Thickness(-10, 0, 0, 0);
        toggle.Click += (_, _) => details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        var panel = new StackPanel { Margin = new Thickness(16, 10, 16, 0) };
        panel.Children.Add(toggle);
        panel.Children.Add(details);
        return panel;
    }

    // ---------------------------------------------------------------- likes and comments

    private Grid Counts()
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 10), MinHeight = 20 };
        _countsRow = grid;
        _likeIcon.Width = _likeIcon.Height = 20;
        _likeIcon.CornerRadius = new CornerRadius(18);
        _likeIcon.Background = Theme.Accent;
        _likeIcon.Child = new TextBlock { Text = Kit.GHeartFill, FontFamily = Theme.Icons, FontSize = 10, Foreground = Theme.OnAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var likes = new StackPanel { Orientation = Orientation.Horizontal };
        likes.Children.Add(_likeIcon);
        _likeCount.Margin = new Thickness(6, 0, 0, 0);
        likes.Children.Add(_likeCount);
        grid.Children.Add(likes);
        _commentCount.HorizontalAlignment = HorizontalAlignment.Right;
        _commentCount.Cursor = Cursors.Hand;
        _commentCount.MouseLeftButtonUp += (_, _) => _ = OpenComments(focus: false);
        grid.Children.Add(_commentCount);
        UpdateCounts();
        return grid;
    }

    private void UpdateCounts()
    {
        _likeIcon.Visibility = _likeCount.Visibility = _post.LikeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _likeCount.Text = PostText.Count(_post.LikeCount);
        _commentCount.Text = _post.ReplyCount > 0 ? PostText.Comments(_post.ReplyCount) : "";
        // No likes and no comments yet: no empty row between the post and its buttons.
        if (_countsRow != null) _countsRow.Visibility = _post.LikeCount > 0 || _post.ReplyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_likeButton != null) SetLikeLook();
    }

    private Grid Actions()
    {
        var grid = new Grid { Margin = new Thickness(8, 4, 8, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        _likeButton = Kit.GhostButton(Kit.GHeart, "Like", () => _ = Like());
        _likeButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetLikeLook();
        var comment = Kit.GhostButton(Kit.GComment, "Comment", () => _ = OpenComments(focus: true));
        comment.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(comment, 1);
        grid.Children.Add(_likeButton);
        grid.Children.Add(comment);
        return grid;
    }

    private void SetLikeLook()
    {
        var line = (StackPanel)_likeButton.Content;
        var glyph = (TextBlock)line.Children[0];
        glyph.Text = _post.Liked ? Kit.GHeartFill : Kit.GHeart;
        // Not liked: clear the colour so it follows the button's own (a null Foreground would hide it).
        foreach (var t in new[] { glyph, (TextBlock)line.Children[1] })
            if (_post.Liked) t.Foreground = Theme.Accent;
            else t.ClearValue(TextBlock.ForegroundProperty);
        _likeButton.ToolTip = _post.Liked ? "Unlike" : "Like";
    }

    private async Task Like()
    {
        if (_post.Id < 0)
        {
            // A dev-build sample post (SampleFeed): show the like, send nothing.
            _post = _post with { Liked = !_post.Liked, LikeCount = Math.Max(0, _post.LikeCount + (_post.Liked ? -1 : 1)) };
            UpdateCounts();
            return;
        }
        if (_liking || !_host.CanPost()) return;
        _liking = true;
        bool like = !_post.Liked;
        var before = _post;
        // Show it at once; put it back if the server says no.
        _post = _post with { Liked = like, LikeCount = Math.Max(0, _post.LikeCount + (like ? 1 : -1)) };
        UpdateCounts();
        try
        {
            int n = await Api.LikePost(_post.Id, like);
            _post = _post with { LikeCount = n };
            UpdateCounts();
        }
        catch (CommunityException ex)
        {
            _post = before;
            UpdateCounts();
            Dialog.Info("That didn't work", ex.Message);
        }
        finally { _liking = false; }
    }

    private async Task OpenComments(bool focus)
    {
        if (_commentsOpen)
        {
            if (focus) _comments.Children.OfType<Grid>().LastOrDefault()?.Children.OfType<TextBox>().FirstOrDefault()?.Focus();
            return;
        }
        _commentsOpen = true;
        _comments.Visibility = Visibility.Visible;
        _comments.Children.Clear();
        _comments.Children.Add(new Border { Height = 1, Background = Theme.LayerStroke, Margin = new Thickness(16, 0, 16, 0) });
        var list = new StackPanel { Margin = new Thickness(16, 12, 16, 0) };
        _comments.Children.Add(list);
        var writer = Writer(list);
        _comments.Children.Add(writer);
        if (focus) writer.Loaded += (_, _) => writer.Children.OfType<TextBox>().FirstOrDefault()?.Focus();
        list.Children.Add(Kit.Text("Loading comments…", 13, Theme.Dim));
        await LoadComments(list);
    }

    private async Task LoadComments(StackPanel list)
    {
        try
        {
            var items = _post.Id < 0 ? SampleFeed.Comments(_post.Id) : await Api.Comments(_post.Id);
            list.Children.Clear();
            // The solution first, then the rest oldest first.
            foreach (var c in items.OrderByDescending(c => c.Id == _post.SolvedReplyId).ThenBy(c => c.CreatedAt))
                list.Children.Add(CommentRow(c, list));
            if (items.Count == 0)
                list.Children.Add(Kit.Text(_post.IsQuestion ? "No answers yet. If you fixed the same problem, say how." : "No comments yet. Say something.", 13, Theme.Dim));
        }
        catch (CommunityException ex)
        {
            list.Children.Clear();
            list.Children.Add(Kit.Text("Can't load comments. " + ex.Message, 13, Theme.Critical));
        }
    }

    private Grid CommentRow(Comment c, StackPanel list)
    {
        bool solution = c.Id == _post.SolvedReplyId;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(Kit.Avatar(c.Author, c.AuthorAvatar, 32));

        var column = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        var bubble = new StackPanel();
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new TextBlock { Text = c.Author, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg });
        if (solution) name.Children.Add(Pad(Kit.Chip("Solution", Theme.Good, Theme.GoodSoft, Kit.GCheck)));
        if (c.Hidden) name.Children.Add(Pad(Kit.Chip("Hidden", Theme.Caution, Theme.CautionSoft)));
        bubble.Children.Add(name);
        var text = ReadOnlyText(c.Body, 14);
        text.Margin = new Thickness(-2, 2, 0, 0);
        bubble.Children.Add(text);
        var box = new Border
        {
            Background = Kit.Bubble,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 14, 9),
            HorizontalAlignment = HorizontalAlignment.Left,
            BorderBrush = solution ? Theme.Good : null,
            BorderThickness = new Thickness(solution ? 1 : 0),
            Child = bubble,
        };
        column.Children.Add(box);

        var line = new WrapPanel { Margin = new Thickness(10, 3, 0, 0) };
        line.Children.Add(Small(PostText.Ago(c.CreatedAt) + (c.EditedAt != null ? ", edited" : ""), null));
        var likeText = c.Liked ? "Liked" : "Like";
        var like = Small(c.Score > 0 ? $"{likeText}  {c.Score}" : likeText, null, c.Liked ? Theme.Accent : Theme.Sub, true);
        like.MouseLeftButtonUp += async (_, _) =>
        {
            if (c.Mine || !_host.CanPost()) return;
            try
            {
                int n = await Api.LikeComment(c.Id, !c.Liked);
                c = c with { Liked = !c.Liked, Score = n };
                Replace(list, grid, CommentRow(c, list));
            }
            catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
        };
        if (c.Mine) like.Visibility = c.Score > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (c.Mine) like.Text = c.Score == 1 ? "1 like" : $"{c.Score} likes";
        line.Children.Add(like);
        if (!c.Mine)
        {
            var reply = Small("Reply", null, Theme.Sub, true);
            reply.MouseLeftButtonUp += (_, _) => ReplyTo(c.Author);
            line.Children.Add(reply);
        }

        if (_post.IsQuestion && _post.Mine && !c.Hidden)
        {
            var mark = Small(solution ? "Unmark solution" : "Mark as solution", null, solution ? Theme.Sub : Theme.Good, true);
            mark.MouseLeftButtonUp += async (_, _) =>
            {
                try
                {
                    await Api.MarkSolution(_post.Id, solution ? null : c.Id);
                    _post = _post with { SolvedReplyId = solution ? null : c.Id };
                    Build();
                    _commentsOpen = false;
                    await OpenComments(focus: false);
                }
                catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
            };
            line.Children.Add(mark);
        }

        var more = Small("More", null, Theme.Sub, true);
        more.MouseLeftButtonUp += (_, _) => CommentMenu(more, c, list, grid, column, box);
        line.Children.Add(more);
        column.Children.Add(line);
        Grid.SetColumn(column, 1);
        grid.Children.Add(column);
        return grid;
    }

    private void CommentMenu(FrameworkElement anchor, Comment c, StackPanel list, Grid row, StackPanel column, Border bubble)
    {
        var entries = new List<Kit.MenuEntry?>();
        void Add(string label, Action run, string glyph, bool danger = false) => entries.Add(new(label, run, glyph, danger));
        Add("Copy text", () => Copy(c.Body), Kit.GCopy);
        if (c.Mine)
        {
            Add("Edit comment", () => EditComment(c, list, row, column, bubble), Kit.GEdit);
            Add("Delete comment", async () =>
            {
                if (!Dialog.Ask("Delete this comment?", "It's deleted for everyone. This can't be undone.", "Delete", danger: true)) return;
                try
                {
                    await Api.DeleteComment(c.Id);
                    list.Children.Remove(row);
                    _post = _post with { ReplyCount = Math.Max(0, _post.ReplyCount - 1), SolvedReplyId = _post.SolvedReplyId == c.Id ? null : _post.SolvedReplyId };
                    UpdateCounts();
                }
                catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
            }, Kit.GDelete, danger: true);
        }
        else
        {
            entries.Add(null);
            entries.Add(new("Report comment"));
            foreach (var reason in Reasons)
                Add(reason, () => _ = Report("reply", c.Id, reason, () => { }), Kit.GFlag);
        }
        if (_host.User?.IsAdmin == true && !c.Mine)
        {
            entries.Add(null);
            entries.Add(new("Moderator"));
            Add(c.Hidden ? "Show to everyone" : "Hide from everyone", async () =>
            {
                try
                {
                    await Api.SetHidden("reply", c.Id, !c.Hidden);
                    Replace(list, row, CommentRow(c with { Hidden = !c.Hidden }, list));
                }
                catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
            }, c.Hidden ? Kit.GView : Kit.GHide);
            Add("Delete for everyone", async () =>
            {
                if (!Dialog.Ask("Delete this comment for everyone?", "This can't be undone.", "Delete", danger: true)) return;
                try
                {
                    await Api.DeleteComment(c.Id);
                    list.Children.Remove(row);
                }
                catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
            }, Kit.GDelete, danger: true);
        }
        Kit.Menu(anchor, entries);
    }

    private void EditComment(Comment c, StackPanel list, Grid row, StackPanel column, Border bubble)
    {
        var box = new TextBox { Style = Ui.S("Input"), Text = c.Body, AcceptsReturn = true, MaxLength = PostText.CommentMax, MinWidth = 280 };
        var error = Kit.Text("", 12.5, Theme.Critical);
        error.Visibility = Visibility.Collapsed;
        var save = Ui.AsyncBtn("Save", async () =>
        {
            var problem = PostText.CommentProblem(box.Text);
            if (problem != null)
            {
                error.Text = problem;
                error.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                await Api.EditComment(c.Id, box.Text.Trim());
                Replace(list, row, CommentRow(c with { Body = box.Text.Trim(), EditedAt = DateTimeOffset.Now }, list));
            }
            catch (CommunityException ex)
            {
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
            }
        }, "BtnPrimary");
        save.Margin = new Thickness(0);
        var cancel = Ui.Btn("Cancel", () => Replace(list, row, CommentRow(c, list)));
        var editor = new StackPanel();
        editor.Children.Add(box);
        editor.Children.Add(error);
        editor.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { save, cancel } });
        int at = column.Children.IndexOf(bubble);
        column.Children.RemoveAt(at);
        column.Children.Insert(at, editor);
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private TextBox? _writer;

    /// <summary>Starts a comment with "@Name ", which is how the other person gets a "replied to you" notification.</summary>
    private void ReplyTo(string name)
    {
        if (!_host.CanPost() || _writer is not { } box) return;
        var tag = "@" + name + " ";
        if (!box.Text.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) box.Text = tag + box.Text;
        box.Focus();
        box.CaretIndex = box.Text.Length;
        box.BringIntoView();
    }

    /// <summary>The comment box at the bottom: avatar, rounded field, send. Enter sends, Shift+Enter starts a new line.</summary>
    private Grid Writer(StackPanel list)
    {
        var grid = new Grid { Margin = new Thickness(16, 4, 16, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var user = _host.User;
        var avatar = user != null ? Kit.Avatar(user.Name, user.AvatarUrl, 32) : Kit.Avatar("?", null, 32);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(avatar);
        var box = new TextBox
        {
            Style = Ui.S("Pill"),
            Tag = user == null ? "Sign in to comment" : _post.IsQuestion ? "Write an answer…" : "Write a comment…",
            AcceptsReturn = true,
            MaxLength = PostText.CommentMax,
            MaxHeight = 160,
            Margin = new Thickness(10, 0, 6, 0),
        };
        _writer = box;
        Kit.PassWheel(box, _host.Scroller);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        Button send = null!;
        send = Kit.IconButton(Kit.GSend, "Send", () => _ = Send(), 15);
        send.Foreground = Theme.Accent;
        send.IsEnabled = false;
        Grid.SetColumn(send, 2);
        grid.Children.Add(send);
        box.TextChanged += (_, _) => send.IsEnabled = box.Text.Trim().Length > 0;
        box.GotKeyboardFocus += (_, _) =>
        {
            if (_host.User == null) { Keyboard.ClearFocus(); _host.CanPost(); }
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                _ = Send();
            }
        };

        async Task Send()
        {
            if (!_host.CanPost()) return;
            var problem = PostText.CommentProblem(box.Text);
            if (problem != null) return;
            box.IsEnabled = send.IsEnabled = false;
            try
            {
                var body = box.Text.Trim();
                long id = await Api.CreateComment(_post.Id, body);
                box.Clear();
                if (list.Children.Count == 1 && list.Children[0] is TextBlock) list.Children.Clear();
                var me = _host.User!;
                list.Children.Add(CommentRow(new Comment { Id = id, Body = body, Author = me.Name, AuthorAvatar = me.AvatarUrl, Mine = true, CreatedAt = DateTimeOffset.Now }, list));
                _post = _post with { ReplyCount = _post.ReplyCount + 1 };
                UpdateCounts();
            }
            catch (CommunityException ex) { Dialog.Info("Comment not sent", ex.Message); }
            finally
            {
                box.IsEnabled = true;
                send.IsEnabled = box.Text.Trim().Length > 0;
                box.Focus();
            }
        }
        return grid;
    }

    // ---------------------------------------------------------------- actions on the post

    private async Task Delete()
    {
        bool mine = _post.Mine;
        if (!Dialog.Ask(mine ? "Delete this post?" : "Delete this post for everyone?",
                "The post, its pictures or video, and all its comments are deleted. This can't be undone.", "Delete", danger: true))
            return;
        try
        {
            await Api.DeletePost(_post.Id);
            _host.Removed(this);
        }
        catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
    }

    private async Task SetHidden(bool hidden)
    {
        try
        {
            await Api.SetHidden("thread", _post.Id, hidden);
            _post = _post with { Hidden = hidden };
            Build();
        }
        catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
    }

    private async Task Report(string kind, long id, string reason, Action? after)
    {
        if (!_host.CanPost()) return;
        if (!Dialog.Ask("Report this?", $"Reason: {reason}.\n\nModerators review reports. After 3 reports from different people it's hidden until they look at it.", "Report"))
            return;
        try
        {
            await Api.Report(kind, id, reason);
            Dialog.Info("Reported", "Thanks. A moderator will look at it.");
            after?.Invoke();
        }
        catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
    }

    /// <summary>The post was edited: redraw it with the new text.</summary>
    public void Update(Post post)
    {
        _post = post;
        bool open = _commentsOpen;
        _commentsOpen = false;
        Build();
        if (open) _ = OpenComments(focus: false);
    }

    private static TextBlock Small(string text, Action? click, Brush? fg = null, bool bold = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = fg ?? Theme.Dim,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 0, 14, 0),
            Cursor = bold ? Cursors.Hand : null,
        };
        if (click != null) t.MouseLeftButtonUp += (_, _) => click();
        return t;
    }

    private static FrameworkElement Pad(FrameworkElement e)
    {
        e.Margin = new Thickness(8, 0, 0, 0);
        return e;
    }

    private static void Replace(StackPanel list, UIElement old, UIElement now)
    {
        int i = list.Children.IndexOf(old);
        if (i < 0) return;
        list.Children.RemoveAt(i);
        list.Children.Insert(i, now);
    }
}
