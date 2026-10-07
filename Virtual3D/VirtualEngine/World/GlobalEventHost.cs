using System;
using System.Collections.Generic;

namespace Virtual3D.World
{
    /// <summary>
    /// Owns <see cref="EventRunner"/> instances that outlive the cinematic / action that started them.
    /// Ticked every play frame from the active graph or map; cleared when play stops.
    /// </summary>
    public static class GlobalEventHost
    {
        private static readonly List<EventRunner> Runners = new();

        public static int ActiveCount => Runners.Count;

        public static IReadOnlyList<EventRunner> ActiveRunners => Runners;

        public static bool Contains(EventRunner? runner)
            => runner != null && Runners.Contains(runner);

        public static void Register(EventRunner runner)
        {
            if (runner == null)
                return;
            if (!Runners.Contains(runner))
                Runners.Add(runner);
        }

        public static void Unregister(EventRunner runner)
        {
            if (runner == null)
                return;
            Runners.Remove(runner);
        }

        /// <summary>Advance all active global event runners.</summary>
        public static void Update(float dt)
        {
            // Inventory / system menus freeze waits and nested StartEvent runners.
            if (Virtual3D.Core.GameManager.ArePlaySystemsPaused)
                return;

            for (int i = Runners.Count - 1; i >= 0; i--)
            {
                if (i >= Runners.Count)
                    continue;
                Runners[i].Update(dt);
            }
        }

        /// <summary>Stop and discard every active runner (play stop / session reset).</summary>
        public static void Clear()
        {
            if (Runners.Count == 0)
                return;

            var copy = Runners.ToArray();
            Runners.Clear();
            foreach (var runner in copy)
            {
                try
                {
                    runner.ForceStop();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GlobalEventHost] ForceStop failed: {ex.Message}");
                }
            }
        }
    }
}
