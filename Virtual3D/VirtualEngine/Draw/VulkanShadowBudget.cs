using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// VRAM-governed point-light shadow quality.
    ///
    /// Each point light's shadow cube costs 6 faces × (D32 depth 4 B + RGBA16F colour 8 B) × size².
    /// Every frame the governor:
    ///   1. Scores each shadow-casting point light by how much light it throws onto the camera
    ///      (intensity × range² / distance² — an inverse-square illuminance proxy). Dim, distant
    ///      lights that the player can barely see rank low.
    ///   2. Works out a byte budget from live VRAM: whatever is free above a safety margin,
    ///      capped at a share of DEVICE_LOCAL. Shadows never take the whole card.
    ///   3. Water-fills that budget. While over budget, the lowest-scoring light is halved
    ///      (halving the face size quarters its cost, so a single step frees the most VRAM per
    ///      visual loss on the least important light). While under budget, the highest-scoring
    ///      lights are restored one step at a time.
    ///   4. Hysteresis: downgrades happen immediately (you must not run out of VRAM), upgrades
    ///      wait a cooldown per light so a flickering budget does not thrash cube re-creation.
    ///
    /// Output is written to <see cref="ELight.EffectiveShadowResolution"/>, which the shadow
    /// passes read in place of the requested <see cref="ELight.ShadowResolution"/>.
    /// </summary>
    internal sealed class VulkanShadowBudget
    {
        /// <summary>Master switch (debug / A-B testing).</summary>
        public static bool Enabled = true;

        /// <summary>Shadows may use at most this share of DEVICE_LOCAL heap.</summary>
        public const double HeapShareCap = 0.35;

        /// <summary>Leave this fraction of the heap free for the rest of the frame.</summary>
        public const double SafetyFraction = 0.92;

        /// <summary>Never go below this face size (matches LightShadowQualityUtil.RetroPixels).</summary>
        public const int MinFacePixels = 512;

        private const long UpgradeCooldownMs = 2000;

        private sealed class LightState
        {
            public int Tier;          // last governed face size (0 = none yet)
            public long ChangedMs;    // last time the tier changed
        }

        private readonly Dictionary<int, LightState> _state = new();
        private long _lastLogMs;

        /// <summary>Bytes one shadow cube of the given face size costs (colour + depth, 6 faces).</summary>
        public static ulong CubeBytes(int facePixels)
        {
            ulong s = (ulong)facePixels;
            return 6ul * s * s * (4ul + 8ul);
        }

        private struct Candidate
        {
            public int Entity;
            public float Score;
            public int Want;   // requested face size (after settings / GPU clamps)
            public int Tier;   // governed face size this frame
        }

        // ---------------------------------------------------------------------------------
        // Slot mode (Settings → Budget → Shadow Light Budget)
        // A fixed pool of cube maps, allocated once. Each frame the most important lights
        // are assigned a slot; everything else casts no point shadow. Slots are reassigned
        // only when a challenger clearly beats the holder, so cubes are not re-rendered
        // every time two lights trade places.
        // ---------------------------------------------------------------------------------

        /// <summary>A challenger must beat the slot holder by this factor to take its slot.</summary>
        public const float HolderBonus = 1.25f;

        private readonly int[] _slotOwner = new int[16]; // slot -> entity index, -1 = free
        private readonly Dictionary<int, int> _slotOfEntity = new();
        private readonly List<(int entity, float score)> _slotCands = new();
        private bool _slotOwnersInit;

        /// <summary>Slot mode active this frame (budget setting on).</summary>
        public static bool SlotModeActive => EngineSettings.ShadowBudgetActive;

        /// <summary>Entity → slot for this frame's assigned lights (slot mode only).</summary>
        public IReadOnlyDictionary<int, int> SlotOfEntity => _slotOfEntity;

        /// <summary>
        /// Assign this frame's point-shadow slots. <paramref name="invalidateSlot"/> is called for
        /// every slot whose owner changed, so the caller can drop that slot's cached faces.
        /// </summary>
        public void AssignSlots(List<int> lightIndices, ECSRegistry registry, Vector3 camPos, int slots, Light3DType type, Action<int> invalidateSlot)
        {
            slots = Math.Clamp(slots, 1, _slotOwner.Length);
            if (!_slotOwnersInit)
            {
                for (int i = 0; i < _slotOwner.Length; i++) _slotOwner[i] = -1;
                _slotOwnersInit = true;
            }

            _slotOfEntity.Clear();
            _slotCands.Clear();
            foreach (int e in lightIndices)
            {
                ELight l = registry.Lights[e];
                l.EffectiveShadowResolution = 0;
                registry.Lights[e] = l;
                if (!l.CastShadows || l.Type != type)
                    continue;

                Vector3 pos = registry.Transforms[e].WorldMatrix.ExtractTranslation();
                float dist = MathF.Max(Vector3.Distance(pos, camPos), 1f);
                float range = MathF.Max(l.Range, 0.1f);
                float score = MathF.Max(l.Intensity, 0f) * range * range / (dist * dist);
                // Spots: a narrow cone throws light onto fewer pixels, so weight by cone width.
                if (type == Light3DType.Spot)
                    score *= MathF.Max(0.05f, MathF.Sin(MathF.Max(l.OuterAngle, 1f) * MathF.PI / 180f));

                // Incumbents keep their slot unless beaten clearly.
                if (IndexOfOwner(e, slots) >= 0)
                    score *= HolderBonus;

                _slotCands.Add((e, score));
            }

            _slotCands.Sort((a, b) => b.score.CompareTo(a.score));
            int take = Math.Min(slots, _slotCands.Count);

            // Selected set = top `take` by adjusted score.
            // Keep incumbents in place where they are still selected; fill the rest into free slots.
            var selected = new HashSet<int>();
            for (int i = 0; i < take; i++) selected.Add(_slotCands[i].entity);

            var newOwner = new int[slots];
            for (int s = 0; s < slots; s++) newOwner[s] = -1;
            var placed = new HashSet<int>();
            for (int s = 0; s < slots; s++)
            {
                int owner = _slotOwner[s];
                if (owner >= 0 && selected.Contains(owner) && placed.Add(owner))
                    newOwner[s] = owner;
            }
            for (int i = 0; i < take; i++)
            {
                int e = _slotCands[i].entity;
                if (placed.Contains(e)) continue;
                for (int s = 0; s < slots; s++)
                {
                    if (newOwner[s] < 0) { newOwner[s] = e; placed.Add(e); break; }
                }
            }

            // Commit: invalidate changed slots, slots beyond the budget are released.
            for (int s = 0; s < _slotOwner.Length; s++)
            {
                int next = s < slots ? newOwner[s] : -1;
                if (_slotOwner[s] != next)
                {
                    _slotOwner[s] = next;
                    invalidateSlot(s);
                }
            }
            for (int s = 0; s < slots; s++)
            {
                if (newOwner[s] >= 0)
                    _slotOfEntity[newOwner[s]] = s;
            }
        }

        private int IndexOfOwner(int entity, int slots)
        {
            for (int s = 0; s < slots; s++)
                if (_slotOwner[s] == entity) return s;
            return -1;
        }

        /// <summary>
        /// Recompute governed face sizes for this frame's shadow-casting point lights.
        /// </summary>
        /// <param name="lightIndices">Active light entity indices (from the scene).</param>
        /// <param name="registry">ECS registry; <see cref="ELight.EffectiveShadowResolution"/> is written here.</param>
        /// <param name="camPos">Camera world position (for the importance score).</param>
        /// <param name="heapBytes">DEVICE_LOCAL heap size; <see cref="ulong.MaxValue"/> when unknown.</param>
        /// <param name="systemUsedBytes">Dedicated VRAM in use across all processes (0 if unknown).</param>
        public void Update(List<int> lightIndices, ECSRegistry registry, Vector3 camPos, ulong heapBytes, ulong systemUsedBytes)
        {
            var cands = new List<Candidate>(lightIndices.Count);
            foreach (int e in lightIndices)
            {
                ELight l = registry.Lights[e];
                l.EffectiveShadowResolution = 0;
                if (!l.CastShadows || l.Type != Light3DType.Point)
                {
                    registry.Lights[e] = l;
                    continue;
                }

                int want = EngineSettings.ResolveShadowMapPixels(
                    Light3DType.Point,
                    l.ShadowResolution > 0 ? l.ShadowResolution : LightShadowQualityUtil.MidPixels);

                Vector3 pos = registry.Transforms[e].WorldMatrix.ExtractTranslation();
                float dist = MathF.Max(Vector3.Distance(pos, camPos), 1f);
                float range = MathF.Max(l.Range, 0.1f);
                float score = MathF.Max(l.Intensity, 0f) * range * range / (dist * dist);

                cands.Add(new Candidate { Entity = e, Score = score, Want = want, Tier = want });
                registry.Lights[e] = l;
            }

            if (cands.Count == 0)
                return;

            // Start from last frame's governed tier (clamped to what the light now requests).
            for (int i = 0; i < cands.Count; i++)
            {
                var c = cands[i];
                if (_state.TryGetValue(c.Entity, out var st) && st.Tier > 0)
                    c.Tier = Math.Min(c.Want, st.Tier);
                cands[i] = c;
            }

            ulong budget = ComputeBudget(heapBytes, systemUsedBytes, cands);
            ulong total = 0;
            foreach (var c in cands) total += CubeBytes(c.Tier);

            // Order by importance, most important first.
            cands.Sort((a, b) => b.Score.CompareTo(a.Score));

            // Pass 1 — shed load: halve the least important light until we fit.
            while (total > budget)
            {
                int victim = -1;
                for (int i = cands.Count - 1; i >= 0; i--)
                {
                    if (cands[i].Tier > MinFacePixels) { victim = i; break; }
                }
                if (victim < 0) break; // everything already at the floor

                var c = cands[victim];
                int next = Math.Max(MinFacePixels, c.Tier / 2);
                total -= CubeBytes(c.Tier);
                total += CubeBytes(next);
                c.Tier = next;
                cands[victim] = c;
            }

            // Pass 2 — spend headroom: restore the most important lights one step at a time.
            long now = Environment.TickCount64;
            bool progressed = true;
            while (progressed)
            {
                progressed = false;
                for (int i = 0; i < cands.Count; i++)
                {
                    var c = cands[i];
                    if (c.Tier >= c.Want) continue;
                    if (!_state.TryGetValue(c.Entity, out var st) || now - st.ChangedMs < UpgradeCooldownMs)
                        continue;

                    int next = Math.Min(c.Want, c.Tier * 2);
                    ulong delta = CubeBytes(next) - CubeBytes(c.Tier);
                    if (total + delta > budget) continue;

                    total += delta;
                    c.Tier = next;
                    cands[i] = c;
                    progressed = true;
                }
            }

            // Publish and remember.
            int changed = 0;
            foreach (var c in cands)
            {
                ELight l = registry.Lights[c.Entity];
                l.EffectiveShadowResolution = c.Tier;
                registry.Lights[c.Entity] = l;

                if (!_state.TryGetValue(c.Entity, out var st))
                {
                    st = new LightState { Tier = 0, ChangedMs = 0 };
                    _state[c.Entity] = st;
                }
                if (st.Tier != c.Tier)
                {
                    st.Tier = c.Tier;
                    st.ChangedMs = now;
                    changed++;
                }
            }

            // Drop state for lights that stopped casting so the dictionary does not grow forever.
            if (_state.Count > cands.Count * 2 + 16)
            {
                var live = new HashSet<int>();
                foreach (var c in cands) live.Add(c.Entity);
                var stale = new List<int>();
                foreach (var k in _state.Keys) if (!live.Contains(k)) stale.Add(k);
                foreach (var k in stale) _state.Remove(k);
            }

            if (changed > 0 && now - _lastLogMs > 1000)
            {
                _lastLogMs = now;
                ulong after = 0;
                foreach (var c in cands) after += CubeBytes(c.Tier);
                EngineDiagnostics.PrintEditor(
                    $"[ShadowBudget] {cands.Count} point lights, budget {budget / (1024 * 1024)} MB, " +
                    $"shadow cubes {after / (1024 * 1024)} MB, {changed} changed");
            }
        }

        /// <summary>
        /// Shadow budget for this frame: free VRAM above the safety margin (excluding what our
        /// shadows already hold), capped at <see cref="HeapShareCap"/> of the heap.
        /// </summary>
        private static ulong ComputeBudget(ulong heapBytes, ulong systemUsedBytes, List<Candidate> cands)
        {
            if (heapBytes == ulong.MaxValue || heapBytes == 0)
                return ulong.MaxValue; // unknown heap: do not govern

            ulong ownShadow = 0;
            foreach (var c in cands) ownShadow += CubeBytes(c.Tier);

            ulong cap = (ulong)(heapBytes * HeapShareCap);
            ulong safe = (ulong)(heapBytes * SafetyFraction);
            ulong otherUsed = systemUsedBytes > ownShadow ? systemUsedBytes - ownShadow : 0;
            ulong free = safe > otherUsed ? safe - otherUsed : 0;

            return Math.Min(cap, free);
        }
    }
}
