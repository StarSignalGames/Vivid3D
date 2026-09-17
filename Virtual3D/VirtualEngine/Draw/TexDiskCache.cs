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
    /// uncompressed RGBA8 chunk capped at 2K for fast reloads.
    /// </summary>
    public static class TexDiskCache
    {
        public const uint MaxDimension = 2048;
        /// <summary>v1 = RGB8 (alpha discarded — caused black boxes on transparent UI/HUD). v2 = RGBA8.</summary>
        private const uint Version = 2;
        private const uint LegacyRgbVersion = 1;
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
        /// Returns false if missing, stale, or invalid. Legacy v1 RGB caches are ignored so they
        /// rebuild as v2 with correct alpha (transparent UI/HUD textures).
        /// </summary>
        public static bool TryLoad(string sourcePath, out int width, out int height, out byte[] rgba)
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

                    if (TryLoadFromBytes(File.ReadAllBytes(cachePath), out width, out height, out rgba))
                        return true;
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
        /// Parses a VTEX v2 chunk (content-pack / VFS payload under the source image key).
        /// </summary>
        public static bool TryLoadFromBytes(byte[]? chunk, out int width, out int height, out byte[] rgba)
        {
            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();

            if (chunk == null || chunk.Length < 16)
                return false;

            try
            {
                if (chunk[0] != Magic[0] || chunk[1] != Magic[1] || chunk[2] != Magic[2] || chunk[3] != Magic[3])
                    return false;

                uint version = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
                // Skip legacy RGB caches — they force A=255 and turn transparent PNGs into black boxes.
                if (version == LegacyRgbVersion)
                    return false;
                if (version != Version)
                    return false;

                width = (int)BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(8));
                height = (int)BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(12));
                if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
                    return false;

                long rgbaBytes = (long)width * height * 4;
                if (16 + rgbaBytes != chunk.Length)
                    return false;

                rgba = new byte[rgbaBytes];
                Buffer.BlockCopy(chunk, 16, rgba, 0, (int)rgbaBytes);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TexDiskCache] Failed to parse VTEX payload: {ex.Message}");
                width = 0;
                height = 0;
                rgba = Array.Empty<byte>();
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
        /// Writes a 2K-capped RGBA8 sidecar beside <paramref name="sourcePath"/>.
        /// <paramref name="rgba"/> must be tightly packed RGBA8 for <paramref name="width"/>×<paramref name="height"/>.
        /// </summary>
        public static void Save(string sourcePath, int width, int height, byte[] rgba)
        {
            if (string.IsNullOrEmpty(sourcePath) || rgba == null || width <= 0 || height <= 0)
                return;

            string cachePath = GetCachePath(sourcePath);
            if (string.IsNullOrEmpty(cachePath))
                return;

            try
            {
                int outW = width;
                int outH = height;
                byte[] pixels = rgba;

                if (outW > MaxDimension || outH > MaxDimension)
                {
                    float scale = Math.Min(MaxDimension / (float)outW, MaxDimension / (float)outH);
                    outW = Math.Max(1, (int)(outW * scale));
                    outH = Math.Max(1, (int)(outH * scale));
                    pixels = DownscaleRgba8(rgba, width, height, outW, outH);
                }

                int rgbaLen = outW * outH * 4;
                if (pixels.Length < rgbaLen)
                    return;

                byte[] chunk = new byte[16 + rgbaLen];
                Magic.CopyTo(chunk, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), Version);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8), (uint)outW);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), (uint)outH);
                Buffer.BlockCopy(pixels, 0, chunk, 16, rgbaLen);

                string? dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string tmpPath = cachePath + ".tmp";
                File.WriteAllBytes(tmpPath, chunk);
                File.Move(tmpPath, cachePath, overwrite: true);
                Console.WriteLine($"[TexDiskCache] Saved {cachePath} ({outW}x{outH} RGBA, {chunk.Length / 1024} KB)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TexDiskCache] Failed to save cache for {sourcePath}: {ex.Message}");
                try
                {
                    string tmpPath = cachePath + ".tmp";
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);
                }
                catch { /* ignore cleanup errors */ }
            }
        }

        /// <summary>Fire-and-forget save so decode paths stay responsive.</summary>
        public static void SaveAsync(string sourcePath, int width, int height, byte[] rgba)
        {
            if (string.IsNullOrEmpty(sourcePath) || rgba == null)
                return;

            // Copy reference is fine — callers retain pixel buffers after SetLoadingData.
            System.Threading.Tasks.Task.Run(() => Save(sourcePath, width, height, rgba));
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
