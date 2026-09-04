using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw.Particles
{
    /// <summary>
    /// Cinematic scrub: CPU SimulateTo into a CPU cache, then (after a GPU fence) pin into
    /// the particle pool and draw from dedicated alive-index buffers + descriptor sets that
    /// GPU simulate never touches. Rain keeps simulating on the normal path.
    /// </summary>
    public sealed unsafe partial class ParticleSystemManager
    {
        /// <summary>Unused for scrub (kept for PlayOnce clear). Rain must not be frozen.</summary>
        public bool HoldSimulation { get; set; }

        public float ScrubFixedDeltaTime { get; set; } = 1f / 20f;
        public int ScrubMaxSteps { get; set; } = 16;

        private readonly HashSet<uint> _pinnedScrubEmitterIds = new();
        private readonly List<GpuParticle> _pinnedScrubParticles = new();
        private readonly List<uint> _pinnedScrubSlotIndices = new();
        private ulong _lastSimulateEmitterKey;
        private float _lastSimulateAge = float.NaN;
        private bool _scrubGpuDirty;

        private VulkanBuffer? _scrubAliveQuads;
        private VulkanBuffer? _scrubAliveRibbon;
        private VulkanBuffer? _scrubAliveLightning;
        private VulkanBuffer? _scrubAliveForceField;
        private VulkanBuffer? _scrubAliveAfterburner;
        private int _scrubQuadCount;
        private int _scrubRibbonCount;
        private int _scrubLightningCount;
        private int _scrubForceFieldCount;
        private int _scrubAfterburnerCount;

        /// <summary>True when a cinematic one-shot scrub overlay should be drawn.</summary>
        public bool HasPinnedScrubParticles =>
            _pinnedScrubParticles.Count > 0
            || _scrubQuadCount + _scrubRibbonCount + _scrubLightningCount
                + _scrubForceFieldCount + _scrubAfterburnerCount > 0;

        /// <summary>
        /// Rebuild emitters from t=0 to <paramref name="ageSeconds"/> and mark for overlay pin.
        /// Caller must pose the FX node at the one-shot key time first. GPU writes happen in
        /// <see cref="PrepareScrubOverlayForDraw"/> after the frame fence.
        /// </summary>
        public void SimulateEmittersTo(
            IReadOnlyList<GpuParticleEmitter> emitters,
            float ageSeconds,
            Vector3 gravity,
            float drag = 0.05f)
        {
            if (emitters == null || emitters.Count == 0 || !_pipelinesReady)
                return;

            ageSeconds = Math.Max(0f, ageSeconds);
            EnsureScrubDrawBuffers();

            ulong emitterKey = 0;
            foreach (var e in emitters)
            {
                if (e == null) continue;
                emitterKey = emitterKey * 16777619u ^ (e.EmitterId & 0xFFFFu);
            }

            // Coarse skip only for tiny jitter — scrub must track the playhead every frame.
            if (emitterKey == _lastSimulateEmitterKey
                && !float.IsNaN(_lastSimulateAge)
                && Math.Abs(ageSeconds - _lastSimulateAge) < (1f / 120f)
                && HasPinnedScrubParticles)
            {
                return;
            }

            _lastSimulateEmitterKey = emitterKey;
            _lastSimulateAge = ageSeconds;

            ClearPendingAgeBoostsForEmitters(emitters);

            float fixedDt = ScrubFixedDeltaTime > 1e-5f ? ScrubFixedDeltaTime : 1f / 30f;
            int maxSteps = Math.Max(1, ScrubMaxSteps);
            int steps = ageSeconds <= 1e-6f
                ? 1
                : Math.Clamp((int)Math.Ceiling(ageSeconds / fixedDt + 1e-6f), 1, maxSteps);
            float stepDt = ageSeconds <= 1e-6f ? 0f : ageSeconds / steps;

            var working = new List<GpuParticle>(256);
            var owner = new List<uint>(256);
            var scrubIds = new HashSet<uint>(emitters.Count);
            foreach (var e in emitters)
            {
                if (e == null) continue;
                scrubIds.Add(e.EmitterId & 0xFFFFu);
            }

            uint frameSeed = 1u;
            for (int step = 0; step < steps; step++)
            {
                float dt = stepDt;
                if (dt <= 1e-8f && step > 0)
                    break;

                foreach (var e in emitters)
                {
                    if (e == null) continue;
                    e.SimulateToStep(this, working, owner, dt, step * stepDt, gravity, drag, frameSeed++);
                }

                for (int i = working.Count - 1; i >= 0; i--)
                {
                    var p = working[i];
                    if (((uint)p.TypeFlags & (uint)ParticleTypeFlags.Alive) == 0)
                    {
                        working.RemoveAt(i);
                        owner.RemoveAt(i);
                        continue;
                    }

                    GpuParticleEmitter.IntegrateScrubParticle(ref p, dt, gravity, drag);
                    p.Age += dt;
                    if (p.MaxAge > 1e-5f && p.Age >= p.MaxAge - 1e-5f)
                    {
                        working.RemoveAt(i);
                        owner.RemoveAt(i);
                        continue;
                    }

                    working[i] = p;
                }
            }

            StorePinnedScrubCpu(scrubIds, working);
            HoldSimulation = false;
        }

        /// <summary>True when the last scrub result can be advanced forward without a full rebuild.</summary>
        public bool CanAdvanceScrubEmitters(IReadOnlyList<GpuParticleEmitter> emitters)
        {
            if (emitters == null || emitters.Count == 0 || _pinnedScrubParticles.Count == 0)
                return false;
            if (float.IsNaN(_lastSimulateAge))
                return false;

            ulong emitterKey = 0;
            foreach (var e in emitters)
            {
                if (e == null) continue;
                emitterKey = emitterKey * 16777619u ^ (e.EmitterId & 0xFFFFu);
            }

            return emitterKey == _lastSimulateEmitterKey;
        }

        /// <summary>
        /// Continue a prior scrub result from <paramref name="fromAge"/> to <paramref name="toAge"/>
        /// (forward only). Much cheaper than rebuilding from t=0 every mouse/frame tick.
        /// </summary>
        public void SimulateEmittersAdvance(
            IReadOnlyList<GpuParticleEmitter> emitters,
            float fromAge,
            float toAge,
            Vector3 gravity,
            float drag = 0.05f)
        {
            if (emitters == null || emitters.Count == 0 || !_pipelinesReady)
                return;

            toAge = Math.Max(0f, toAge);
            fromAge = Math.Max(0f, fromAge);
            if (toAge <= fromAge + 1e-5f)
            {
                _lastSimulateAge = toAge;
                _scrubGpuDirty = true;
                return;
            }

            EnsureScrubDrawBuffers();

            ulong emitterKey = 0;
            var scrubIds = new HashSet<uint>(emitters.Count);
            foreach (var e in emitters)
            {
                if (e == null) continue;
                scrubIds.Add(e.EmitterId & 0xFFFFu);
                emitterKey = emitterKey * 16777619u ^ (e.EmitterId & 0xFFFFu);
            }

            float delta = toAge - fromAge;
            float fixedDt = ScrubFixedDeltaTime > 1e-5f ? ScrubFixedDeltaTime : 1f / 20f;
            int maxSteps = Math.Max(1, ScrubMaxSteps);
            int steps = Math.Clamp((int)Math.Ceiling(delta / fixedDt + 1e-6f), 1, maxSteps);
            float stepDt = delta / steps;

            var working = new List<GpuParticle>(_pinnedScrubParticles.Count + 32);
            var owner = new List<uint>(_pinnedScrubParticles.Count + 32);
            foreach (var p in _pinnedScrubParticles)
            {
                if (((uint)p.TypeFlags & (uint)ParticleTypeFlags.Alive) == 0)
                    continue;
                if (!scrubIds.Contains(p.EmitterId & 0xFFFFu))
                    continue;
                working.Add(p);
                owner.Add(p.EmitterId & 0xFFFFu);
            }

            uint frameSeed = (uint)(fromAge * 1000f) + 1u;
            for (int step = 0; step < steps; step++)
            {
                float t0 = fromAge + step * stepDt;
                foreach (var e in emitters)
                {
                    if (e == null) continue;
                    e.SimulateToStep(this, working, owner, stepDt, t0, gravity, drag, frameSeed++);
                }

                for (int i = working.Count - 1; i >= 0; i--)
                {
                    var p = working[i];
                    if (((uint)p.TypeFlags & (uint)ParticleTypeFlags.Alive) == 0)
                    {
                        working.RemoveAt(i);
                        owner.RemoveAt(i);
                        continue;
                    }

                    GpuParticleEmitter.IntegrateScrubParticle(ref p, stepDt, gravity, drag);
                    p.Age += stepDt;
                    if (p.MaxAge > 1e-5f && p.Age >= p.MaxAge - 1e-5f)
                    {
                        working.RemoveAt(i);
                        owner.RemoveAt(i);
                        continue;
                    }

                    working[i] = p;
                }
            }

            _lastSimulateEmitterKey = emitterKey;
            _lastSimulateAge = toAge;
            StorePinnedScrubCpu(scrubIds, working);
            HoldSimulation = false;
        }

        public void UnpinScrubEmitters(IEnumerable<GpuParticleEmitter> emitters)
        {
            if (emitters == null || _pinnedScrubEmitterIds.Count == 0)
                return;

            var remove = new HashSet<uint>();
            foreach (var e in emitters)
            {
                if (e != null)
                    remove.Add(e.EmitterId & 0xFFFFu);
            }

            if (remove.Count == 0)
                return;

            foreach (var id in remove)
                _pinnedScrubEmitterIds.Remove(id);

            for (int i = _pinnedScrubParticles.Count - 1; i >= 0; i--)
            {
                if (remove.Contains(_pinnedScrubParticles[i].EmitterId & 0xFFFFu))
                    _pinnedScrubParticles.RemoveAt(i);
            }

            if (_pinnedScrubEmitterIds.Count == 0)
                ClearPinnedScrubParticles();
            else
                _scrubGpuDirty = true;
        }

        public void ClearPinnedScrubParticles()
        {
            _pinnedScrubEmitterIds.Clear();
            _pinnedScrubParticles.Clear();
            _lastSimulateEmitterKey = 0;
            _lastSimulateAge = float.NaN;
            _scrubGpuDirty = true;
            HoldSimulation = false;
        }

        /// <summary>
        /// After the previous frame's GPU work has finished, commit scrub particles into the
        /// shared pool and dedicated overlay alive lists. Safe to call every frame; no-ops
        /// unless SimulateTo / Clear marked the overlay dirty.
        /// </summary>
        public void PrepareScrubOverlayForDraw()
        {
            if (!_scrubGpuDirty || !_pipelinesReady)
                return;

            _scrubGpuDirty = false;
            EnsureScrubDrawBuffers();

            if (_pinnedScrubParticles.Count == 0 || _pinnedScrubEmitterIds.Count == 0)
            {
                FreePinnedScrubSlots();
                _scrubQuadCount = _scrubRibbonCount = _scrubLightningCount = 0;
                _scrubForceFieldCount = _scrubAfterburnerCount = 0;
                return;
            }

            PinScrubOverlayGpu();
        }

        /// <summary>No-op — overlay buffers are not wiped by GPU simulate.</summary>
        public void RecommitPinnedScrubParticles() { }

        private void StorePinnedScrubCpu(HashSet<uint> scrubEmitterIds, List<GpuParticle> scrubParticles)
        {
            _pinnedScrubEmitterIds.Clear();
            foreach (var id in scrubEmitterIds)
                _pinnedScrubEmitterIds.Add(id);

            _pinnedScrubParticles.Clear();
            foreach (var p in scrubParticles)
            {
                if (((uint)p.TypeFlags & (uint)ParticleTypeFlags.Alive) != 0
                    && scrubEmitterIds.Contains(p.EmitterId & 0xFFFFu))
                    _pinnedScrubParticles.Add(p);
            }

            _scrubGpuDirty = true;
        }

        private void PinScrubOverlayGpu()
        {
            FreePinnedScrubSlots();

            var pool = _particlePools[0];
            if (pool?.MappedData == null || _counterBuffer?.MappedData == null || _deadIndices?.MappedData == null)
                return;

            var particles = (GpuParticle*)pool.MappedData;
            var counters = (ParticleCounterBlock*)_counterBuffer.MappedData;
            uint* dead = (uint*)_deadIndices.MappedData;

            var quads = new List<uint>(128);
            var ribbons = new List<uint>(16);
            var lightning = new List<uint>(16);
            var fields = new List<uint>(8);
            var abs = new List<uint>(8);

            foreach (var p in _pinnedScrubParticles)
            {
                if (!TryAllocParticleIndex(counters, dead, out uint idx))
                    break;

                particles[idx] = p;
                _pinnedScrubSlotIndices.Add(idx);

                uint flags = (uint)p.TypeFlags;
                if ((flags & (uint)ParticleTypeFlags.Afterburner) != 0)
                    abs.Add(idx);
                else if ((flags & (uint)ParticleTypeFlags.ForceField) != 0)
                    fields.Add(idx);
                else if ((flags & (uint)ParticleTypeFlags.Lightning) != 0)
                    lightning.Add(idx);
                else if ((flags & (uint)ParticleTypeFlags.Ribbon) != 0)
                    ribbons.Add(idx);
                else
                    quads.Add(idx);
            }

            WriteAliveList(_scrubAliveQuads, quads);
            WriteAliveList(_scrubAliveRibbon, ribbons);
            WriteAliveList(_scrubAliveLightning, lightning);
            WriteAliveList(_scrubAliveForceField, fields);
            WriteAliveList(_scrubAliveAfterburner, abs);

            _scrubQuadCount = quads.Count;
            _scrubRibbonCount = ribbons.Count;
            _scrubLightningCount = lightning.Count;
            _scrubForceFieldCount = fields.Count;
            _scrubAfterburnerCount = abs.Count;
        }

        private void EnsureScrubDrawBuffers()
        {
            if (_scrubAliveQuads != null)
                return;

            ulong aliveBytes = Math.Max(16, (ulong)_maxAliveIndices * sizeof(uint));
            var ssbo = BufferUsageFlags.StorageBufferBit;
            var host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            _scrubAliveQuads = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host);
            _scrubAliveRibbon = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host);
            _scrubAliveLightning = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host);
            _scrubAliveForceField = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host);
            _scrubAliveAfterburner = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host);
            RefreshScrubGraphicsDescriptorSets();
        }

        private void DisposeScrubDrawBuffers()
        {
            _scrubAliveQuads?.Dispose();
            _scrubAliveRibbon?.Dispose();
            _scrubAliveLightning?.Dispose();
            _scrubAliveForceField?.Dispose();
            _scrubAliveAfterburner?.Dispose();
            _scrubAliveQuads = null;
            _scrubAliveRibbon = null;
            _scrubAliveLightning = null;
            _scrubAliveForceField = null;
            _scrubAliveAfterburner = null;
        }

        private void ClearPendingAgeBoostsForEmitters(IReadOnlyList<GpuParticleEmitter> emitters)
        {
            if (_pendingAgeBoosts.Count == 0) return;
            var ids = new HashSet<uint>();
            foreach (var e in emitters)
            {
                if (e != null) ids.Add(e.EmitterId & 0xFFFFu);
            }

            for (int i = _pendingAgeBoosts.Count - 1; i >= 0; i--)
            {
                if (ids.Contains(_pendingAgeBoosts[i].EmitterIdLo))
                    _pendingAgeBoosts.RemoveAt(i);
            }
        }

        private void FreePinnedScrubSlots()
        {
            var pool = _particlePools[0];
            if (pool?.MappedData == null || _counterBuffer?.MappedData == null || _deadIndices?.MappedData == null)
            {
                _pinnedScrubSlotIndices.Clear();
                return;
            }

            FreePinnedScrubSlots(
                (ParticleCounterBlock*)_counterBuffer.MappedData,
                (uint*)_deadIndices.MappedData,
                (GpuParticle*)pool.MappedData);
        }

        private void FreePinnedScrubSlots(ParticleCounterBlock* counters, uint* dead, GpuParticle* particles)
        {
            if (_pinnedScrubSlotIndices.Count == 0)
                return;

            const uint aliveBit = (uint)ParticleTypeFlags.Alive;
            foreach (uint idx in _pinnedScrubSlotIndices)
            {
                if (idx >= _maxParticles)
                    continue;
                particles[idx].TypeFlags = (ParticleTypeFlags)((uint)particles[idx].TypeFlags & ~aliveBit);
                if (counters->DeadCount < (int)_maxParticles)
                {
                    dead[counters->DeadCount] = idx;
                    counters->DeadCount++;
                }
            }

            _pinnedScrubSlotIndices.Clear();
        }

        private bool TryAllocParticleIndex(ParticleCounterBlock* counters, uint* dead, out uint idx)
        {
            idx = 0;
            if (counters->DeadCount > 0)
            {
                counters->DeadCount--;
                idx = dead[counters->DeadCount];
                return idx < _maxParticles;
            }

            idx = counters->AllocCursor++;
            return idx < _maxParticles;
        }

        private static void WriteAliveList(VulkanBuffer? buf, List<uint> indices)
        {
            if (buf?.MappedData == null) return;
            uint* dst = (uint*)buf.MappedData;
            uint cap = (uint)(buf.Size / sizeof(uint));
            int n = Math.Min(indices.Count, (int)cap);
            for (int i = 0; i < n; i++)
                dst[i] = indices[i];
        }

        /// <summary>
        /// Second-pass draws for cinematic scrub overlays. Uses dedicated descriptor sets so
        /// we never UpdateDescriptorSets mid-command-buffer (that raced rain draws).
        /// </summary>
        private void RecordScrubOverlayDraws(CommandBuffer cmd, bool hybridOverlayDepth)
        {
            // Never composite scrub pins into Play / MP4 frames.
            if (GameManager.CineExportInProgress || GameCine.IsAnyPlaying)
                return;
            if (_scrubQuadCount + _scrubRibbonCount + _scrubLightningCount
                + _scrubForceFieldCount + _scrubAfterburnerCount <= 0)
                return;
            if (_scrubGraphicsDescriptorSets.Length == 0)
                return;

            var ds = _scrubGraphicsDescriptorSets[_inFlightSlot];
            var texSet = _textureDescriptorSet;
            DescriptorSet* sets = stackalloc DescriptorSet[2];
            sets[0] = ds;
            sets[1] = texSet;

            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsPipelineLayout, 0, 2, sets, 0, null);

            if (_scrubQuadCount > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _billboardOverlayPipeline : _billboardPipeline);
                _vk.CmdDraw(cmd, ParticleTopologyConstants.QuadVertexCount, (uint)_scrubQuadCount, 0, 0);
            }

            if (_scrubRibbonCount > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _ribbonOverlayPipeline : _ribbonPipeline);
                _vk.CmdDraw(cmd, ParticleTopologyConstants.RibbonMaxNodes * 2u, (uint)_scrubRibbonCount, 0, 0);
            }

            if (_scrubLightningCount > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _lightningOverlayPipeline : _lightningPipeline);
                uint verts = ParticleTopologyConstants.LightningMaxSegments * 2u;
                uint instances = (uint)_scrubLightningCount * ParticleTopologyConstants.LightningMaxBranches;
                _vk.CmdDraw(cmd, verts, instances, 0, 0);
            }

            if (_scrubForceFieldCount > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _forceFieldOverlayPipeline : _forceFieldPipeline);
                _vk.CmdDraw(cmd, ParticleTopologyConstants.ForceFieldVertexCount, (uint)_scrubForceFieldCount, 0, 0);
            }

            if (_scrubAfterburnerCount > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _afterburnerOverlayPipelineAdditive : _afterburnerPipelineAdditive);
                _vk.CmdDraw(cmd, ParticleTopologyConstants.AfterburnerVertexCount, (uint)_scrubAfterburnerCount, 0, 0);
            }

            // Restore primary graphics set for any later draws in this pass.
            sets[0] = _graphicsDescriptorSets[_inFlightSlot];
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsPipelineLayout, 0, 2, sets, 0, null);
        }

        private void SetGraphicsBufferBinding(DescriptorSet set, uint binding, VulkanBuffer buffer)
        {
            var info = new DescriptorBufferInfo
            {
                Buffer = buffer.Buffer,
                Offset = 0,
                Range = buffer.Size,
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &info,
            };
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        }
    }
}
