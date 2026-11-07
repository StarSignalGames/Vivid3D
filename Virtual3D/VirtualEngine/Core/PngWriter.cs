using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Virtual3D.Core
{
    /// <summary>
    /// Minimal PNG encoder (8-bit RGBA, no filtering beyond "none", zlib via System.IO.Compression).
    /// Used for screenshots from the engine and from the test suite. No external package needed.
    /// </summary>
    public static class PngWriter
    {
        private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly uint[] CrcTable = BuildCrcTable();

        /// <summary>Writes RGBA8 pixels (4 bytes per pixel, row-major) to a PNG file.</summary>
        public static void WriteRgba(string path, byte[] rgba, int width, int height)
        {
            if (rgba == null) throw new ArgumentNullException(nameof(rgba));
            if (width <= 0 || height <= 0) throw new ArgumentException("Image size must be positive.");
            if (rgba.Length < width * height * 4) throw new ArgumentException("Pixel buffer too small for the image size.");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllBytes(path, Encode(rgba, width, height, bgra: false));
        }

        /// <summary>Writes BGRA8 pixels (the engine's readback order) to a PNG file.</summary>
        public static void WriteBgra(string path, byte[] bgra, int width, int height)
        {
            if (bgra == null) throw new ArgumentNullException(nameof(bgra));
            if (width <= 0 || height <= 0) throw new ArgumentException("Image size must be positive.");
            if (bgra.Length < width * height * 4) throw new ArgumentException("Pixel buffer too small for the image size.");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllBytes(path, Encode(bgra, width, height, bgra: true));
        }

        /// <summary>Encodes pixels to PNG bytes in memory.</summary>
        public static byte[] Encode(byte[] pixels, int width, int height, bool bgra)
        {
            int stride = width * 4;
            // Raw scanlines: one filter byte (0 = none) before each row, RGBA order.
            var raw = new byte[(stride + 1) * height];
            for (int y = 0; y < height; y++)
            {
                int dst = y * (stride + 1);
                raw[dst] = 0;
                int src = y * stride;
                if (!bgra)
                {
                    Buffer.BlockCopy(pixels, src, raw, dst + 1, stride);
                }
                else
                {
                    for (int x = 0; x < width; x++)
                    {
                        int s = src + x * 4;
                        int d = dst + 1 + x * 4;
                        raw[d + 0] = pixels[s + 2];
                        raw[d + 1] = pixels[s + 1];
                        raw[d + 2] = pixels[s + 0];
                        raw[d + 3] = pixels[s + 3];
                    }
                }
            }

            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                    z.Write(raw, 0, raw.Length);
                compressed = ms.ToArray();
            }

            using var output = new MemoryStream();
            output.Write(Signature, 0, Signature.Length);

            var header = new byte[13];
            WriteBigEndian(header, 0, (uint)width);
            WriteBigEndian(header, 4, (uint)height);
            header[8] = 8;   // bit depth
            header[9] = 6;   // colour type RGBA
            header[10] = 0;  // compression
            header[11] = 0;  // filter
            header[12] = 0;  // interlace
            WriteChunk(output, "IHDR", header);
            WriteChunk(output, "IDAT", compressed);
            WriteChunk(output, "IEND", Array.Empty<byte>());
            return output.ToArray();
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            var lenBytes = new byte[4];
            WriteBigEndian(lenBytes, 0, (uint)data.Length);
            stream.Write(lenBytes, 0, 4);

            var typeBytes = Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes, 0, 4);
            stream.Write(data, 0, data.Length);

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc(crc, typeBytes);
            crc = UpdateCrc(crc, data);
            crc ^= 0xFFFFFFFFu;

            var crcBytes = new byte[4];
            WriteBigEndian(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static uint UpdateCrc(uint crc, byte[] bytes)
        {
            foreach (byte b in bytes)
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static void WriteBigEndian(byte[] target, int offset, uint value)
        {
            target[offset + 0] = (byte)(value >> 24);
            target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8);
            target[offset + 3] = (byte)value;
        }
    }
}
