using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Periodic fullscreen digital glitch for menus/logos — as if the image is arriving
    /// over an unstable futuristic data link. Idle frames are left untouched; bursts run
    /// a fragment shader (scanline jitter, true RGB split, block remap).
    /// </summary>
    public sealed class DigitalGlitchFilter : IDisposable
    {
        private Tex2D? _capture;
        private readonly Random _rng = new();
        private float _time;
        private float _nextBurstAt;
        private float _burstEnd;
        private float _burstDuration;
        private float _burstPeak;
        private int _burstKind;
        private bool _disposed;

        public bool Enabled { get; set; } = true;

        /// <summary>Seconds between bursts (randomized).</summary>
        public float MinInterval { get; set; } = 1.7f;
        public float MaxInterval { get; set; } = 4.4f;

        /// <summary>How long a burst lasts.</summary>
        public float MinBurst { get; set; } = 0.06f;
        public float MaxBurst { get; set; } = 0.22f;

        /// <summary>Overall tear / split scale (1 = default).</summary>
        public float Strength { get; set; } = 1f;

        /// <summary>Horizontal RGB channel split in pixels (scaled by burst intensity).</summary>
        public float RgbSplit { get; set; } = 8f;

        /// <summary>Scanline bands across the captured height. Higher = thinner tears.</summary>
        public float BandCount { get; set; } = 48f;

        /// <summary>Macroblock size in pixels for digital remaps.</summary>
        public float BlockPx { get; set; } = 28f;

        public DigitalGlitchFilter()
        {
            ScheduleNextBurst(first: true);
        }

        public bool AutoBursts { get; set; } = true;

        public bool IsBursting => Enabled && _time < _burstEnd && _burstPeak > 0.001f;

        /// <summary>Fire a burst immediately (signal lock / handshake).</summary>
        public void TriggerBurst(bool hit = true, float peakMul = 1.2f)
        {
            if (!Enabled || _disposed)
                return;
            _burstKind = hit ? 1 : 0;
            _burstDuration = hit ? 0.16f : 0.08f;
            _burstPeak = (hit ? 0.88f : 0.5f) * peakMul * Strength;
            _burstEnd = _time + _burstDuration;
            _nextBurstAt = _burstEnd + Lerp(MinInterval, MaxInterval, (float)_rng.NextDouble());
        }

        public void Update(float dt)
        {
            if (!Enabled || _disposed)
                return;

            _time += Math.Max(0f, dt);
            if (AutoBursts && _time >= _nextBurstAt && _time >= _burstEnd)
                BeginBurst();
        }

        /// <summary>
        /// After the menu/logo has been drawn, capture that rect and blit it through
        /// the glitch shader if a burst is active. No-op between bursts.
        /// </summary>
        public void Apply(Draw2D renderer, Vector2 localPos, Vector2 localSize, float minIntensity = 0f)
        {
            if (!Enabled || renderer == null || localSize.X < 2f || localSize.Y < 2f)
                return;
            if (!renderer.CanCaptureSwapchainBackdrop)
                return;

            float env = Math.Max(BurstEnvelope(), minIntensity);
            if (env < 0.02f)
                return;

            if (!TryCapture(renderer, localPos, localSize) || _capture == null)
                return;

            renderer.DrawGlitched(
                localPos, localSize, _capture,
                env, _time, RgbSplit, BandCount, BlockPx);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _capture?.Dispose();
            _capture = null;
        }

        private void BeginBurst()
        {
            _burstKind = _rng.NextDouble() < 0.32 ? 1 : 0; // 0 = tick, 1 = hit
            bool hit = _burstKind == 1;
            _burstDuration = Lerp(MinBurst, MaxBurst, (float)_rng.NextDouble());
            if (hit)
                _burstDuration *= 1.35f;
            _burstPeak = (hit ? 0.72f : 0.38f) * (0.7f + 0.3f * (float)_rng.NextDouble()) * Strength;
            _burstEnd = _time + _burstDuration;
            ScheduleNextBurst(first: false);

            // Occasional double-tap: another hit right after this one.
            if (hit && _rng.NextDouble() < 0.28)
                _nextBurstAt = _burstEnd + 0.08f + 0.18f * (float)_rng.NextDouble();
        }

        private void ScheduleNextBurst(bool first)
        {
            float wait = Lerp(MinInterval, MaxInterval, (float)_rng.NextDouble());
            if (first)
                wait = 0.45f + 0.9f * (float)_rng.NextDouble();
            _nextBurstAt = _time + wait;
        }

        private float BurstEnvelope()
        {
            float remaining = _burstEnd - _time;
            if (remaining <= 0f || _burstDuration < 1e-4f)
                return 0f;
            float t = 1f - remaining / _burstDuration;
            float attack = Math.Clamp(t / 0.18f, 0f, 1f);
            float decay = Math.Clamp((1f - t) / 0.72f, 0f, 1f);
            float env = Math.Min(attack, decay);
            return _burstPeak * env * env * (3f - 2f * env);
        }

        private bool TryCapture(Draw2D renderer, Vector2 localPos, Vector2 localSize)
        {
            Vector2 p0 = renderer.ProjectToScreen(localPos.X, localPos.Y);
            Vector2 p1 = renderer.ProjectToScreen(localPos.X + localSize.X, localPos.Y);
            Vector2 p2 = renderer.ProjectToScreen(localPos.X, localPos.Y + localSize.Y);
            Vector2 p3 = renderer.ProjectToScreen(localPos.X + localSize.X, localPos.Y + localSize.Y);

            float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
            float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
            float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
            float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

            int x = (int)MathF.Floor(minX);
            int y = (int)MathF.Floor(minY);
            int w = Math.Max(1, (int)MathF.Ceiling(maxX - minX));
            int h = Math.Max(1, (int)MathF.Ceiling(maxY - minY));

            int fbH = renderer.CurrentHeight;
            if (fbH > 0)
                y = fbH - y - h;

            _capture ??= new Tex2D();
            return renderer.TryCaptureSwapchainRegion(x, y, w, h, _capture);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
    }
}
