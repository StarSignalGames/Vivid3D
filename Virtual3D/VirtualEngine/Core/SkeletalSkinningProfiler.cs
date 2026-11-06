using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Virtual3D.Core
{
    /// <summary>
    /// Aggregated CPU timings for blend-space → bone matrices → GPU skin dispatch → resolve hooks.
    /// Flushes a summary every 5 seconds to <c>skinningProfile.txt</c> (does not log every frame).
    /// </summary>
    public static class SkeletalSkinningProfiler
    {
        /// <summary>When false, all hooks are no-ops.</summary>
        public static bool Enabled { get; set; } = false;

        public const double FlushIntervalSeconds = 5.0;

        public enum Bucket
        {
            BlendSpaceUpdate = 0,
            BlendSpaceApplyClip,
            BlendSpaceMultiBlend,
            AnimMatricesTotal,
            AnimMatricesBones,
            AnimMatricesBvhRefit,
            BakeSkeletalAabb,
            CompUpdateBoneMatrices,
            UploadBoneBuffer,
            RecordGpuSkin,
            RefreshSkinnedAddresses,
            ResolveSkeletalRelated,
            Count
        }

        private static readonly string[] BucketNames =
        {
            "BlendSpace.Update",
            "BlendSpace.ApplyClip",
            "BlendSpace.MultiBlend",
            "UpdateAnimationMatrices",
            "UpdateBoneMatrices (comp)",
            "BVH Refit (anim path)",
            "BakeToECS skeletal AABB",
            "SkeletalMesh.UpdateBoneMatrices",
            "Upload bone SSBO",
            "RecordRasterSkeletalSkinning",
            "Refresh skinned vertex addresses",
            "Resolve (when skeletal present)",
        };

        private static readonly long[] _ticks = new long[(int)Bucket.Count];
        private static readonly int[] _calls = new int[(int)Bucket.Count];

        private static long _windowStartTimestamp = Stopwatch.GetTimestamp();
        private static int _frames;
        private static int _blendSpacePlayers;
        private static int _blendSingleClip;
        private static int _blendMulti;
        private static int _skeletalInstances;
        private static int _skinVerts;
        private static int _skinPasses;
        private static int _bvhRefits;
        private static int _resolveFull;
        private static int _resolvePatch;
        private static int _resolveSkip;
        private static string _lastResolveMode = "";
        private static string? _lastWrittenPath;
        private static int _flushIndex;
        private static readonly object _flushLock = new();

        public static string? LastWrittenPath => _lastWrittenPath;

        public static void ResetWindow()
        {
            for (int i = 0; i < _ticks.Length; i++)
            {
                Interlocked.Exchange(ref _ticks[i], 0);
                Interlocked.Exchange(ref _calls[i], 0);
            }
            Interlocked.Exchange(ref _frames, 0);
            Interlocked.Exchange(ref _blendSpacePlayers, 0);
            Interlocked.Exchange(ref _blendSingleClip, 0);
            Interlocked.Exchange(ref _blendMulti, 0);
            Interlocked.Exchange(ref _skeletalInstances, 0);
            Interlocked.Exchange(ref _skinVerts, 0);
            Interlocked.Exchange(ref _skinPasses, 0);
            Interlocked.Exchange(ref _bvhRefits, 0);
            Interlocked.Exchange(ref _resolveFull, 0);
            Interlocked.Exchange(ref _resolvePatch, 0);
            Interlocked.Exchange(ref _resolveSkip, 0);
            _windowStartTimestamp = Stopwatch.GetTimestamp();
        }

        public static long Begin() => Enabled ? Stopwatch.GetTimestamp() : 0;

        public static void End(Bucket bucket, long startTimestamp)
        {
            if (!Enabled || startTimestamp == 0)
                return;
            long dt = Stopwatch.GetTimestamp() - startTimestamp;
            if (dt < 0)
                return;
            Interlocked.Add(ref _ticks[(int)bucket], dt);
            Interlocked.Increment(ref _calls[(int)bucket]);
        }

        public static void AddCall(Bucket bucket) => Interlocked.Increment(ref _calls[(int)bucket]);

        public static void NoteBlendSpacePlayer() => Interlocked.Increment(ref _blendSpacePlayers);

        public static void NoteBlendSingleClip() => Interlocked.Increment(ref _blendSingleClip);

        public static void NoteBlendMulti() => Interlocked.Increment(ref _blendMulti);

        public static void NoteBvhRefit() => Interlocked.Increment(ref _bvhRefits);

        public static void NoteSkinDispatch(int instances, int verts, int passCount)
        {
            if (!Enabled)
                return;
            // Keep latest-frame snapshot for the window average via summing then / frames.
            Interlocked.Add(ref _skeletalInstances, instances);
            Interlocked.Add(ref _skinVerts, verts);
            Interlocked.Add(ref _skinPasses, passCount);
        }

        public static void NoteResolveMode(string mode)
        {
            if (!Enabled || string.IsNullOrEmpty(mode))
                return;
            _lastResolveMode = mode;
            if (mode.Contains("full", StringComparison.OrdinalIgnoreCase)
                || mode.Contains("lod-change", StringComparison.OrdinalIgnoreCase)
                || mode == "init")
                Interlocked.Increment(ref _resolveFull);
            else if (mode.Contains("patch", StringComparison.OrdinalIgnoreCase)
                     || mode.Contains("slot-fill", StringComparison.OrdinalIgnoreCase)
                     || mode.Contains("view-only", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref _resolvePatch);
            else
                // skipped / skeletal-addr / view-skip / skipped-no-lod
                Interlocked.Increment(ref _resolveSkip);
        }

        /// <summary>Call once per rendered frame (after skeletal work). Flushes every 5s.</summary>
        public static void EndFrame()
        {
            if (!Enabled)
                return;

            Interlocked.Increment(ref _frames);

            double elapsed = (Stopwatch.GetTimestamp() - _windowStartTimestamp) / (double)Stopwatch.Frequency;
            if (elapsed < FlushIntervalSeconds)
                return;

            lock (_flushLock)
            {
                elapsed = (Stopwatch.GetTimestamp() - _windowStartTimestamp) / (double)Stopwatch.Frequency;
                if (elapsed < FlushIntervalSeconds)
                    return;
                FlushUnlocked(elapsed);
                ResetWindow();
            }
        }

        private static double TicksToMs(long ticks) =>
            ticks * 1000.0 / Stopwatch.Frequency;

        private static void FlushUnlocked(double windowSec)
        {
            int frames = Math.Max(Volatile.Read(ref _frames), 1);
            double fps = frames / Math.Max(windowSec, 1e-6);

            var sb = new StringBuilder(2048);
            sb.AppendLine("========== Skeletal / BlendSpace / Skinning profile ==========");
            sb.Append("flush #").Append(++_flushIndex)
                .Append("  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
                .Append("  window=").Append(windowSec.ToString("0.00")).Append('s')
                .Append("  frames=").Append(frames)
                .Append("  ~FPS=").Append(fps.ToString("0.0"))
                .Append("  bindPoseNoSkin=").Append(Virtual3D.Draw.GameRenderer.DebugBindPoseNoSkinning ? "ON" : "off")
                .AppendLine();
            sb.Append("blendSpace updates/frame≈").Append((Volatile.Read(ref _blendSpacePlayers) / (double)frames).ToString("0.00"))
                .Append("  singleClip=").Append(Volatile.Read(ref _blendSingleClip))
                .Append("  multiBlend=").Append(Volatile.Read(ref _blendMulti))
                .AppendLine();
            sb.Append("skin instances/frame≈").Append((Volatile.Read(ref _skeletalInstances) / (double)frames).ToString("0.00"))
                .Append("  verts/frame≈").Append((Volatile.Read(ref _skinVerts) / (double)frames).ToString("0"))
                .Append("  skinPasses/frame≈").Append((Volatile.Read(ref _skinPasses) / (double)frames).ToString("0.00"))
                .AppendLine();
            sb.Append("BVH refits=").Append(Volatile.Read(ref _bvhRefits))
                .Append("  resolve full=").Append(Volatile.Read(ref _resolveFull))
                .Append(" patch=").Append(Volatile.Read(ref _resolvePatch))
                .Append(" skip=").Append(Volatile.Read(ref _resolveSkip))
                .Append("  lastMode=").Append(_lastResolveMode)
                .AppendLine();
            sb.AppendLine("--- CPU ms / frame (avg) | total ms | calls ---");

            double sumCpu = 0;
            for (int i = 0; i < (int)Bucket.Count; i++)
            {
                long t = Volatile.Read(ref _ticks[i]);
                int c = Volatile.Read(ref _calls[i]);
                double totalMs = TicksToMs(t);
                double perFrame = totalMs / frames;
                sumCpu += perFrame;
                sb.Append(BucketNames[i].PadRight(36))
                    .Append(perFrame.ToString("0.000").PadLeft(8)).Append(" ms/f  ")
                    .Append(totalMs.ToString("0.1").PadLeft(8)).Append(" ms  ")
                    .Append("calls=").Append(c)
                    .AppendLine();
            }

            sb.Append("SUM all buckets (nested overlap)".PadRight(36))
                .Append(sumCpu.ToString("0.000").PadLeft(8)).Append(" ms/f")
                .AppendLine();
            sb.AppendLine("Nested: ApplyClip/Multi inside BlendSpace.Update; CompUpdateBoneMatrices inside AnimMatricesBones.");
            sb.AppendLine("GPU skin kernel time is NOT measured here (CPU record only) — verts/frame shows dispatch size.");
            sb.AppendLine();

            string text = sb.ToString();
            foreach (string path in ResolveOutputPaths())
            {
                try
                {
                    File.AppendAllText(path, text);
                    _lastWrittenPath = path;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SkeletalSkinningProfiler] write failed '{path}': {ex.Message}");
                }
            }

            if (_lastWrittenPath != null && _flushIndex <= 2)
                Console.WriteLine($"[SkeletalSkinningProfiler] wrote {_lastWrittenPath}");
        }

        private static string[] ResolveOutputPaths()
        {
            // BaseDirectory (next to editor/player) + project root when set.
            string basePath = Path.Combine(AppContext.BaseDirectory, "skinningProfile.txt");
            string? projectPath = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                    projectPath = Path.Combine(ProjectInfo.CurrentProjectPath, "skinningProfile.txt");
            }
            catch
            {
                /* ProjectInfo may be early */
            }

            if (projectPath != null
                && !string.Equals(projectPath, basePath, StringComparison.OrdinalIgnoreCase))
                return new[] { basePath, projectPath };
            return new[] { basePath };
        }
    }
}
