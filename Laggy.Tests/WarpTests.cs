using Laggy.Net;

namespace Laggy.Tests;

public class WarpTests
{
    [Fact]
    public void RegBody_keeps_plus_literal_so_Cloudflare_accepts_it()
    {
        // Cloudflare's WARP reg API 400s ("Invalid registration request") when '+' is escaped as \u002B.
        // A base64 WireGuard key routinely contains '+', so the body must keep it literal.
        string body = WarpAccount.RegBody("SYJRFtxBzq5wFok+5uuMbxAjbpJVoQaabUHhl4PBrh8=");
        Assert.Contains("\"key\":\"SYJRFtxBzq5wFok+5uuMbxAjbpJVoQaabUHhl4PBrh8=\"", body);
        Assert.DoesNotContain("\\u002B", body);
    }

    [Fact]
    public void BuildInit_is_a_148_byte_type1_handshake()
    {
        var rng = new Random(1);
        byte[] priv = new byte[32], pub = new byte[32], peer = new byte[32];
        rng.NextBytes(priv); rng.NextBytes(pub); rng.NextBytes(peer);

        byte[] msg = WarpProbe.BuildInit(priv, pub, peer);

        Assert.Equal(148, msg.Length);           // WireGuard MessageInitiation size
        Assert.Equal(1, msg[0]);                  // type = handshake initiation
        Assert.Equal(new byte[16], msg[^16..]);   // mac2 is zero (no cookie)
    }
}
