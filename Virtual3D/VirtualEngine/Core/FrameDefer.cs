using System;
using System.Collections.Generic;

namespace Virtual3D.Core
{
    /// <summary>Moments in the main-thread frame where deferred work can run.</summary>
    public enum FramePhase
    {
        /// <summary>Start of the window update, before the active state updates.</summary>
        BeforeUpdate,

        /// <summary>End of <see cref="World.GameGraph.Update"/> for that graph.</summary>
        AfterGraphUpdate,

        /// <summary>After Jolt step + body sync inside <see cref="World.GameGraph.Update"/> (sim frames only).</summary>
        AfterPhysics,

        /// <summary>End of <see cref="World.GameGraph.UpdateAnimationMatrices"/>.</summary>
        AfterAnimationMatrices,

        /// <summary>Start of the active <see cref="UI.GameUI.Update"/>.</summary>
        BeforeUiUpdate,

        /// <summary>End of the active <see cref="UI.GameUI.Update"/>.</summary>
        AfterUiUpdate,

        /// <summary>Start of the active <see cref="UI.GameUI.Render"/>.</summary>
        BeforeUiPresent,

        /// <summary>End of the active <see cref="UI.GameUI.Render"/>.</summary>
        AfterUiPresent,

        /// <summary>Just before the active state's <c>RenderState</c>.</summary>
        BeforeRender,

        /// <summary>Just after the active state's <c>RenderState</c>.</summary>
        AfterRender,

        /// <summary>Before the swapchain image transitions to PresentSrc.</summary>
        BeforePresent,

        /// <summary>After swapchain present (same window as <see cref="LightWindow.AfterSwapchainPresent"/>).</summary>
        AfterPresent
    }

    /// <summary>How long a deferred callback stays registered.</summary>
    public enum DeferMode
    {
        /// <summary>Run once at the next matching phase, then remove.</summary>
        Once,

        /// <summary>Run every frame at that phase until cancelled.</summary>
        Always
    }

    /// <summary>Token returned by <see cref="FrameDefer.Add"/> / <see cref="FrameDefer.Once"/> / <see cref="FrameDefer.Always"/>.</summary>
    public readonly struct DeferHandle : IEquatable<DeferHandle>
    {
        internal DeferHandle(long id) => Id = id;

        internal long Id { get; }

        public bool IsValid => Id != 0;

        public bool Equals(DeferHandle other) => Id == other.Id;
        public override bool Equals(object? obj) => obj is DeferHandle other && Equals(other);
        public override int GetHashCode() => Id.GetHashCode();
        public static bool operator ==(DeferHandle a, DeferHandle b) => a.Id == b.Id;
        public static bool operator !=(DeferHandle a, DeferHandle b) => a.Id != b.Id;
    }

    /// <summary>
    /// Schedule a lambda for a specific frame moment. Use <see cref="DeferMode.Once"/> for
    /// one-shot work after layout/render settles, or <see cref="DeferMode.Always"/> for a
    /// lasting tick. Call sites are main-thread only; registration is lock-safe from any thread.
    /// </summary>
    /// <example>
    /// FrameDefer.Once(FramePhase.AfterUiPresent, () => RefreshOverlay());
    /// FrameDefer.Always(FramePhase.AfterGraphUpdate, () => SyncDebugDraw());
    /// </example>
    public static class FrameDefer
    {
        private sealed class Entry
        {
            public long Id;
            public FramePhase Phase;
            public DeferMode Mode;
            public Action Action = null!;
        }

        private static readonly object Gate = new();
        private static readonly List<Entry> Entries = new(32);
        private static long _nextId = 1;

        public static DeferHandle Once(FramePhase phase, Action action) =>
            Add(phase, action, DeferMode.Once);

        public static DeferHandle Always(FramePhase phase, Action action) =>
            Add(phase, action, DeferMode.Always);

        public static DeferHandle Add(FramePhase phase, Action action, DeferMode mode)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            lock (Gate)
            {
                long id = _nextId++;
                Entries.Add(new Entry
                {
                    Id = id,
                    Phase = phase,
                    Mode = mode,
                    Action = action
                });
                return new DeferHandle(id);
            }
        }

        public static bool Cancel(DeferHandle handle)
        {
            if (!handle.IsValid)
                return false;

            lock (Gate)
            {
                for (int i = 0; i < Entries.Count; i++)
                {
                    if (Entries[i].Id != handle.Id)
                        continue;
                    Entries.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        /// <summary>Drop every callback, or only those for <paramref name="phase"/>.</summary>
        public static void Clear(FramePhase? phase = null)
        {
            lock (Gate)
            {
                if (phase == null)
                {
                    Entries.Clear();
                    return;
                }

                FramePhase keepOut = phase.Value;
                for (int i = Entries.Count - 1; i >= 0; i--)
                {
                    if (Entries[i].Phase == keepOut)
                        Entries.RemoveAt(i);
                }
            }
        }

        /// <summary>Invoke every callback registered for <paramref name="phase"/>. Main thread.</summary>
        public static void Run(FramePhase phase)
        {
            List<Entry> batch;
            lock (Gate)
            {
                if (Entries.Count == 0)
                    return;

                batch = new List<Entry>(8);
                for (int i = 0; i < Entries.Count; i++)
                {
                    Entry e = Entries[i];
                    if (e.Phase == phase)
                        batch.Add(e);
                }

                if (batch.Count == 0)
                    return;
            }

            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    batch[i].Action();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[FrameDefer] {phase}: {ex.Message}");
                }
            }

            lock (Gate)
            {
                // Only strip Once entries that were in this batch (new Once from a
                // callback for the same phase stay for the next frame).
                for (int i = 0; i < batch.Count; i++)
                {
                    Entry ran = batch[i];
                    if (ran.Mode != DeferMode.Once)
                        continue;
                    for (int j = Entries.Count - 1; j >= 0; j--)
                    {
                        if (Entries[j].Id == ran.Id)
                        {
                            Entries.RemoveAt(j);
                            break;
                        }
                    }
                }
            }
        }
    }
}
