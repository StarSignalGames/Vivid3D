using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Vivid3D.Core;
using Vivid3D.Vulkan;

namespace Vivid3D.Draw.Particles
{
    /// <summary>
    /// Unified GPU particle infrastructure: global SSBO pools, spawn-request batching,
    /// compute simulation, and vertex-buffer-less indirect draws for quads / ribbons / lightning.
    /// </summary>
    public sealed unsafe partial class ParticleSystemManager : IDisposable
    {
        private const uint WorkgroupSize = 256;
        private const ulong MinBufferSize = 16;

        private readonly Vk _vk;
        private readonly Device _device;
        private readonly PhysicalDevice _physicalDevice;
        private readonly VulkanRTContext _context;

        private readonly GpuParticleEmitterRegistry _emitterRegistry = new();
        /// <summary>Heap staging for spawn upload — never stackalloc (192B × N blew stacks / crashed Collect).</summary>
        private ParticleSpawnRequest[]? _spawnStaging;

        private uint _maxParticles;
        private readonly uint _maxSpawnRequests;
        private uint _maxAliveIndices;
        private const uint AbsoluteMaxParticles = 262_144u;
        private const uint InitialParticleCapacity = 1_024u;
        private const uint GrowParticleStep = 8_192u;
        private int _particleShrinkCooldown;

        private int _readPingIndex;
        private int _writePingIndex;
        private int _inFlightSlot;
        private uint _frameIndex;
        private float _simTime;
        private bool _pipelinesReady;
        private bool _gpuResourcesReady;
        private bool _simStepRanThisFrame;
        private bool _forceNextStep;

        /// <summary>
        /// After the next spawn upload + GPU step, bump Age on matching live particles.
        /// Used by cinematic scrubbing so one-shot FX can be seeked to an arbitrary age.
        /// </summary>
        private readonly List<(uint EmitterIdLo, float AgeSeconds, int DeferFrames)> _pendingAgeBoosts = new();

        // ── Global GPU pools ──────────────────────────────────────────────────
        private VulkanBuffer?[] _particlePools = new VulkanBuffer?[2];
        private VulkanBuffer? _indirectDrawBuffer;
        private VulkanBuffer? _counterBuffer;
        private VulkanBuffer?[] _spawnRequestBuffers = new VulkanBuffer?[2];
        private VulkanBuffer?[] _simParamsBuffers = new VulkanBuffer?[2];
        private VulkanBuffer?[] _aliveIndicesQuad = new VulkanBuffer?[2];
        private VulkanBuffer? _aliveIndicesQuadRender;
        private VulkanBuffer? _aliveIndicesRibbon;
        private VulkanBuffer? _aliveIndicesLightning;
        private VulkanBuffer? _aliveIndicesForceField;
        private VulkanBuffer? _aliveIndicesAfterburner;
        private VulkanBuffer? _deadIndices;
        private VulkanBuffer? _ribbonHistory;

        // Soft-depth sampling (graphics binding SceneDepth).
        private Sampler _sceneDepthSampler;
        private ImageView _sceneDepthImageView;
        private bool _sceneDepthBound;
        private Sampler _rainHeightSampler;
        private ImageView _rainHeightImageView;
        private bool _rainHeightBound;

        // ── Descriptor resources ──────────────────────────────────────────────
        private DescriptorPool _descriptorPool;
        private DescriptorSetLayout _particleDescriptorSetLayout;
        private DescriptorSet[] _computeDescriptorSets = Array.Empty<DescriptorSet>();
        private DescriptorSet[] _graphicsDescriptorSets = Array.Empty<DescriptorSet>();
        /// <summary>Graphics sets that permanently bind scrub overlay alive lists (no mid-CB updates).</summary>
        private DescriptorSet[] _scrubGraphicsDescriptorSets = Array.Empty<DescriptorSet>();
        private bool _descriptorResourcesCreated;

        // ── Pipelines ───────────────────────────────────────────────────────
        private Pipeline _spawnPipeline;
        private Pipeline _simulatePipeline;
        private Pipeline _finalizePipeline;
        private Pipeline _billboardPipeline;
        private Pipeline _ribbonPipeline;
        private Pipeline _lightningPipeline;
        private Pipeline _lightningPipelineDepthDebug;
        private Pipeline _forceFieldPipeline;
        private Pipeline _forceFieldMeshPipeline;
        private Pipeline _afterburnerPipelineAdditive;
        private Pipeline _afterburnerPipelineAlpha;
        private Pipeline _billboardOverlayPipeline;
        private Pipeline _ribbonOverlayPipeline;
        private Pipeline _lightningOverlayPipeline;
        private Pipeline _lightningOverlayPipelineDepthDebug;
        private Pipeline _forceFieldOverlayPipeline;
        private Pipeline _forceFieldMeshOverlayPipeline;
        private Pipeline _afterburnerOverlayPipelineAdditive;
        private Pipeline _afterburnerOverlayPipelineAlpha;
        private readonly Dictionary<int, ForceFieldMeshGpu> _forceFieldMeshCache = new();

        private PipelineLayout _computePipelineLayout;
        private PipelineLayout _graphicsPipelineLayout;

        public GpuParticleEmitterRegistry Emitters => _emitterRegistry;
        public uint MaxParticles => _maxParticles;
        public bool PipelinesReady => _pipelinesReady;
        public bool Enabled { get; set; } = true;

        public bool DebugLightningDepthWriteOpaque { get; set; }

        /// <summary>
        /// Invoked once per GPU particle simulation substep (after <paramref name="stepDt"/>
        /// is finalized). Use to advance CPU-side FX playback clocks in lockstep with
        /// shield particle Age on the GPU.
        /// </summary>
        public event Action<float>? SimulationStep;

        /// <summary>
        /// Capture live emitter poses into the render freeze. Call on the game thread
        /// immediately after BakeToECS so attached VFX match the mesh snapshot while
        /// the overlapped render task is still recording.
        /// </summary>
        public void FreezeEmitterRenderPoses()
        {
            _emitterRegistry.FreezeRenderPoses();
        }

        // When true, hitch dt is clamped to FixedDeltaTime * MaxSubSteps. Simulation still
        // runs once per graphics frame (skipping frames left attached FX in last pose).
        public bool UseFixedTimeStep { get; set; } = true;
        public float FixedDeltaTime { get; set; } = 1.0f / 60.0f;
        public int MaxSubSteps { get; set; } = 4;
        private float _wallClockDelta;

        // Texture sampling (set = 1) uses VulkanRTManager's global texture array.
        private DescriptorSetLayout _textureDescriptorSetLayout;
        private DescriptorSet _textureDescriptorSet;
        public uint ParticleTextureIndex { get; set; }

        public void ConfigureTextureSet(DescriptorSetLayout layout, DescriptorSet set)
        {
            _textureDescriptorSetLayout = layout;
            _textureDescriptorSet = set;
        }

        /// <summary>
        /// Bind MainDepth (or compatible depth view) for afterburner soft-particle fade.
        /// Call before graphics draws; safe to call every frame when the view is stable.
        /// </summary>
        public void ConfigureSceneDepth(ImageView depthView, Sampler? sampler = null)
        {
            _sceneDepthImageView = depthView;
            if (sampler.HasValue && sampler.Value.Handle != 0)
                _sceneDepthSampler = sampler.Value;
            else if (_sceneDepthSampler.Handle == 0)
                CreateSceneDepthSampler();
            _sceneDepthBound = depthView.Handle != 0;
            if (_descriptorResourcesCreated && _sceneDepthBound)
                UpdateSceneDepthDescriptors();
        }

        /// <summary>Bind the camera-local rain height/normal map for weather particle collide / snap.</summary>
        public void ConfigureRainHeightMap(ImageView heightView, Sampler sampler)
        {
            bool viewChanged = _rainHeightImageView.Handle != heightView.Handle;
            bool samplerChanged = sampler.Handle != 0 && _rainHeightSampler.Handle != sampler.Handle;
            _rainHeightImageView = heightView;
            if (sampler.Handle != 0)
                _rainHeightSampler = sampler;
            bool wasBound = _rainHeightBound;
            _rainHeightBound = heightView.Handle != 0;
            if (_descriptorResourcesCreated && _rainHeightBound && (viewChanged || samplerChanged || !wasBound))
                UpdateRainHeightDescriptors();
        }

        public bool TryGetCounters(out ParticleCounterBlock counters)
        {
            counters = default;
            if (_counterBuffer?.MappedData == null)
                return false;
            counters = *(ParticleCounterBlock*)_counterBuffer.MappedData;
            return true;
        }

        /// <summary>
        /// GPU sources for building billboard reflection BLAS (alive quad list after simulate).
        /// </summary>
        public bool TryGetRtBillboardReflectionSources(
            out VulkanBuffer particlePool,
            out VulkanBuffer aliveQuadIndices,
            out VulkanBuffer simParams,
            out VulkanBuffer counterBlock,
            out uint aliveQuadCount,
            out int simParamsSlot)
        {
            particlePool = null!;
            aliveQuadIndices = null!;
            simParams = null!;
            counterBlock = null!;
            aliveQuadCount = 0;
            simParamsSlot = _inFlightSlot;

            if (!_pipelinesReady || !Enabled)
                return false;
            if (_particlePools[0] == null || _aliveIndicesQuadRender == null || _simParamsBuffers[_inFlightSlot] == null || _counterBuffer == null)
                return false;

            uint alive = 0;
            if (_counterBuffer.MappedData != null)
            {
                var counters = (ParticleCounterBlock*)_counterBuffer.MappedData;
                alive = counters->AliveQuadCount;
                if (alive == 0)
                    alive = counters->PrevAliveQuadCount;
            }

            if (alive == 0)
                return false;

            particlePool = _particlePools[0]!;
            aliveQuadIndices = _aliveIndicesQuadRender;
            simParams = _simParamsBuffers[_inFlightSlot]!;
            counterBlock = _counterBuffer;
            aliveQuadCount = Math.Min(alive, _maxAliveIndices);
            return true;
        }

        public int RegisteredEmitterCount => _emitterRegistry.Count;

        // Diagnostics: pool size, last simulation step delta, and the running count of simulation steps.
        public uint DiagCapacity => _maxParticles;
        public float DiagLastStepDelta => _wallClockDelta;
        public uint DiagSimSteps => (uint)_frameIndex;
        private ulong _diagSpawnTotal;
        public ulong DiagSpawnTotal => _diagSpawnTotal;

        /// <summary>
        /// True when GPU emitters are spawning or particles may still be aging.
        /// Scene View idle-skip must keep recording 3D so editor FX animate at rest.
        /// </summary>
        public bool NeedsContinuousSimulation()
        {
            if (!_pipelinesReady || !Enabled)
                return false;
            if (_emitterRegistry.HasActiveEmitter())
                return true;
            return ReadRawAliveCountHint() > 0;
        }

        /// <summary>
        /// Host-mapped alive counters without the collision-path floor of 1.
        /// </summary>
        private unsafe uint ReadRawAliveCountHint()
        {
            if (_counterBuffer?.MappedData == null)
                return 0;
            var c = (ParticleCounterBlock*)_counterBuffer.MappedData;
            uint n = Math.Max(c->AliveQuadCount, c->PrevAliveQuadCount);
            n = Math.Max(n, c->AliveRibbonCount);
            n = Math.Max(n, c->AliveLightningCount);
            n = Math.Max(n, c->AliveForceFieldCount);
            n = Math.Max(n, c->AliveAfterburnerCount);
            return n;
        }

        /// <summary>
        /// True when any registered quad emitter requests scene mesh collision
        /// (particles may outlive an inactive emitter, so IsActive is ignored).
        /// </summary>
        public bool HasCollidingEmittersConfigured()
        {
            var snap = _emitterRegistry.SnapshotSpan();
            for (int i = 0; i < snap.Length; i++)
            {
                var emitter = snap[i];
                if (emitter is QuadParticleEmitter quad && quad.CollideWithScene)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Host-mapped view of last-frame alive quads (pool 0 + render alive list).
        /// Valid only until the next <see cref="RecordComputeFrame"/> resets counters.
        /// </summary>
        public unsafe bool TryGetCollidingParticleSnapshot(out ParticleCollisionSnapshot snapshot)
        {
            snapshot = default;
            if (!_pipelinesReady || !Enabled)
                return false;
            if (!HasCollidingEmittersConfigured())
                return false;

            var pool = _particlePools[0];
            if (pool?.MappedData == null ||
                _aliveIndicesQuadRender?.MappedData == null ||
                _counterBuffer?.MappedData == null)
                return false;

            var counters = (ParticleCounterBlock*)_counterBuffer.MappedData;
            // Prefer AliveQuadCount; if another in-flight frame already zeroed it, fall back
            // to PrevAliveQuadCount (unified list length — may include non-quads; filter later).
            uint alive = counters->AliveQuadCount;
            uint* indices = (uint*)_aliveIndicesQuadRender.MappedData;
            if (alive == 0)
            {
                alive = counters->PrevAliveQuadCount;
                int prevPing = 1 - _writePingIndex;
                if (_aliveIndicesQuad[prevPing]?.MappedData != null)
                    indices = (uint*)_aliveIndicesQuad[prevPing].MappedData;
                if (alive == 0)
                    return false;
            }

            uint cap = Math.Min(alive, _maxAliveIndices);
            snapshot = new ParticleCollisionSnapshot
            {
                Particles = (GpuParticle*)pool.MappedData,
                AliveIndices = indices,
                Count = (int)cap,
            };
            return true;
        }

        public bool TryReadFirstSpawnRequest(out ParticleSpawnRequest req)
        {
            req = default;
            if (_spawnRequestBuffers[_inFlightSlot]?.MappedData == null)
                return false;
            req = *(ParticleSpawnRequest*)_spawnRequestBuffers[_inFlightSlot].MappedData;
            return true;
        }

        public ParticleSystemManager(
            VulkanRTContext context,
            uint maxParticles = InitialParticleCapacity,
            uint maxSpawnRequests = 1024,
            uint maxAliveIndices = InitialParticleCapacity)
        {
            _context = context;
            _vk = context.Vk;
            _device = context.Device;
            _physicalDevice = context.PhysicalDevice;
            // Cap hint only — GPU pools allocate on first emitter/scrub/pipeline use.
            _maxParticles = Math.Clamp(maxParticles, InitialParticleCapacity, AbsoluteMaxParticles);
            _maxSpawnRequests = Math.Max(64u, maxSpawnRequests);
            _maxAliveIndices = Math.Clamp(maxAliveIndices, InitialParticleCapacity, AbsoluteMaxParticles);
        }

        /// <summary>True once particle SSBOs / ribbon history have been created.</summary>
        public bool GpuResourcesReady => _gpuResourcesReady;

        public void EnsureGpuResources()
        {
            if (_gpuResourcesReady)
                return;
            AllocateGlobalResources();
            RebindBufferDescriptors();
            _gpuResourcesReady = true;
        }

        /// <summary>
        /// The descriptor sets are written once, when the pipelines are created. Pools that are released (a scene change) and
        /// allocated again are NEW buffers, so the sets must be written again or the compute / draw passes read buffers that
        /// no longer exist (a destroyed-buffer validation error, then a lost device).
        /// </summary>
        private void RebindBufferDescriptors()
        {
            if (_descriptorResourcesCreated)
                UpdateAllDescriptorSets();
        }

        public void RegisterEmitter(GpuParticleEmitter emitter)
        {
            if (emitter == null)
                return;
            EnsureGpuResources();
            emitter.BindGpuPool(this);
            // Resolve textures on the game thread before render Collect ever sees them.
            uint fallback = ParticleTextureGpu.DefaultGpuIndex;
            if (emitter is QuadParticleEmitter quad)
                quad.EnsureGpuTexture(fallback);
            else if (emitter is StreakParticleEmitter ribbon)
                ribbon.EnsureGpuTexture(fallback);
            _emitterRegistry.Add(emitter);
        }
        public void UnregisterEmitter(GpuParticleEmitter emitter) => _emitterRegistry.Remove(emitter);

        /// <summary>
        /// True when spawn/sim/draw must run: active emitters, live GPU particles, or scrub overlay.
        /// Inactive post-burst PlayFX nodes used to keep the full compute path hot every frame.
        /// </summary>
        public bool NeedsGpuSimulation()
        {
            if (!_pipelinesReady || !Enabled)
                return false;
            if (HasPinnedScrubParticles)
                return true;
            if (_emitterRegistry.HasActiveEmitter())
                return true;
            return ReadRawAliveCountHint() > 0;
        }

        /// <summary>
        /// Drop every CPU emitter and kill live GPU particles. Call when the scene graph
        /// is cleared (File → New Scene / Open Scene) so FX from the previous scene cannot
        /// keep spawning or drawing.
        /// </summary>
        public unsafe void ResetForSceneChange()
        {
            _emitterRegistry.Clear();
            if (!_gpuResourcesReady)
                return;
            for (int poolIdx = 0; poolIdx < _particlePools.Length; poolIdx++)
            {
                var pool = _particlePools[poolIdx];
                if (pool?.MappedData == null)
                    continue;
                var particles = (GpuParticle*)pool.MappedData;
                for (uint i = 0; i < _maxParticles; i++)
                {
                    particles[i].Age = Math.Max(particles[i].MaxAge, particles[i].Age);
                    particles[i].TypeFlags &= ~ParticleTypeFlags.Alive;
                }
            }
            ResetCounterBlockCpu();
            ForceNextSimStep();
            // Free large pools when the scene drops all emitters — next RegisterEmitter reallocates.
            ReleaseGpuPools(resetCapacityHint: true);
        }

        /// <summary>Dispose particle SSBOs and allow a smaller re-alloc on next use.</summary>
        public void ReleaseGpuPools(bool resetCapacityHint = true)
        {
            if (!_gpuResourcesReady)
                return;

            for (int i = 0; i < 2; i++)
            {
                _particlePools[i]?.Dispose();
                _particlePools[i] = null;
                _spawnRequestBuffers[i]?.Dispose();
                _spawnRequestBuffers[i] = null;
                _aliveIndicesQuad[i]?.Dispose();
                _aliveIndicesQuad[i] = null;
                _simParamsBuffers[i]?.Dispose();
                _simParamsBuffers[i] = null;
            }

            _indirectDrawBuffer?.Dispose();
            _indirectDrawBuffer = null;
            _counterBuffer?.Dispose();
            _counterBuffer = null;
            _aliveIndicesQuadRender?.Dispose();
            _aliveIndicesQuadRender = null;
            _aliveIndicesRibbon?.Dispose();
            _aliveIndicesRibbon = null;
            _aliveIndicesLightning?.Dispose();
            _aliveIndicesLightning = null;
            _aliveIndicesForceField?.Dispose();
            _aliveIndicesForceField = null;
            _aliveIndicesAfterburner?.Dispose();
            _aliveIndicesAfterburner = null;
            _deadIndices?.Dispose();
            _deadIndices = null;
            _ribbonHistory?.Dispose();
            _ribbonHistory = null;

            try
            {
                ResourceLoadTrace.ClearGpuResourceLive("particles.Poolsx2");
                ResourceLoadTrace.ClearGpuResourceLive("particles.RibbonHistory");
                ResourceLoadTrace.ClearGpuResourceLive("particles.DeadList");
                ResourceLoadTrace.ClearGpuResourceLive("particles.AliveLists");
            }
            catch { /* ignore */ }

            _gpuResourcesReady = false;
            if (resetCapacityHint)
            {
                // Back to the compact start size — next scene grows on demand.
                _maxParticles = InitialParticleCapacity;
                _maxAliveIndices = InitialParticleCapacity;
                _particleShrinkCooldown = 0;
            }
        }

        /// <summary>
        /// Grow or shrink particle pools from live free/alive counts. Hard-capped at <see cref="AbsoluteMaxParticles"/>.
        /// </summary>
        public unsafe void EnsureParticleCapacity(uint extraNeeded = 0)
        {
            EnsureGpuResources();
            if (_counterBuffer?.MappedData == null)
                return;

            if (_particleShrinkCooldown > 0)
                _particleShrinkCooldown--;

            var counters = (ParticleCounterBlock*)_counterBuffer.MappedData;
            int freeSlots = Math.Max(0, counters->DeadCount);
            uint alive = counters->AliveTotalCount;
            if (alive == 0)
                alive = (uint)Math.Max(0, (int)_maxParticles - freeSlots);

            uint want = (uint)Math.Max(0, (int)extraNeeded - freeSlots);
            if (want > 0 || freeSlots < (int)Math.Max(64u, _maxParticles / 16))
            {
                if (_maxParticles >= AbsoluteMaxParticles)
                    return;

                uint next = Math.Min(AbsoluteMaxParticles, Math.Max(_maxParticles + GrowParticleStep, _maxParticles + want));
                if (next <= _maxParticles)
                    return;

                Console.WriteLine($"[Particles] Growing pool {_maxParticles} → {next}");
                ResizeParticlePools(next);
                _particleShrinkCooldown = 120;
                return;
            }

            // Shrink when sustained headroom is large (avoid thrash right after a burst).
            if (_particleShrinkCooldown > 0 || _maxParticles <= InitialParticleCapacity)
                return;
            if (alive > _maxParticles / 8 || freeSlots < (int)(_maxParticles * 3 / 4))
                return;

            uint target = Math.Max(InitialParticleCapacity, AlignParticleCapacity(alive * 2));
            if (target >= _maxParticles / 2)
                return;

            Console.WriteLine($"[Particles] Shrinking pool {_maxParticles} → {target} (alive≈{alive})");
            ResizeParticlePools(target);
            _particleShrinkCooldown = 180;
        }

        private static uint AlignParticleCapacity(uint n)
        {
            if (n <= InitialParticleCapacity)
                return InitialParticleCapacity;
            uint step = GrowParticleStep;
            return ((n + step - 1) / step) * step;
        }

        private void ResizeParticlePools(uint next)
        {
            ReleaseGpuPools(resetCapacityHint: false);
            _maxParticles = next;
            _maxAliveIndices = next;
            AllocateGlobalResources();
            RebindBufferDescriptors();
            _gpuResourcesReady = true;
        }

        /// <summary>
        /// Immediately retires live GPU particles belonging to <paramref name="emitterId"/>
        /// (low 16 bits). Clears TypeFlags and strips them from host-mapped alive lists +
        /// indirect draw counts so they vanish even when Scene View skips further compute.
        /// </summary>
        public unsafe void RetireParticlesForEmitter(uint emitterId)
        {
            uint id = emitterId & 0xFFFFu;
            if (ClearEmitterAliveFlags(id))
                PurgeDeadFromAliveListsAndIndirectCpu();
        }

        public void RetireParticlesForEmitters(IEnumerable<GpuParticleEmitter> emitters)
        {
            bool any = false;
            foreach (var e in emitters)
            {
                if (ClearEmitterAliveFlags(e.EmitterId & 0xFFFFu))
                    any = true;
            }
            if (any)
                PurgeDeadFromAliveListsAndIndirectCpu();
        }

        /// <summary>Clear Alive bit on every pool particle owned by <paramref name="emitterIdLo"/>.</summary>
        private unsafe bool ClearEmitterAliveFlags(uint emitterIdLo)
        {
            const uint aliveBit = 1u << 3;
            bool any = false;
            // Slots past the allocator high-water mark were never written.
            uint scanCount = _maxParticles;
            if (_counterBuffer?.MappedData != null)
                scanCount = Math.Min(_maxParticles, ((ParticleCounterBlock*)_counterBuffer.MappedData)->AllocCursor);
            if (scanCount == 0)
                return false;
            for (int poolIdx = 0; poolIdx < _particlePools.Length; poolIdx++)
            {
                var pool = _particlePools[poolIdx];
                if (pool?.MappedData == null) continue;
                var particles = (GpuParticle*)pool.MappedData;
                for (uint i = 0; i < scanCount; i++)
                {
                    if ((particles[i].EmitterId & 0xFFFFu) != emitterIdLo)
                        continue;
                    uint tf = (uint)particles[i].TypeFlags;
                    if ((tf & aliveBit) == 0)
                        continue;
                    particles[i].Age = Math.Max(particles[i].MaxAge, particles[i].Age);
                    particles[i].TypeFlags = (ParticleTypeFlags)(tf & ~aliveBit);
                    any = true;
                }
            }
            return any;
        }

        /// <summary>
        /// Drop !Alive entries from every host-mapped alive index buffer and patch
        /// counters + indirect InstanceCount so graphics stops drawing them this frame
        /// (compute may not run again while Scene View is idle).
        /// </summary>
        private unsafe void PurgeDeadFromAliveListsAndIndirectCpu()
        {
            var pool = _particlePools[0];
            if (pool?.MappedData == null || _counterBuffer?.MappedData == null)
                return;

            var particles = (GpuParticle*)pool.MappedData;
            const uint aliveBit = 1u << 3;
            uint hint = ReadAliveCountHint();

            uint Filter(VulkanBuffer? buf, uint countHint)
            {
                if (buf?.MappedData == null || countHint == 0)
                    return 0;
                uint* indices = (uint*)buf.MappedData;
                uint cap = (uint)Math.Min(countHint, buf.Size / sizeof(uint));
                uint w = 0;
                for (uint i = 0; i < cap; i++)
                {
                    uint pi = indices[i];
                    if (pi >= _maxParticles)
                        continue;
                    if (((uint)particles[pi].TypeFlags & aliveBit) == 0)
                        continue;
                    indices[w++] = pi;
                }
                return w;
            }

            uint quadRender = Filter(_aliveIndicesQuadRender, hint);
            uint quad0 = Filter(_aliveIndicesQuad[0], hint);
            uint quad1 = Filter(_aliveIndicesQuad[1], hint);
            uint ribbon = Filter(_aliveIndicesRibbon, hint);
            uint lightning = Filter(_aliveIndicesLightning, hint);
            uint forceField = Filter(_aliveIndicesForceField, hint);
            uint afterburner = Filter(_aliveIndicesAfterburner, hint);

            uint prevAlive = Math.Max(quadRender, Math.Max(quad0, quad1));
            prevAlive = Math.Max(prevAlive, ribbon + lightning + forceField + afterburner);

            var c = (ParticleCounterBlock*)_counterBuffer.MappedData;
            c->AliveQuadCount = quadRender;
            c->AliveRibbonCount = ribbon;
            c->AliveLightningCount = lightning;
            c->AliveForceFieldCount = forceField;
            c->AliveAfterburnerCount = afterburner;
            c->AliveTotalCount = prevAlive;
            c->PrevAliveQuadCount = prevAlive;

            if (_indirectDrawBuffer?.MappedData != null)
            {
                var cmds = (GpuDrawIndirectCommand*)_indirectDrawBuffer.MappedData;
                cmds[0].InstanceCount = quadRender;
                cmds[1].InstanceCount = ribbon;
                const uint lightningMaxBranches = 16u;
                cmds[2].InstanceCount = lightning * lightningMaxBranches;
                cmds[3].InstanceCount = forceField;
                cmds[4].InstanceCount = afterburner;
            }

            ForceNextSimStep();
        }

        /// <summary>
        /// Kill live particles whose type flags intersect <paramref name="flags"/> (e.g. weather
        /// rain after cinematic export rebinds bindless texture resolve).
        /// </summary>
        public unsafe void RetireParticlesWithTypeFlags(ParticleTypeFlags flags)
        {
            uint mask = (uint)flags;
            if (mask == 0)
                return;

            const uint aliveBit = 1u << 3;
            for (int poolIdx = 0; poolIdx < _particlePools.Length; poolIdx++)
            {
                var pool = _particlePools[poolIdx];
                if (pool?.MappedData == null)
                    continue;
                var particles = (GpuParticle*)pool.MappedData;
                for (uint i = 0; i < _maxParticles; i++)
                {
                    uint tf = (uint)particles[i].TypeFlags;
                    if ((tf & aliveBit) == 0)
                        continue;
                    if ((tf & mask) == 0)
                        continue;
                    particles[i].Age = Math.Max(particles[i].MaxAge, particles[i].Age);
                    particles[i].TypeFlags = (ParticleTypeFlags)(tf & ~aliveBit);
                }
            }

            ForceNextSimStep();
        }

        private unsafe uint ReadAliveCountHint()
        {
            if (_counterBuffer?.MappedData == null) return _maxAliveIndices;
            var c = (ParticleCounterBlock*)_counterBuffer.MappedData;
            uint n = Math.Max(c->AliveQuadCount, c->PrevAliveQuadCount);
            n = Math.Max(n, c->AliveRibbonCount);
            n = Math.Max(n, c->AliveLightningCount);
            n = Math.Max(n, c->AliveForceFieldCount);
            n = Math.Max(n, c->AliveAfterburnerCount);
            return Math.Min(Math.Max(n, 1u), _maxAliveIndices);
        }

        private static unsafe void RetireMatchingInAliveList(
            GpuParticle* particles, uint emitterIdLo, VulkanBuffer? indicesBuf, uint countHint)
        {
            if (indicesBuf?.MappedData == null || countHint == 0) return;
            uint* indices = (uint*)indicesBuf.MappedData;
            // Cap to buffer capacity derived from size.
            uint cap = (uint)Math.Min(countHint, indicesBuf.Size / sizeof(uint));
            const uint aliveBit = 1u << 3;
            for (uint i = 0; i < cap; i++)
            {
                uint pi = indices[i];
                if ((particles[pi].EmitterId & 0xFFFFu) != emitterIdLo)
                    continue;
                particles[pi].Age = Math.Max(particles[pi].MaxAge, particles[pi].Age);
                particles[pi].TypeFlags = (ParticleTypeFlags)((uint)particles[pi].TypeFlags & ~aliveBit);
            }
        }

        /// <summary>
        /// Hint that a burst should appear on the next recorded frame. Simulation already
        /// steps every graphics frame; this remains for callers that armed the old 60 Hz skip.
        /// </summary>
        public void ForceNextSimStep() => _forceNextStep = true;

        /// <summary>
        /// Queue an age boost for particles belonging to <paramref name="emitters"/>.
        /// Applied on a later sim step (after spawn has landed in the pool) so cinematic
        /// scrubbing can seek one-shot FX to an arbitrary age.
        /// </summary>
        public void QueueAgeBoostForEmitters(IEnumerable<GpuParticleEmitter> emitters, float ageSeconds, int deferFrames = 1)
        {
            if (emitters == null || ageSeconds <= 1e-5f)
                return;
            int defer = Math.Max(0, deferFrames);
            foreach (var e in emitters)
            {
                if (e == null) continue;
                uint id = e.EmitterId & 0xFFFFu;
                for (int i = _pendingAgeBoosts.Count - 1; i >= 0; i--)
                {
                    if (_pendingAgeBoosts[i].EmitterIdLo == id)
                        _pendingAgeBoosts.RemoveAt(i);
                }
                _pendingAgeBoosts.Add((id, ageSeconds, defer));
            }
        }

        public void ClearPendingAgeBoosts() => _pendingAgeBoosts.Clear();

        /// <summary>
        /// Creates compute + graphics pipelines from precompiled SPIR-V bytecode.
        /// Call once shader assets exist; frame recording no-ops until this succeeds.
        /// </summary>
        public void InitializePipelines(ParticleShaderBytecode bytecode)
        {
            // Pipeline creation requires valid pipeline layouts, which are created alongside
            // the descriptor set layout. Create descriptor resources first.
            EnsureGpuResources();
            CreateDescriptorResources();

            if (bytecode.HasCompute)
                CreateComputePipelines(bytecode);

            if (bytecode.HasGraphics)
                CreateGraphicsPipelines(bytecode);

            _pipelinesReady = bytecode.HasCompute && bytecode.HasGraphics;
        }

        /// <summary>Select graphics descriptor slot without running compute (scrub-only frames).</summary>
        public void BindGraphicsSlot(int inFlightSlot) => _inFlightSlot = inFlightSlot & 1;

        /// <summary>
        /// Records spawn/sim/compact compute and compute→graphics barriers.
        /// Call <see cref="RecordGraphicsDraws"/> inside an active render pass subpass.
        /// <paramref name="deltaTime"/> should be wall-clock seconds; cinematic time tracks
        /// scale it via <see cref="GameManager.TimeScale"/> before spawn/sim.
        /// </summary>
        public void RecordComputeFrame(CommandBuffer cmd, float deltaTime, in ParticleSimParams simParams, int inFlightSlot = 0)
        {
            if (!_pipelinesReady || !Enabled)
                return;
            // Keep graphics slot current even when we early-out (draw may still run).
            _inFlightSlot = inFlightSlot & 1;
            if (!NeedsGpuSimulation())
                return;

            EnsureParticleCapacity();

            // Time-track modulation: every particle path ages/spawns from this dt.
            // Scrubbed one-shots are pinned and re-committed after sim — do not freeze
            // the whole system (that stopped rain while scrubbing over an FX key).
            deltaTime = GameManager.ScaledDeltaTime(Math.Max(0f, deltaTime));
            if (UseFixedTimeStep && FixedDeltaTime > 0.00001f)
                deltaTime = Math.Min(deltaTime, FixedDeltaTime * Math.Max(1, MaxSubSteps));
            _wallClockDelta = deltaTime;
            _forceNextStep = false;
            HoldSimulation = false;

            _frameIndex++;
            _simTime += deltaTime;
            _simStepRanThisFrame = false;

            // One GPU step per displayed frame. Descriptor set / spawn / sim-params are
            // keyed by the raster in-flight slot so a later CPU record cannot overwrite
            // the ViewProj + nozzle pose still being drawn from the other slot.
            RecordSingleSimStep(cmd, deltaTime, simParams);
        }

        private void RecordSingleSimStep(CommandBuffer cmd, float stepDt, in ParticleSimParams simParams)
        {
            // Age boosts queued by cinematic scrub SeekPlayback — apply before clocks/spawns
            // so particles spawned on the previous frame jump to the scrubbed age.
            ApplyPendingAgeBoosts();

            // Advance CPU-side FX clocks (ripple follow, bolt colours, spawn windows)
            // before collecting spawn requests so this substep sees current state.
            SimulationStep?.Invoke(stepDt);

            int activeRequestCount = UploadSpawnRequests(stepDt);
            var frameParams = simParams;
            frameParams.DeltaTime = stepDt;
            frameParams.FrameDelta = _wallClockDelta;
            frameParams.Time = _simTime;
            frameParams.FrameIndex = _frameIndex;
            frameParams.ActiveEmitterCount = (uint)activeRequestCount;
            frameParams.TotalParticleCapacity = _maxParticles;
            frameParams.ParticleTextureIndex = ParticleTextureIndex;
            UploadSimParams(frameParams);

            ResetCounters(cmd);
            RecordComputePhase(cmd, (uint)activeRequestCount);
            RecordComputeToGraphicsBarriers(cmd);
            _simStepRanThisFrame = true;
            _writePingIndex = _inFlightSlot;
            _readPingIndex = 1 - _inFlightSlot;
        }

        private unsafe void ApplyPendingAgeBoosts()
        {
            if (_pendingAgeBoosts.Count == 0)
                return;

            for (int i = _pendingAgeBoosts.Count - 1; i >= 0; i--)
            {
                var (id, age, defer) = _pendingAgeBoosts[i];
                if (defer > 0)
                {
                    _pendingAgeBoosts[i] = (id, age, defer - 1);
                    continue;
                }

                AgeParticlesForEmitter(id, age);
                _pendingAgeBoosts.RemoveAt(i);
            }
        }

        private unsafe void AgeParticlesForEmitter(uint emitterIdLo, float ageSeconds)
        {
            if (ageSeconds <= 1e-5f)
                return;

            const uint aliveBit = 1u << 3;
            for (int poolIdx = 0; poolIdx < _particlePools.Length; poolIdx++)
            {
                var pool = _particlePools[poolIdx];
                if (pool?.MappedData == null) continue;
                var particles = (GpuParticle*)pool.MappedData;

                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesQuad[poolIdx], ReadAliveCountHint());
                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesQuadRender, ReadAliveCountHint());
                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesRibbon, ReadAliveCountHint());
                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesLightning, ReadAliveCountHint());
                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesForceField, ReadAliveCountHint());
                AgeMatchingInAliveList(particles, emitterIdLo, ageSeconds, aliveBit,
                    _aliveIndicesAfterburner, ReadAliveCountHint());
            }
        }

        private static unsafe void AgeMatchingInAliveList(
            GpuParticle* particles, uint emitterIdLo, float ageSeconds, uint aliveBit,
            VulkanBuffer? indicesBuf, uint countHint)
        {
            if (indicesBuf?.MappedData == null || countHint == 0) return;
            uint* indices = (uint*)indicesBuf.MappedData;
            uint cap = (uint)Math.Min(countHint, indicesBuf.Size / sizeof(uint));
            for (uint i = 0; i < cap; i++)
            {
                uint pi = indices[i];
                if ((particles[pi].EmitterId & 0xFFFFu) != emitterIdLo)
                    continue;
                if (((uint)particles[pi].TypeFlags & aliveBit) == 0)
                    continue;

                // Ballistic catch-up for billboard quads so scrub mid-life is not stuck at spawn.
                // Ribbons / lightning / fields / afterburners keep their own follow/snap paths.
                uint flags = (uint)particles[pi].TypeFlags;
                bool isQuad = (flags & (uint)ParticleTypeFlags.Quad) != 0
                    && (flags & (uint)ParticleTypeFlags.Ribbon) == 0
                    && (flags & (uint)ParticleTypeFlags.Lightning) == 0
                    && (flags & (uint)ParticleTypeFlags.ForceField) == 0
                    && (flags & (uint)ParticleTypeFlags.Afterburner) == 0;
                if (isQuad)
                {
                    float gScale = Math.Max(0f, particles[pi].Extra.X);
                    var gravity = new Vector3(0f, -9.81f, 0f) * gScale;
                    var vel = particles[pi].Velocity.Xyz;
                    var pos = particles[pi].Position.Xyz;
                    pos += vel * ageSeconds + gravity * (0.5f * ageSeconds * ageSeconds);
                    vel += gravity * ageSeconds;
                    particles[pi].Position = new Vector4(pos, particles[pi].Position.W);
                    particles[pi].Velocity = new Vector4(vel, particles[pi].Velocity.W);
                }

                particles[pi].Age += ageSeconds;
                if (particles[pi].MaxAge > 0f && particles[pi].Age >= particles[pi].MaxAge)
                {
                    particles[pi].Age = particles[pi].MaxAge;
                    particles[pi].TypeFlags = (ParticleTypeFlags)((uint)particles[pi].TypeFlags & ~aliveBit);
                }
            }
        }

        /// <summary>
        /// Vertex-buffer-less indirect draws for quads, ribbons, and lightning.
        /// Must be recorded inside an already-started render pass subpass.
        /// </summary>
        public void RecordGraphicsDraws(CommandBuffer cmd, Extent2D renderExtent, bool hybridOverlayDepth = false)
        {
            if (!_pipelinesReady || !Enabled)
                return;

            // Graphics uses the same in-flight slot as compute so ViewProj / spawn pose
            // match the mesh instance buffer recorded into this command buffer.
            RecordGraphicsPhase(cmd, renderExtent, hybridOverlayDepth);
        }

        /// <summary>Convenience wrapper: compute + barriers only (graphics requires an active render pass).</summary>
        public void RecordFrame(CommandBuffer cmd, float deltaTime, in ParticleSimParams simParams)
        {
            RecordComputeFrame(cmd, deltaTime, simParams);
        }

        private void AllocateGlobalResources()
        {
            ulong particleBytes = Math.Max(MinBufferSize, (ulong)_maxParticles * GpuParticle.SizeInBytes);
            ulong spawnBytes = Math.Max(MinBufferSize, (ulong)_maxSpawnRequests * ParticleSpawnRequest.SizeInBytes);
            ulong aliveBytes = Math.Max(MinBufferSize, (ulong)_maxAliveIndices * sizeof(uint));
            ulong deadBytes = Math.Max(MinBufferSize, (ulong)_maxParticles * sizeof(uint));
            // RibbonHistorySlots rows of RibbonMaxNodes vec4 (particle index modulo slots).
            ulong ribbonRows = Math.Min(_maxParticles, ParticleTopologyConstants.RibbonHistorySlots);
            ulong ribbonHistoryBytes = Math.Max(
                MinBufferSize,
                ribbonRows * ParticleTopologyConstants.RibbonMaxNodes * 16ul);

            Vivid3D.Core.MemDiag.Note(
                $"ParticleSystem.AllocateGlobalResources maxP={_maxParticles} particlePoolx2={Vivid3D.Core.MemDiag.FormatMb((long)particleBytes * 2)} " +
                $"ribbon={Vivid3D.Core.MemDiag.FormatMb((long)ribbonHistoryBytes)} dead={Vivid3D.Core.MemDiag.FormatMb((long)deadBytes)} alive={Vivid3D.Core.MemDiag.FormatMb((long)aliveBytes)}");
            Vivid3D.Core.MemDiag.Alloc("particles.Poolsx2", (long)particleBytes * 2, $"HostVisible maxP={_maxParticles}");
            Vivid3D.Core.MemDiag.Alloc("particles.RibbonHistory", (long)ribbonHistoryBytes, $"maxP={_maxParticles} nodes={ParticleTopologyConstants.RibbonMaxNodes}");
            Vivid3D.Core.MemDiag.Alloc("particles.DeadList", (long)deadBytes);
            Vivid3D.Core.MemDiag.Alloc("particles.AliveLists", (long)aliveBytes * 2);
            try
            {
                ResourceLoadTrace.NoteGpuResourceLive("particles.Poolsx2", (long)particleBytes * 2, $"HostVisible maxP={_maxParticles}");
                ResourceLoadTrace.NoteGpuResourceLive("particles.RibbonHistory", (long)ribbonHistoryBytes, $"maxP={_maxParticles} nodes={ParticleTopologyConstants.RibbonMaxNodes}");
                ResourceLoadTrace.NoteGpuResourceLive("particles.DeadList", (long)deadBytes);
                ResourceLoadTrace.NoteGpuResourceLive("particles.AliveLists", (long)aliveBytes * 2);
            }
            catch { /* ignore */ }

            var ssbo = BufferUsageFlags.StorageBufferBit;
            var host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            var deviceLocal = MemoryPropertyFlags.DeviceLocalBit;

            // "particles.*" names skip VulkanBuffer's own Note — live rows come from NoteGpuResourceLive above.
            for (int i = 0; i < 2; i++)
            {
                _particlePools[i] = new VulkanBuffer(_vk, _device, _physicalDevice, particleBytes, ssbo, host, "particles.Pool");
            }

            // Alive-list ping-pong starts with "write 0, read 1".
            _writePingIndex = 0;
            _readPingIndex = 1;

            _indirectDrawBuffer = new VulkanBuffer(
                _vk, _device, _physicalDevice,
                Math.Max(MinBufferSize, ParticleIndirectOffsets.BufferSize),
                ssbo | BufferUsageFlags.IndirectBufferBit,
                host,
                "particles.Indirect");

            _counterBuffer = new VulkanBuffer(
                _vk, _device, _physicalDevice,
                Math.Max(MinBufferSize, (ulong)ParticleCounterBlock.SizeInBytes),
                ssbo | BufferUsageFlags.TransferDstBit,
                host,
                "particles.Counters");

            _spawnRequestBuffers[0] = new VulkanBuffer(_vk, _device, _physicalDevice, spawnBytes, ssbo, host, "particles.Spawn");
            _spawnRequestBuffers[1] = new VulkanBuffer(_vk, _device, _physicalDevice, spawnBytes, ssbo, host, "particles.Spawn");
            _aliveIndicesQuad[0] = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesQuad[1] = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesQuadRender = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesRibbon = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesLightning = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesForceField = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _aliveIndicesAfterburner = new VulkanBuffer(_vk, _device, _physicalDevice, aliveBytes, ssbo, host, "particles.Alive");
            _deadIndices = new VulkanBuffer(_vk, _device, _physicalDevice, deadBytes, ssbo, host, "particles.DeadList");
            _ribbonHistory = new VulkanBuffer(_vk, _device, _physicalDevice, ribbonHistoryBytes, ssbo, deviceLocal, "particles.RibbonHistory");
            for (int i = 0; i < 2; i++)
            {
                _simParamsBuffers[i] = new VulkanBuffer(
                    _vk, _device, _physicalDevice,
                    Math.Max(MinBufferSize, (ulong)sizeof(ParticleSimParams)),
                    BufferUsageFlags.UniformBufferBit,
                    host,
                    "particles.SimParams");
            }

            WriteIndirectTemplates();
            ResetCounterBlockCpu();
        }

        private void WriteIndirectTemplates()
        {
            var templates = ParticleIndirectTemplates.CreateDefault();
            var commands = new GpuDrawIndirectCommand[]
            {
                templates.Quad,
                templates.Ribbon,
                templates.Lightning,
                templates.ForceField,
                templates.Afterburner,
            };

            fixed (GpuDrawIndirectCommand* p = commands)
            {
                _indirectDrawBuffer!.CopyFrom(p, (ulong)(commands.Length * GpuDrawIndirectCommand.SizeInBytes));
            }
        }

        private void ResetCounterBlockCpu()
        {
            var counters = new ParticleCounterBlock
            {
                AllocCursor = 0,
                DeadCount = (int)_maxParticles,
                PrevAliveQuadCount = 0,
            };

            _counterBuffer!.CopyFrom(&counters, (ulong)ParticleCounterBlock.SizeInBytes);

            // Fill dead indices with 0..N-1 once so the allocator can recycle immediately.
            if (_deadIndices?.MappedData != null)
            {
                var p = (uint*)_deadIndices.MappedData;
                for (uint i = 0; i < _maxParticles; i++)
                    p[i] = i;
            }
        }

        private int UploadSpawnRequests(float deltaTime)
        {
            // Idle registry (post-burst PlayFX waiting on AutoDestroy): skip Collect entirely.
            if (!_emitterRegistry.HasActiveEmitter())
                return 0;

            int cap = (int)_maxSpawnRequests;
            if (_spawnStaging == null || _spawnStaging.Length < cap)
                _spawnStaging = new ParticleSpawnRequest[cap];

            // Single pass — the old while+stackalloc loop re-invoked BuildSpawnRequest with
            // the same dt (double rate-spawn) and could stack-overflow on 192B × 512.
            int count = _emitterRegistry.CollectActiveSpawnRequests(_spawnStaging.AsSpan(0, cap), deltaTime);
            if (count <= 0)
                return 0;

            // Diagnostics: total particles requested this run (sum of each request's spawn count).
            for (int di = 0; di < count; di++)
                _diagSpawnTotal += (ulong)Math.Max(0, _spawnStaging[di].IdTypeMaxSpawn.W);

            fixed (ParticleSpawnRequest* src = _spawnStaging)
            {
                _spawnRequestBuffers[_inFlightSlot]!.CopyFromAt(
                    src, 0, (ulong)(count * ParticleSpawnRequest.SizeInBytes));
            }

            return count;
        }

        private void UploadSimParams(in ParticleSimParams simParams)
        {
            var p = simParams;
            _simParamsBuffers[_inFlightSlot]!.CopyFrom(&p, (ulong)sizeof(ParticleSimParams));
        }

        private void ResetCounters(CommandBuffer cmd)
        {
            // Clear per-frame type counts: AliveQuad/Ribbon/Lightning/Total (first 16 bytes).
            // Keep PrevAliveQuadCount + allocator state persistent.
            // AliveForceFieldCount @28, AliveAfterburnerCount @32.
            _vk.CmdFillBuffer(cmd, _counterBuffer!.Buffer, 0, 16, 0);
            _vk.CmdFillBuffer(cmd, _counterBuffer.Buffer, 28, 8, 0);

            VulkanSync.MemoryBarrier(
                _vk,
                cmd,
                AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
        }

        private void RecordComputePhase(CommandBuffer cmd, uint activeRequestCount)
        {
            var ds = _computeDescriptorSets[_inFlightSlot];

            // a) Spawn
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _spawnPipeline);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _computePipelineLayout, 0, 1, &ds, 0, null);
            uint spawnGroups = Math.Max(1u, (activeRequestCount + WorkgroupSize - 1) / WorkgroupSize);
            _vk.CmdDispatch(cmd, spawnGroups, 1, 1);

            VulkanSync.MemoryBarrier(
                _vk,
                cmd,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            // b) Simulate survivors from previous alive list (O(Nalive), not O(Npool))
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _simulatePipeline);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _computePipelineLayout, 0, 1, &ds, 0, null);
            // Host-mapped PrevAlive lags the GPU (in-flight frames). Under-dispatch drops
            // live particles from the alive list. Extra threads early-out in the shader.
            // Prefer alive+margin over the full 262k pool — rain was paying for every idle slot.
            uint prevAlive = GetPrevAliveQuadCountCpu();
            uint margin = prevAlive > 20_000u ? 8_192u : 16_384u;
            uint simCount = Math.Min(_maxParticles, Math.Max(prevAlive + margin, 8_192u));
            if (activeRequestCount > 0)
                simCount = Math.Min(_maxParticles, Math.Max(simCount, prevAlive + activeRequestCount + 4_096u));
            uint simGroups = Math.Max(1u, (simCount + WorkgroupSize - 1) / WorkgroupSize);
            _vk.CmdDispatch(cmd, simGroups, 1, 1);

            VulkanSync.MemoryBarrier(
                _vk,
                cmd,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            // d) Finalize indirect args from compacted counters (single workgroup)
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _finalizePipeline);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _computePipelineLayout, 0, 1, &ds, 0, null);
            _vk.CmdDispatch(cmd, 1, 1, 1);
        }

        private uint GetPrevAliveQuadCountCpu()
        {
            if (_counterBuffer?.MappedData == null)
                return 0;
            var cnt = (ParticleCounterBlock*)_counterBuffer.MappedData;
            return cnt->PrevAliveQuadCount;
        }

        private void RecordComputeToGraphicsBarriers(CommandBuffer cmd)
        {
            var barriers = stackalloc BufferMemoryBarrier[5];

            barriers[0] = CreateBufferBarrier(
                _particlePools[0]!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit);

            barriers[1] = CreateBufferBarrier(
                _indirectDrawBuffer!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.IndirectCommandReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.DrawIndirectBit);

            barriers[2] = CreateBufferBarrier(
                _aliveIndicesQuad[_inFlightSlot]!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);

            barriers[3] = CreateBufferBarrier(
                _counterBuffer!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexShaderBit);

            barriers[4] = CreateBufferBarrier(
                _deadIndices!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit);

            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(barriers, 5));

            // Ribbon/lightning/forcefield/afterburner alive-index buffers + ribbon path history.
            var extra = stackalloc BufferMemoryBarrier[5];
            extra[0] = CreateBufferBarrier(
                _aliveIndicesRibbon!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);
            extra[1] = CreateBufferBarrier(
                _aliveIndicesLightning!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);
            extra[2] = CreateBufferBarrier(
                _ribbonHistory!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);
            extra[3] = CreateBufferBarrier(
                _aliveIndicesForceField!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);
            extra[4] = CreateBufferBarrier(
                _aliveIndicesAfterburner!.Buffer,
                AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.VertexShaderBit);
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(extra, 5));
        }

        private static BufferMemoryBarrier CreateBufferBarrier(
            Silk.NET.Vulkan.Buffer buffer,
            AccessFlags srcAccess,
            AccessFlags dstAccess,
            PipelineStageFlags srcStage,
            PipelineStageFlags dstStage)
        {
            return new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = buffer,
                Offset = 0,
                Size = Vk.WholeSize,
            };
        }

        private void RecordGraphicsPhase(CommandBuffer cmd, Extent2D extent, bool hybridOverlayDepth)
        {
            var ds = _graphicsDescriptorSets[_inFlightSlot];
            var texSet = _textureDescriptorSet;

            // Match the negative-height viewport flip used by every other pass in
            // VulkanRasterManager (vis-buffer, gizmo, skybox, grid, etc). Those passes
            // never negate Y in the shader themselves - they rely on this viewport trick
            // to correct Vulkan's inverted clip-space Y against our OpenTK-style
            // projection matrices. Without this, particle fragments rasterize to the
            // vertically mirrored screen pixel relative to the depth/color buffers that
            // every other pass wrote, so depth testing samples the wrong part of the
            // scene (symptom: occlusion looking "correct" from some camera angles and
            // completely wrong from others, even though particle shape/position looks
            // right in isolation).
            var viewport = new Viewport
            {
                X = 0,
                Y = extent.Height,
                Width = extent.Width,
                Height = -(float)extent.Height,
                MinDepth = 0f,
                MaxDepth = 1f,
            };
            var scissor = new Rect2D { Offset = new Offset2D { X = 0, Y = 0 }, Extent = extent };

            _vk.CmdSetViewport(cmd, 0, 1, &viewport);
            _vk.CmdSetScissor(cmd, 0, 1, &scissor);

            // d) Vertex-buffer-less indirect draws per topology.
            DescriptorSet* sets = stackalloc DescriptorSet[2];
            sets[0] = ds;
            sets[1] = texSet;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsPipelineLayout, 0, 2, sets, 0, null);

            // Quads — VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP (4 procedural corners per instance)
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, hybridOverlayDepth ? _billboardOverlayPipeline : _billboardPipeline);
            _vk.CmdDrawIndirect(
                cmd,
                _indirectDrawBuffer!.Buffer,
                ParticleIndirectOffsets.QuadCommandByteOffset,
                1,
                ParticleIndirectOffsets.CommandStride);

            // Ribbons — triangle strip per ribbon chain
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, hybridOverlayDepth ? _ribbonOverlayPipeline : _ribbonPipeline);
            _vk.CmdDrawIndirect(
                cmd,
                _indirectDrawBuffer.Buffer,
                ParticleIndirectOffsets.RibbonCommandByteOffset,
                1,
                ParticleIndirectOffsets.CommandStride);

            // Lightning — triangle strip / segmented arcs
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                DebugLightningDepthWriteOpaque
                    ? (hybridOverlayDepth ? _lightningOverlayPipelineDepthDebug : _lightningPipelineDepthDebug)
                    : (hybridOverlayDepth ? _lightningOverlayPipeline : _lightningPipeline));
            _vk.CmdDrawIndirect(
                cmd,
                _indirectDrawBuffer.Buffer,
                ParticleIndirectOffsets.LightningCommandByteOffset,
                1,
                ParticleIndirectOffsets.CommandStride);

            // Force field — UV-sphere triangle list (hex shell / impact ripple)
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, hybridOverlayDepth ? _forceFieldOverlayPipeline : _forceFieldPipeline);
            _vk.CmdDrawIndirect(
                cmd,
                _indirectDrawBuffer.Buffer,
                ParticleIndirectOffsets.ForceFieldCommandByteOffset,
                1,
                ParticleIndirectOffsets.CommandStride);

            // Optional FBX mesh shields (same frag, CPU age + push constants)
            RecordMeshForceFieldDraws(cmd, ds, texSet, hybridOverlayDepth);

            // Afterburner — dual-shell tapered tubes (additive then alpha emitters)
            RecordAfterburnerDraws(cmd, hybridOverlayDepth);

            // Cinematic one-shot scrub overlays (separate alive lists; not wiped by simulate).
            RecordScrubOverlayDraws(cmd, hybridOverlayDepth);
        }

        private void RecordAfterburnerDraws(CommandBuffer cmd, bool hybridOverlayDepth)
        {
            // Indirect draw covers all afterburner instances; select pipeline by majority
            // blend mode among active emitters (additive is the common jet look).
            bool anyAlpha = false;
            bool anyAdditive = false;
            var snap = _emitterRegistry.SnapshotSpan();
            for (int i = 0; i < snap.Length; i++)
            {
                if (snap[i] is not AfterburnerParticleEmitter ab)
                    continue;
                if (ab.BlendMode == ParticleBlendMode.Alpha)
                    anyAlpha = true;
                else
                    anyAdditive = true;
            }

            // Default additive when none registered yet (still safe empty indirect draw).
            if (!anyAlpha && !anyAdditive)
                anyAdditive = true;

            if (anyAdditive && _afterburnerPipelineAdditive.Handle != 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _afterburnerOverlayPipelineAdditive : _afterburnerPipelineAdditive);
                _vk.CmdDrawIndirect(
                    cmd,
                    _indirectDrawBuffer!.Buffer,
                    ParticleIndirectOffsets.AfterburnerCommandByteOffset,
                    1,
                    ParticleIndirectOffsets.CommandStride);
            }

            // Alpha-blend variant: only draw again if we have alpha emitters AND no additive
            // pass already consumed the same indirect buffer (would double-draw).
            // When both modes coexist, prefer additive pipeline (fragment outputs match)
            // — alpha-mode particles still look acceptable under additive. Full per-instance
            // pipeline switching would need a second alive list.
            if (anyAlpha && !anyAdditive && _afterburnerPipelineAlpha.Handle != 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                    hybridOverlayDepth ? _afterburnerOverlayPipelineAlpha : _afterburnerPipelineAlpha);
                _vk.CmdDrawIndirect(
                    cmd,
                    _indirectDrawBuffer!.Buffer,
                    ParticleIndirectOffsets.AfterburnerCommandByteOffset,
                    1,
                    ParticleIndirectOffsets.CommandStride);
            }
        }

        private void RecordMeshForceFieldDraws(CommandBuffer cmd, DescriptorSet ds, DescriptorSet texSet, bool hybridOverlayDepth)
        {
            if (_forceFieldMeshPipeline.Handle == 0)
                return;

            bool bound = false;
            DescriptorSet* sets = stackalloc DescriptorSet[2];
            var snap = _emitterRegistry.SnapshotSpan();
            for (int ei = 0; ei < snap.Length; ei++)
            {
                if (snap[ei] is not ForceFieldParticleEmitter field)
                    continue;
                field.EnsureShieldMeshLoaded();
                if (!field.IsMeshShieldVisible() || field.ShieldMesh == null)
                    continue;

                var gpu = GetOrUploadForceFieldMesh(field);
                if (gpu == null)
                    continue;

                if (!bound)
                {
                    sets[0] = ds;
                    sets[1] = texSet;
                    _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics,
                        hybridOverlayDepth ? _forceFieldMeshOverlayPipeline : _forceFieldMeshPipeline);
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsPipelineLayout, 0, 2, sets, 0, null);
                    bound = true;
                }

                var push = ForceFieldMeshPush.FromEmitter(field);
                _vk.CmdPushConstants(
                    cmd,
                    _graphicsPipelineLayout,
                    ShaderStageFlags.VertexBit,
                    0,
                    (uint)ForceFieldMeshPush.SizeInBytes,
                    &push);

                ulong vbOffset = 0;
                Silk.NET.Vulkan.Buffer vb = gpu.VertexBuffer.Buffer;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);
                _vk.CmdBindIndexBuffer(cmd, gpu.IndexBuffer.Buffer, 0, IndexType.Uint32);
                _vk.CmdDrawIndexed(cmd, gpu.IndexCount, 1, 0, 0, 0);
            }
        }

        private ForceFieldMeshGpu? GetOrUploadForceFieldMesh(ForceFieldParticleEmitter field)
        {
            var mesh = field.ShieldMesh;
            if (mesh == null || mesh.VertexCount == 0 || mesh.IndexCount == 0)
                return null;

            int key = mesh.MeshId;
            if (_forceFieldMeshCache.TryGetValue(key, out var cached))
                return cached;

            var src = mesh.Vertices;
            var packed = new ForceFieldMeshVertex[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                packed[i] = new ForceFieldMeshVertex
                {
                    Position = src[i].Position,
                    Normal = UnpackPackedNormal(src[i].PackedNormal),
                };
            }

            ulong vSize = (ulong)(packed.Length * ForceFieldMeshVertex.SizeInBytes);
            ulong iSize = (ulong)(mesh.Indices.Length * sizeof(uint));
            var vBuf = new VulkanBuffer(
                _vk, _device, _physicalDevice, vSize,
                BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            var iBuf = new VulkanBuffer(
                _vk, _device, _physicalDevice, iSize,
                BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            fixed (ForceFieldMeshVertex* pV = packed)
                vBuf.CopyFrom(pV, vSize);
            fixed (uint* pI = mesh.Indices)
                iBuf.CopyFrom(pI, iSize);

            cached = new ForceFieldMeshGpu
            {
                VertexBuffer = vBuf,
                IndexBuffer = iBuf,
                IndexCount = (uint)mesh.Indices.Length,
            };
            _forceFieldMeshCache[key] = cached;
            return cached;
        }

        private static Vector3 UnpackPackedNormal(uint packed)
        {
            float x = ((packed & 1023u) / 1023f) * 2f - 1f;
            float y = (((packed >> 10) & 1023u) / 1023f) * 2f - 1f;
            float z = (((packed >> 20) & 1023u) / 1023f) * 2f - 1f;
            var n = new Vector3(x, y, z);
            return n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitZ;
        }

        private sealed class ForceFieldMeshGpu : IDisposable
        {
            public VulkanBuffer VertexBuffer = null!;
            public VulkanBuffer IndexBuffer = null!;
            public uint IndexCount;

            public void Dispose()
            {
                VertexBuffer?.Dispose();
                IndexBuffer?.Dispose();
            }
        }

        public void Dispose()
        {
            DestroyPipelines();

            for (int i = 0; i < 2; i++)
            {
                _particlePools[i]?.Dispose();
                _particlePools[i] = null;
            }

            try
            {
                ResourceLoadTrace.ClearGpuResourceLive("particles.Poolsx2");
                ResourceLoadTrace.ClearGpuResourceLive("particles.RibbonHistory");
                ResourceLoadTrace.ClearGpuResourceLive("particles.DeadList");
                ResourceLoadTrace.ClearGpuResourceLive("particles.AliveLists");
            }
            catch { /* ignore */ }

            _indirectDrawBuffer?.Dispose();
            _counterBuffer?.Dispose();
            _spawnRequestBuffers[0]?.Dispose();
            _spawnRequestBuffers[1]?.Dispose();
            _aliveIndicesQuad[0]?.Dispose();
            _aliveIndicesQuad[1]?.Dispose();
            _aliveIndicesRibbon?.Dispose();
            _aliveIndicesLightning?.Dispose();
            _aliveIndicesForceField?.Dispose();
            _aliveIndicesAfterburner?.Dispose();
            _deadIndices?.Dispose();
            _ribbonHistory?.Dispose();
            DisposeScrubDrawBuffers();
            _simParamsBuffers[0]?.Dispose();
            _simParamsBuffers[1]?.Dispose();

            foreach (var kv in _forceFieldMeshCache)
                kv.Value.Dispose();
            _forceFieldMeshCache.Clear();

            if (_sceneDepthSampler.Handle != 0)
            {
                _vk.DestroySampler(_device, _sceneDepthSampler, null);
                _sceneDepthSampler = default;
            }

            if (_descriptorResourcesCreated && _descriptorPool.Handle != 0)
            {
                _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
                _descriptorPool = default;
            }

            if (_particleDescriptorSetLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _particleDescriptorSetLayout, null);
                _particleDescriptorSetLayout = default;
            }

        }
    }
}
