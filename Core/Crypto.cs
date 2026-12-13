using System;
using System.Security.Cryptography;
using System.Text;

namespace PhoneSync.Core
{
    /// <summary>Crypto helpers that match the phone side (mobile\src\...\Crypto.java).</summary>
    internal static class Crypto
    {
        public static byte[] Raw(ECParameters p)
        {
            var r = new byte[65];
            r[0] = 4;
            Buffer.BlockCopy(p.Q.X, 0, r, 1 + 32 - p.Q.X.Length, p.Q.X.Length);
            Buffer.BlockCopy(p.Q.Y, 0, r, 33 + 32 - p.Q.Y.Length, p.Q.Y.Length);
            return r;
        }

        public static ECParameters Params(byte[] raw)
        {
            if (raw == null || raw.Length != 65 || raw[0] != 4) throw new CryptographicException("bad public key");
            return new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = raw.AsSpan(1, 32).ToArray(), Y = raw.AsSpan(33, 32).ToArray() }
            };
        }

        public static bool Verify(byte[] pubRaw, byte[] data, byte[] sig)
        {
            try
            {
                using var k = ECDsa.Create(Params(pubRaw));
                return k.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            }
            catch { return false; }
        }

        public static byte[] Sha256(params byte[][] parts)
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var p in parts) h.AppendData(p);
            return h.GetHashAndReset();
        }

        public static byte[] Hmac(byte[] key, params byte[][] parts)
        {
            using var h = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            foreach (var p in parts) h.AppendData(p);
            return h.GetHashAndReset();
        }

        public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        public static string Sas(byte[] npc, byte[] nphone, byte[] transcript)
        {
            var h = Sha256(Utf8("PhoneSync-SAS"), npc, nphone, transcript);
            long v = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
            return (v % 1000000L).ToString("D6");
        }

        public static string Fingerprint(byte[] pubRaw)
        {
            var h = Sha256(pubRaw);
            return $"{h[0]:X2}:{h[1]:X2}:{h[2]:X2}:{h[3]:X2}";
        }
    }

    /// <summary>
    /// The PC's long-term identity key. Kept in the Windows user key store (CNG),
    /// marked non-exportable, so it is never written to a plain file.
    /// </summary>
    internal sealed class Identity
    {
        private const string KeyName = "PhoneSync-Identity-v1";
        private static Identity _instance;
        private readonly ECDsaCng _key;
        public byte[] PubRaw { get; }

        private Identity(ECDsaCng k)
        {
            _key = k;
            PubRaw = Crypto.Raw(k.ExportParameters(false));
        }

        public static Identity Get()
        {
            if (_instance != null) return _instance;
            CngKey k;
            if (CngKey.Exists(KeyName))
                k = CngKey.Open(KeyName);
            else
                k = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters
                {
                    ExportPolicy = CngExportPolicies.None,
                    KeyCreationOptions = CngKeyCreationOptions.None,
                });
            _instance = new Identity(new ECDsaCng(k));
            return _instance;
        }

        public byte[] Sign(byte[] data) =>
            _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }
}
