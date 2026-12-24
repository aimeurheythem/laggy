using System.Text.Json.Serialization;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Laggy.Community;

/// <summary>
/// Talks to the community's Supabase project: Discord sign-in (OAuth with PKCE through the user's own browser) and
/// the database functions in supabase-setup.sql. Only the sign-in's refresh token is kept on disk, encrypted with
/// Windows DPAPI for the current Windows user. Every call starts from a click or from opening the Community page,
/// except the small notifications check (<see cref="Notices"/>), which never runs while a game does.
/// </summary>
internal sealed class CommunityClient
{
    public static CommunityClient Shared { get; } = new();

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new NullAsFalse() },
    };

    /// <summary>
    /// SQL answers null for a yes/no it can't decide (for example "mine" when nobody is signed in).
    /// Read that as false instead of failing the whole answer.
    /// </summary>
    private sealed class NullAsFalse : JsonConverter<bool>
    {
        public override bool HandleNull => true;
        public override bool Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.True || (reader.TokenType != JsonTokenType.False && reader.TokenType != JsonTokenType.Null && reader.GetBoolean());
        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
    }
    private static string SessionFile => Path.Combine(AppPaths.Data, "community-session.bin");

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _refresh;
    private string? _access;
    private DateTimeOffset _accessExpires;
    private int _signOuts; // a token answer that arrives after a sign-out is dropped

    /// <summary>Who is signed in, once read from the server. <see cref="UserChanged"/> fires when it changes.</summary>
    public CommunityUser? User
    {
        get => _user;
        private set
        {
            if (_user == value) return;
            _user = value;
            UserChanged?.Invoke();
        }
    }
    private CommunityUser? _user;

    /// <summary>The signed-in user, their name or their picture changed (also on sign-out).</summary>
    public event Action? UserChanged;
    public bool SignedIn => _refresh != null;

    private CommunityClient()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Laggy/" + SetupCard.AppVersion());
        _refresh = LoadRefreshToken();
    }

    // ---------------------------------------------------------------- feed

    public const int PageSize = 15;

    public async Task<List<Post>> Feed(string? category, string? query, Post? after) =>
        await Rpc<List<Post>>("feed", new
        {
            p_category = category, p_query = query,
            p_before_time = after?.CreatedAt, p_before_id = after?.Id, p_limit = PageSize,
        }) ?? [];

    public async Task<Post> GetPost(long id) =>
        await Rpc<Post>("get_post", new { p_id = id }) ?? throw new CommunityException("This post was deleted or hidden.");

    public async Task<List<Comment>> Comments(long post) => await Rpc<List<Comment>>("comments", new { p_post = post }) ?? [];

    public async Task<long> CreatePost(string category, string kind, string? title, string body, IReadOnlyList<MediaItem> media, string? setup) =>
        await Rpc<long>("create_post", new { p_category = category, p_kind = kind, p_title = title, p_body = body, p_media = media, p_setup = setup });

    public async Task<long> CreateComment(long post, string body) =>
        await Rpc<long>("create_comment", new { p_post = post, p_body = body });

    public Task EditPost(long id, string category, string? title, string body) =>
        Rpc<JsonElement?>("edit_post", new { p_id = id, p_category = category, p_title = title, p_body = body });

    public Task EditComment(long id, string body) => Rpc<JsonElement?>("edit_comment", new { p_id = id, p_body = body });

    /// <summary>Deletes a post, then (for the author) its pictures and video in storage.</summary>
    public async Task DeletePost(long id)
    {
        var paths = await Rpc<List<string>>("delete_post", new { p_id = id }) ?? [];
        var own = User == null ? [] : paths.Where(p => p.StartsWith(User.Id + "/", StringComparison.Ordinal)).ToList();
        if (own.Count > 0) await RemoveFiles(own);
    }

    public Task DeleteComment(long id) => Rpc<JsonElement?>("delete_comment", new { p_id = id });
    public async Task<int> LikePost(long post, bool like) => await Rpc<int>("like_post", new { p_post = post, p_like = like });
    public async Task<int> LikeComment(long comment, bool like) => await Rpc<int>("like_comment", new { p_comment = comment, p_like = like });
    public Task MarkSolution(long post, long? comment) => Rpc<JsonElement?>("mark_solution", new { p_post = post, p_comment = comment });
    public Task Report(string kind, long id, string reason) => Rpc<JsonElement?>("report", new { p_kind = kind, p_id = id, p_reason = reason });

    /// <summary>What others did with the user's posts and comments, newest first. A database without the newer function only knows comments on their posts.</summary>
    public async Task<(List<Notice> Items, bool Old)> Activity()
    {
        try { return (await Rpc<List<Notice>>("activity", new { p_limit = 40 }) ?? [], false); }
        catch (MissingFunctionException) { return (await Rpc<List<Notice>>("notifications", new { p_since = DateTimeOffset.UtcNow.AddDays(-30) }) ?? [], true); }
    }

    public async Task<List<QueueItem>> Queue() => await Rpc<List<QueueItem>>("admin_queue", new { }) ?? [];
    public Task SetHidden(string kind, long id, bool hidden) => Rpc<JsonElement?>("admin_set_hidden", new { p_kind = kind, p_id = id, p_hidden = hidden });
    public Task Ban(Guid user, bool banned) => Rpc<JsonElement?>("admin_ban", new { p_user = user, p_banned = banned });

    // ---------------------------------------------------------------- media

    /// <summary>Public address of a file in the media bucket.</summary>
    public static string MediaUrl(string path) => SampleFeed.FileUrl(path) ?? $"{CommunityConfig.Url}/storage/v1/object/public/media/{path}";

    private readonly HttpClient _upload = new() { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Uploads one file into the user's own folder and returns its path ("&lt;user id&gt;/&lt;uuid&gt;.jpg").</summary>
    public async Task<string> Upload(byte[] data, string contentType, string extension, CancellationToken cancel)
    {
        if (User == null) throw new CommunityException("Sign in with Discord first.");
        var token = await AccessToken() ?? throw new CommunityException("Sign in with Discord first.");
        var path = $"{User.Id}/{Guid.NewGuid()}.{extension}";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{CommunityConfig.Url}/storage/v1/object/media/{path}")
        {
            Content = new ByteArrayContent(data),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        request.Headers.Add("apikey", CommunityConfig.AnonKey);
        request.Headers.Add("x-upsert", "false");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpStatusCode status;
        string body;
        try
        {
            using var response = await _upload.SendAsync(request, cancel);
            status = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CommunityException("The upload stopped. Check your internet connection and try again.");
        }
        if ((int)status >= 400)
        {
            Log.Write($"Community: upload refused ({(int)status}): {body}");
            throw new CommunityException((int)status switch
            {
                413 => "That file is too big. Videos can be 50 MB at most.",
                403 => "Upload refused. You can upload 30 files per hour, and not while banned.",
                _ => $"The upload was refused ({(int)status}).",
            });
        }
        return path;
    }

    /// <summary>Deletes the user's own files (after deleting a post, or removing an upload from a draft).</summary>
    public async Task RemoveFiles(IReadOnlyList<string> paths)
    {
        var token = await AccessToken();
        if (token == null || paths.Count == 0) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"{CommunityConfig.Url}/storage/v1/object/media")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { prefixes = paths }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("apikey", CommunityConfig.AnonKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode) Log.Write($"Community: couldn't delete files ({(int)response.StatusCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Write("Community: couldn't delete files: " + ex.Message);
        }
    }

    /// <summary>Downloads a picture (post media, Discord avatars, YouTube thumbnails). Null when it fails.</summary>
    public async Task<byte[]?> Fetch(string url)
    {
        try { return await _http.GetByteArrayAsync(url); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    /// <summary>Downloads a post's video into a file, reporting how far it is (0 to 1).</summary>
    public async Task Download(string url, string file, long maxBytes, IProgress<double>? progress, CancellationToken cancel)
    {
        using var response = await _upload.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0, done = 0;
        if (total > maxBytes) throw new IOException("The video is larger than the community allows.");
        await using var from = await response.Content.ReadAsStreamAsync(cancel);
        await using var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        int read;
        while ((read = await from.ReadAsync(buffer, cancel)) > 0)
        {
            done += read;
            if (done > maxBytes) throw new IOException("The video is larger than the community allows.");
            await to.WriteAsync(buffer.AsMemory(0, read), cancel);
            if (total > 0) progress?.Report((double)done / total);
        }
        if (total > 0 && done != total) throw new IOException("The download stopped early.");
    }

    /// <summary>Reads who is signed in (name, picture, moderator, banned). Signs out locally when the saved sign-in no longer works.</summary>
    public async Task<CommunityUser?> RefreshUser()
    {
        if (!SignedIn) return User = null;
        if (await AccessToken() == null) return User = null; // the saved sign-in stopped working; already signed out
        return User = await Rpc<CommunityUser?>("me", new { });
    }

    private async Task<T?> Rpc<T>(string function, object args)
    {
        if (!CommunityConfig.Ready) throw new CommunityException("The community isn't connected in this build.");
        var payload = JsonSerializer.Serialize(args, Json);
        for (int attempt = 0; ; attempt++)
        {
            var token = await AccessToken();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{CommunityConfig.Url}/rest/v1/rpc/{function}")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("apikey", CommunityConfig.AnonKey);
            // Signed out: the legacy anon key is a JWT and may go in Authorization; a new publishable key
            // (sb_publishable_...) must not, the apikey header alone is enough for it.
            var bearer = token ?? (CommunityConfig.AnonKey.StartsWith("eyJ", StringComparison.Ordinal) ? CommunityConfig.AnonKey : null);
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            string body;
            HttpStatusCode status;
            try
            {
                using var response = await _http.SendAsync(request);
                status = response.StatusCode;
                body = await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new CommunityException("Can't reach the community server. Check your internet connection and try again.");
            }

            // An expired or revoked session: refresh once, then retry.
            if (status == HttpStatusCode.Unauthorized && token != null && attempt == 0)
            {
                _access = null;
                continue;
            }
            if (status == HttpStatusCode.NotFound && body.Contains("PGRST202", StringComparison.Ordinal)) throw new MissingFunctionException(ServerMessage(body, status));
            if ((int)status >= 400) throw new CommunityException(ServerMessage(body, status));
            if (string.IsNullOrWhiteSpace(body)) return default;
            try { return JsonSerializer.Deserialize<T>(body, Json); }
            catch (JsonException ex)
            {
                Log.Write($"Community: unreadable answer from {function}: {ex.Message}");
                throw new CommunityException("The community server sent an answer Laggy couldn't read.");
            }
        }
    }

    /// <summary>The database's own refusal ("You can start 5 posts per hour") or a plain explanation.</summary>
    internal static string ServerMessage(string body, HttpStatusCode status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
            string? message = root.TryGetProperty("message", out var m) ? m.GetString() : null;
            // P0001: an exception raised on purpose in supabase-setup.sql, written for the user.
            if (code == "P0001" && !string.IsNullOrWhiteSpace(message)) return message;
            if (code == "23514") return "The post is too short or too long.";
            if (code == "PGRST202") return "The community database isn't set up yet (supabase-setup.sql hasn't run).";
            Log.Write($"Community: server refused ({(int)status} {code}): {message}");
        }
        catch (JsonException) { Log.Write($"Community: server refused ({(int)status})."); }
        return (int)status == 429 ? "Too many requests. Wait a minute and try again." : $"The community server refused the request ({(int)status}).";
    }

    // ---------------------------------------------------------------- sign-in

    /// <summary>
    /// Opens Discord sign-in in the user's browser and waits (up to 3 minutes) for it to come back to a one-time local
    /// address (http://127.0.0.1:port/callback, port from CallbackPorts), then trades the code for a session.
    /// </summary>
    public async Task SignInWithDiscord(CancellationToken cancel)
    {
        if (!CommunityConfig.Ready) throw new CommunityException("The community isn't connected in this build.");
        var verifier = Pkce.NewVerifier();
        var listener = StartListener(out int port);
        try
        {
            var redirect = $"http://127.0.0.1:{port}/callback";
            var url = $"{CommunityConfig.Url}/auth/v1/authorize?provider=discord&redirect_to={Uri.EscapeDataString(redirect)}" +
                      $"&code_challenge={Pkce.Challenge(verifier)}&code_challenge_method=s256";
            OpenInBrowser(url);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            string code;
            try { code = await WaitForCode(listener, timeout.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new CommunityException("Sign-in timed out. Try again, and finish it in the browser within 3 minutes.");
            }
            await Token("pkce", new { auth_code = code, code_verifier = verifier });
        }
        finally { listener.Stop(); }
        await RefreshUser();
        Log.Write("Community: signed in with Discord.");
    }

    /// <summary>
    /// Local ports the sign-in may come back to. Each one is listed exactly in the Supabase redirect allow list
    /// (see SETUP.md); a wildcard port pattern there could also match addresses that lead off this PC.
    /// </summary>
    internal static readonly int[] CallbackPorts = [53682, 53683, 53684, 53685, 53686];

    private static TcpListener StartListener(out int port)
    {
        foreach (var p in CallbackPorts)
        {
            var listener = new TcpListener(IPAddress.Loopback, p);
            try { listener.Start(); port = p; return listener; }
            catch (SocketException) { }
        }
        throw new CommunityException("Sign-in needs one free local port (53682 to 53686). Close the app using them and try again.");
    }

    private static async Task<string> WaitForCode(TcpListener listener, CancellationToken cancel)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel);
            using var stream = client.GetStream();
            using var read = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            read.CancelAfter(TimeSpan.FromSeconds(5));
            string? requestLine;
            try
            {
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                requestLine = await reader.ReadLineAsync(read.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { continue; } // a browser pre-connect that never sent anything

            var (path, query) = ParseRequestLine(requestLine);
            if (path != "/callback")
            {
                await Respond(stream, 404, "Not found.");
                continue;
            }
            if (query.TryGetValue("code", out var code) && code.Length > 0)
            {
                await Respond(stream, 200, "Signed in. You can close this tab and go back to Laggy.");
                return code;
            }
            var reason = query.GetValueOrDefault("error_description") ?? query.GetValueOrDefault("error") ?? "no sign-in code";
            await Respond(stream, 400, "Sign-in didn't finish. You can close this tab and try again in Laggy.");
            throw new CommunityException("Discord sign-in didn't finish: " + reason);
        }
    }

    /// <summary>"GET /callback?code=abc HTTP/1.1" becomes ("/callback", {code: abc}).</summary>
    internal static (string Path, Dictionary<string, string> Query) ParseRequestLine(string? line)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = (line ?? "").Split(' ');
        if (parts.Length < 2 || parts[0] != "GET") return ("", query);
        var target = parts[1];
        int q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        if (q >= 0)
            foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
                var value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                query.TryAdd(key, value);
            }
        return (path, query);
    }

    private static async Task Respond(NetworkStream stream, int status, string message)
    {
        var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Laggy</title></head>" +
                   "<body style=\"background:#1c1c1c;color:#f3f3f3;font:16px 'Segoe UI',sans-serif;display:grid;place-items:center;height:90vh\">" +
                   "<p>" + WebUtility.HtmlEncode(message) + "</p></body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        var head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : status == 404 ? "Not Found" : "Bad Request")}\r\n" +
                   $"Content-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(bytes);
        }
        catch (IOException) { }
    }

    /// <summary>
    /// Opens a web page through explorer.exe, so the browser starts as the signed-in user and not as administrator
    /// (Laggy itself always runs elevated). Only http and https addresses.
    /// </summary>
    public static void OpenInBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + uri.AbsoluteUri.Replace("\"", "%22") + "\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { Log.Write("Community: couldn't open the browser: " + ex.Message); }
    }

    public async Task SignOut()
    {
        var token = _access;
        SignOutLocal();
        if (token == null || !CommunityConfig.Ready) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{CommunityConfig.Url}/auth/v1/logout");
            request.Headers.Add("apikey", CommunityConfig.AnonKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var _ = await _http.SendAsync(request);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
    }

    private void SignOutLocal()
    {
        _signOuts++;
        _refresh = null;
        _access = null;
        User = null;
        try { File.Delete(SessionFile); } catch { }
    }

    /// <summary>A valid access token, refreshed when it is about to expire; null when signed out.</summary>
    private async Task<string?> AccessToken()
    {
        if (_refresh == null) return null;
        if (_access != null && _accessExpires > DateTimeOffset.UtcNow.AddMinutes(1)) return _access;
        await _tokenGate.WaitAsync();
        try
        {
            if (_refresh == null) return null;
            if (_access != null && _accessExpires > DateTimeOffset.UtcNow.AddMinutes(1)) return _access;
            try { await Token("refresh_token", new { refresh_token = _refresh }); }
            catch (SessionRejected)
            {
                // The saved sign-in was revoked or expired: back to signed out.
                SignOutLocal();
                return null;
            }
            return _access;
        }
        finally { _tokenGate.Release(); }
    }

    private async Task Token(string grant, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{CommunityConfig.Url}/auth/v1/token?grant_type={grant}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("apikey", CommunityConfig.AnonKey);
        int signOuts = _signOuts;
        string text;
        HttpStatusCode status;
        try
        {
            using var response = await _http.SendAsync(request);
            status = response.StatusCode;
            text = await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CommunityException("Can't reach the community server. Check your internet connection and try again.");
        }
        if (signOuts != _signOuts) throw new CommunityException("Signed out.");
        if ((int)status >= 400)
        {
            Log.Write($"Community: sign-in refused ({(int)status}).");
            // 400/401: the code or refresh token is invalid, so the saved sign-in is over. Anything else is the server's trouble.
            if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                throw new SessionRejected();
            throw new CommunityException($"The community server couldn't sign you in right now ({(int)status}). Try again later.");
        }
        SessionAnswer? session;
        try { session = JsonSerializer.Deserialize<SessionAnswer>(text, Json); }
        catch (JsonException) { session = null; }
        if (session?.AccessToken is not { Length: > 0 } || session.RefreshToken is not { Length: > 0 })
            throw new CommunityException("Discord sign-in was refused. Try signing in again.");
        _access = session.AccessToken;
        _accessExpires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, session.ExpiresIn));
        _refresh = session.RefreshToken; // Supabase rotates refresh tokens: keep the newest.
        SaveRefreshToken(_refresh);
    }

    /// <summary>The server refused the code or refresh token itself (not an outage).</summary>
    private sealed class SessionRejected() : CommunityException("Discord sign-in was refused. Try signing in again.");

    private sealed record SessionAnswer
    {
        public string? AccessToken { get; init; }
        public string? RefreshToken { get; init; }
        public int ExpiresIn { get; init; }
    }

    // ---------------------------------------------------------------- saved sign-in (DPAPI, current Windows user)

    // Computed on each use, not a static field: Shared (above) reads the saved sign-in before the fields down here are set,
    // so a field was still null then and every restart signed the user out.
    private static byte[] Entropy => Encoding.UTF8.GetBytes(Edition.AppId + ".community");

    private static string? LoadRefreshToken()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(SessionFile), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            Log.Write("Community: saved sign-in unreadable, signed out: " + ex.Message);
            return null;
        }
    }

    private static void SaveRefreshToken(string token)
    {
        try { File.WriteAllBytes(SessionFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) { Log.Write("Community: couldn't save the sign-in: " + ex.Message); }
    }
}

/// <summary>PKCE (RFC 7636): proves the app that started sign-in is the one finishing it.</summary>
internal static class Pkce
{
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
