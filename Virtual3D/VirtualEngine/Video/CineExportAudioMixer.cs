using System;
using System.Collections.Generic;
using System.IO;
using Virtual3D.Audio;

namespace Virtual3D.Video
{
    /// <summary>Decodes export audio segments to PCM and mixes to stereo float at the export sample rate.</summary>
    public static class CineExportAudioMixer
    {
        public const int ExportSampleRate = 48000;

        public static float[] Mix(IReadOnlyList<CineExportAudioSegment> segments, double durationSeconds)
        {
            int totalFrames = Math.Max(1, (int)Math.Ceiling(durationSeconds * ExportSampleRate));
            var mix = new float[totalFrames * 2];

            foreach (var seg in segments)
            {
                if (seg.Duration <= 0.001 || string.IsNullOrWhiteSpace(seg.FilePath))
                    continue;

                if (!TryDecodePcm(seg.FilePath, out RawSoundData raw))
                {
                    Console.WriteLine($"[CineExportAudioMixer] Skipped audio (decode failed): {seg.FilePath}");
                    continue;
                }

                AddSegmentToMix(mix, totalFrames, seg, raw);
            }

            NormalizePeak(mix, 0.98f);
            return mix;
        }

        private static void AddSegmentToMix(float[] mix, int totalFrames, CineExportAudioSegment seg, RawSoundData raw)
        {
            if (raw.PCM == null || raw.PCM.Length == 0 || raw.SampleRate == 0 || raw.Channels == 0)
                return;

            int bytesPerSample = Math.Max(1, (int)(raw.BitsPerSample / 8));
            int channels = (int)raw.Channels;
            int frameSize = channels * bytesPerSample;
            if (frameSize <= 0)
                return;

            int srcFrames = raw.PCM.Length / frameSize;
            double srcRate = raw.SampleRate;
            int dstStartFrame = (int)Math.Round(seg.TimelineStart * ExportSampleRate);
            int dstFrames = Math.Max(1, (int)Math.Ceiling(seg.Duration * ExportSampleRate));
            float vol = Math.Clamp(seg.Volume, 0f, 2f);

            for (int d = 0; d < dstFrames; d++)
            {
                int dstFrame = dstStartFrame + d;
                if (dstFrame < 0 || dstFrame >= totalFrames)
                    continue;

                // Map export timeline sample → source file time (linear interpolation resample).
                double srcTime = seg.SourceStart + d / (double)ExportSampleRate;
                double srcFrameExact = srcTime * srcRate;

                if (srcFrameExact < 0)
                    continue;

                int srcFrame0 = (int)Math.Floor(srcFrameExact);
                if (srcFrame0 >= srcFrames)
                    continue;

                int srcFrame1 = Math.Min(srcFrame0 + 1, srcFrames - 1);
                float frac = (float)(srcFrameExact - srcFrame0);

                ReadStereoSample(raw, srcFrame0, bytesPerSample, channels, out float l0, out float r0);
                ReadStereoSample(raw, srcFrame1, bytesPerSample, channels, out float l1, out float r1);

                float l = (l0 + (l1 - l0) * frac) * vol;
                float r = (r0 + (r1 - r0) * frac) * vol;

                int di = dstFrame * 2;
                mix[di] += l;
                mix[di + 1] += r;
            }
        }

        private static void NormalizePeak(float[] mix, float targetPeak)
        {
            float peak = 0f;
            for (int i = 0; i < mix.Length; i++)
                peak = Math.Max(peak, Math.Abs(mix[i]));

            if (peak <= targetPeak || peak < 1e-6f)
                return;

            float scale = targetPeak / peak;
            for (int i = 0; i < mix.Length; i++)
                mix[i] *= scale;
        }

        private static void ReadStereoSample(RawSoundData raw, int frame, int bytesPerSample, int channels, out float l, out float r)
        {
            l = r = 0f;
            int offset = frame * channels * bytesPerSample;
            if (offset + bytesPerSample > raw.PCM.Length)
                return;

            float SampleAt(int ch)
            {
                int idx = offset + ch * bytesPerSample;
                if (idx + bytesPerSample > raw.PCM.Length)
                    return 0f;

                if (raw.BitsPerSample == 16)
                {
                    short s = BitConverter.ToInt16(raw.PCM, idx);
                    return s / 32768f;
                }

                if (raw.BitsPerSample == 8)
                    return (raw.PCM[idx] - 128) / 128f;

                if (raw.BitsPerSample == 32)
                    return BitConverter.ToSingle(raw.PCM, idx);

                return 0f;
            }

            l = SampleAt(0);
            r = channels > 1 ? SampleAt(1) : l;
        }

        private static bool TryDecodePcm(string path, out RawSoundData raw)
        {
            raw = default;
            try
            {
                if (CineExportMediaAudioDecoder.TryDecode(path, out raw))
                    return true;

                raw = GameSound.DecodeFile(path);
                return raw.PCM != null && raw.PCM.Length > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineExportAudioMixer] Decode error for {path}: {ex.Message}");
                return false;
            }
        }
    }
}
