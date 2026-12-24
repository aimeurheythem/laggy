using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Laggy.Net;

/// <summary>
/// A free Cloudflare WARP account Laggy registers for itself, so its tunnel needs no Cloudflare app on the PC.
/// Same request the open wgcf tool sends (POST /v0a2158/reg with a WireGuard public key); nothing personal is sent,
/// only a freshly generated key and generic device fields. The private key never leaves this machine.
/// </summary>
public sealed record WarpAccount(
    string PrivateKey, string PublicKey, string PeerPublicKey,
    string EndpointHost, string? V4Entry, string AddressV4, string AddressV6)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    // Cloudflare's reg API rejects a body where '+' is escaped as \u002B (the base64 key and the tos offset both contain '+'),
    // so the body must keep '+' literal. The default System.Text.Json encoder escapes it; the relaxed one does not.
    private static readonly JsonSerializerOptions RegJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string FilePath => Path.Combine(NetPaths.Warp, "account.json");

    /// <summary>The registration request body for a public key. Internal so a test can assert '+' is not escaped.</summary>
    internal static string RegBody(string publicKey) =>
        JsonSerializer.Serialize(new
        {
            key = publicKey,
            install_id = "",
            fcm_token = "",
            tos = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"),
            model = "PC",
            serial_number = "",
            locale = "en_US",
        }, RegJson);

    /// <summary>The account registered earlier, or null when there is none yet.</summary>
    public static WarpAccount? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<WarpAccount>(File.ReadAllText(FilePath)) : null; }
        catch { return null; }
    }

    public void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(this));

    /// <summary>Generates a WireGuard key, registers a fresh free WARP account, and returns it (not yet saved).</summary>
    public static WarpAccount Register()
    {
        var gen = new X25519KeyPairGenerator();
        gen.Init(new X25519KeyGenerationParameters(new SecureRandom()));
        var kp = gen.GenerateKeyPair();
        string priv = Convert.ToBase64String(((X25519PrivateKeyParameters)kp.Private).GetEncoded());
        string pub = Convert.ToBase64String(((X25519PublicKeyParameters)kp.Public).GetEncoded());

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.cloudflareclient.com/v0a2158/reg")
        {
            Content = new StringContent(RegBody(pub), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.11-2223");
        req.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");

        using var resp = Http.Send(req);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(resp.Content.ReadAsStream());
        var cfg = doc.RootElement.GetProperty("config");
        var peer = cfg.GetProperty("peers")[0];
        var ep = peer.GetProperty("endpoint");
        var addr = cfg.GetProperty("interface").GetProperty("addresses");
        return new WarpAccount(
            priv, pub,
            peer.GetProperty("public_key").GetString()!,
            ep.GetProperty("host").GetString()!,
            ep.TryGetProperty("v4", out var v4) ? v4.GetString() : null,
            addr.GetProperty("v4").GetString()!,
            addr.GetProperty("v6").GetString()!);
    }

    /// <summary>The WireGuard .conf for this account, pointing at <paramref name="endpoint"/> (host:port) or the default.</summary>
    public string Config(string? endpoint = null) =>
        $"""
        [Interface]
        PrivateKey = {PrivateKey}
        Address = {AddressV4}/32, {AddressV6}/128
        DNS = 1.1.1.1
        MTU = 1280

        [Peer]
        PublicKey = {PeerPublicKey}
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = {endpoint ?? EndpointHost}
        """;
}
