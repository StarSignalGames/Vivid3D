using System;
using System.IO;
using System.Text;

namespace Virtual3D.Core
{
    /// <summary>
    /// Low-rate Bench5/6 GPU timing snapshot for agent/user inspection.
    /// EMA every frame in memory; disk write at most every 2s when values move.
    /// </summary>
    public static class BenchGpuTiming
    {
        public static string LogPath =>
            Path.Combine(@"C:\GameProjects\Virtual3D\docs", "bench_gpu_timing.txt");

        private const double FlushIntervalSec = 2.0;
        private const float FpsDelta = 2f;
        private const float MsDelta = 0.5f;
        private const float EmaAlpha = 0.12f;

        private static float _emaFps;
        private static float _emaVisMs;
        private static float _emaResolveMs;
        private static float _emaDeferredMs;
        private static float _emaCsmMs;
        private static int _lastC;
        private static int _lastNc;
        private static int _lastDraws;
        private static int _lastPool;
        private static int _fluxOrig;
        private static int _fluxAfter;
        private static int _fluxJobs;
        private static int _fluxState;
        private static string _fluxNote = "";
        private static string _lastScene = "";
        private static double _lastFlushSec = -999;
        private static float _flushedFps;
        private static float _flushedVis;
        private static bool _forceFlush;

        public static void NotifySceneChanged(string? sceneHint)
        {
            _lastScene = sceneHint ?? "";
            _forceFlush = true;
        }

        public static void NotifyCullModeChanged()
        {
            _forceFlush = true;
        }

        /// <summary>Call once per presented frame with latest GPU stamp ms (0 if unavailable).</summary>
        public static void Tick(
            float fps,
            int culled,
            int notCulled,
            int bvhDrawCount,
            int instancePool,
            float visMs,
            float resolveMs,
            float deferredMs,
            float csmMs,
            int fluxOrig = 0,
            int fluxAfter = 0,
            int fluxJobs = 0,
            int fluxState = 0,
            string? fluxNote = null)
        {
            _emaFps = Ema(_emaFps, fps);
            _emaVisMs = Ema(_emaVisMs, visMs);
            _emaResolveMs = Ema(_emaResolveMs, resolveMs);
            _emaDeferredMs = Ema(_emaDeferredMs, deferredMs);
            _emaCsmMs = Ema(_emaCsmMs, csmMs);
            _lastC = culled;
            _lastNc = notCulled;
            _lastDraws = bvhDrawCount;
            _lastPool = instancePool;
            _fluxOrig = fluxOrig;
            _fluxAfter = fluxAfter;
            _fluxJobs = fluxJobs;
            _fluxState = fluxState;
            if (!string.IsNullOrEmpty(fluxNote) && !string.Equals(_fluxNote, fluxNote, StringComparison.Ordinal))
            {
                _fluxNote = fluxNote;
                _forceFlush = true;
            }

            double now = Environment.TickCount64 / 1000.0;
            bool intervalOk = (now - _lastFlushSec) >= FlushIntervalSec;
            bool moved = MathF.Abs(_emaFps - _flushedFps) >= FpsDelta
                || MathF.Abs(_emaVisMs - _flushedVis) >= MsDelta;
            if (!_forceFlush && (!intervalOk || !moved))
                return;

            Flush(now);
        }

        /// <summary>Force a snapshot (e.g. end of F9 capture).</summary>
        public static void FlushNow()
        {
            Flush(Environment.TickCount64 / 1000.0);
        }

        private static float Ema(float prev, float sample)
        {
            if (prev <= 1e-6f)
                return sample;
            return prev + (sample - prev) * EmaAlpha;
        }

        private static void Flush(double nowSec)
        {
            _forceFlush = false;
            _lastFlushSec = nowSec;
            _flushedFps = _emaFps;
            _flushedVis = _emaVisMs;

            try
            {
                string dir = Path.GetDirectoryName(LogPath)!;
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var sb = new StringBuilder(512);
                sb.AppendLine("=== Bench GPU timing (EMA, low-rate) ===");
                sb.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"Scene: {(string.IsNullOrEmpty(_lastScene) ? "(unknown)" : _lastScene)}");
                sb.AppendLine($"Mode: {ProjectInfo.Mode} | Play={ProjectInfo.IsPlaySession}");
                sb.AppendLine($"FPS: {_emaFps:F1}");
                sb.AppendLine($"Cull C: {_lastC}  NC: {_lastNc}  BVH draws: {_lastDraws}  Pool: {_lastPool}");
                sb.AppendLine($"GPU Vis: {_emaVisMs:F2} ms");
                sb.AppendLine($"GPU Resolve: {_emaResolveMs:F2} ms");
                sb.AppendLine($"GPU Deferred: {_emaDeferredMs:F2} ms");
                sb.AppendLine($"GPU CSM: {_emaCsmMs:F2} ms");
                sb.AppendLine($"Flux: meshlets={(_fluxState & 1) != 0} cut={(_fluxState & 2) != 0} ready={(_fluxState & 4) != 0} jobs={_fluxJobs} orig={_fluxOrig} after={_fluxAfter} {_fluxNote}");
                sb.AppendLine();
                sb.AppendLine("Notes: Vis ≫ Resolve ⇒ triangle/draw bound. BVH draws ≪ NC ⇒ instanced merge OK.");
                File.WriteAllText(LogPath, sb.ToString());
            }
            catch
            {
                // Never hitch the frame on logging failure.
            }
        }
    }
}
