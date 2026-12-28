using System;
using System.IO;
using System.Net;

using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    internal static class PortalTransport {
        internal static byte[] ParsePairCode(string code)
        {
            if (code == null || !code.Trim().StartsWith("P1.", StringComparison.Ordinal)) throw new ArgumentException("配对码格式无效，请重新配对。");
            byte[] bytes;
            try { bytes = Crypto.FromBase64Url(code.Trim().Substring(3)); }
            catch { throw new ArgumentException("配对码格式无效。"); }
            if (bytes.Length != 32) throw new ArgumentException("配对码必须包含 256 位随机密钥。");
            return bytes;
        }
    }

    internal sealed class SecureSession : IDisposable
    {
        internal const int MaxPlaintext = 768 * 1024;
        internal const int MaxWire = 1024 * 1024;
        private readonly byte[] secret;
        private readonly byte side;
        private ECDiffieHellmanCng ecdh;
        internal readonly byte[] Hello;
        internal byte[] TranscriptHash { get; private set; }
        private byte[] sessionId, sendEnc, recvEnc, sendMac, recvMac;
        private ulong sendSeq, recvSeq;
        internal SecureSession(byte[] pairingSecret, byte role)
        {
            if (pairingSecret.Length != 32 || role > 1) throw new ArgumentException();
            secret = (byte[])pairingSecret.Clone(); side = role;
            ecdh = new ECDiffieHellmanCng(256); ecdh.KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash; ecdh.HashAlgorithm = CngAlgorithm.Sha256;
            byte[] publicKey = ecdh.Key.Export(CngKeyBlobFormat.EccPublicBlob);
            if (publicKey.Length != 72) throw new CryptographicException("Unexpected curve.");
            byte[] body = Crypto.Join(Encoding.ASCII.GetBytes("PTL1"), new byte[] { 1, side }, Crypto.Random(32), publicKey);
            Hello = Crypto.Join(body, Crypto.Hmac(secret, Crypto.Join(Encoding.ASCII.GetBytes("portal-hello-v1"), body)));
        }
        internal static bool IsHello(byte[] b) { return b.Length >= 5 && b[0] == 80 && b[1] == 84 && b[2] == 76 && b[3] == 49 && b[4] == 1; }
        internal void AcceptHello(byte[] peer)
        {
            if (sendEnc != null || peer.Length != 142 || !IsHello(peer) || peer[5] != (1 - side)) throw new CryptographicException("Invalid peer hello.");
            byte[] body = Crypto.Slice(peer, 0, 110);
            if (!Crypto.Equal(Crypto.Slice(peer, 110, 32), Crypto.Hmac(secret, Crypto.Join(Encoding.ASCII.GetBytes("portal-hello-v1"), body)))) throw new CryptographicException("Pairing authentication failed.");
            byte[] ordered = side == 0 ? Crypto.Join(Hello, peer) : Crypto.Join(peer, Hello);
            TranscriptHash = Crypto.Sha(Crypto.Join(Encoding.ASCII.GetBytes("portal-transcript-v1"), ordered));
            sessionId = Crypto.Slice(TranscriptHash, 0, 16);
            byte[] shared;
            using (CngKey pub = CngKey.Import(Crypto.Slice(peer, 38, 72), CngKeyBlobFormat.EccPublicBlob)) shared = ecdh.DeriveKeyMaterial(pub);
            byte[] prk = Crypto.Hmac(TranscriptHash, shared);
            Array.Clear(shared, 0, shared.Length); ecdh.Dispose(); ecdh = null;
            sendEnc = Crypto.Expand(prk, side == 0 ? "portal-a-b-enc-v1" : "portal-b-a-enc-v1");
            recvEnc = Crypto.Expand(prk, side == 0 ? "portal-b-a-enc-v1" : "portal-a-b-enc-v1");
            sendMac = Crypto.Expand(prk, side == 0 ? "portal-a-b-mac-v1" : "portal-b-a-mac-v1");
            recvMac = Crypto.Expand(prk, side == 0 ? "portal-b-a-mac-v1" : "portal-a-b-mac-v1");
            Array.Clear(prk, 0, prk.Length);
        }
        internal byte[] Encrypt(byte[] plaintext, bool confirmation)
        {
            if (sendEnc == null || plaintext.Length > MaxPlaintext || sendSeq == UInt64.MaxValue) throw new CryptographicException("Invalid encryption state.");
            byte[] iv = Crypto.Random(16); byte[] ciphertext;
            using (Aes aes = Aes.Create())
            {
                aes.Key = sendEnc; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform encrypt = aes.CreateEncryptor()) { byte[] data = Crypto.Join(new byte[] { confirmation ? (byte)1 : (byte)2 }, plaintext); ciphertext = encrypt.TransformFinalBlock(data, 0, data.Length); }
            }
            byte[] body = Crypto.Join(Encoding.ASCII.GetBytes("PTL1"), new byte[] { 2, side }, sessionId, BitConverter.GetBytes(++sendSeq), iv, ciphertext);
            return Crypto.Join(body, Crypto.Hmac(sendMac, body));
        }
        internal byte[] Decrypt(byte[] packet, out bool confirmation)
        {
            confirmation = false;
            if (recvEnc == null || packet.Length < 94 || packet.Length > MaxWire || packet[0] != 80 || packet[1] != 84 || packet[2] != 76 || packet[3] != 49 || packet[4] != 2 || packet[5] != (1 - side)) throw new CryptographicException("Invalid encrypted packet.");
            int cipherLen = packet.Length - 78;
            if (cipherLen % 16 != 0) throw new CryptographicException("Invalid ciphertext length.");
            byte[] body = Crypto.Slice(packet, 0, packet.Length - 32);
            if (!Crypto.Equal(Crypto.Slice(packet, packet.Length - 32, 32), Crypto.Hmac(recvMac, body))) throw new CryptographicException("Message authentication failed.");
            if (!Crypto.Equal(Crypto.Slice(packet, 6, 16), sessionId) || recvSeq == UInt64.MaxValue || BitConverter.ToUInt64(packet, 22) != recvSeq + 1) throw new CryptographicException("Replay or session mismatch.");
            byte[] clear;
            using (Aes aes = Aes.Create())
            {
                aes.Key = recvEnc; aes.IV = Crypto.Slice(packet, 30, 16); aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform decrypt = aes.CreateDecryptor()) clear = decrypt.TransformFinalBlock(packet, 46, cipherLen);
            }
            if (clear.Length < 1 || clear.Length > MaxPlaintext + 1 || (clear[0] != 1 && clear[0] != 2)) throw new CryptographicException("Invalid plaintext.");
            ++recvSeq; confirmation = clear[0] == 1; return Crypto.Slice(clear, 1, clear.Length - 1);
        }
        public void Dispose()
        {
            if (ecdh != null) { ecdh.Dispose(); ecdh = null; }
            foreach (byte[] b in new byte[][] { secret, sendEnc, recvEnc, sendMac, recvMac }) if (b != null) Array.Clear(b, 0, b.Length);
        }
    }
    internal static class Crypto
    {
        internal static byte[] Random(int n) { byte[] b = new byte[n]; using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(b); return b; }
        internal static byte[] Sha(byte[] b) { using (SHA256 h = SHA256.Create()) return h.ComputeHash(b); }
        internal static byte[] Hmac(byte[] k, byte[] b) { using (HMACSHA256 h = new HMACSHA256(k)) return h.ComputeHash(b); }
        internal static byte[] Expand(byte[] prk, string info) { return Hmac(prk, Join(Encoding.ASCII.GetBytes(info), new byte[] { 1 })); }
        internal static bool Equal(byte[] a, byte[] b) { if (a == null || b == null || a.Length != b.Length) return false; int diff = 0; for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i]; return diff == 0; }
        internal static byte[] Slice(byte[] b, int start, int count) { byte[] result = new byte[count]; Buffer.BlockCopy(b, start, result, 0, count); return result; }
        internal static byte[] Join(params byte[][] arrays) { int len = 0; foreach (byte[] a in arrays) len = checked(len + a.Length); byte[] b = new byte[len]; int pos = 0; foreach (byte[] a in arrays) { Buffer.BlockCopy(a, 0, b, pos, a.Length); pos += a.Length; } return b; }
        internal static string Base64Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        internal static byte[] FromBase64Url(string text) { string s = text.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '=')); }
    }
}

