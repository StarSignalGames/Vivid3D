using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using StbImageSharp;
using Virtual3D.Draw;

namespace Virtual3D.IO
{
    /// <summary>
    /// Engine-side Windows .ani (RIFF ACON) importer. Decodes frames to RGBA textures for Draw2D —
    /// does not use the OS cursor APIs.
    /// </summary>
    public static class AniCursorImporter
    {
        private const double JiffySeconds = 1.0 / 60.0;

        /// <summary>Decoded animated cursor: unique frames + playback steps (rate / sequence).</summary>
        public sealed class Clip : IDisposable
        {
            public Tex2D[] Frames { get; init; } = Array.Empty<Tex2D>();
            /// <summary>Frame index per animation step (length = Steps).</summary>
            public int[] Sequence { get; init; } = Array.Empty<int>();
            /// <summary>Duration of each step in seconds (length = Steps).</summary>
            public double[] StepDurations { get; init; } = Array.Empty<double>();

            public int StepCount => Sequence.Length;

            public void Dispose()
            {
                foreach (Tex2D? f in Frames)
                    f?.Dispose();
            }
        }

        public static bool IsAniExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            if (!ext.StartsWith('.'))
                ext = "." + ext;
            return string.Equals(ext, ".ani", StringComparison.OrdinalIgnoreCase);
        }

        public static Clip? TryLoad(string absolutePath)
        {
            try
            {
                if (!File.Exists(absolutePath))
                    return null;
                return TryLoad(File.ReadAllBytes(absolutePath));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AniCursor] Load failed ({absolutePath}): {ex.Message}");
                return null;
            }
        }

        public static Clip? TryLoad(byte[] data)
        {
            try
            {
                return Parse(data);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AniCursor] Parse failed: {ex.Message}");
                return null;
            }
        }

        private static Clip Parse(byte[] data)
        {
            if (data.Length < 12)
                throw new InvalidDataException("ANI too small");

            using var ms = new MemoryStream(data, writable: false);
            using var br = new BinaryReader(ms, Encoding.ASCII, leaveOpen: true);

            string riff = ReadFourCc(br);
            int riffSize = br.ReadInt32();
            string form = ReadFourCc(br);
            if (!string.Equals(riff, "RIFF", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(form, "ACON", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Not a RIFF ACON (.ani) file");

            uint cSteps = 0, jifRate = 1;
            int[]? rates = null;
            int[]? seq = null;
            var iconChunks = new List<byte[]>();

            long end = Math.Min(data.Length, 8L + riffSize);
            while (ms.Position + 8 <= end)
            {
                string id = ReadFourCc(br);
                int chunkSize = br.ReadInt32();
                if (chunkSize < 0 || ms.Position + chunkSize > data.Length)
                    break;

                long chunkStart = ms.Position;
                if (string.Equals(id, "LIST", StringComparison.OrdinalIgnoreCase))
                {
                    if (chunkSize >= 4)
                    {
                        string listType = ReadFourCc(br);
                        if (string.Equals(listType, "fram", StringComparison.OrdinalIgnoreCase))
                            ReadFramList(br, chunkStart + chunkSize, iconChunks);
                    }
                }
                else if (string.Equals(id, "anih", StringComparison.OrdinalIgnoreCase))
                {
                    uint cb = br.ReadUInt32();
                    br.ReadUInt32(); // cFrames (advisory; we use decoded icon count)
                    cSteps = br.ReadUInt32();
                    br.ReadUInt32(); // cx
                    br.ReadUInt32(); // cy
                    br.ReadUInt32(); // cBitCount
                    br.ReadUInt32(); // cPlanes
                    jifRate = br.ReadUInt32();
                    br.ReadUInt32(); // flags (AF_ICON / AF_SEQUENCE)
                    if (cb > 36)
                        ms.Position = chunkStart + Math.Min(chunkSize, (int)cb);
                }
                else if (string.Equals(id, "rate", StringComparison.OrdinalIgnoreCase))
                {
                    int n = chunkSize / 4;
                    rates = new int[n];
                    for (int i = 0; i < n; i++)
                        rates[i] = br.ReadInt32();
                }
                else if (string.Equals(id, "seq ", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(id, "seq", StringComparison.OrdinalIgnoreCase))
                {
                    int n = chunkSize / 4;
                    seq = new int[n];
                    for (int i = 0; i < n; i++)
                        seq[i] = br.ReadInt32();
                }

                ms.Position = chunkStart + chunkSize;
                if ((chunkSize & 1) != 0 && ms.Position < data.Length)
                    ms.Position++; // RIFF word align
            }

            if (iconChunks.Count == 0)
                throw new InvalidDataException("ANI has no icon frames");

            // Prefer decoded unique frames from icon chunks (cFrames is advisory).
            var frames = new List<Tex2D>(iconChunks.Count);
            foreach (byte[] icon in iconChunks)
            {
                Tex2D? tex = WindowsIconDecoder.TryDecodeLargestToTexture(icon);
                if (tex != null)
                    frames.Add(tex);
            }

            if (frames.Count == 0)
                throw new InvalidDataException("ANI frames could not be decoded");

            int stepCount = cSteps > 0 ? (int)cSteps : frames.Count;
            if (seq != null && seq.Length > 0)
                stepCount = seq.Length;
            else if (rates != null && rates.Length > 0)
                stepCount = Math.Max(stepCount, rates.Length);

            stepCount = Math.Max(1, stepCount);
            var sequence = new int[stepCount];
            var durations = new double[stepCount];
            double defaultDur = Math.Max(JiffySeconds, (jifRate > 0 ? jifRate : 1) * JiffySeconds);

            for (int i = 0; i < stepCount; i++)
            {
                int frameIndex = seq != null && i < seq.Length ? seq[i] : i % frames.Count;
                if (frameIndex < 0 || frameIndex >= frames.Count)
                    frameIndex = Math.Clamp(frameIndex, 0, frames.Count - 1);
                sequence[i] = frameIndex;

                int jif = rates != null && i < rates.Length ? rates[i] : (int)(jifRate > 0 ? jifRate : 1);
                if (jif <= 0)
                    jif = 1;
                durations[i] = jif * JiffySeconds;
                if (durations[i] < JiffySeconds)
                    durations[i] = defaultDur;
            }

            return new Clip
            {
                Frames = frames.ToArray(),
                Sequence = sequence,
                StepDurations = durations
            };
        }

        private static void ReadFramList(BinaryReader br, long listEnd, List<byte[]> icons)
        {
            Stream s = br.BaseStream;
            while (s.Position + 8 <= listEnd)
            {
                string id = ReadFourCc(br);
                int size = br.ReadInt32();
                if (size < 0 || s.Position + size > listEnd)
                    break;
                long start = s.Position;
                if (string.Equals(id, "icon", StringComparison.OrdinalIgnoreCase))
                    icons.Add(br.ReadBytes(size));
                s.Position = start + size;
                if ((size & 1) != 0 && s.Position < listEnd)
                    s.Position++;
            }
        }

        private static string ReadFourCc(BinaryReader br)
        {
            Span<byte> b = stackalloc byte[4];
            int n = br.Read(b);
            if (n < 4)
                return "";
            return Encoding.ASCII.GetString(b);
        }
    }

    /// <summary>Decodes Windows .ICO / .CUR image blobs (PNG or classic DIB + AND mask) to RGBA.</summary>
    public static class WindowsIconDecoder
    {
        public static Tex2D? TryDecodeLargestToTexture(byte[] iconOrCur)
        {
            if (!TryDecodeLargestRgba(iconOrCur, out byte[] rgba, out int w, out int h) || w < 1 || h < 1)
                return null;
            return Tex2D.CreateUiIcon(w, h, rgba);
        }

        public static bool TryDecodeLargestRgba(byte[] data, out byte[] rgba, out int width, out int height)
        {
            rgba = Array.Empty<byte>();
            width = height = 0;
            if (data == null || data.Length < 6)
                return false;

            // Some ANI "icon" chunks are raw PNG.
            if (IsPng(data))
                return TryDecodePng(data, out rgba, out width, out height);

            using var ms = new MemoryStream(data, writable: false);
            using var br = new BinaryReader(ms);

            ushort reserved = br.ReadUInt16();
            ushort type = br.ReadUInt16(); // 1=ICO, 2=CUR
            ushort count = br.ReadUInt16();
            if (reserved != 0 || (type != 1 && type != 2) || count == 0)
            {
                // Fall back: treat whole blob as PNG/BMP via Stb if possible.
                return TryDecodePng(data, out rgba, out width, out height);
            }

            int bestArea = -1;
            int bestOffset = 0;
            int bestSize = 0;
            int bestW = 0, bestH = 0;

            for (int i = 0; i < count; i++)
            {
                if (ms.Position + 16 > data.Length)
                    break;
                int w = br.ReadByte();
                int h = br.ReadByte();
                br.ReadByte(); // colors
                br.ReadByte(); // reserved
                br.ReadUInt16(); // planes / hotspotX
                br.ReadUInt16(); // bitcount / hotspotY
                int bytesInRes = br.ReadInt32();
                int imageOffset = br.ReadInt32();
                int aw = w == 0 ? 256 : w;
                int ah = h == 0 ? 256 : h;
                int area = aw * ah;
                if (area > bestArea && bytesInRes > 0 && imageOffset >= 0 && imageOffset + bytesInRes <= data.Length)
                {
                    bestArea = area;
                    bestOffset = imageOffset;
                    bestSize = bytesInRes;
                    bestW = aw;
                    bestH = ah;
                }
            }

            if (bestArea < 0)
                return false;

            byte[] image = new byte[bestSize];
            Buffer.BlockCopy(data, bestOffset, image, 0, bestSize);
            if (IsPng(image))
                return TryDecodePng(image, out rgba, out width, out height);

            return TryDecodeDibIcon(image, bestW, bestH, out rgba, out width, out height);
        }

        private static bool IsPng(byte[] data) =>
            data.Length >= 8
            && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47;

        private static bool TryDecodePng(byte[] data, out byte[] rgba, out int width, out int height)
        {
            rgba = Array.Empty<byte>();
            width = height = 0;
            try
            {
                using var ms = new MemoryStream(data, writable: false);
                ImageResult image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                width = image.Width;
                height = image.Height;
                rgba = image.Data;
                return width > 0 && height > 0 && rgba != null && rgba.Length >= width * height * 4;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryDecodeDibIcon(
            byte[] dib,
            int hintW,
            int hintH,
            out byte[] rgba,
            out int width,
            out int height)
        {
            rgba = Array.Empty<byte>();
            width = height = 0;
            if (dib.Length < 40)
                return false;

            using var ms = new MemoryStream(dib, writable: false);
            using var br = new BinaryReader(ms);

            int biSize = br.ReadInt32();
            if (biSize < 40)
                return false;
            int biWidth = br.ReadInt32();
            int biHeight = br.ReadInt32(); // often 2 * image height (XOR + AND)
            br.ReadUInt16(); // planes
            ushort bitCount = br.ReadUInt16();
            int compression = br.ReadInt32();
            br.ReadInt32(); // sizeImage
            br.ReadInt32();
            br.ReadInt32();
            int clrUsed = br.ReadInt32();
            br.ReadInt32();

            if (biWidth <= 0 || compression != 0)
                return false;

            width = biWidth;
            // Icon DIBs store XOR+AND stacked; height field is double.
            height = biHeight > 0 ? biHeight / 2 : hintH;
            if (height <= 0)
                height = hintH > 0 ? hintH : Math.Abs(biHeight);
            if (width <= 0 || height <= 0)
                return false;

            ms.Position = biSize;

            int paletteEntries = 0;
            if (bitCount <= 8)
            {
                paletteEntries = clrUsed > 0 ? clrUsed : (1 << bitCount);
                if (paletteEntries <= 0 || paletteEntries > 256)
                    paletteEntries = 1 << Math.Clamp((int)bitCount, 1, 8);
            }

            var palette = new byte[paletteEntries * 4];
            for (int i = 0; i < paletteEntries; i++)
            {
                if (ms.Position + 4 > dib.Length)
                    break;
                byte b = br.ReadByte();
                byte g = br.ReadByte();
                byte r = br.ReadByte();
                br.ReadByte(); // reserved
                palette[i * 4 + 0] = r;
                palette[i * 4 + 1] = g;
                palette[i * 4 + 2] = b;
                palette[i * 4 + 3] = 255;
            }

            rgba = new byte[width * height * 4];
            int rowXor = ((width * bitCount + 31) / 32) * 4;
            long xorStart = ms.Position;
            long xorBytes = (long)rowXor * height;
            long andStart = xorStart + xorBytes;
            int rowAnd = ((width + 31) / 32) * 4;

            for (int y = 0; y < height; y++)
            {
                // DIB rows are bottom-up.
                int srcY = height - 1 - y;
                long rowPos = xorStart + (long)srcY * rowXor;
                if (rowPos < 0 || rowPos + rowXor > dib.Length)
                    continue;

                for (int x = 0; x < width; x++)
                {
                    int dst = (y * width + x) * 4;
                    byte r = 0, g = 0, b = 0, a = 255;

                    if (bitCount == 32)
                    {
                        int i = (int)rowPos + x * 4;
                        if (i + 3 >= dib.Length) continue;
                        b = dib[i];
                        g = dib[i + 1];
                        r = dib[i + 2];
                        a = dib[i + 3];
                    }
                    else if (bitCount == 24)
                    {
                        int i = (int)rowPos + x * 3;
                        if (i + 2 >= dib.Length) continue;
                        b = dib[i];
                        g = dib[i + 1];
                        r = dib[i + 2];
                    }
                    else if (bitCount == 8)
                    {
                        int i = (int)rowPos + x;
                        if (i >= dib.Length) continue;
                        int idx = dib[i];
                        if (idx * 4 + 3 < palette.Length)
                        {
                            r = palette[idx * 4];
                            g = palette[idx * 4 + 1];
                            b = palette[idx * 4 + 2];
                        }
                    }
                    else if (bitCount == 4)
                    {
                        int i = (int)rowPos + (x / 2);
                        if (i >= dib.Length) continue;
                        int idx = (x & 1) == 0 ? (dib[i] >> 4) & 0xF : dib[i] & 0xF;
                        if (idx * 4 + 3 < palette.Length)
                        {
                            r = palette[idx * 4];
                            g = palette[idx * 4 + 1];
                            b = palette[idx * 4 + 2];
                        }
                    }
                    else if (bitCount == 1)
                    {
                        int i = (int)rowPos + (x / 8);
                        if (i >= dib.Length) continue;
                        int idx = (dib[i] >> (7 - (x & 7))) & 1;
                        if (idx * 4 + 3 < palette.Length)
                        {
                            r = palette[idx * 4];
                            g = palette[idx * 4 + 1];
                            b = palette[idx * 4 + 2];
                        }
                    }

                    // AND mask: 1 = transparent
                    if (bitCount < 32 && andStart + (long)srcY * rowAnd < dib.Length)
                    {
                        long andRow = andStart + (long)srcY * rowAnd;
                        int ai = (int)andRow + (x / 8);
                        if (ai < dib.Length)
                        {
                            bool mask = ((dib[ai] >> (7 - (x & 7))) & 1) != 0;
                            if (mask)
                                a = 0;
                        }
                    }

                    rgba[dst] = r;
                    rgba[dst + 1] = g;
                    rgba[dst + 2] = b;
                    rgba[dst + 3] = a;
                }
            }

            // If 32bpp had no useful alpha, apply AND mask when present.
            if (bitCount == 32 && andStart + rowAnd <= dib.Length)
            {
                bool anyAlpha = false;
                for (int i = 3; i < rgba.Length; i += 4)
                {
                    if (rgba[i] != 0) { anyAlpha = true; break; }
                }
                if (!anyAlpha)
                {
                    for (int y = 0; y < height; y++)
                    {
                        int srcY = height - 1 - y;
                        long andRow = andStart + (long)srcY * rowAnd;
                        for (int x = 0; x < width; x++)
                        {
                            int ai = (int)andRow + (x / 8);
                            if (ai >= dib.Length) continue;
                            bool mask = ((dib[ai] >> (7 - (x & 7))) & 1) != 0;
                            if (mask)
                                rgba[(y * width + x) * 4 + 3] = 0;
                            else
                                rgba[(y * width + x) * 4 + 3] = 255;
                        }
                    }
                }
            }

            return true;
        }
    }
}
