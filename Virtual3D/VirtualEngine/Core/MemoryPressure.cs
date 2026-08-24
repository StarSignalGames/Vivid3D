using System;
using System.Threading;

namespace Virtual3D.Core
{
    /// <summary>
    /// Notifies the editor when VRAM or system RAM is exhausted so the user can save and exit.
    /// </summary>
    public static class MemoryPressure
    {
        /// <summary>Fired on the allocating thread. UI handlers should marshal to the UI thread if needed.</summary>
        public static event Action<string>? Exhausted;

        private static int _promptOpen;

        public static void NotifyExhausted(string detail)
        {
            Console.WriteLine($"[Memory] Exhausted: {detail}");
            if (Interlocked.Exchange(ref _promptOpen, 1) != 0)
                return;

            try
            {
                Exhausted?.Invoke(detail);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Memory] Exhausted handler failed: {ex.Message}");
                Interlocked.Exchange(ref _promptOpen, 0);
            }
        }

        /// <summary>Allow another prompt after the user cancels.</summary>
        public static void ResetPromptGuard()
        {
            Interlocked.Exchange(ref _promptOpen, 0);
        }
    }
}
