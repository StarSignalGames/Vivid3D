namespace Virtual3D.IO
{
    /// <summary>Options for YPAK content packing.</summary>
    public sealed class ContentPackOptions
    {
        public bool Encrypt { get; init; }
        public byte[]? EncryptionKey { get; init; }

        public static ContentPackOptions Plaintext => new();

        public static ContentPackOptions Encrypted(byte[] key) => new()
        {
            Encrypt = true,
            EncryptionKey = key,
        };

        public static ContentPackOptions EngineDefault => Encrypted(ContentKeyStore.GetEngineKey());
    }
}
