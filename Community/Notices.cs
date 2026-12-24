namespace Laggy.Community;

/// <summary>
/// What other players did with the user's posts and comments: the list behind the bell. Read from the server at startup,
/// when Community opens and every few minutes while the window is on screen, never while a game runs.
/// </summary>
internal static class Notices
{
    private static CommunityClient Api => CommunityClient.Shared;
    private static AppSettings S => AppSettings.Current;
    private static DateTime _checkedAt = DateTime.MinValue;
    private static bool _checking;
    /// <summary>Counts sign-ins and sign-outs, so an answer for the account before is thrown away.</summary>
    private static int _account;

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<Notice> Items { get; private set; } = [];
    /// <summary>True once the list was read for the signed-in user.</summary>
    public static bool Checked { get; private set; }
    /// <summary>The server only knows comments on your posts: upgrade-notifications.sql hasn't run there.</summary>
    public static bool OldServer { get; private set; }
    /// <summary>Raised on the UI thread.</summary>
    public static event Action? Changed;

    public static bool IsNew(Notice n) => S.CommunitySeen is not { } seen || n.CreatedAt > seen;
    public static int Unread => Items.Count(IsNew);

    /// <summary>Reads the list again, unless that happened less than <paramref name="olderThan"/> ago.</summary>
    public static async Task CheckAsync(TimeSpan olderThan)
    {
        if (!App.SelfTest && !Api.SignedIn && Checked) Clear(); // the sign-in ended by itself
        if (App.SelfTest || !CommunityConfig.Ready || !Api.SignedIn || _checking || DateTime.Now - _checkedAt < olderThan) return;
        _checking = true;
        int account = _account;
        try
        {
            if (await Task.Run(() => Net.NetServices.Games.Find()) != null) return;
            var (items, old) = await Api.Activity();
            if (account != _account) return;
            bool same = Checked && old == OldServer && items.SequenceEqual(Items);
            (Items, OldServer, Checked, _checkedAt) = (items, old, true, DateTime.Now);
            if (!same) Changed?.Invoke();
        }
        catch (CommunityException) { }
        catch (Exception ex) { Log.Write("Community: notifications check failed: " + ex.Message); }
        finally { _checking = false; }
        if (account != _account) await CheckAsync(TimeSpan.Zero);
    }

    /// <summary>The list was looked at: nothing in it is new any more.</summary>
    public static void MarkSeen()
    {
        if (Unread == 0) return;
        S.CommunitySeen = Items.Max(n => n.CreatedAt); // the server's clock, not this PC's
        S.Save();
        Changed?.Invoke();
    }

    /// <summary>Signed in or out: the list belongs to another account now.</summary>
    public static void Clear()
    {
        _account++;
        (Items, Checked, _checkedAt) = ([], false, DateTime.MinValue);
        Changed?.Invoke();
    }

    /// <summary>For the self-test's pictures.</summary>
    internal static void ShowSamples(IReadOnlyList<Notice> items)
    {
        (Items, Checked) = (items, true);
        Changed?.Invoke();
    }

    /// <summary>What happened, after the person's name.</summary>
    public static string Verb(string kind) => kind switch
    {
        "reply" => "replied to you",
        "thread" => "also commented on a post you commented on",
        "post_like" => "liked your post",
        "comment_like" => "liked your comment",
        _ => "commented on your post",
    };
}
