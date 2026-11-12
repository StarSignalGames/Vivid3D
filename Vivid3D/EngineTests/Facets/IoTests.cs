using System.Security.Cryptography;
using Virtual3D.IO;

namespace EngineTests.Facets;

/// <summary>IO: content encryption, compression and project key storage.</summary>
public static class IoTests
{
    private const string Area = "IO";

    private static byte[] Repetitive(int length)
    {
        const string pattern = "engine content block ";
        var data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)pattern[i % pattern.Length];
        return data;
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Encrypt and Decrypt round-trip a payload", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            byte[] plain = RandomNumberGenerator.GetBytes(4096);
            var payload = ContentEncryption.Encrypt(plain, "textures/rock.png", key);
            byte[] back = ContentEncryption.Decrypt(payload.Ciphertext, payload.Nonce, payload.Tag, "textures/rock.png", key);
            Check.SequenceEqual(plain, back, "decrypted payload");
        });

        Catalog.Add(compliance, Area, "Ciphertext differs from plaintext", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            byte[] plain = Repetitive(512);
            var payload = ContentEncryption.Encrypt(plain, "scripts/a.lua", key);
            Check.That(!payload.Ciphertext.AsSpan().SequenceEqual(plain), "ciphertext is not the plaintext");
        });

        Catalog.Add(compliance, Area, "Project keys have the engine key size", () =>
        {
            Check.Equal(ContentEncryption.KeySize, ContentKeyStore.GenerateProjectKey().Length, "generated key length");
            Check.Equal(ContentEncryption.KeySize, ContentKeyStore.GetEngineKey().Length, "engine key length");
        });

        Catalog.Add(compliance, Area, "Compression round-trips and skips incompressible data", () =>
        {
            byte[] text = Repetitive(64 * 1024);
            byte[] packed = ContentEncryption.CompressIfBeneficial(text, ".txt", out bool compressed);
            Check.That(compressed, "repetitive text compresses");
            Check.That(packed.Length < text.Length, "compressed output is smaller");
            byte[] back = ContentEncryption.DecompressIfNeeded(packed, compressed, text.Length);
            Check.SequenceEqual(text, back, "decompressed text");

            byte[] noise = RandomNumberGenerator.GetBytes(4096);
            ContentEncryption.CompressIfBeneficial(noise, ".png", out bool noiseCompressed);
            Check.That(!noiseCompressed, "random data is stored uncompressed");
        });

        Catalog.Add(integrity, Area, "Tampered ciphertext is rejected", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            var payload = ContentEncryption.Encrypt(Repetitive(256), "a.bin", key);
            byte[] tampered = (byte[])payload.Ciphertext.Clone();
            tampered[10] ^= 0x01;
            bool rejected = false;
            try { ContentEncryption.Decrypt(tampered, payload.Nonce, payload.Tag, "a.bin", key); }
            catch (CryptographicException) { rejected = true; }
            Check.That(rejected, "flipped bit must fail authentication");
        });

        Catalog.Add(integrity, Area, "A different file path cannot decrypt the payload", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            var payload = ContentEncryption.Encrypt(Repetitive(256), "a.bin", key);
            bool rejected = false;
            try { ContentEncryption.Decrypt(payload.Ciphertext, payload.Nonce, payload.Tag, "b.bin", key); }
            catch (CryptographicException) { rejected = true; }
            Check.That(rejected, "per-file keys must not decrypt another path");
        });

        Catalog.Add(integrity, Area, "File key derivation is deterministic", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            byte[] a = ContentEncryption.DeriveFileKey(key, "maps/level1.map");
            byte[] b = ContentEncryption.DeriveFileKey(key, "maps/level1.map");
            Check.SequenceEqual(a, b, "same inputs give the same key");
            Check.Equal(ContentEncryption.KeySize, a.Length, "derived key length");
        });

        Catalog.Add(integrity, Area, "Project key file round-trips through disk", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), $"enginetests_keys_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                byte[] key = ContentKeyStore.GenerateProjectKey();
                ContentKeyStore.WriteProjectContentKeyFile(dir, key);
                string file = Directory.GetFiles(dir).Single();
                Check.That(ContentKeyStore.TryLoadProjectContentKeyFile(file, out byte[]? loaded), "key file loads");
                Check.SequenceEqual(key, loaded!, "loaded key");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });

        Catalog.Add(benchmarks, Area, "Encrypt and decrypt 64 KiB", () =>
        {
            byte[] key = ContentKeyStore.GenerateProjectKey();
            byte[] plain = RandomNumberGenerator.GetBytes(64 * 1024);
            Bench.Measure("IO.Encrypt+Decrypt.64KiB", 200, () =>
            {
                var p = ContentEncryption.Encrypt(plain, "bench.bin", key);
                ContentEncryption.Decrypt(p.Ciphertext, p.Nonce, p.Tag, "bench.bin", key);
            }, batches: 9);
        });
    }
}
