using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using Virtual3D.Audio;

namespace Virtual3D.Video
{
    public sealed class CineExportSpatialVoice
    {
        public string FilePath { get; init; } = "";
        public Vector3 Position { get; init; }
        public float Volume { get; init; } = 1f;
        public float MaxDistance { get; init; } = 50f;
        public float Pitch { get; init; } = 1f;
        public bool Playing { get; init; }
        public bool Looping { get; init; }
    }

    public sealed class CineExportSpatialFrame
    {
        public Vector3 ListenerPos { get; init; }
        public Vector3 ListenerForward { get; init; }
        public Vector3 ListenerRight { get; init; }
        public List<CineExportSpatialVoice> Voices { get; init; } = new();
        /// <summary>2D rain bed gain this video frame (0 = silent, already includes indoor duck).</summary>
        public float RainVolume { get; init; }
        public string RainFilePath { get; init; } = "";
    }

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

        /// <summary>
        /// Mix scene 3D sounds onto an existing stereo buffer using per-video-frame listener/source poses.
        /// </summary>
        public static void Mix3D(float[] mix, IReadOnlyList<CineExportSpatialFrame> frames, float videoDt)
        {
            if (mix == null || mix.Length < 2 || frames == null || frames.Count == 0 || videoDt <= 1e-6f)
                return;

            int totalFrames = mix.Length / 2;

            int voiceCount = 0;
            for (int f = 0; f < frames.Count; f++)
                voiceCount = Math.Max(voiceCount, frames[f].Voices.Count);

            if (voiceCount > 0)
                MixSpatialVoices(mix, totalFrames, frames, videoDt, voiceCount);

            MixRainBed(mix, totalFrames, frames, videoDt);
            NormalizePeak(mix, 0.98f);
        }

        private static void MixSpatialVoices(
            float[] mix,
            int totalFrames,
            IReadOnlyList<CineExportSpatialFrame> frames,
            float videoDt,
            int voiceCount)
        {
            var decoded = new Dictionary<string, RawSoundData>(StringComparer.OrdinalIgnoreCase);
            var firstPlay = new int[voiceCount];
            Array.Fill(firstPlay, -1);
            for (int f = 0; f < frames.Count; f++)
            {
                var fr = frames[f];
                for (int v = 0; v < fr.Voices.Count; v++)
                {
                    if (fr.Voices[v].Playing && firstPlay[v] < 0)
                        firstPlay[v] = f;
                }
            }

            for (int d = 0; d < totalFrames; d++)
            {
                double t = d / (double)ExportSampleRate;
                float vf = (float)(t / videoDt);
                int i0 = Math.Clamp((int)Math.Floor(vf), 0, frames.Count - 1);
                int i1 = Math.Min(i0 + 1, frames.Count - 1);
                float frac = Math.Clamp(vf - i0, 0f, 1f);

                var a = frames[i0];
                var b = frames[i1];
                Vector3 lpos = Vector3.Lerp(a.ListenerPos, b.ListenerPos, frac);
                Vector3 lfwd = LerpDir(a.ListenerForward, b.ListenerForward, frac, -Vector3.UnitZ);
                Vector3 lrt = LerpDir(a.ListenerRight, b.ListenerRight, frac, Vector3.UnitX);

                int n = Math.Min(a.Voices.Count, b.Voices.Count);
                for (int v = 0; v < n; v++)
                {
                    if (firstPlay[v] < 0)
                        continue;

                    var va = a.Voices[v];
                    var vb = b.Voices[v];
                    bool playing = frac < 0.5f ? va.Playing : vb.Playing;
                    if (!playing)
                        continue;

                    string path = frac < 0.5f ? va.FilePath : vb.FilePath;
                    if (string.IsNullOrWhiteSpace(path))
                        continue;

                    if (!decoded.TryGetValue(path, out RawSoundData raw))
                    {
                        if (!TryDecodePcm(path, out raw))
                            continue;
                        decoded[path] = raw;
                    }

                    if (raw.PCM == null || raw.PCM.Length == 0 || raw.SampleRate == 0 || raw.Channels == 0)
                        continue;

                    int bytesPerSample = Math.Max(1, (int)(raw.BitsPerSample / 8));
                    int channels = (int)raw.Channels;
                    int frameSize = channels * bytesPerSample;
                    if (frameSize <= 0)
                        continue;

                    int srcFrames = raw.PCM.Length / frameSize;
                    double fileDur = srcFrames / (double)raw.SampleRate;
                    if (fileDur <= 1e-4)
                        continue;

                    double srcTime = t - firstPlay[v] * videoDt;
                    if (srcTime < 0)
                        continue;

                    bool looping = frac < 0.5f ? va.Looping : vb.Looping;
                    if (looping)
                        srcTime %= fileDur;
                    else if (srcTime >= fileDur)
                        continue;

                    float pitch = Math.Max(0.01f, va.Pitch + (vb.Pitch - va.Pitch) * frac);
                    srcTime *= pitch;

                    if (looping)
                    {
                        srcTime %= fileDur;
                        if (srcTime < 0)
                            srcTime += fileDur;
                    }
                    else if (srcTime >= fileDur)
                        continue;

                    double srcFrameExact = srcTime * raw.SampleRate;
                    int srcFrame0 = (int)Math.Floor(srcFrameExact);
                    if (srcFrame0 < 0 || srcFrame0 >= srcFrames)
                        continue;
                    int srcFrame1 = looping
                        ? (srcFrame0 + 1) % srcFrames
                        : Math.Min(srcFrame0 + 1, srcFrames - 1);
                    float sfrac = (float)(srcFrameExact - srcFrame0);

                    ReadStereoSample(raw, srcFrame0, bytesPerSample, channels, out float sl0, out float sr0);
                    ReadStereoSample(raw, srcFrame1, bytesPerSample, channels, out float sl1, out float sr1);
                    float sl = sl0 + (sl1 - sl0) * sfrac;
                    float sr = sr0 + (sr1 - sr0) * sfrac;
                    float mono = (sl + sr) * 0.5f;

                    Vector3 spos = Vector3.Lerp(va.Position, vb.Position, frac);
                    float vol = Math.Clamp(va.Volume + (vb.Volume - va.Volume) * frac, 0f, 2f);
                    float maxDist = Math.Max(0.1f, va.MaxDistance + (vb.MaxDistance - va.MaxDistance) * frac);
                    Vector3 toSrc = spos - lpos;
                    float dist = toSrc.Length;
                    float gain = vol * GameAudio.DistanceGain(dist, maxDist);
                    if (gain <= 1e-5f)
                        continue;

                    float pan = 0f;
                    if (dist > 1e-4f)
                    {
                        Vector3 dir = toSrc / dist;
                        pan = Math.Clamp(Vector3.Dot(dir, lrt), -1f, 1f);
                        // Behind the listener: slight extra attenuation, keep stereo.
                        float front = Vector3.Dot(dir, lfwd);
                        if (front < 0f)
                            gain *= 0.65f + 0.35f * (1f + front);
                    }

                    float ang = (pan * 0.5f + 0.5f) * (MathF.PI * 0.5f);
                    float lg = gain * MathF.Cos(ang);
                    float rg = gain * MathF.Sin(ang);

                    int di = d * 2;
                    mix[di] += mono * lg;
                    mix[di + 1] += mono * rg;
                }
            }
        }

        private static void MixRainBed(
            float[] mix,
            int totalFrames,
            IReadOnlyList<CineExportSpatialFrame> frames,
            float videoDt)
        {
            string path = "";
            bool any = false;
            for (int f = 0; f < frames.Count; f++)
            {
                if (frames[f].RainVolume > 1e-4f)
                    any = true;
                if (string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(frames[f].RainFilePath))
                    path = frames[f].RainFilePath;
            }

            if (!any || string.IsNullOrWhiteSpace(path) || !TryDecodePcm(path, out RawSoundData raw))
                return;
            if (raw.PCM == null || raw.PCM.Length == 0 || raw.SampleRate == 0 || raw.Channels == 0)
                return;

            int bytesPerSample = Math.Max(1, (int)(raw.BitsPerSample / 8));
            int channels = (int)raw.Channels;
            int frameSize = channels * bytesPerSample;
            if (frameSize <= 0)
                return;

            int srcFrames = raw.PCM.Length / frameSize;
            double fileDur = srcFrames / (double)raw.SampleRate;
            if (fileDur <= 1e-4)
                return;

            for (int d = 0; d < totalFrames; d++)
            {
                double t = d / (double)ExportSampleRate;
                float vf = (float)(t / videoDt);
                int i0 = Math.Clamp((int)Math.Floor(vf), 0, frames.Count - 1);
                int i1 = Math.Min(i0 + 1, frames.Count - 1);
                float frac = Math.Clamp(vf - i0, 0f, 1f);
                float vol = Math.Clamp(frames[i0].RainVolume + (frames[i1].RainVolume - frames[i0].RainVolume) * frac, 0f, 2f);
                if (vol <= 1e-5f)
                    continue;

                double srcTime = t % fileDur;
                if (srcTime < 0)
                    srcTime += fileDur;
                double srcFrameExact = srcTime * raw.SampleRate;
                int srcFrame0 = (int)Math.Floor(srcFrameExact);
                if (srcFrame0 < 0)
                    continue;
                srcFrame0 %= srcFrames;
                int srcFrame1 = (srcFrame0 + 1) % srcFrames;
                float sfrac = (float)(srcFrameExact - Math.Floor(srcFrameExact));

                ReadStereoSample(raw, srcFrame0, bytesPerSample, channels, out float l0, out float r0);
                ReadStereoSample(raw, srcFrame1, bytesPerSample, channels, out float l1, out float r1);
                int di = d * 2;
                mix[di] += (l0 + (l1 - l0) * sfrac) * vol;
                mix[di + 1] += (r0 + (r1 - r0) * sfrac) * vol;
            }
        }

        private static Vector3 LerpDir(Vector3 a, Vector3 b, float t, Vector3 fallback)
        {
            Vector3 d = Vector3.Lerp(a, b, t);
            return d.LengthSquared > 1e-8f ? Vector3.Normalize(d) : fallback;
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

                double srcTime = seg.SourceStart + d / (double)ExportSampleRate;
                double srcFrameExact = srcTime * srcRate;

                if (seg.Looping && srcFrames > 0 && srcRate > 1e-4)
                {
                    double fileDur = srcFrames / srcRate;
                    if (fileDur > 1e-4)
                    {
                        srcTime %= fileDur;
                        if (srcTime < 0)
                            srcTime += fileDur;
                        srcFrameExact = srcTime * srcRate;
                    }
                }

                if (srcFrameExact < 0)
                    continue;

                int srcFrame0 = (int)Math.Floor(srcFrameExact);
                if (srcFrame0 < 0)
                    continue;
                if (srcFrame0 >= srcFrames)
                {
                    if (!seg.Looping)
                        continue;
                    srcFrame0 %= srcFrames;
                }

                int srcFrame1 = seg.Looping
                    ? (srcFrame0 + 1) % srcFrames
                    : Math.Min(srcFrame0 + 1, srcFrames - 1);
                float frac = (float)(srcFrameExact - Math.Floor(srcFrameExact));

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
