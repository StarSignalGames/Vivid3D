using System;
using System.IO;
using System.Text;

namespace Virtual3D.IO
{
    public readonly struct YpakEntry
    {
        public string RelativePath { get; init; }
        public long Offset { get; init; }
        public int SizeOnDisk { get; init; }
        public int OriginalSize { get; init; }
        public byte Flags { get; init; }
        public long LastWriteTime { get; init; }
        public byte[] Nonce { get; init; }
        public byte[] Tag { get; init; }

        public bool IsCompressed => (Flags & ContentEncryption.FlagCompressed) != 0;
        public bool IsEncrypted => (Flags & ContentEncryption.FlagEncrypted) != 0;
    }

    public static class YpakIndexIO
    {
        public static YpakEntry ReadEntry(BinaryReader br, int version)
        {
            string relativePath = br.ReadString();
            long offset = br.ReadInt64();
            int sizeOnDisk = br.ReadInt32();
            int originalSize = br.ReadInt32();

            byte flags;
            long lastWrite = 0;
            byte[] nonce = Array.Empty<byte>();
            byte[] tag = Array.Empty<byte>();

            if (version >= ContentEncryption.YpakVersionEncrypted)
            {
                flags = br.ReadByte();
                lastWrite = br.ReadInt64();
                if ((flags & ContentEncryption.FlagEncrypted) != 0)
                {
                    nonce = br.ReadBytes(ContentEncryption.NonceSize);
                    tag = br.ReadBytes(ContentEncryption.TagSize);
                }
            }
            else
            {
                byte isCompressed = br.ReadByte();
                flags = isCompressed == 1 ? ContentEncryption.FlagCompressed : (byte)0;
                if (version >= 2)
                    lastWrite = br.ReadInt64();
            }

            return new YpakEntry
            {
                RelativePath = relativePath.Replace('\\', '/'),
                Offset = offset,
                SizeOnDisk = sizeOnDisk,
                OriginalSize = originalSize,
                Flags = flags,
                LastWriteTime = lastWrite,
                Nonce = nonce,
                Tag = tag,
            };
        }

        public static void WriteEntry(BinaryWriter writer, YpakEntry entry, int version)
        {
            writer.Write(entry.RelativePath);
            writer.Write(entry.Offset);
            writer.Write(entry.SizeOnDisk);
            writer.Write(entry.OriginalSize);

            if (version >= ContentEncryption.YpakVersionEncrypted)
            {
                writer.Write(entry.Flags);
                writer.Write(entry.LastWriteTime);
                if (entry.IsEncrypted)
                {
                    writer.Write(entry.Nonce);
                    writer.Write(entry.Tag);
                }
            }
            else
            {
                writer.Write(entry.IsCompressed ? (byte)1 : (byte)0);
                writer.Write(entry.LastWriteTime);
            }
        }

        public static void WriteHeader(BinaryWriter writer, int version, int fileCount)
        {
            writer.Write("YPAK");
            writer.Write(version);
            writer.Write(fileCount);
        }

        public static (int version, int fileCount) ReadHeader(BinaryReader br)
        {
            string magic = br.ReadString();
            if (magic != "YPAK")
                throw new InvalidDataException($"Invalid YPAK magic: {magic}");
            return (br.ReadInt32(), br.ReadInt32());
        }
    }
}
