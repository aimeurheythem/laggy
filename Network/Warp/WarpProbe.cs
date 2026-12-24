using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Laggy.Net;

/// <summary>
/// Picks the fastest Cloudflare WARP entry for the tunnel. It sends a real WireGuard handshake initiation to each
/// candidate IP:port and times the handshake response, so the measurement is over the actual WireGuard path and,
/// unlike ICMP ping, reflects the port (this line's latency to Cloudflare depends on the entry port). It never
/// completes or decrypts the handshake; a type-2 reply means reachable and its round trip is the latency.
/// Run with the tunnel down (at connect time) so the probe measures the direct path, not a path through the tunnel.
/// </summary>
internal static class WarpProbe
{
    private static readonly byte[] Construction = Encoding.ASCII.GetBytes("Noise_IKpsk2_25519_ChaChaPoly_BLAKE2s");
    private static readonly byte[] Identifier = Encoding.ASCII.GetBytes("WireGuard v1 zx2c4 Jason@zx2c4.com");
    private static readonly byte[] LabelMac1 = Encoding.ASCII.GetBytes("mac1----");
    private static readonly SecureRandom Rng = new();

    // Cloudflare WARP endpoint UDP ports (reg response endpoint.ports plus other documented WARP ports), verified 2026-12-23.
    private static readonly int[] Ports = { 2408, 500, 1701, 4500, 1070, 928 };

    // Cloudflare WARP entry IPs across both documented anycast blocks (162.159.192-204.x and 188.114.96-99.x).
    // Different anycast IPs can land on different Cloudflare PoPs, so probing a spread finds the closest entry,
    // not just the one the account was assigned. These are Cloudflare's published WARP endpoints (verified).
    private static readonly string[] EntryPool =
    {
        "162.159.192.1", "162.159.192.9", "162.159.193.1", "162.159.193.10",
        "162.159.195.1", "162.159.195.9", "162.159.204.1",
        "188.114.96.191", "188.114.96.224", "188.114.97.191", "188.114.97.224",
        "188.114.98.224", "188.114.99.224",
    };

    /// <summary>
    /// The fastest "ip:port" among Cloudflare's WARP entries for this account, or null to use the default endpoint
    /// (no reply, a lookup failure, or any error — probing never blocks the tunnel).
    /// </summary>
    public static string? FastestEndpoint(WarpAccount account, int probesPer = 3, int timeoutMs = 500)
    {
        try
        {
            byte[] sPriv = Convert.FromBase64String(account.PrivateKey);
            byte[] sPub = Convert.FromBase64String(account.PublicKey);
            byte[] peer = Convert.FromBase64String(account.PeerPublicKey);

            var candidates = new List<IPEndPoint>();
            foreach (string ip in CandidateIps(account))
                if (IPAddress.TryParse(ip, out var addr))
                    foreach (int port in Ports)
                        candidates.Add(new IPEndPoint(addr, port));

            // Probe every entry:port in parallel (handshakes are independent) so the wide sweep stays a few seconds.
            var gate = new object();
            string? best = null;
            double bestRtt = double.MaxValue;
            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = 32 }, ep =>
            {
                double min = double.MaxValue;
                for (int i = 0; i < probesPer; i++)
                {
                    double? rtt = ProbeOnce(BuildInit(sPriv, sPub, peer), ep, timeoutMs);
                    if (rtt is double r && r < min) min = r;
                }
                if (min == double.MaxValue) return; // no reply from this entry
                lock (gate)
                {
                    if (min < bestRtt)
                    {
                        bestRtt = min;
                        best = $"{ep.Address}:{ep.Port}";
                    }
                }
            });
            if (best != null)
                Log.Write($"WARP probe: fastest of {candidates.Count} entries is {best} at {bestRtt:F1} ms");
            return best;
        }
        catch (Exception ex)
        {
            Log.Write("WARP probe failed, using default endpoint: " + ex.Message);
            return null;
        }
    }

    /// <summary>Cloudflare entry IPs to try: the account's assigned v4 entry plus the current A records of the endpoint host.</summary>
    private static List<string> CandidateIps(WarpAccount account)
    {
        var set = new HashSet<string>();
        if (account.V4Entry is string v4 && v4.IndexOf(':') is int c && c > 0)
            set.Add(v4[..c]);
        try
        {
            string host = account.EndpointHost.Split(':')[0];
            foreach (var a in Dns.GetHostAddresses(host))
                if (a.AddressFamily == AddressFamily.InterNetwork)
                    set.Add(a.ToString());
        }
        catch { /* DNS down: fall back to whatever the account gave. */ }
        foreach (string ip in EntryPool) set.Add(ip); // cast a wide net across Cloudflare's PoPs
        return set.ToList();
    }

    private static double? ProbeOnce(byte[] init, IPEndPoint ep, int timeoutMs)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = timeoutMs };
        try
        {
            var sw = Stopwatch.StartNew();
            s.SendTo(init, ep);
            var buf = new byte[256];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n = s.ReceiveFrom(buf, ref from);
            if (n > 0 && buf[0] == 2) // WireGuard handshake response
                return sw.Elapsed.TotalMilliseconds;
        }
        catch (SocketException) { /* timeout or unreachable */ }
        return null;
    }

    /// <summary>A WireGuard handshake-initiation message (148 bytes) for this account. Internal so a test can check its shape.</summary>
    internal static byte[] BuildInit(byte[] sPriv, byte[] sPub, byte[] peerPub)
    {
        byte[] ci = Hash(Construction);
        byte[] hi = Hash(ci, Identifier);
        hi = Hash(hi, peerPub);

        var eg = new X25519KeyPairGenerator();
        eg.Init(new X25519KeyGenerationParameters(Rng));
        var ekp = eg.GenerateKeyPair();
        byte[] ePriv = ((X25519PrivateKeyParameters)ekp.Private).GetEncoded();
        byte[] ePub = ((X25519PublicKeyParameters)ekp.Public).GetEncoded();

        ci = Kdf1(ci, ePub);
        hi = Hash(hi, ePub);
        (ci, byte[] k1) = Kdf2(ci, Agree(ePriv, peerPub));
        byte[] encStatic = Aead(k1, sPub, hi);
        hi = Hash(hi, encStatic);
        (ci, byte[] k2) = Kdf2(ci, Agree(sPriv, peerPub));
        byte[] encTimestamp = Aead(k2, Tai64N(), hi);
        hi = Hash(hi, encTimestamp);

        byte[] sender = new byte[4];
        Rng.NextBytes(sender);
        byte[] msg = Cat(new byte[] { 1, 0, 0, 0 }, sender, ePub, encStatic, encTimestamp);
        byte[] mac1 = Mac16(Hash(LabelMac1, peerPub), msg);
        return Cat(msg, mac1, new byte[16]); // mac2 is zero (no cookie)
    }

    // --- Noise / WireGuard primitives (BLAKE2s, HMAC-BLAKE2s KDF, ChaCha20-Poly1305, X25519). ---

    private static byte[] Hash(params byte[][] parts)
    {
        var d = new Blake2sDigest(256);
        foreach (var p in parts) d.BlockUpdate(p, 0, p.Length);
        var o = new byte[32];
        d.DoFinal(o, 0);
        return o;
    }

    private static byte[] Mac16(byte[] key, byte[] data)
    {
        var d = new Blake2sDigest(key, 16, null, null);
        d.BlockUpdate(data, 0, data.Length);
        var o = new byte[16];
        d.DoFinal(o, 0);
        return o;
    }

    private static byte[] Hmac(byte[] key, byte[] msg)
    {
        var m = new HMac(new Blake2sDigest(256));
        m.Init(new KeyParameter(key));
        m.BlockUpdate(msg, 0, msg.Length);
        var o = new byte[32];
        m.DoFinal(o, 0);
        return o;
    }

    private static byte[] Kdf1(byte[] key, byte[] input) => Hmac(Hmac(key, input), new byte[] { 1 });

    private static (byte[], byte[]) Kdf2(byte[] key, byte[] input)
    {
        byte[] t0 = Hmac(key, input);
        byte[] t1 = Hmac(t0, new byte[] { 1 });
        byte[] t2 = Hmac(t0, Cat(t1, new byte[] { 2 }));
        return (t1, t2);
    }

    private static byte[] Aead(byte[] key, byte[] plaintext, byte[] ad)
    {
        var c = new ChaCha20Poly1305();
        c.Init(true, new AeadParameters(new KeyParameter(key), 128, new byte[12], ad)); // nonce = counter 0
        var o = new byte[c.GetOutputSize(plaintext.Length)];
        int n = c.ProcessBytes(plaintext, 0, plaintext.Length, o, 0);
        c.DoFinal(o, n);
        return o;
    }

    private static byte[] Agree(byte[] priv, byte[] pub)
    {
        var a = new X25519Agreement();
        a.Init(new X25519PrivateKeyParameters(priv));
        var o = new byte[a.AgreementSize];
        a.CalculateAgreement(new X25519PublicKeyParameters(pub), o, 0);
        return o;
    }

    private static byte[] Tai64N()
    {
        double u = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
        long secs = 0x400000000000000aL + (long)u;
        uint nanos = (uint)((u - Math.Floor(u)) * 1e9);
        var b = new byte[12];
        BinaryPrimitives.WriteInt64BigEndian(b, secs);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), nanos);
        return b;
    }

    private static byte[] Cat(params byte[][] parts)
    {
        var ms = new MemoryStream();
        foreach (var p in parts) ms.Write(p);
        return ms.ToArray();
    }
}
