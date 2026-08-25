using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Cached peak envelopes for cinematic timeline waveform drawing.
    /// </summary>
    public static class AudioWaveformCache
    {
        private sealed class CacheEntry
        {
            public required float[] Peaks { get; init; }
            public DateTime LastWriteUtc { get; init; }
        }

        private static readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private const int MaxPeaks = 2048;

        /// <summary>
        /// Returns abs peak samples for <paramref name="path"/>, sized for roughly
        /// <paramref name="pixelWidth"/> columns (clamped). Null if unreadable.
        /// </summary>
        public static float[]? GetPeaks(string? path, int pixelWidth)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string fullPath;
            try
            {
                fullPath = File.Exists(path) ? path : ResourceManager.GetPath(path);
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                return null;

            int columns = Math.Clamp(pixelWidth, 8, MaxPeaks);
            DateTime writeUtc = File.GetLastWriteTimeUtc(fullPath);
            string key = $"{fullPath}|{columns}";

            if (_cache.TryGetValue(key, out var cached)
                && cached.LastWriteUtc == writeUtc
                && cached.Peaks.Length == columns)
            {
                return cached.Peaks;
            }

            float[]? peaks = BuildPeaks(fullPath, columns);
            if (peaks == null)
                return null;

            _cache[key] = new CacheEntry { Peaks = peaks, LastWriteUtc = writeUtc };
            return peaks;
        }

        public static void Invalidate(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string needle;
            try { needle = File.Exists(path) ? path : ResourceManager.GetPath(path); }
            catch { return; }
            if (string.IsNullOrWhiteSpace(needle)) return;

            var remove = new List<string>();
            foreach (var k in _cache.Keys)
            {
                if (k.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                    remove.Add(k);
            }
            foreach (var k in remove)
                _cache.Remove(k);
        }

        private static float[]? BuildPeaks(string fullPath, int columns)
        {
            try
            {
                using var reader = new AudioFileReader(fullPath);
                int channels = Math.Max(1, reader.WaveFormat.Channels);
                long totalFrames = Math.Max(1, (long)(reader.Length / (reader.WaveFormat.BitsPerSample / 8) / channels));
                int framesPerColumn = (int)Math.Max(1, totalFrames / columns);

                var peaks = new float[columns];
                var buffer = new float[4096 * channels];
                int col = 0;
                float colPeak = 0f;
                int framesInCol = 0;

                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0 && col < columns)
                {
                    int frames = read / channels;
                    for (int f = 0; f < frames; f++)
                    {
                        float samplePeak = 0f;
                        for (int c = 0; c < channels; c++)
                        {
                            float a = Math.Abs(buffer[f * channels + c]);
                            if (a > samplePeak) samplePeak = a;
                        }
                        if (samplePeak > colPeak) colPeak = samplePeak;
                        framesInCol++;
                        if (framesInCol >= framesPerColumn)
                        {
                            peaks[col++] = Math.Clamp(colPeak, 0f, 1f);
                            colPeak = 0f;
                            framesInCol = 0;
                            if (col >= columns) break;
                        }
                    }
                }

                if (col < columns && framesInCol > 0)
                    peaks[col++] = Math.Clamp(colPeak, 0f, 1f);
                for (; col < columns; col++)
                    peaks[col] = 0f;

                // Soft normalize so quiet clips still read.
                float max = 0.001f;
                for (int i = 0; i < peaks.Length; i++)
                    if (peaks[i] > max) max = peaks[i];
                float inv = 1f / max;
                for (int i = 0; i < peaks.Length; i++)
                    peaks[i] = Math.Clamp(peaks[i] * inv, 0f, 1f);

                return peaks;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AudioWaveformCache] Failed '{fullPath}': {ex.Message}");
                return null;
            }
        }
    }
}
