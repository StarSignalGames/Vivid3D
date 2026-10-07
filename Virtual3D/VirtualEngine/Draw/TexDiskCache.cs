using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Sidecar disk cache for project textures: beside the source as <c>*.tex</c>
    /// (or under LocalAppData when the project lives in Program Files), holding an
    /// uncompressed RGBA8 chunk. Model textures store <see cref="TextureQuality"/> so
    /// quality changes invalidate the cache.
    /// </summary>
    public static class TexDiskCache
    {
        /// <summary>v1 = RGB8 (rejected). v2 = RGBA8 no quality. v3 = RGBA8 + TextureQuality.</summary>
        private const uint VersionV2 = 2;
        private const uint VersionV3 = 3;
        private const uint LegacyRgbVersion = 1;
        private const int HeaderSizeV2 = 16;
        private const int HeaderSizeV3 = 20;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("VTEX");

        /// <summary>
        /// Preferred write path for the sidecar (Program Files sources redirect to LocalAppData).
        /// </summary>
        public static string GetCachePath(string sourcePath)
        {
            if (string.IsNullOrEmpty(sourcePath))
                return string.Empty;
            string beside = Path.ChangeExtension(sourcePath, ".tex") ?? string.Empty;
            if (string.IsNullOrEmpty(beside))
                return string.Empty;
            return VirtualInstall.ResolveWritableFilePath(beside);
        }

        /// <summary>All candidate <c>.tex</c> locations (writable overlay first, then beside source).</summary>
        public static IEnumerable<string> EnumerateCachePaths(string sourcePath)
        {
            if (string.IsNullOrEmpty(sourcePath))
                yield break;

            string beside = Path.ChangeExtension(sourcePath, ".tex") ?? string.Empty;
            if (string.IsNullOrEmpty(beside))
                yield break;

            string writable = VirtualInstall.ResolveWritableFilePath(beside);
            if (!string.Equals(writable, beside, StringComparison.OrdinalIgnoreCase))
                yield return writable;
            yield return beside;
        }

        /// <summary>
        /// Tries to load RGBA8 pixels from the sidecar <c>.tex</c> next to <paramref name="sourcePath"/>.
        /// When <paramref name="requiredQuality"/> is set, caches cooked at a different quality are ignored.
        /// Legacy v1 RGB caches are ignored. v2 caches are treated as <see cref="TextureQuality.Ultra"/>.
        /// </summary>
        public static bool TryLoad(
            string sourcePath,
            out int width,
            out int height,
            out byte[] rgba,
            TextureQuality? requiredQuality = null)
        {
            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();

            foreach (string cachePath in EnumerateCachePaths(sourcePath))
            {
                if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath))
                    continue;

                try
                {
                    if (File.Exists(sourcePath))
                    {
                        var srcTime = File.GetLastWriteTimeUtc(sourcePath);
                        var cacheTime = File.GetLastWriteTimeUtc(cachePath);
                        if (srcTime > cacheTime)
                            continue;
                    }

                    if (TryLoadFromBytes(File.ReadAllBytes(cachePath), out width, out height, out rgba, out TextureQuality cachedQuality)
                        && MatchesRequiredQuality(cachedQuality, requiredQuality))
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[TexDiskCache] Failed to load {cachePath}: {ex.Message}");
                }
            }

            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();
            return false;
        }

        /// <summary>
        /// Parses a VTEX chunk (content-pack / VFS payload).
        /// </summary>
        public static bool TryLoadFromBytes(byte[]? chunk, out int width, out int height, out byte[] rgba)
            => TryLoadFromBytes(chunk, out width, out height, out rgba, out _);

        /// <summary>
        /// Parses a VTEX chunk and reports the cooked <see cref="TextureQuality"/>.
        /// v2 caches report <see cref="TextureQuality.Ultra"/>.
        /// </summary>
        public static bool TryLoadFromBytes(
            byte[]? chunk,
            out int width,
            out int height,
            out byte[] rgba,
            out TextureQuality quality)
        {
            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();
            quality = TextureQuality.Ultra;

            if (chunk == null || chunk.Length < HeaderSizeV2)
                return false;

            try
            {
                if (chunk[0] != Magic[0] || chunk[1] != Magic[1] || chunk[2] != Magic[2] || chunk[3] != Magic[3])
                    return false;

                uint version = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
                if (version == LegacyRgbVersion)
                    return false;

                int headerSize;
                if (version == VersionV3)
                {
                    headerSize = HeaderSizeV3;
                    if (chunk.Length < headerSize)
                        return false;
                    uint rawQuality = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(16));
                    if (rawQuality > (uint)TextureQuality.Low)
                        return false;
                    quality = (TextureQuality)rawQuality;
                }
                else if (version == VersionV2)
                {
                    headerSize = HeaderSizeV2;
                    quality = TextureQuality.Ultra;
                }
                else
                {
                    return false;
                }

                width = (int)BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(8));
                height = (int)BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(12));
                if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
                    return false;

                long rgbaBytes = (long)width * height * 4;
                if (headerSize + rgbaBytes != chunk.Length)
                    return false;

                rgba = new byte[rgbaBytes];
                Buffer.BlockCopy(chunk, headerSize, rgba, 0, (int)rgbaBytes);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TexDiskCache] Failed to parse VTEX payload: {ex.Message}");
                width = 0;
                height = 0;
                rgba = Array.Empty<byte>();
                quality = TextureQuality.Ultra;
                return false;
            }
        }

        /// <summary>True when <paramref name="ext"/> is an LDR image that can be cooked to <c>.tex</c>.</summary>
        public static bool IsCookableImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".tga", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Cooks <paramref name="rgba"/> to the active quality scale and returns the scaled buffer.
        /// Input is treated as full-resolution (Ultra) source pixels.
        /// </summary>
        public static byte[] CookRgba8(
            byte[] rgba,
            int width,
            int height,
            TextureQuality quality,
            out int outW,
            out int outH)
        {
            return RescaleCookedRgba8(rgba, width, height, TextureQuality.Ultra, quality, out outW, out outH);
        }

        /// <summary>
        /// Rescales pixels already cooked at <paramref name="fromQuality"/> to <paramref name="toQuality"/>.
        /// Used when a packed game only ships one .tex tier and Settings changes quality at runtime.
        /// Cannot invent detail when upscaling — returns the source buffer unchanged.
        /// </summary>
        public static byte[] RescaleCookedRgba8(
            byte[] rgba,
            int width,
            int height,
            TextureQuality fromQuality,
            TextureQuality toQuality,
            out int outW,
            out int outH)
        {
            outW = width;
            outH = height;
            if (rgba == null || width <= 0 || height <= 0)
            {
                outW = Math.Max(1, outW);
                outH = Math.Max(1, outH);
                return rgba ?? Array.Empty<byte>();
            }

            if (fromQuality == toQuality)
                return rgba;

            int fromDiv = EngineSettings.GetScaleDivisor(fromQuality);
            int toDiv = EngineSettings.GetScaleDivisor(toQuality);
            if (toDiv <= fromDiv)
                return rgba;

            int relative = toDiv / Math.Max(1, fromDiv);
            outW = Math.Max(1, width / relative);
            outH = Math.Max(1, height / relative);
            if (outW == width && outH == height)
                return rgba;

            return DownscaleRgba8(rgba, width, height, outW, outH);
        }

        /// <summary>
        /// Writes an RGBA8 sidecar beside <paramref name="sourcePath"/> at <paramref name="quality"/>.
        /// </summary>
        public static void Save(string sourcePath, int width, int height, byte[] rgba, TextureQuality quality = TextureQuality.Ultra)
        {
            if (string.IsNullOrEmpty(sourcePath) || rgba == null || width <= 0 || height <= 0)
                return;

            string cachePath = GetCachePath(sourcePath);
            if (string.IsNullOrEmpty(cachePath))
                return;

            WriteToPath(cachePath, width, height, rgba, quality);
        }

        /// <summary>
        /// Writes a VTEX file to an explicit path. <see cref="TextureQuality.Ultra"/> keeps
        /// <paramref name="width"/>×<paramref name="height"/> (same as the source PNG/JPG).
        /// </summary>
        public static bool WriteToPath(
            string destPath,
            int width,
            int height,
            byte[] rgba,
            TextureQuality quality = TextureQuality.Ultra)
        {
            if (string.IsNullOrEmpty(destPath) || rgba == null || width <= 0 || height <= 0)
                return false;

            try
            {
                byte[] pixels = CookRgba8(rgba, width, height, quality, out int outW, out int outH);
                int rgbaLen = outW * outH * 4;
                if (pixels.Length < rgbaLen)
                    return false;

                byte[] chunk = new byte[HeaderSizeV3 + rgbaLen];
                Magic.CopyTo(chunk, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), VersionV3);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8), (uint)outW);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), (uint)outH);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(16), (uint)quality);
                Buffer.BlockCopy(pixels, 0, chunk, HeaderSizeV3, rgbaLen);

                string? dir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string tmpPath = destPath + ".tmp";
                File.WriteAllBytes(tmpPath, chunk);
                File.Move(tmpPath, destPath, overwrite: true);
                Console.WriteLine($"[TexDiskCache] Wrote {destPath} ({outW}x{outH} RGBA, quality={quality}, {chunk.Length / 1024} KB)");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TexDiskCache] Failed to write {destPath}: {ex.Message}");
                try
                {
                    string tmpPath = destPath + ".tmp";
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);
                }
                catch { /* ignore cleanup errors */ }
                return false;
            }
        }

        /// <summary>Fire-and-forget save so decode paths stay responsive.</summary>
        public static void SaveAsync(string sourcePath, int width, int height, byte[] rgba, TextureQuality quality = TextureQuality.Ultra)
        {
            if (string.IsNullOrEmpty(sourcePath) || rgba == null)
                return;

            System.Threading.Tasks.Task.Run(() => Save(sourcePath, width, height, rgba, quality));
        }

        private static bool MatchesRequiredQuality(TextureQuality cached, TextureQuality? required)
        {
            if (required == null)
                return true;
            return cached == required.Value;
        }

        private static byte[] DownscaleRgba8(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH && src.Length >= srcW * srcH * 4)
                return src;

            byte[] dst = new byte[dstW * dstH * 4];
            for (int y = 0; y < dstH; y++)
            {
                int sy = y * srcH / dstH;
                for (int x = 0; x < dstW; x++)
                {
                    int sx = x * srcW / dstW;
                    int si = (sy * srcW + sx) * 4;
                    int di = (y * dstW + x) * 4;
                    if ((uint)(si + 3) < (uint)src.Length)
                    {
                        dst[di] = src[si];
                        dst[di + 1] = src[si + 1];
                        dst[di + 2] = src[si + 2];
                        dst[di + 3] = src[si + 3];
                    }
                    else
                    {
                        dst[di] = dst[di + 1] = dst[di + 2] = dst[di + 3] = 255;
                    }
                }
            }
            return dst;
        }
    }
}
