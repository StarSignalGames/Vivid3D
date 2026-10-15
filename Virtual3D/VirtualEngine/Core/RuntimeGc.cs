using System.Runtime;

namespace Virtual3D.Core
{
    /// <summary>
    /// Process-wide GC policy for the realtime loop.
    /// Full collections stay on scene loads. Update, render, and UI passes do not collect.
    /// </summary>
    public static class RuntimeGc
    {
        private static int _configured;

        public static void EnableSustainedLowLatency()
        {
            if (System.Threading.Interlocked.Exchange(ref _configured, 1) != 0)
                return;

            try
            {
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            }
            catch (InvalidOperationException)
            {
                // Concurrent GC is off, or this runtime does not support the mode.
            }
        }

        /// <summary>Scene load and other transitional boundaries only.</summary>
        public static void CollectAtTransition()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();
        }
    }
}
