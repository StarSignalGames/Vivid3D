using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Ring-buffer of RT/raster/present milestones. Dump on fence timeouts to find what
    /// was in flight when the graphics queue wedged.
    /// </summary>
    public static class RtHangDiag
    {
        public static bool Enabled { get; set; } = true;

        private const int Capacity = 64;
        private static readonly string[] _lines = new string[Capacity];
        private static readonly long[] _ticks = new long[Capacity];
        private static int _write;
        private static int _count;
        private static readonly object _lock = new();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();

        private static int _rasterSubmitCount;
        private static int _rtSubmitCount;
        private static int _traceRaysRecordedCount;
        private static int _tlasBuildCount;
        private static int _presentOkCount;
        private static int _presentFailCount;
        private static int _rasterTimeoutCount;
        private static int _transferTimeoutCount;

        /// <summary>Last RT record summary (overwritten each RenderECS record).</summary>
        public static string LastRtRecordSummary { get; private set; } = "(none)";

        public static void Note(string message)
        {
            if (!Enabled)
                return;
            lock (_lock)
            {
                int i = _write;
                _lines[i] = message;
                _ticks[i] = _clock.ElapsedMilliseconds;
                _write = (i + 1) % Capacity;
                if (_count < Capacity)
                    _count++;
            }
        }

        public static void NoteRasterSubmit(int frameIdx, bool recorded)
        {
            Interlocked.Increment(ref _rasterSubmitCount);
            Note($"Raster SUBMIT frame={frameIdx} recorded={recorded} totalSubmits={_rasterSubmitCount}");
        }

        public static void NoteRtRecord(
            int frameIdx,
            int renderables,
            int instCount,
            bool blasReady,
            bool hasQuarantine,
            bool blasFenceIdle,
            bool tlasBuilt,
            bool hasRtGeometry,
            bool suspended,
            int pendingBlas,
            int w,
            int h)
        {
            LastRtRecordSummary =
                $"frame={frameIdx} renderables={renderables} inst={instCount} " +
                $"blasReady={blasReady} quarantine={hasQuarantine} fenceIdle={blasFenceIdle} " +
                $"tlasBuilt={tlasBuilt} traceRays={hasRtGeometry} suspended={suspended} " +
                $"pendingBlas={pendingBlas} extent={w}x{h}";
            if (tlasBuilt)
                Interlocked.Increment(ref _tlasBuildCount);
            if (hasRtGeometry)
                Interlocked.Increment(ref _traceRaysRecordedCount);
            Note($"RT RECORD {LastRtRecordSummary}");
        }

        public static void NoteRtSubmit(int frameIdx, bool hybrid)
        {
            Interlocked.Increment(ref _rtSubmitCount);
            Note($"RT SUBMIT frame={frameIdx} hybrid={hybrid} totalRtSubmits={_rtSubmitCount} totalTraceRecorded={_traceRaysRecordedCount}");
        }

        public static void NotePresent(string outcome)
        {
            if (outcome.Contains("ok", StringComparison.OrdinalIgnoreCase) || outcome == "Succeeded")
                Interlocked.Increment(ref _presentOkCount);
            else
                Interlocked.Increment(ref _presentFailCount);
            Note($"PRESENT {outcome} ok={_presentOkCount} fail={_presentFailCount}");
        }

        public static void NoteBlas(string msg) => Note($"BLAS {msg}");

        public static void Dump(string reason)
        {
            if (!Enabled)
                return;

            var sb = new StringBuilder(2048);
            sb.AppendLine("======== RtHangDiag DUMP ========");
            sb.AppendLine($"reason: {reason}");
            sb.AppendLine($"elapsedMs={_clock.ElapsedMilliseconds}");
            sb.AppendLine($"counters: rasterSubmit={_rasterSubmitCount} rtSubmit={_rtSubmitCount} " +
                          $"traceRecorded={_traceRaysRecordedCount} tlasBuild={_tlasBuildCount} " +
                          $"presentOk={_presentOkCount} presentFail={_presentFailCount} " +
                          $"rasterTimeout={_rasterTimeoutCount} transferTimeout={_transferTimeoutCount}");
            sb.AppendLine($"lastRtRecord: {LastRtRecordSummary}");
            sb.AppendLine("--- recent events (oldest→newest) ---");

            lock (_lock)
            {
                int n = _count;
                int start = (_write - n + Capacity) % Capacity;
                for (int k = 0; k < n; k++)
                {
                    int i = (start + k) % Capacity;
                    sb.Append('[').Append(_ticks[i]).Append("ms] ").AppendLine(_lines[i]);
                }
            }

            sb.AppendLine("======== end RtHangDiag ========");
            EngineDiagnostics.PrintEditorError(sb.ToString());
        }

        public static void OnRasterTimeout(int frameIdx)
        {
            Interlocked.Increment(ref _rasterTimeoutCount);
            Dump($"Raster fence timeout frame={frameIdx}");
        }

        public static void OnTransferTimeout(string detail)
        {
            Interlocked.Increment(ref _transferTimeoutCount);
            Dump($"Transfer/PresentSrc timeout: {detail}");
        }
    }
}
