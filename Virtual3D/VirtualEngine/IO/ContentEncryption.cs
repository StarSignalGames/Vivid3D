using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Virtual3D.IO
{
    public static class ContentEncryption
    {
        public const int KeySize = 32;
        public const int NonceSize = 12;
        public const int TagSize = 16;

        public const byte FlagCompressed = 1;
        public const byte FlagEncrypted = 2;

        public const int YpakVersionPlain = 2;
        public const int YpakVersionEncrypted = 3;

        public readonly struct EncryptedPayload
        {
            public EncryptedPayload(byte[] ciphertext, byte[] nonce, byte[] tag)
            {
                Ciphertext = ciphertext;
                Nonce = nonce;
                Tag = tag;
            }

            public byte[] Ciphertext { get; }
            public byte[] Nonce { get; }
            public byte[] Tag { get; }
        }

        public static byte[] DeriveFileKey(byte[] masterKey, string relativePath)
        {
            string normalized = relativePath.Replace('\\', '/');
            byte[] info = Encoding.UTF8.GetBytes("YPAK-v1:" + normalized);
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, KeySize, info);
        }

        public static EncryptedPayload Encrypt(byte[] plaintext, string relativePath, byte[] masterKey)
        {
            byte[] fileKey = DeriveFileKey(masterKey, relativePath);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[TagSize];

            using var aes = new AesGcm(fileKey, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
            return new EncryptedPayload(ciphertext, nonce, tag);
        }

        public static byte[] Decrypt(byte[] ciphertext, byte[] nonce, byte[] tag, string relativePath, byte[] masterKey)
        {
            byte[] fileKey = DeriveFileKey(masterKey, relativePath);
            byte[] plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(fileKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
            return plaintext;
        }

        public static byte[]? TryDecryptEntry(
            byte[] ciphertext,
            byte[] nonce,
            byte[] tag,
            string relativePath,
            byte[]? masterKey,
            bool isEncrypted)
        {
            if (!isEncrypted)
                return ciphertext;

            if (masterKey == null || masterKey.Length != KeySize)
            {
                Console.WriteLine($"[ContentEncryption] Missing key for encrypted entry: {relativePath}");
                return null;
            }

            try
            {
                return Decrypt(ciphertext, nonce, tag, relativePath, masterKey);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentEncryption] Decrypt failed for {relativePath}: {ex.Message}");
                return null;
            }
        }

        public static byte[] DecompressIfNeeded(byte[] data, bool isCompressed, int originalLength)
        {
            if (!isCompressed)
                return data;

            using var msCompressed = new MemoryStream(data);
            using var zReader = new ZLibStream(msCompressed, CompressionMode.Decompress);
            using var msDecompressed = new MemoryStream();
            zReader.CopyTo(msDecompressed);
            return msDecompressed.ToArray();
        }

        public static byte[] CompressIfBeneficial(byte[] payload, string ext, out bool compressed)
        {
            compressed = false;
            // Already-compressed media — skip zlib. Raw VTEX under a .png/.jpg key must still compress.
            bool looksLikeVtex = payload != null
                && payload.Length >= 4
                && payload[0] == (byte)'V'
                && payload[1] == (byte)'T'
                && payload[2] == (byte)'E'
                && payload[3] == (byte)'X';
            bool skipZlib = !looksLikeVtex
                && (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".mp3" || ext == ".mp4");
            if (skipZlib)
                return payload;

            using var ms = new MemoryStream();
            using (var zWriter = new ZLibStream(ms, CompressionLevel.Optimal))
            {
                zWriter.Write(payload, 0, payload.Length);
            }

            byte[] compressedData = ms.ToArray();
            if (compressedData.Length < payload.Length)
            {
                compressed = true;
                return compressedData;
            }

            return payload;
        }
    }
}
