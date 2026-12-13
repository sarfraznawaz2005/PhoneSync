using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneSync.Core
{
    /// <summary>
    /// Encrypted channel, PC = initiator. Same protocol as mobile\src\...\Chan.java.
    /// </summary>
    internal sealed class Channel : IDisposable
    {
        private const int MaxFrame = 8 * 1024 * 1024;
        private readonly Stream _s;
        private readonly IDisposable _owner;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private AesGcm _in, _out;
        private long _cIn, _cOut;

        public byte[] PeerId { get; private set; }
        public string PeerName { get; private set; } = "Phone";
        public byte[] Transcript { get; private set; }

        public Channel(Stream s, IDisposable owner) { _s = s; _owner = owner; }

        private async Task<byte[]> ReadFrameAsync(CancellationToken ct)
        {
            var len = new byte[4];
            await _s.ReadExactlyAsync(len, ct);
            int n = BinaryPrimitives.ReadInt32BigEndian(len);
            if (n < 0 || n > MaxFrame) throw new IOException("bad frame size");
            var b = new byte[n];
            await _s.ReadExactlyAsync(b, ct);
            return b;
        }

        private async Task WriteFrameAsync(byte[] b, CancellationToken ct)
        {
            var len = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(len, b.Length);
            await _s.WriteAsync(len, ct);
            await _s.WriteAsync(b, ct);
            await _s.FlushAsync(ct);
        }

        public async Task HandshakeAsync(string myName, CancellationToken ct)
        {
            var id = Identity.Get();
            using var eph = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var myE = Crypto.Raw(eph.ExportParameters(false));
            var hi = new JsonObject
            {
                ["t"] = "hi", ["v"] = 1, ["name"] = myName,
                ["id"] = Convert.ToBase64String(id.PubRaw), ["e"] = Convert.ToBase64String(myE)
            };
            await WriteFrameAsync(Encoding.UTF8.GetBytes(hi.ToJsonString()), ct);

            var r = JsonNode.Parse(Encoding.UTF8.GetString(await ReadFrameAsync(ct)))!.AsObject();
            if ((string)r["t"] != "hi" || (int?)r["v"] != 1) throw new IOException("bad hello from phone");
            PeerId = Convert.FromBase64String((string)r["id"]);
            var peerE = Convert.FromBase64String((string)r["e"]);
            PeerName = (string)r["name"] ?? "Phone";
            Transcript = Crypto.Sha256(Crypto.Utf8("PhoneSync/1"), myE, peerE, id.PubRaw, PeerId);
            if (!Crypto.Verify(PeerId, Cat(Crypto.Utf8("P"), Transcript), Convert.FromBase64String((string)r["sig"])))
                throw new IOException("phone signature check failed");

            var auth = new JsonObject { ["t"] = "auth", ["sig"] = Convert.ToBase64String(id.Sign(Cat(Crypto.Utf8("C"), Transcript))) };
            await WriteFrameAsync(Encoding.UTF8.GetBytes(auth.ToJsonString()), ct);

            using var peer = ECDiffieHellman.Create(Crypto.Params(peerE));
            var z = eph.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);
            _out = new AesGcm(Crypto.Hmac(z, Transcript, Crypto.Utf8("c2p")), 16);
            _in = new AesGcm(Crypto.Hmac(z, Transcript, Crypto.Utf8("p2c")), 16);
        }

        public async Task SendAsync(JsonObject m, CancellationToken ct = default)
        {
            var plain = Encoding.UTF8.GetBytes(m.ToJsonString());
            await _writeLock.WaitAsync(ct);
            try
            {
                var outBuf = new byte[plain.Length + 16];
                _out.Encrypt(Nonce(_cOut++), plain, outBuf.AsSpan(0, plain.Length), outBuf.AsSpan(plain.Length, 16));
                await WriteFrameAsync(outBuf, ct);
            }
            finally { _writeLock.Release(); }
        }

        public async Task<JsonObject> ReceiveAsync(CancellationToken ct)
        {
            var f = await ReadFrameAsync(ct);
            if (f.Length < 16) throw new IOException("short frame");
            var plain = new byte[f.Length - 16];
            _in.Decrypt(Nonce(_cIn++), f.AsSpan(0, plain.Length), f.AsSpan(plain.Length, 16), plain);
            return JsonNode.Parse(Encoding.UTF8.GetString(plain))!.AsObject();
        }

        private static byte[] Nonce(long ctr)
        {
            var n = new byte[12];
            BinaryPrimitives.WriteInt64BigEndian(n.AsSpan(4), ctr);
            return n;
        }

        private static byte[] Cat(params byte[][] parts)
        {
            int n = 0;
            foreach (var p in parts) n += p.Length;
            var r = new byte[n];
            int o = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, r, o, p.Length); o += p.Length; }
            return r;
        }

        public void Dispose()
        {
            try { _owner?.Dispose(); } catch { }
            try { _s.Dispose(); } catch { }
            _in?.Dispose();
            _out?.Dispose();
        }
    }
}
