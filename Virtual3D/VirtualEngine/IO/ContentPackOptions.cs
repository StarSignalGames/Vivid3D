namespace Virtual3D.IO
{
    /// <summary>Options for YPAK content packing.</summary>
    public sealed class ContentPackOptions
    {
        /// <summary>When true, zlib-compress entries that benefit from it (skips already-compressed media).</summary>
        public bool Compress { get; init; } = true;

        public bool Encrypt { get; init; }
        public byte[]? EncryptionKey { get; init; }

        public static ContentPackOptions Plaintext => new() { Compress = true, Encrypt = false };

        public static ContentPackOptions Encrypted(byte[] key) => new()
        {
            Compress = true,
            Encrypt = true,
            EncryptionKey = key,
        };

        public static ContentPackOptions Create(bool compress, bool encrypt, byte[]? encryptionKey = null) => new()
        {
            Compress = compress,
            Encrypt = encrypt,
            EncryptionKey = encrypt ? encryptionKey : null,
        };

        public static ContentPackOptions EngineDefault => Encrypted(ContentKeyStore.GetEngineKey());
    }
}
