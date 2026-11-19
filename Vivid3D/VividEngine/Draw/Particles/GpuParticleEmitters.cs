using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.World;

namespace Vivid3D.Draw.Particles
{
    /// <summary>
    /// Optional hook used by the rasterizer to resolve <see cref="Tex2D"/> instances into
    /// bindless texture-array slots before spawn packing.
    /// </summary>
    public static class ParticleTextureGpu
    {
        public static Func<Tex2D?, int>? ResolveIndex { get; set; }
        /// <summary>Fallback bindless slot (usually game/particle.png) set by the rasterizer.</summary>
        public static uint DefaultGpuIndex { get; set; }
        public const string DefaultPath = "game/particle.png";

        public static uint ResolveOrDefault(Tex2D? tex, uint fallback)
        {
            if (ResolveIndex == null)
                return fallback != 0 ? fallback : DefaultGpuIndex;
            int idx = ResolveIndex(tex);
            if (idx >= 0)
                return (uint)idx;
            return fallback != 0 ? fallback : DefaultGpuIndex;
        }
    }

    public enum ParticleSpawnMode3D
    {
        Constant,
        Timed,
        Burst
    }

    /// <summary>How colliding billboard particles respond to scene mesh hits.</summary>
    public enum ParticleCollisionResponse
    {
        /// <summary>Remove into-surface velocity and damp tangents (smoke buildup).</summary>
        StickSlide = 0,
        /// <summary>Reflect velocity × restitution.</summary>
        Bounce = 1
    }

    /// <summary>Billboard quad orientation relative to camera / velocity / authored euler.</summary>
    public enum ParticleBillboardOrientation
    {
        /// <summary>Always face the camera (classic billboard).</summary>
        FaceCamera = 0,
        /// <summary>Fixed pitch/yaw/roll for every particle (authored euler degrees).</summary>
        Static = 1,
        /// <summary>Billboard plane faces along each particle's velocity.</summary>
        Forward = 2,
        /// <summary>Face the camera, but roll so local up aligns with velocity (projected on the camera plane).</summary>
        FaceCameraDirection = 3
    }

    /// <summary>
    /// Per-FX playback style (singular or composite). Loop restarts when the FX cycle
    /// completes — all emitters finished spawning and their particles have expired.
    /// </summary>
    public enum ParticleFxPlaybackMode
    {
        Once,
        Loop
    }

    /// <summary>
    /// Begin = auto-play when the owning scene/node starts (respects <see cref="ParticleFxPlaybackMode"/>).
    /// Wait = stay idle until <see cref="ParticleEffectInstance.PlayOnce"/> is called from code/logic.
    /// </summary>
    public enum ParticleFxSceneBeginMode
    {
        Begin,
        Wait
    }

    /// <summary>
    /// CPU-side emitter configuration for the unified GPU particle pool.
    /// Distinct from <see cref="Vivid3D.World.ParticleEmitter"/> (legacy 2D CPU path).
    /// </summary>
    public abstract class GpuParticleEmitter
    {
        private static uint _nextEmitterId = 1;

        public uint EmitterId { get; }
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;

        /// <summary>
        /// Live FX-node world matrix (offset baked in). Updated on the game thread.
        /// </summary>
        public Matrix4 WorldTransform { get; set; } = Matrix4.Identity;

        /// <summary>
        /// Pose captured with the mesh ECS snapshot. Spawn/draw must use this, not
        /// <see cref="WorldTransform"/> — render is overlapped with the next Update, which
        /// would otherwise slide attached VFX along thrust relative to the baked mesh.
        /// </summary>
        public Matrix4 RenderWorldTransform { get; private set; } = Matrix4.Identity;
        public Vector3 RenderPosition { get; private set; }
        public Quaternion RenderRotation { get; private set; } = Quaternion.Identity;
        private bool _renderPoseFrozen;

        public void FreezeRenderPose()
        {
            RenderWorldTransform = WorldTransform;
            RenderPosition = Position;
            RenderRotation = Rotation;
            _renderPoseFrozen = true;
            OnFreezeRenderPose();
        }

        /// <summary>Lock spawn to an explicit world pose (cinematic scrub pose cache).</summary>
        public void FreezeRenderPoseAt(Matrix4 world, Vector3 position, Quaternion rotation)
        {
            RenderWorldTransform = world;
            RenderPosition = position;
            RenderRotation = rotation;
            WorldTransform = world;
            Position = position;
            Rotation = rotation;
            _renderPoseFrozen = true;
            OnFreezeRenderPose();
        }

        public bool RenderPoseFrozen => _renderPoseFrozen;

        protected virtual void OnFreezeRenderPose() { }

        protected Matrix4 SpawnWorldTransform => _renderPoseFrozen ? RenderWorldTransform : WorldTransform;
        protected Vector3 SpawnPosition => _renderPoseFrozen ? RenderPosition : Position;
        protected Quaternion SpawnRotation => _renderPoseFrozen ? RenderRotation : Rotation;

        /// <summary>
        /// Offset from the owning FX's origin, in the FX's local space (i.e. rotated
        /// and scaled by its transform on every sync — unlike a one-off world-space
        /// nudge, this stays glued to the correct spot as the FX is moved/rotated).
        /// Used by composite-template layers (<see cref="ParticleTemplate.LocalOffset"/>)
        /// so a companion effect (e.g. an impact spark burst) can be anchored to a
        /// point like "the sphere's impact pole" rather than the FX's center.
        /// </summary>
        public Vector3 LocalSpawnOffset { get; set; } = Vector3.Zero;

        /// <summary>
        /// >0: this emitter is a companion layer whose reach/size fields were authored
        /// against a sibling <see cref="ForceFieldParticleEmitter"/> at this radius (see
        /// <see cref="ParticleTemplate.RadiusScaleReference"/>). <see cref="ParticleEffectInstance"/>
        /// calls <see cref="SyncRadiusScale"/> every sync with the sibling's *current*
        /// Radius / this value, so companion effects (e.g. an impact spark burst or
        /// lightning crackle) automatically grow/shrink together with the shield —
        /// whether that's from editing Radius directly or rescaling the FX via the gizmo.
        /// 0 (default): no linkage; fields stay exactly as authored.
        /// </summary>
        public float RadiusScaleReference { get; set; } = 0f;

        private float _appliedRadiusRatio = 1f;

        /// <summary>
        /// Rescales this emitter's reach/size fields (see <see cref="OnRadiusRescale"/>
        /// overrides) from whatever ratio was last applied to <paramref name="newRatio"/> —
        /// a relative delta, so repeated calls track live changes without compounding.
        /// No-op if <see cref="RadiusScaleReference"/> is 0 (not a radius-linked emitter).
        /// </summary>
        /// <returns>True if the ratio actually changed (fields were rescaled).</returns>
        public bool SyncRadiusScale(float newRatio)
        {
            if (RadiusScaleReference <= 1e-5f)
                return false;
            newRatio = Math.Max(1e-4f, newRatio);
            if (Math.Abs(newRatio - _appliedRadiusRatio) < 1e-5f)
                return false;
            float factor = newRatio / _appliedRadiusRatio;
            OnRadiusRescale(factor);
            _appliedRadiusRatio = newRatio;
            return true;
        }

        /// <summary>Applies a relative rescale factor to this emitter's authored reach/size
        /// fields. Override to also rescale type-specific fields (e.g. lightning bolt reach).</summary>
        protected virtual void OnRadiusRescale(float factor)
        {
            LocalSpawnOffset *= factor;
        }

        /// <summary>Optional display name for properties/UI (template layer name).</summary>
        public string DisplayName { get; set; } = "";

        public float SpawnRate { get; set; } = 32f;
        public float Accumulator { get; set; }
        public bool IsActive { get; set; } = true;
        public uint MaxParticles { get; set; } = 4096;
        public float Size { get; set; } = 1f;
        public float Lifetime { get; set; } = 2f;
        public uint RandomSeed { get; set; }

        private Vector3 _prevUploadedPosition;
        private bool _hasPrevUploadedPosition;
        private ParticleSystemManager? _boundGpuPool;

        /// <summary>
        /// Random spawn volume radius in meters. 0 = all particles spawn at the emitter origin.
        /// &gt;0 = uniform random point inside a sphere of this radius around the emitter.
        /// </summary>
        public float SpawnRadius { get; set; } = 0f;

        /// <summary>
        /// Multiplier on global particle gravity (1 = normal, 0 = no gravity).
        /// Smoke / fog typically use 0 so plumes rise on velocity alone.
        /// </summary>
        public float GravityScale { get; set; } = 1f;

        // Template-driven spawn modes
        public ParticleSpawnMode3D SpawnMode { get; set; } = ParticleSpawnMode3D.Constant;
        public float SpawnDurationSeconds { get; set; } = 0f; // for Timed
        public uint BurstSpawnCount { get; set; } = 0;        // for Burst
        private float _spawnTimeRemaining;
        private bool _burstFired;

        private static uint WangHash(uint seed)
        {
            seed = (seed ^ 61u) ^ (seed >> 16);
            seed *= 9u;
            seed = seed ^ (seed >> 4);
            seed *= 0x27d4eb2du;
            seed = seed ^ (seed >> 15);
            return seed;
        }

        public abstract ParticleTypeFlags TypeFlags { get; }

        protected GpuParticleEmitter()
        {
            EmitterId = _nextEmitterId++;
            RandomSeed = EmitterId * 747796405u + 2891336453u;
            ResetSpawnState();
        }

        public virtual void ResetSpawnState(bool advanceSeed = true)
        {
            _spawnTimeRemaining = SpawnDurationSeconds;
            _burstFired = false;
            Accumulator = 0f;
            IsActive = true;
            _hasPrevUploadedPosition = false;

            // Advance seed so "Test Once" / normal Begin replays look different,
            // while remaining stable over the emitter's lifetime. Scrub seeks pass
            // advanceSeed:false so the same playhead always yields the same particles.
            if (advanceSeed)
                RandomSeed = WangHash(RandomSeed + 1u);
        }

        /// <summary>
        /// Queue enough Constant/Timed spawns for a cinematic scrub seek of
        /// <paramref name="ageSeconds"/> so the next upload is not just one frame of particles.
        /// No-op for Burst (already fired by <see cref="ResetSpawnState"/>).
        /// </summary>
        public void ArmScrubSpawnCatchUp(float ageSeconds)
        {
            if (ageSeconds <= 1e-4f)
                return;
            if (SpawnMode != ParticleSpawnMode3D.Constant && SpawnMode != ParticleSpawnMode3D.Timed)
                return;

            float window = ageSeconds;
            if (SpawnMode == ParticleSpawnMode3D.Timed)
            {
                float dur = SpawnDurationSeconds > 0.01f ? SpawnDurationSeconds : 1f;
                window = Math.Min(ageSeconds, dur);
            }

            Accumulator += Math.Max(0f, SpawnRate * window);
            if (MaxParticles > 0 && Accumulator > MaxParticles)
                Accumulator = MaxParticles;

            // Timed sync may have cleared IsActive when the spawn window is exhausted —
            // keep the emitter uploadable so catch-up particles still land for age boost.
            if (Accumulator > 1e-4f)
                IsActive = true;
        }

        public void UnfreezeRenderPose() => _renderPoseFrozen = false;

        /// <summary>
        /// One fixed scrub substep: emit any particles due in <paramref name="dt"/> into
        /// <paramref name="working"/> using the frozen spawn pose. Integration/aging is done
        /// by <see cref="ParticleSystemManager.SimulateEmittersTo"/>.
        /// </summary>
        public virtual void SimulateToStep(
            ParticleSystemManager mgr,
            List<GpuParticle> working,
            List<uint> ownerEmitterLo,
            float dt,
            float timeAtStepStart,
            Vector3 gravity,
            float drag,
            uint frameSeed)
        {
            // Default: use BuildSpawnRequest then synthesize billboard-like particles when Quad.
            // Type-specific emitters override for lightning / fields / afterburners / ribbons.
            var req = BuildSpawnRequest(dt);
            int spawnCount = Math.Max(0, req.IdTypeMaxSpawn.W);
            if (spawnCount <= 0)
                return;

            uint seedBase = (uint)req.SeedPad.X ^ (frameSeed * 9781u) ^ EmitterId;
            for (int i = 0; i < spawnCount; i++)
            {
                uint seed = seedBase ^ ((uint)i * 747796405u);
                if (!TrySpawnScrubParticle(req, ref seed, out var p))
                    continue;
                working.Add(p);
                ownerEmitterLo.Add(EmitterId & 0xFFFFu);
            }
        }

        /// <summary>Build one GPU particle from a spawn request (CPU scrub path).</summary>
        protected virtual bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            p = default;
            return false;
        }

        /// <summary>Advance a scrub particle by <paramref name="dt"/> (matches GPU quad ballistics).</summary>
        public static void IntegrateScrubParticle(ref GpuParticle p, float dt, Vector3 gravity, float drag)
        {
            if (dt <= 0f) return;

            uint flags = (uint)p.TypeFlags;
            bool isAfterburner = (flags & (uint)ParticleTypeFlags.Afterburner) != 0;
            bool isLightning = (flags & (uint)ParticleTypeFlags.Lightning) != 0;
            bool isField = (flags & (uint)ParticleTypeFlags.ForceField) != 0;
            bool isRibbon = (flags & (uint)ParticleTypeFlags.Ribbon) != 0;
            bool tipRibbon = isRibbon && p.Extra.X > 1.5f;

            if (isAfterburner || isLightning || isField || tipRibbon)
                return;

            if (isRibbon)
            {
                var vel = p.Velocity.Xyz;
                float trailDrag = Math.Max(0f, p.Velocity.W);
                float gravityScale = p.Extra.X > 0.5f ? Math.Max(0f, p.Extra.W) : 1f;
                vel += gravity * (0.25f * gravityScale * dt);
                vel *= MathF.Exp(-trailDrag * dt);
                p.Velocity = new Vector4(vel, p.Velocity.W);
                p.Position = new Vector4(p.Position.Xyz + vel * dt, p.Position.W);
                return;
            }

            // Billboard quads
            {
                var vel = p.Velocity.Xyz;
                float gravityScale = Math.Max(0f, p.Extra.X);
                vel += gravity * (gravityScale * dt);
                bool isRain = (flags & (uint)ParticleTypeFlags.WeatherRain) != 0;
                if (!isRain)
                    vel *= MathF.Exp(-Math.Max(0f, drag) * dt);
                p.Velocity = new Vector4(vel, p.Velocity.W);
                bool isMist = (flags & (uint)ParticleTypeFlags.WeatherMist) != 0;
                if (!isMist)
                    p.Position = new Vector4(p.Position.Xyz + vel * dt, p.Position.W);
            }
        }

        protected static uint WangHashU(uint seed)
        {
            seed = (seed ^ 61u) ^ (seed >> 16);
            seed *= 9u;
            seed = seed ^ (seed >> 4);
            seed *= 0x27d4eb2du;
            seed = seed ^ (seed >> 15);
            return seed;
        }

        protected static float Rand01(ref uint seed)
        {
            seed = WangHashU(seed);
            return seed / 4294967295f;
        }

        internal bool TryGetPreviousUploadedPosition(out Vector3 prev)
        {
            prev = _prevUploadedPosition;
            return _hasPrevUploadedPosition;
        }

        internal void NoteUploadedPosition(Vector3 position)
        {
            _prevUploadedPosition = position;
            _hasPrevUploadedPosition = true;
        }

        /// <summary>
        /// Singleton FX (afterburner shells, tip ribbons) spawn once into a GPU pool.
        /// Cinematic export uses a separate empty pool — re-arm so they appear there too.
        /// </summary>
        internal void BindGpuPool(ParticleSystemManager pool)
        {
            if (pool == null || ReferenceEquals(_boundGpuPool, pool))
                return;
            _boundGpuPool = pool;
            ArmRespawnForGpuPool();
        }

        protected virtual void ArmRespawnForGpuPool() { }

        /// <summary>
        /// Keeps a timed emitter's spawn window aligned with an external clock
        /// (e.g. the shield ripple sweep). Call each frame before spawn upload.
        /// </summary>
        public void SyncTimedSpawnElapsed(float totalDurationSeconds, float elapsedSeconds)
        {
            if (SpawnMode != ParticleSpawnMode3D.Timed)
                return;

            SpawnDurationSeconds = Math.Max(0.01f, totalDurationSeconds);
            _spawnTimeRemaining = Math.Max(0f, totalDurationSeconds - Math.Max(0f, elapsedSeconds));
            // Re-activate when the external clock rewinds (Loop / PlayOnce), and clear
            // when the window is exhausted — previously only the inactive path was set,
            // so a stuck inactive flag could block a restart mid-sync.
            IsActive = _spawnTimeRemaining > 1e-4f;
        }

        /// <summary>Writes one spawn request record for this emitter into the flat GPU upload buffer.</summary>
        public virtual ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            uint spawnCount = 0;

            switch (SpawnMode)
            {
                case ParticleSpawnMode3D.Constant:
                    Accumulator += deltaTime * SpawnRate;
                    spawnCount = (uint)Accumulator;
                    spawnCount = Math.Min(spawnCount, 8192u);
                    Accumulator -= spawnCount;
                    break;
                case ParticleSpawnMode3D.Timed:
                    if (_spawnTimeRemaining <= 0f)
                    {
                        IsActive = false;
                        spawnCount = 0;
                    }
                    else
                    {
                        _spawnTimeRemaining -= deltaTime;
                        Accumulator += deltaTime * SpawnRate;
                        spawnCount = (uint)Accumulator;
                        Accumulator -= spawnCount;
                        if (_spawnTimeRemaining <= 0f)
                            IsActive = false;
                    }
                    break;
                case ParticleSpawnMode3D.Burst:
                    if (!_burstFired)
                    {
                        spawnCount = BurstSpawnCount > 0 ? BurstSpawnCount : (uint)Math.Max(1, SpawnRate);
                        _burstFired = true;
                        IsActive = false; // one pattern, one time
                    }
                    else
                    {
                        spawnCount = 0;
                        IsActive = false;
                    }
                    break;
            }

            // Emitter budget: never request more than this emitter allows.
            if (MaxParticles > 0 && spawnCount > MaxParticles)
                spawnCount = MaxParticles;

            return new ParticleSpawnRequest
            {
                PositionSpawnRate = new Vector4(SpawnPosition.X, SpawnPosition.Y, SpawnPosition.Z, SpawnRate),
                Rotation = new Vector4(SpawnRotation.X, SpawnRotation.Y, SpawnRotation.Z, SpawnRotation.W),
                IdTypeMaxSpawn = new Vector4i((int)EmitterId, (int)TypeFlags, (int)MaxParticles, (int)spawnCount),
                SeedPad = new Vector4i((int)RandomSeed, 0, 0, 0),
                SizeLifeAccDt = new Vector4(Size, Lifetime, Accumulator, deltaTime),
                Params0 = GetParams0(),
                Params1 = GetParams1(),
                WorldTransform = SpawnWorldTransform,
            };
        }

        protected abstract Vector4 GetParams0();
        protected abstract Vector4 GetParams1();
    }

    /// <summary>Standard camera-facing billboard quads (4 generated vertices per instance).</summary>
    public sealed class QuadParticleEmitter : GpuParticleEmitter
    {
        public Vector4 StartColor { get; set; } = new Vector4(1f, 1f, 1f, 1f);
        public Vector4 EndColor { get; set; } = new Vector4(1f, 1f, 1f, 0f);
        /// <summary>Billboard half-extent at birth (meters). Synced with <see cref="GpuParticleEmitter.Size"/>.</summary>
        public float StartSize
        {
            get => Size;
            set => Size = Math.Max(0.001f, value);
        }

        /// <summary>Billboard half-extent at death (meters). 0 = stay at initial size. Lerped with <see cref="SizeInertia"/>.</summary>
        public float EndSize { get; set; } = 0f;

        /// <summary>
        /// Size-over-life curve power. 1 = linear start→end; &gt;1 holds near start longer then shrinks;
        /// &lt;1 reaches end size earlier.
        /// </summary>
        public float SizeInertia { get; set; } = 1f;

        /// <summary>Multiplies initial velocity range at spawn. 1 = authored speed.</summary>
        public float SpeedMultiplier { get; set; } = 1f;

        /// <summary>
        /// Inclusive per-axis minimum spawn velocity in emitter local space.
        /// Transformed by <see cref="GpuParticleEmitter.WorldTransform"/> at spawn.
        /// </summary>
        public Vector3 InitialVelocityMin { get; set; } = new Vector3(0f, 2f, 0f);

        /// <summary>Inclusive per-axis maximum spawn velocity (see <see cref="InitialVelocityMin"/>).</summary>
        public Vector3 InitialVelocityMax { get; set; } = new Vector3(0f, 2f, 0f);

        /// <summary>How each billboard is oriented (Face Camera / Static / Forward / Face+Direction).</summary>
        public ParticleBillboardOrientation OrientationMode { get; set; } = ParticleBillboardOrientation.FaceCamera;

        /// <summary>
        /// Pitch / Yaw / Roll in degrees. Full basis when <see cref="OrientationMode"/> is Static;
        /// applied as an offset after Forward / FaceCameraDirection basis construction.
        /// </summary>
        public Vector3 StaticEulerDegrees { get; set; } = Vector3.Zero;

        /// <summary>
        /// When false, particles ignore world gravity (packs gravity scale 0). When true, uses <see cref="GpuParticleEmitter.GravityScale"/>.
        /// </summary>
        public bool GravityEnabled { get; set; } = true;

        /// <summary>When true, billboards collide against scene mesh triangles (OpenCL/CPU batch).</summary>
        public bool CollideWithScene { get; set; }

        /// <summary>Stick/slide (smoke) or bounce on mesh hit.</summary>
        public ParticleCollisionResponse CollisionResponse { get; set; } = ParticleCollisionResponse.StickSlide;

        /// <summary>Tangential damping for StickSlide (0 = ice, 1 = stop immediately).</summary>
        public float CollisionFriction { get; set; } = 0.35f;

        /// <summary>Bounce energy retained (0–1).</summary>
        public float CollisionRestitution { get; set; } = 0.3f;

        /// <summary>Extra cast length / push-out radius in meters.</summary>
        public float CollisionRadius { get; set; } = 0.05f;

        /// <summary>Content-relative path for the particle sprite (drag/drop from content browser).</summary>
        public string TexturePath { get; set; } = ParticleTextureGpu.DefaultPath;
        public Tex2D? Texture { get; set; }
        public uint GpuTextureIndex { get; set; }

        public bool SpawnInBox { get; set; }

        /// <summary>0 = mid follow volume, 1 = close camera, 2 = far. Packed into Extra.y for rain.</summary>
        public int RainVolumeLayer { get; set; }

        /// <summary>OR'd into <see cref="TypeFlags"/> (rain wrap, splash snap, velocity stretch).</summary>
        public ParticleTypeFlags ExtraTypeFlags { get; set; }

        /// <summary>
        /// Twinkle: each billboard brightness-pulses on its own phase. 0 = off. Amount is how far it dims and
        /// overshoots (0 = steady, 1 = strong glints); Speed sets the pulse rate (0 = slow, 1 = fast).
        /// </summary>
        public float TwinkleAmount { get; set; }
        public float TwinkleSpeed { get; set; } = 0.5f;

        /// <summary>
        /// Per-particle size variety for camera-facing billboards: each particle's size is scaled by a random factor
        /// in 1 +/- SizeVariance (0 = all the same size).
        /// </summary>
        public float SizeVariance { get; set; }

        /// <summary>
        /// Share of particles (0..1) that twinkle, chosen per particle. Needs TwinkleAmount &gt; 0. 0.02 = 1 in 50.
        /// When 0, every particle twinkles (TwinkleAmount applies to all).
        /// </summary>
        public float TwinkleChance { get; set; }

        /// <summary>
        /// Packs twinkle into TypeFlags: bit 16 on, bits 17-20 amount, bits 21-24 speed (all 0..15).
        /// The GPU decodes it in particle_billboard.frag.
        /// </summary>
        private uint TwinkleBits()
        {
            if (TwinkleAmount <= 0f)
                return 0u;
            uint amt = (uint)Math.Clamp(MathF.Round(TwinkleAmount * 15f), 0f, 15f);
            uint spd = (uint)Math.Clamp(MathF.Round(TwinkleSpeed * 15f), 0f, 15f);
            return (1u << 16) | (amt << 17) | (spd << 21);
        }

        public override ParticleTypeFlags TypeFlags =>
            ParticleTypeFlags.Quad
            | ExtraTypeFlags
            | (SpawnInBox ? ParticleTypeFlags.SpawnBox : 0)
            | (ParticleTypeFlags)TwinkleBits();

        private bool _gpuTextureResolved;

        /// <summary>
        /// Uniform multiplier on billboard size and spawn radius (set from the owning FX's scale), so an FX authored at
        /// editor scale can be reused on something much larger. 1 = as authored.
        /// </summary>
        public float SizeScale { get; set; } = 1f;

        /// <summary>
        /// Forget the resolved bindless slot so the next <see cref="EnsureGpuTexture"/> resolves it again. Needed when an
        /// emitter was registered before the texture resolver existed (it then silently kept the fallback slot 0).
        /// </summary>
        public void InvalidateGpuTexture()
        {
            _gpuTextureResolved = false;
            GpuTextureIndex = 0;
        }

        public void SetParticleImage(string path)
        {
            TexturePath = ResourceManager.NormalizePath(path ?? ParticleTextureGpu.DefaultPath);
            Texture = string.IsNullOrWhiteSpace(TexturePath) ? null : ResourceManager.LoadTexture(TexturePath);
            GpuTextureIndex = 0;
            _gpuTextureResolved = false;
        }

        /// <summary>
        /// Resolve bindless slot once (game-thread Register / first use). Hot Collect must not
        /// call <see cref="ResourceManager.LoadTexture"/> every frame — that was a fire-spam
        /// hitch / crash source on the render thread.
        /// </summary>
        public void EnsureGpuTexture(uint fallbackIndex)
        {
            if (_gpuTextureResolved)
                return;
            try
            {
                if (Texture == null && !string.IsNullOrWhiteSpace(TexturePath))
                    Texture = ResourceManager.LoadTexture(TexturePath);
                uint resolvedIdx = ParticleTextureGpu.ResolveOrDefault(Texture, fallbackIndex);
                GpuTextureIndex = resolvedIdx;
                // Until the bindless hook is bound (a fresh Test Project / game RT binds it on its first frame) the slot is only a
                // fallback sprite: keep it unresolved so it is looked up again, instead of caching the plain default for good.
                _gpuTextureResolved = Texture == null || ParticleTextureGpu.ResolveIndex != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Particles] EnsureGpuTexture '{TexturePath}': {ex.Message}");
                GpuTextureIndex = fallbackIndex != 0 ? fallbackIndex : ParticleTextureGpu.DefaultGpuIndex;
                _gpuTextureResolved = true;
            }
        }

        public override ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            // Pack:
            // - Rotation.xyz: velocityMin * SpeedMultiplier
            // - Rotation.w: EndColor.rgb packed as uint bits (floatBitsToUint in spawn.comp)
            // - Params0: start color
            // - Params1.xyz: velocityMax * SpeedMultiplier; Params1.w: EndColor.a
            // - SizeLifeAccDt.x: StartSize, .y: Lifetime, .z: Static pitch deg, .w: EndSize
            // - SeedPad.y: orientation mode; .z: yaw|roll centi; .w: texture index
            // - SizeInertia baked in spawn via TextureIndex high-half (see spawn.comp)
            float speedMul = Math.Max(0f, SpeedMultiplier);
            var req = base.BuildSpawnRequest(deltaTime);
            // Velocity is authored in emitter local space; rotate into world for Forward / sim.
            Matrix4 world = SpawnWorldTransform;
            Vector3 velMin = Vector3.TransformVector(InitialVelocityMin * speedMul, world);
            Vector3 velMax = Vector3.TransformVector(InitialVelocityMax * speedMul, world);
            req.Rotation = new Vector4(velMin.X, velMin.Y, velMin.Z, PackRgb888ToFloat(EndColor.Xyz));
            req.Params0 = StartColor;
            req.Params1 = new Vector4(velMax.X, velMax.Y, velMax.Z, EndColor.W);
            // Params2.x = spawn radius, Params2.y = gravity scale
            // Params2.z = collide mode (0 off, 1 stick, 2 bounce), Params2.w = friction or restitution
            float collideMode = 0f;
            float collideParam = 0f;
            if (CollideWithScene)
            {
                collideMode = CollisionResponse == ParticleCollisionResponse.Bounce ? 2f : 1f;
                collideParam = CollisionResponse == ParticleCollisionResponse.Bounce
                    ? Math.Clamp(CollisionRestitution, 0f, 1f)
                    : Math.Clamp(CollisionFriction, 0f, 1f);
            }

            float gravity = GravityEnabled ? Math.Max(0f, GravityScale) : 0f;
            if ((ExtraTypeFlags & ParticleTypeFlags.WeatherRain) != 0)
                collideMode = RainVolumeLayer;
            req.Params2 = new Vector4(Math.Max(0f, SpawnRadius) * Math.Max(0.0001f, SizeScale), gravity, collideMode, collideParam);

            int mode = (int)OrientationMode;
            if (mode < 0 || mode > 3) mode = 0;
            // SeedPad.z packs yaw*100 (int) in low 16 and roll*100 in high 16 (Static + Forward offset).
            int yawCenti = (int)Math.Clamp(StaticEulerDegrees.Y * 100f, -32767f, 32767f);
            int rollCenti = (int)Math.Clamp(StaticEulerDegrees.Z * 100f, -32767f, 32767f);
            int packedYawRoll = (yawCenti & 0xFFFF) | ((rollCenti & 0xFFFF) << 16);

            // SeedPad.w low bits = texture; high bits reserved — SizeInertia packed in spawn from Accumulator field.
            // Encode SizeInertia in IdTypeMaxSpawn.z high unused… use SeedPad.x unused nibble — instead pass via
            // SizeLifeAccDt leftover: we use .w for EndSize; pass inertia as quantized in SeedPad after mode.
            // Pack inertia*1000 into the upper bits of SeedPad.y with mode in low 2 bits.
            int inertiaMilli = (int)Math.Clamp(SizeInertia * 1000f, 1f, 100_000f);
            int modeAndInertia = (mode & 3) | ((inertiaMilli & 0x3FFFFFFF) << 2);
            // Camera-facing billboards carry per-particle variety in the yaw/roll slot (unused when facing the camera):
            // low 16 = size variance x1000, high 16 = twinkle chance x100. See particle_spawn.comp.
            // The shader reads this slot as variety for every camera-facing billboard (mode 0), so it must always be
            // written there: zero when unused. Passing yaw/roll through made ordinary emitters (exhaust, smoke) read
            // them as huge random size variance.
            int zPacked = packedYawRoll;
            if (mode == 0)
            {
                int varMilli = (int)(Math.Clamp(SizeVariance, 0f, 1f) * 1000f) & 0xFFFF;
                int twCenti = (int)(Math.Clamp(TwinkleChance, 0f, 1f) * 100f) & 0xFFFF;
                zPacked = varMilli | (twCenti << 16);
            }
            req.SeedPad = new Vector4i(req.SeedPad.X, modeAndInertia, zPacked, (int)GpuTextureIndex);

            float scale = Math.Max(0.0001f, SizeScale);
            float startSize = Math.Max(0.001f, Size * scale);
            float endSize = EndSize > 0.0001f ? Math.Max(0.001f, EndSize * scale) : startSize;
            req.SizeLifeAccDt = new Vector4(
                startSize,
                req.SizeLifeAccDt.Y,
                StaticEulerDegrees.X,
                endSize);
            return req;
        }

        protected override Vector4 GetParams0() =>
            new Vector4(StartColor.X, StartColor.Y, StartColor.Z, StartColor.W);

        protected override Vector4 GetParams1() =>
            new Vector4(EndColor.X, EndColor.Y, EndColor.Z, EndColor.W);

        protected override void OnRadiusRescale(float factor)
        {
            base.OnRadiusRescale(factor);
            InitialVelocityMin *= factor;
            InitialVelocityMax *= factor;
            Size *= factor;
            SpawnRadius *= factor;
        }

        protected override bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            // Mirror particle_spawn.comp quad path so scrub matches play.
            Vector3 velMin = Vector3.ComponentMin(req.Rotation.Xyz, req.Params1.Xyz);
            Vector3 velMax = Vector3.ComponentMax(req.Rotation.Xyz, req.Params1.Xyz);
            var vel = new Vector3(
                Mix(velMin.X, velMax.X, Rand01(ref seed)),
                Mix(velMin.Y, velMax.Y, Rand01(ref seed)),
                Mix(velMin.Z, velMax.Z, Rand01(ref seed)));

            uint endRgbBits = BitConverter.SingleToUInt32Bits(req.Rotation.W);
            Vector3 endRgb = new Vector3(
                ((endRgbBits >> 16) & 255u) / 255f,
                ((endRgbBits >> 8) & 255u) / 255f,
                (endRgbBits & 255u) / 255f);
            endRgb = Vector3.Clamp(endRgb, Vector3.Zero, Vector3.One);
            uint endPacked =
                ((uint)(endRgb.X * 255f) << 16) |
                ((uint)(endRgb.Y * 255f) << 8) |
                (uint)(endRgb.Z * 255f);

            Vector3 spawnPos = req.PositionSpawnRate.Xyz;
            float spawnRadius = Math.Max(0f, req.Params2.X);
            uint typeFlagsReq = (uint)req.IdTypeMaxSpawn.Y;
            bool spawnBox = (typeFlagsReq & (uint)ParticleTypeFlags.SpawnBox) != 0;
            if (spawnBox)
            {
                var local = new Vector3(Rand01(ref seed), Rand01(ref seed), Rand01(ref seed)) * 2f - Vector3.One;
                spawnPos = Vector3.TransformPosition(local, req.WorldTransform);
            }
            else if (spawnRadius > 1e-5f)
            {
                float z = Rand01(ref seed) * 2f - 1f;
                float t = Rand01(ref seed) * MathF.Tau;
                float xy = MathF.Sqrt(Math.Max(0f, 1f - z * z));
                var dir = new Vector3(xy * MathF.Cos(t), xy * MathF.Sin(t), z);
                float rad = spawnRadius * MathF.Pow(Rand01(ref seed), 1f / 3f);
                spawnPos += dir * rad;
            }

            float gravityScale = Math.Max(0f, req.Params2.Y);
            float collideMode = req.Params2.Z;
            float collideParam = Math.Clamp(req.Params2.W, 0f, 1f);

            int modeAndInertia = req.SeedPad.Y;
            uint orientMode = (uint)(modeAndInertia & 3);
            float sizeInertia = Math.Max(0.01f, (modeAndInertia >> 2) * 0.001f);
            float pitchDeg = req.SizeLifeAccDt.Z;
            float endSize = Math.Max(0.001f, req.SizeLifeAccDt.W);
            float startSize = Math.Max(0.001f, req.SizeLifeAccDt.X);
            int yawRollPacked = req.SeedPad.Z;
            short yawCenti = (short)(yawRollPacked & 0xFFFF);
            short rollCenti = (short)((yawRollPacked >> 16) & 0xFFFF);
            float yawDeg = yawCenti * 0.01f;

            // Pack euler for Static (full basis) and Forward / FaceCameraDirection (offset).
            bool packEuler = orientMode >= 1u && orientMode <= 3u;
            float posW = packEuler ? pitchDeg : 1f;
            float velW = packEuler ? yawDeg : 0f;
            uint endA = (uint)(Math.Clamp(req.Params1.W, 0f, 1f) * 255f);
            uint seg = endA;
            if (packEuler)
                seg |= ((uint)(ushort)rollCenti) << 16;

            uint texIdx = (uint)Math.Max(0, req.SeedPad.W) & 0xFFFFu;
            // packHalf2x16(sizeInertia, 0) — approximate with quantized milli in high bits for scrub draw.
            uint inertiaBits = (uint)Math.Clamp(sizeInertia * 1000f, 1f, 65535f);

            p = new GpuParticle
            {
                Position = new Vector4(spawnPos, posW),
                Velocity = new Vector4(vel, velW),
                Color = req.Params0,
                Age = 0f,
                MaxAge = Math.Max(0.01f, req.SizeLifeAccDt.Y),
                Size = startSize,
                TypeFlags = (ParticleTypeFlags)(typeFlagsReq | (uint)ParticleTypeFlags.Alive | ((orientMode & 3u) << 8)),
                ParentIndex = endPacked,
                SegmentIndex = seg,
                EmitterId = (uint)req.IdTypeMaxSpawn.X,
                TextureIndex = texIdx | (inertiaBits << 16),
                Extra = new Vector4(gravityScale, collideMode, collideParam, endSize),
            };
            return true;
        }

        private static float Mix(float a, float b, float t) => a + (b - a) * t;

        private static float PackRgb888ToFloat(Vector3 rgb)
        {
            uint r = (uint)Math.Clamp((int)MathF.Round(Math.Clamp(rgb.X, 0f, 1f) * 255f), 0, 255);
            uint g = (uint)Math.Clamp((int)MathF.Round(Math.Clamp(rgb.Y, 0f, 1f) * 255f), 0, 255);
            uint b = (uint)Math.Clamp((int)MathF.Round(Math.Clamp(rgb.Z, 0f, 1f) * 255f), 0, 255);
            uint packed = (r << 16) | (g << 8) | b;
            return BitConverter.Int32BitsToSingle((int)packed);
        }
    }

    /// <summary>
    /// Connected ribbon / streak trail particles rendered as <c>VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP</c>.
    /// Spawn packing (see BuildSpawnRequest):
    /// - Params0: start color rgba
    /// - Params1.xyz: end color rgb; Params1.w: nodeSpacing (meters between trail samples)
    /// - Size: ribbon half-width (RibbonWidth)
    /// - SeedPad.y: stiffness*1000 (stored in SegmentIndex low 16 bits; high bits track trail ring state)
    /// Tip-driven packing (TipDriven=true): Params2.z=2 / Rotation.w=2 singleton snapped to
    /// emitter Position each frame (wing-tip / nozzle trails). Trail history SSBO otherwise shared.
    /// </summary>
    public sealed class StreakParticleEmitter : GpuParticleEmitter
    {
        public float RibbonWidth { get; set; } = 0.15f;
        public float NodeSpacing { get; set; } = 0.08f;
        public float Stiffness { get; set; } = 0.85f;
        public float TrailDrag { get; set; } = 2.5f;
        /// <summary>
        /// Maximum recorded path length in meters (tip-driven). Low acceleration uses about
        /// a third of this; full throttle uses the full value.
        /// </summary>
        public float MaxTrailLength { get; set; } = 0.7f;
        public uint MaxNodes { get; set; } = ParticleTopologyConstants.RibbonMaxNodes;
        public Vector4 StartColor { get; set; } = new Vector4(0.4f, 0.8f, 1f, 1f);
        public Vector4 EndColor { get; set; } = new Vector4(0.1f, 0.2f, 1f, 0f);
        public Vector3 InitialVelocity { get; set; } = new Vector3(0f, 1.5f, 0f);
        public float VelocityVariance { get; set; } = 0.35f;

        /// <summary>
        /// When true, one ribbon head snaps to <see cref="GpuParticleEmitter.Position"/> every
        /// frame (gapless path) and fades after the emitter stops — for wing tips, fins, etc.
        /// When false, ribbons are ballistic streaks (sword trails, streams).
        /// </summary>
        public bool TipDriven { get; set; }

        /// <summary>Content-relative path for the ribbon sprite (drag/drop from content browser).</summary>
        public string TexturePath { get; set; } = ParticleTextureGpu.DefaultPath;
        public Tex2D? Texture { get; set; }
        public uint GpuTextureIndex { get; set; }

        private bool _tipSpawned;

        public override ParticleTypeFlags TypeFlags => ParticleTypeFlags.Ribbon;

        private bool _gpuTextureResolved;

        public void SetParticleImage(string path)
        {
            TexturePath = ResourceManager.NormalizePath(path ?? ParticleTextureGpu.DefaultPath);
            Texture = string.IsNullOrWhiteSpace(TexturePath) ? null : ResourceManager.LoadTexture(TexturePath);
            GpuTextureIndex = 0;
            _gpuTextureResolved = false;
        }

        public void EnsureGpuTexture(uint fallbackIndex)
        {
            if (_gpuTextureResolved)
                return;
            try
            {
                if (Texture == null && !string.IsNullOrWhiteSpace(TexturePath))
                    Texture = ResourceManager.LoadTexture(TexturePath);
                uint resolvedIdx = ParticleTextureGpu.ResolveOrDefault(Texture, fallbackIndex);
                GpuTextureIndex = resolvedIdx;
                _gpuTextureResolved = Texture == null || ParticleTextureGpu.ResolveIndex != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Particles] Ribbon EnsureGpuTexture '{TexturePath}': {ex.Message}");
                GpuTextureIndex = fallbackIndex != 0 ? fallbackIndex : ParticleTextureGpu.DefaultGpuIndex;
                _gpuTextureResolved = true;
            }
        }

        public override void ResetSpawnState(bool advanceSeed = true)
        {
            base.ResetSpawnState(advanceSeed);
            // Do NOT clear _tipSpawned — property-edit PlayOnce would stack trails.
            // Respawn is armed only via NotifyStopped().
        }

        /// <summary>Call when the FX stops so the next PlayOnce can spawn a fresh tip trail.</summary>
        public void NotifyStopped() => _tipSpawned = false;

        protected override void ArmRespawnForGpuPool() => _tipSpawned = false;

        public override ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            Size = RibbonWidth > 0.0001f ? RibbonWidth : Size;

            if (TipDriven)
                return BuildTipDrivenSpawnRequest(deltaTime);

            var req = base.BuildSpawnRequest(deltaTime);
            req.Params0 = StartColor;
            req.Params1 = new Vector4(EndColor.X, EndColor.Y, EndColor.Z, NodeSpacing);
            // Pack directed streak motion into Rotation (xyz) + variance in w — spawn reads it for ribbons.
            req.Rotation = new Vector4(InitialVelocity.X, InitialVelocity.Y, InitialVelocity.Z, VelocityVariance);
            // Params2.x = spawn radius, Params2.y = gravity scale (baked into Extra.w)
            req.Params2 = new Vector4(Math.Max(0f, SpawnRadius), Math.Max(0f, GravityScale), 0f, 0f);
            // SeedPad: x=seed, y=stiffness*1000, z=trailDrag*100, w=textureIndex
            req.SeedPad = new Vector4i(
                req.SeedPad.X,
                (int)(Stiffness * 1000f),
                (int)(TrailDrag * 100f),
                (int)GpuTextureIndex);
            return req;
        }

        private ParticleSpawnRequest BuildTipDrivenSpawnRequest(float deltaTime)
        {
            // One head = one GPU particle. Spawn once; keep uploading so simulate can snap.
            bool trackContinuously =
                SpawnMode == ParticleSpawnMode3D.Constant ||
                SpawnMode == ParticleSpawnMode3D.Timed;

            uint spawnCount = 0;
            if (!_tipSpawned)
            {
                spawnCount = 1;
                _tipSpawned = true;
            }

            if (SpawnMode == ParticleSpawnMode3D.Burst && _tipSpawned)
                IsActive = false;
            else if (trackContinuously)
                IsActive = true;

            MaxParticles = 1;
            float spacing = Math.Max(0.01f, NodeSpacing);

            return new ParticleSpawnRequest
            {
                PositionSpawnRate = new Vector4(SpawnPosition.X, SpawnPosition.Y, SpawnPosition.Z, 0f),
                // Tip-driven marker: Rotation.w = 2 (not a velocity variance).
                Rotation = new Vector4(0f, 0f, 0f, 2f),
                IdTypeMaxSpawn = new Vector4i(
                    (int)EmitterId,
                    (int)ParticleTypeFlags.Ribbon,
                    1,
                    (int)spawnCount),
                SeedPad = new Vector4i(
                    (int)RandomSeed,
                    (int)(Math.Clamp(Stiffness, 0f, 1f) * 1000f),
                    (int)(spacing * 1000f),
                    (int)GpuTextureIndex),
                SizeLifeAccDt = new Vector4(
                    Math.Max(0.002f, RibbonWidth),
                    Math.Max(0.08f, Lifetime),
                    Math.Max(0.05f, MaxTrailLength),
                    deltaTime),
                Params0 = StartColor,
                Params1 = new Vector4(EndColor.X, EndColor.Y, EndColor.Z, spacing),
                Params2 = new Vector4(0f, 0f, 2f, 0f), // Params2.z = 2 => tip-driven
                WorldTransform = SpawnWorldTransform,
            };
        }

        protected override Vector4 GetParams0() =>
            new Vector4(RibbonWidth, NodeSpacing, Stiffness, TrailDrag);

        protected override Vector4 GetParams1() =>
            new Vector4(StartColor.X, StartColor.Y, StartColor.Z, StartColor.W);

        protected override bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            bool tipDriven = req.Params2.Z >= 1.5f || req.Rotation.W >= 1.5f;
            Vector3 pos = req.PositionSpawnRate.Xyz;
            float width = Math.Max(0.0025f, req.SizeLifeAccDt.X);
            float life = Math.Max(0.08f, req.SizeLifeAccDt.Y);
            float spacing = Math.Max(0.01f, req.Params1.W);
            float stiffness = Math.Max(0f, req.SeedPad.Y);
            float trailDrag = Math.Max(0.02f, req.SeedPad.Z * 0.01f);
            float gravityScale = Math.Max(0f, req.Params2.Y);

            Vector3 vel;
            float velW;
            if (tipDriven)
            {
                vel = Vector3.Zero;
                velW = Math.Max(0.05f, req.SizeLifeAccDt.Z); // max trail length
            }
            else
            {
                Vector3 baseVel = req.Rotation.Xyz;
                float variance = Math.Max(0f, req.Rotation.W);
                vel = baseVel + new Vector3(
                    (Rand01(ref seed) * 2f - 1f) * variance,
                    (Rand01(ref seed) * 2f - 1f) * variance,
                    (Rand01(ref seed) * 2f - 1f) * variance);
                velW = trailDrag;
            }

            Vector3 endRgb = Vector3.Clamp(req.Params1.Xyz, Vector3.Zero, Vector3.One);
            uint endPacked =
                ((uint)(endRgb.X * 255f) << 16) |
                ((uint)(endRgb.Y * 255f) << 8) |
                (uint)(endRgb.Z * 255f);

            p = new GpuParticle
            {
                Position = new Vector4(pos, spacing),
                Velocity = new Vector4(vel, velW),
                Color = req.Params0,
                Age = 0f,
                MaxAge = life,
                Size = width,
                TypeFlags = ParticleTypeFlags.Ribbon | ParticleTypeFlags.Alive,
                ParentIndex = endPacked,
                SegmentIndex = ((uint)Math.Clamp(stiffness, 0, 65535)) | (1u << 24),
                EmitterId = (uint)req.IdTypeMaxSpawn.X,
                TextureIndex = (uint)Math.Max(0, req.SeedPad.W),
                Extra = tipDriven
                    ? new Vector4(2f, endRgb.X, endRgb.Y, endRgb.Z)
                    : new Vector4(1f, 0f, 0f, gravityScale),
            };
            return true;
        }
    }

    /// <summary>
    /// Procedural branching lightning arcs.
    /// All editable bolt parameters are packed into the spawn request and baked onto each particle;
    /// mid-flight edits only affect bolts spawned after the change.
    /// </summary>
    public sealed class LightningParticleEmitter : GpuParticleEmitter
    {
        public uint BranchCount { get; set; } = 3;

        /// <summary>Seconds for branches to step from 1 up to <see cref="BranchCount"/> (only visible when BranchCount &gt; 1).</summary>
        public float BranchGrowDuration { get; set; } = 0.06f;

        /// <summary>Seconds the fully-grown bolt stays visible before fading out.</summary>
        public float HoldDuration { get; set; } = 0.35f;

        /// <summary>Seconds of soft alpha dissolve after <see cref="HoldDuration"/>.</summary>
        public float FadeOutDuration { get; set; } = 0.5f;

        public float DisplacementScale { get; set; } = 0.35f;
        public float Chaos { get; set; } = 4.5f;
        public float SegmentLength { get; set; } = 0.25f;
        public Vector3 TargetOffset { get; set; } = new Vector3(0f, 4f, 0f);
        public Vector4 CoreColor { get; set; } = new Vector4(0.7f, 0.9f, 1f, 1f);
        public Vector4 GlowColor { get; set; } = new Vector4(0.2f, 0.5f, 1f, 0.35f);

        /// <summary>
        /// 0 (default) = every bolt uses the exact <see cref="TargetOffset"/> direction,
        /// unchanged from before. &gt;0 = each bolt instead gets its own random direction,
        /// baked at spawn, within a cone of this half-angle (degrees) around TargetOffset's
        /// axis — same reach (length), different heading per bolt. Lets one emitter fire a
        /// burst that fans out in many directions (e.g. an "electric static" crackle around
        /// an impact point) instead of every bolt tracing the same line. Uniform-on-cap
        /// sampling naturally weights toward the cone's rim, so a wide angle (~90-110°)
        /// reads as "mostly hugging the surface perpendicular to the axis, in every
        /// tangential direction" rather than "shooting straight out along the axis."
        /// </summary>
        public float DirectionSpreadDegrees { get; set; } = 0f;

        /// <summary>
        /// When true, and this emitter is a layer in a composite FX alongside a
        /// ForceField sibling, <see cref="ParticleEffectInstance"/> continuously walks
        /// this emitter's spawn anchor outward from the impact pole to match the
        /// shield's own ripple wavefront (with a fresh random azimuth each sync) —
        /// instead of a fixed <see cref="GpuParticleEmitter.LocalSpawnOffset"/>. Used so
        /// an "electric static" crackle travels from the impact point to the far side
        /// together with the hex reveal, rather than staying clustered at the origin.
        /// </summary>
        public bool FollowShieldRippleFront { get; set; } = false;

        /// <summary>
        /// Reach length (world units, at a shield radius of <see cref="GpuParticleEmitter.RadiusScaleReference"/>)
        /// used instead of <see cref="TargetOffset"/>'s own magnitude when
        /// <see cref="FollowShieldRippleFront"/> is active — that field's *direction* gets
        /// fully recomputed every sync from the current ring point's surface normal, so a
        /// separate, never-mutated length is needed here to scale it by.
        /// </summary>
        public float RippleFollowReach { get; set; } = 1f;

        public override ParticleTypeFlags TypeFlags => ParticleTypeFlags.Lightning;

        public override ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            // Lightning bake-at-spawn packing (new particles only; in-flight bolts unchanged):
            // - Rotation.xyz: targetOffset
            // - Rotation.w: displacementScale
            // - Params0: coreColor (rgba)
            // - Params1.xyz: glowColor.rgb, Params1.w: glowColor.a
            // - Params2.x: directionSpreadDegrees (0 = disabled, use targetOffset as-is)
            // - Params2.yzw: branchGrowDuration, holdDuration, fadeOutDuration
            // - SeedPad.y: branchCount, SeedPad.z: (int)(chaos*1000), SeedPad.w: (int)(segmentLength*1000)
            float grow = Math.Max(0.01f, BranchGrowDuration);
            float hold = Math.Max(0f, HoldDuration);
            float fade = Math.Max(0.05f, FadeOutDuration);
            Lifetime = grow + hold + fade;

            var req = base.BuildSpawnRequest(deltaTime);
            req.Rotation = new Vector4(TargetOffset.X, TargetOffset.Y, TargetOffset.Z, DisplacementScale);
            req.Params0 = CoreColor;
            req.Params1 = GlowColor;
            req.Params2 = new Vector4(
                Math.Clamp(DirectionSpreadDegrees, 0f, 179f),
                grow,
                hold,
                fade);
            req.SeedPad = new Vector4i(
                req.SeedPad.X,
                (int)Math.Max(1u, BranchCount),
                (int)Math.Clamp(Chaos * 1000f, 0f, 2_000_000f),
                (int)Math.Clamp(SegmentLength * 1000f, 1f, 2_000_000f));
            return req;
        }

        protected override Vector4 GetParams0() => CoreColor;

        protected override Vector4 GetParams1() => GlowColor;

        protected override bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            Vector3 targetOffset = req.Rotation.Xyz;
            float spreadDeg = Math.Max(0f, req.Params2.X);
            if (spreadDeg > 1e-3f && targetOffset.LengthSquared > 1e-8f)
            {
                float axisLen = targetOffset.Length;
                Vector3 axis = targetOffset / axisLen;
                Vector3 t1 = MathF.Abs(axis.Y) < 0.99f
                    ? Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY))
                    : Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitX));
                Vector3 t2 = Vector3.Cross(axis, t1);
                float thetaMax = spreadDeg * MathF.PI / 180f;
                float u1 = Rand01(ref seed);
                float u2 = Rand01(ref seed);
                float cosTheta = Mix(1f, MathF.Cos(thetaMax), u1);
                float sinTheta = MathF.Sqrt(Math.Max(0f, 1f - cosTheta * cosTheta));
                float phi = u2 * MathF.Tau;
                Vector3 dirRand = axis * cosTheta + (t1 * MathF.Cos(phi) + t2 * MathF.Sin(phi)) * sinTheta;
                targetOffset = dirRand * axisLen;
            }

            Vector3 glowRgb = Vector3.Clamp(req.Params1.Xyz, Vector3.Zero, Vector3.One);
            uint glowA = (uint)(Math.Clamp(req.Params1.W, 0f, 1f) * 255f);
            uint glowPacked = (glowA << 24) | ((uint)(glowRgb.X * 255f) << 16) | ((uint)(glowRgb.Y * 255f) << 8) | (uint)(glowRgb.Z * 255f);
            uint branchCount = (uint)Math.Clamp(req.SeedPad.Y, 1, 16);
            uint seedWithBranches = (seed & 0x0FFFFFFFu) | (((branchCount - 1u) & 0xFu) << 28);
            float segLen = Math.Max(0.01f, req.SeedPad.W * 0.001f);
            float chaos = Math.Max(0f, req.SeedPad.Z * 0.001f);
            uint chaosMilli = (uint)Math.Clamp(chaos * 1000f, 0f, 65535f);

            p = new GpuParticle
            {
                Position = new Vector4(req.PositionSpawnRate.Xyz, req.Rotation.W),
                Velocity = new Vector4(targetOffset, segLen),
                Color = req.Params0,
                Age = Math.Max(0f, req.SizeLifeAccDt.W),
                MaxAge = Math.Max(0.01f, req.SizeLifeAccDt.Y),
                Size = Math.Max(0.01f, req.SizeLifeAccDt.X),
                TypeFlags = ParticleTypeFlags.Lightning | ParticleTypeFlags.Alive,
                ParentIndex = seedWithBranches,
                SegmentIndex = glowPacked,
                EmitterId = ((uint)req.IdTypeMaxSpawn.X & 0xFFFFu) | (chaosMilli << 16),
                TextureIndex = 0,
                Extra = new Vector4(
                    Math.Max(0.01f, req.Params2.Y),
                    Math.Max(0f, req.Params2.Z),
                    Math.Max(0.05f, req.Params2.W),
                    0f),
            };
            return true;
        }

        private static float Mix(float a, float b, float t) => a + (b - a) * t;

        protected override void OnRadiusRescale(float factor)
        {
            base.OnRadiusRescale(factor);
            TargetOffset *= factor;
            Size *= factor;
            DisplacementScale *= factor;
        }
    }

    /// <summary>
    /// Halo-style spherical energy shield: soft shell + hex grid with ripples from an impact pole.
    /// Impact aim is the emitter quaternion's local +Z (baked at spawn; gizmo rotation aims the hit).
    /// Spawn packing:
    /// - Rotation: impact orientation quaternion
    /// - SizeLifeAccDt.x: radius
    /// - Params0: shell/core color rgba (a = shell opacity)
    /// - Params1.xyz: ripple color rgb, Params1.w: idleShell (0/1 as float)
    /// - SeedPad.y: hexSize*1000 (angular center→vertex size), SeedPad.z: rippleSpeed*1000, SeedPad.w: packed(lineWidth*255 | rippleWidth*255&lt;&lt;8 | intensity*255&lt;&lt;16)
    /// </summary>
    public sealed class ForceFieldParticleEmitter : GpuParticleEmitter
    {
        public float Radius { get; set; } = 2.5f;
        /// <summary>FX node uniform scale applied at spawn (gizmo scale).</summary>
        public float WorldScale { get; set; } = 1f;
        /// <summary>
        /// Angular size of one hex (center→vertex) on the sphere. Larger = bigger hexes.
        /// Typical range 0.15–0.8; default ~0.35 is clearly readable.
        /// </summary>
        public float HexSize { get; set; } = 0.35f;
        public float LineWidth { get; set; } = 0.16f;
        /// <summary>
        /// Universal timing knob (editor: "Shield Speed"). Controls how fast the
        /// reveal wave sweeps from the impact point to the far pole, AND how fast
        /// the whole shield (hex grid + sphere membrane) fades in/out — both are
        /// keyed to this single sweep so they always stay in sync.
        /// </summary>
        public float RippleSpeed { get; set; } = 1.35f;
        public float RippleWidth { get; set; } = 0.22f;
        public float ImpactIntensity { get; set; } = 1.15f;
        public bool IdleShell { get; set; } = false;
        public Vector4 ShellColor { get; set; } = new Vector4(0.25f, 0.78f, 1.0f, 0.55f);
        public Vector4 RippleColor { get; set; } = new Vector4(0.75f, 0.98f, 1.0f, 1.0f);
        /// <summary>
        /// 0 = hex interiors stay dark/transparent as before (only outlines + faint
        /// membrane glow show). 1 = hex interiors are fully filled with
        /// <see cref="InternalHexColor"/>. Fades in/out with the same ripple/reveal
        /// timeline as everything else.
        /// </summary>
        public float InternalHexStrength { get; set; } = 0f;
        public Vector3 InternalHexColor { get; set; } = new Vector3(0.25f, 0.78f, 1.0f);

        /// <summary>
        /// Optional FBX path. When set, the first mesh replaces the procedural sphere
        /// (authored size, AABB centered at the FX origin). Empty = sphere fallback.
        /// </summary>
        public string MeshPath { get; set; } = "";

        /// <summary>Centered shield mesh (CPU). Null when using the sphere path.</summary>
        public Mesh? ShieldMesh { get; private set; }

        /// <summary>Local AABB Z after centering — ripple front is normalized across this span.</summary>
        public float MeshZMin { get; private set; }
        public float MeshZMax { get; private set; } = 1f;

        /// <summary>
        /// Local-space impact point: geometric front centre after AABB centering
        /// (<c>(0, 0, MeshZMax)</c>). Sparks / ribbons / initial lightning anchor here —
        /// not the max-+Z vertex, which is often a corner on authored plates.
        /// </summary>
        public Vector3 MeshApexLocal { get; private set; } = new Vector3(0f, 0f, 1f);

        /// <summary>Rough half-extent used to scale companion bolt reach to the mesh.</summary>
        public float MeshCharacteristicSize { get; private set; } = 1f;

        private ShieldMeshEdge[] _meshEdges = Array.Empty<ShieldMeshEdge>();
        private Vector3[] _meshVertexPositions = Array.Empty<Vector3>();
        private Vector3[] _meshVertexNormals = Array.Empty<Vector3>();

        private readonly struct ShieldMeshEdge
        {
            public readonly Vector3 A;
            public readonly Vector3 B;
            public readonly Vector3 Normal;
            public ShieldMeshEdge(Vector3 a, Vector3 b, Vector3 n)
            {
                A = a; B = b; Normal = n;
            }
        }

        /// <summary>
        /// Seconds since the parent FX was last triggered. Synced from
        /// <see cref="ParticleEffectInstance"/> so mesh shields (no GPU particle) still age.
        /// </summary>
        public float PlaybackAge { get; set; }

        public bool HasShieldMesh => ShieldMesh != null && ShieldMesh.IndexCount > 0;

        public override ParticleTypeFlags TypeFlags => ParticleTypeFlags.ForceField;

        /// <summary>Load/clear the optional FBX shield mesh. Invalid/empty paths fall back to sphere.</summary>
        public void SetShieldMesh(string? path)
        {
            MeshPath = string.IsNullOrWhiteSpace(path) ? "" : ResourceManager.NormalizePath(path);
            ClearMeshState();
            if (string.IsNullOrWhiteSpace(MeshPath))
                return;

            try
            {
                var model = ResourceManager.LoadModel(MeshPath);
                if (model == null)
                    return;

                ShieldMesh = BuildCenteredShieldMesh(model, out float zMin, out float zMax);
                MeshZMin = zMin;
                MeshZMax = zMax;
                if (ShieldMesh != null)
                    BuildMeshCompanionCache(ShieldMesh);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ForceField] Failed to load shield mesh '{MeshPath}': {ex.Message}");
                ClearMeshState();
            }
        }

        private void ClearMeshState()
        {
            ShieldMesh = null;
            MeshZMin = 0f;
            MeshZMax = 1f;
            MeshApexLocal = new Vector3(0f, 0f, 1f);
            MeshCharacteristicSize = 1f;
            _meshEdges = Array.Empty<ShieldMeshEdge>();
            _meshVertexPositions = Array.Empty<Vector3>();
            _meshVertexNormals = Array.Empty<Vector3>();
        }

        /// <summary>
        /// Picks a local surface point on a mesh edge crossed by the ripple front's Z plane
        /// (same travel timing as the hex reveal). Falls back to the nearest vertex.
        /// </summary>
        public bool TrySampleMeshRippleFront(float travel, float rippleWidth, out Vector3 localPos, out Vector3 localNormal)
        {
            localPos = MeshApexLocal;
            localNormal = Vector3.UnitZ;
            if (!HasShieldMesh)
                return false;

            // Impact frame: always the geometric front centre on +Z.
            if (travel <= 1e-3f)
                return true;

            float zSpan = Math.Max(1e-5f, MeshZMax - MeshZMin);
            float zT = Math.Clamp(travel, 0f, 1f);
            // Match frag: localZ = zMax - zT * zSpan (0 at +Z front … 1 at -Z back).
            float targetZ = MeshZMax - zT * zSpan;
            float zBand = Math.Max(1e-4f, (Math.Max(0.02f, rippleWidth) / MathF.PI) * zSpan * 0.45f);
            targetZ = Math.Clamp(
                targetZ + (float)(Random.Shared.NextDouble() * 2.0 - 1.0) * zBand,
                MeshZMin, MeshZMax);

            // Prefer real edge intersections with the ripple Z plane — bolts sit on
            // mesh edges at the wavefront, not on a virtual sphere ring.
            // Pick the crossing closest to the local Z axis so FX stay centred on
            // the plate (random reservoir sampling drifted to corners/rims).
            int edgeCount = _meshEdges.Length;
            if (edgeCount > 0)
            {
                bool found = false;
                float bestRadial = float.MaxValue;
                Vector3 bestPos = MeshApexLocal;
                Vector3 bestN = Vector3.UnitZ;

                for (int i = 0; i < edgeCount; i++)
                {
                    ref readonly var e = ref _meshEdges[i];
                    float za = e.A.Z;
                    float zb = e.B.Z;
                    float zaDist = za - targetZ;
                    float zbDist = zb - targetZ;
                    if (zaDist * zbDist > 0f && Math.Abs(zaDist) > zBand && Math.Abs(zbDist) > zBand)
                        continue;
                    bool crosses = zaDist * zbDist <= 0f && Math.Abs(zb - za) > 1e-6f;
                    bool near = Math.Min(Math.Abs(zaDist), Math.Abs(zbDist)) <= zBand;
                    if (!crosses && !near)
                        continue;

                    float denom = zb - za;
                    float t = Math.Abs(denom) > 1e-6f
                        ? Math.Clamp((targetZ - za) / denom, 0f, 1f)
                        : 0.5f;
                    Vector3 pos = Vector3.Lerp(e.A, e.B, t);
                    float radial = pos.X * pos.X + pos.Y * pos.Y;
                    if (radial < bestRadial)
                    {
                        bestRadial = radial;
                        bestPos = pos;
                        bestN = e.Normal;
                        found = true;
                    }
                }

                if (found)
                {
                    localPos = bestPos;
                    localNormal = bestN.LengthSquared > 1e-8f ? bestN.Normalized() : Vector3.UnitZ;
                    return true;
                }
            }

            // Fallback: vertex nearest the centre line on the target Z plane.
            int best = -1;
            float bestScore = float.MaxValue;
            for (int i = 0; i < _meshVertexPositions.Length; i++)
            {
                Vector3 p = _meshVertexPositions[i];
                float dZ = Math.Abs(p.Z - targetZ);
                float radial = p.X * p.X + p.Y * p.Y;
                float score = dZ * dZ * 4f + radial;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }
            if (best < 0)
                return false;

            localPos = _meshVertexPositions[best];
            localNormal = _meshVertexNormals[best].LengthSquared > 1e-8f
                ? _meshVertexNormals[best].Normalized()
                : Vector3.UnitZ;
            return true;
        }

        private void BuildMeshCompanionCache(Mesh mesh)
        {
            var verts = mesh.Vertices;
            var indices = mesh.Indices;
            _meshVertexPositions = new Vector3[verts.Length];
            _meshVertexNormals = new Vector3[verts.Length];

            float apexZ = float.MinValue;
            Vector3 absMax = Vector3.Zero;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 p = verts[i].Position;
                Vector3 n = UnpackNormal(verts[i].PackedNormal);
                _meshVertexPositions[i] = p;
                _meshVertexNormals[i] = n;
                if (p.Z > apexZ)
                    apexZ = p.Z;
                absMax = Vector3.ComponentMax(absMax, new Vector3(Math.Abs(p.X), Math.Abs(p.Y), Math.Abs(p.Z)));
            }

            // Front-centre on the mesh Z axis (AABB is centred at origin). Using the
            // literal max-+Z vertex put impact FX on plate corners / rim asymmetry.
            MeshApexLocal = verts.Length > 0
                ? new Vector3(0f, 0f, apexZ)
                : new Vector3(0f, 0f, Math.Max(0.05f, MeshZMax));
            MeshCharacteristicSize = Math.Max(0.05f, Math.Max(absMax.X, Math.Max(absMax.Y, absMax.Z)));

            int triCount = indices.Length / 3;
            var edges = new List<ShieldMeshEdge>(triCount * 3);
            for (int t = 0; t < triCount; t++)
            {
                int i0 = (int)indices[t * 3];
                int i1 = (int)indices[t * 3 + 1];
                int i2 = (int)indices[t * 3 + 2];
                if ((uint)i0 >= (uint)verts.Length || (uint)i1 >= (uint)verts.Length || (uint)i2 >= (uint)verts.Length)
                    continue;

                Vector3 p0 = verts[i0].Position;
                Vector3 p1 = verts[i1].Position;
                Vector3 p2 = verts[i2].Position;
                Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
                if (fn.LengthSquared > 1e-12f)
                    fn.Normalize();
                else
                    fn = Vector3.UnitZ;

                edges.Add(new ShieldMeshEdge(p0, p1, fn));
                edges.Add(new ShieldMeshEdge(p1, p2, fn));
                edges.Add(new ShieldMeshEdge(p2, p0, fn));
            }

            _meshEdges = edges.ToArray();
        }

        public void EnsureShieldMeshLoaded()
        {
            if (HasShieldMesh)
                return;
            if (string.IsNullOrWhiteSpace(MeshPath))
                return;
            SetShieldMesh(MeshPath);
        }

        /// <summary>True while the mesh shield should be drawn for the current playback age.</summary>
        public bool IsMeshShieldVisible()
        {
            if (!HasShieldMesh)
                return false;
            if (IdleShell)
                return true;

            float life = Math.Max(0.01f, Lifetime);
            if (PlaybackAge < 0f || PlaybackAge > life)
                return false;

            // Match particle_forcefield.frag: fully faded once travel reaches the far pole.
            float lifeT = Math.Clamp(PlaybackAge / life, 0f, 1f);
            float travel = Math.Clamp(lifeT * Math.Max(0.01f, RippleSpeed), 0f, 1f);
            return travel < 1f - 1e-3f;
        }

        public override ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            EnsureShieldMeshLoaded();

            float r = Math.Max(0.05f, Radius * Math.Max(0.01f, WorldScale));
            Size = r;
            var req = base.BuildSpawnRequest(deltaTime);

            // Mesh shields are drawn from the emitter (CPU age + mesh VB/IB), not the
            // procedural UV-sphere indirect path — suppress GPU particle spawn.
            if (HasShieldMesh)
            {
                req.IdTypeMaxSpawn = new Vector4i(
                    req.IdTypeMaxSpawn.X,
                    req.IdTypeMaxSpawn.Y,
                    req.IdTypeMaxSpawn.Z,
                    0);
            }

            // Keep authored FX rotation (impact aim). Do not overwrite with velocity packing.
            req.Params0 = ShellColor;
            req.Params1 = new Vector4(RippleColor.X, RippleColor.Y, RippleColor.Z, IdleShell ? 1f : 0f);
            req.Params2 = new Vector4(InternalHexColor.X, InternalHexColor.Y, InternalHexColor.Z,
                Math.Clamp(InternalHexStrength, 0f, 1f));

            int lineW = (int)Math.Clamp(LineWidth * 255f, 0f, 255f);
            int ripW = (int)Math.Clamp(RippleWidth * 255f, 0f, 255f);
            int inten = (int)Math.Clamp(ImpactIntensity * 255f, 0f, 255f);
            int packed = lineW | (ripW << 8) | (inten << 16);

            req.SeedPad = new Vector4i(
                req.SeedPad.X,
                (int)Math.Clamp(HexSize * 1000f, 1f, 2_000_000f),
                (int)Math.Clamp(RippleSpeed * 1000f, 0f, 2_000_000f),
                packed);
            return req;
        }

        protected override Vector4 GetParams0() => ShellColor;

        protected override Vector4 GetParams1() =>
            new Vector4(RippleColor.X, RippleColor.Y, RippleColor.Z, IdleShell ? 1f : 0f);

        protected override bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            Vector4 q = req.Rotation;
            float qLen = q.Length;
            if (qLen < 1e-6f)
                q = new Vector4(0f, 0f, 0f, 1f);
            else
                q /= qLen;

            // local +Z rotated by quat (x,y,z,w)
            Vector3 u = q.Xyz;
            float s = q.W;
            Vector3 v = Vector3.UnitZ;
            Vector3 impactN = (2f * Vector3.Dot(u, v) * u + (s * s - Vector3.Dot(u, u)) * v + 2f * s * Vector3.Cross(u, v));
            if (impactN.LengthSquared > 1e-12f)
                impactN.Normalize();
            else
                impactN = Vector3.UnitZ;

            float hexSize = Math.Max(0.05f, req.SeedPad.Y * 0.001f);
            float rippleSpeed = Math.Max(0f, req.SeedPad.Z * 0.001f);
            uint packedStyle = (uint)Math.Max(0, req.SeedPad.W);
            Vector3 ripRgb = Vector3.Clamp(req.Params1.Xyz, Vector3.Zero, Vector3.One);
            uint ripPacked =
                ((uint)(ripRgb.X * 255f) << 16) |
                ((uint)(ripRgb.Y * 255f) << 8) |
                (uint)(ripRgb.Z * 255f);
            uint idleBit = req.Params1.W > 0.5f ? 1u : 0u;
            uint speedMilli = (uint)Math.Clamp(rippleSpeed * 1000f, 0f, 65535f);

            p = new GpuParticle
            {
                Position = new Vector4(req.PositionSpawnRate.Xyz, Math.Max(0.05f, req.SizeLifeAccDt.X)),
                Velocity = new Vector4(impactN, hexSize),
                Color = req.Params0,
                Age = Math.Max(0f, req.SizeLifeAccDt.W),
                MaxAge = Math.Max(0.05f, req.SizeLifeAccDt.Y),
                Size = Math.Max(0.05f, req.SizeLifeAccDt.X),
                TypeFlags = ParticleTypeFlags.ForceField | ParticleTypeFlags.Alive,
                ParentIndex = ripPacked | (idleBit << 24),
                SegmentIndex = packedStyle,
                EmitterId = ((uint)req.IdTypeMaxSpawn.X & 0xFFFFu) | (speedMilli << 16),
                TextureIndex = 0,
                Extra = new Vector4(
                    Vector3.Clamp(req.Params2.Xyz, Vector3.Zero, Vector3.One),
                    Math.Clamp(req.Params2.W, 0f, 1f)),
            };
            return true;
        }

        private static Mesh? BuildCenteredShieldMesh(ImportedModel model, out float zMin, out float zMax)
        {
            zMin = 0f;
            zMax = 1f;

            model.RootNode.UpdateWorldTransform(Matrix4.Identity);
            if (!TryFindFirstMesh(model.RootNode, out Mesh? srcMesh, out Matrix4 bake)
                || srcMesh == null || srcMesh.VertexCount == 0)
            {
                if (model.Meshes.Count == 0 || model.Meshes[0].VertexCount == 0)
                    return null;
                srcMesh = model.Meshes[0];
                bake = Matrix4.Identity;
            }

            var srcVerts = srcMesh.Vertices;
            var baked = new Vertex[srcVerts.Length];
            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);
            Matrix4 normalMatrix = bake;
            normalMatrix.Invert();
            normalMatrix.Transpose();

            for (int i = 0; i < srcVerts.Length; i++)
            {
                Vector3 p = Vector3.TransformPosition(srcVerts[i].Position, bake);
                Vector3 n = UnpackNormal(srcVerts[i].PackedNormal);
                n = Vector3.TransformNormal(n, normalMatrix);
                if (n.LengthSquared > 1e-12f)
                    n.Normalize();
                else
                    n = Vector3.UnitZ;

                baked[i] = new Vertex(p, n, srcVerts[i].UV, Vector3.UnitX, Vector4.One);
                min = Vector3.ComponentMin(min, p);
                max = Vector3.ComponentMax(max, p);
            }

            Vector3 center = (min + max) * 0.5f;
            for (int i = 0; i < baked.Length; i++)
            {
                Vector3 p = baked[i].Position - center;
                baked[i] = new Vertex(p, UnpackNormal(baked[i].PackedNormal), baked[i].UV, Vector3.UnitX, Vector4.One);
            }

            zMin = min.Z - center.Z;
            zMax = max.Z - center.Z;
            if (Math.Abs(zMax - zMin) < 1e-5f)
            {
                zMin = -0.5f;
                zMax = 0.5f;
            }

            return new Mesh(baked, (uint[])srcMesh.Indices.Clone());
        }

        private static bool TryFindFirstMesh(GraphNode node, out Mesh? mesh, out Matrix4 world)
        {
            foreach (var c in node.Components)
            {
                if (c is StaticMeshComponent sm && sm.Mesh != null && sm.Mesh.VertexCount > 0)
                {
                    mesh = sm.Mesh;
                    world = node.WorldMatrix;
                    return true;
                }
                if (c is SkeletalMeshComponent sk && sk.Mesh != null && sk.Mesh.VertexCount > 0)
                {
                    mesh = sk.Mesh;
                    world = node.WorldMatrix;
                    return true;
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn && TryFindFirstMesh(gn, out mesh, out world))
                    return true;
            }

            mesh = null;
            world = Matrix4.Identity;
            return false;
        }

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023u) / 1023f) * 2f - 1f;
            float y = (((packed >> 10) & 1023u) / 1023f) * 2f - 1f;
            float z = (((packed >> 20) & 1023u) / 1023f) * 2f - 1f;
            var n = new Vector3(x, y, z);
            return n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitZ;
        }
    }

    /// <summary>
    /// Solid-geometry afterburner / exhaust plume: one emitter = one nozzle.
    /// Flight-sim afterburner: dual open tapered cones (glow + inverted-normal core).
    /// Surface material — length fade, flow noise, Fresnel limb, sin shock-rings (DCS/MSFS/UE pattern).
    /// One emitter = one nozzle. Exhaust along local -Z.
    /// <para>
    /// <b>Exhaust axis:</b> local <c>-Z</c> of <see cref="GpuParticleEmitter.Rotation"/>
    /// (behind the nozzle / opposite the ship forward +Z convention).
    /// </para>
    /// Packing (<see cref="BuildSpawnRequest"/> → spawn.comp):
    /// <list type="bullet">
    /// <item><see cref="ParticleSpawnRequest.SizeLifeAccDt"/>.x = StartRadius; Length in Extra.w via Params2 path / Velocity.w</item>
    /// <item>Rotation = nozzle orientation quaternion (exhaust along local -Z)</item>
    /// <item>Params0 = CoreColor rgba</item>
    /// <item>Params1 = GlowColor rgba</item>
    /// <item>Params2 = (EndRadius, DiamondCount, DiamondSpacing, DiamondBrightness)</item>
    /// <item>SeedPad.y = FlickerSpeed*1000, SeedPad.z = SoftDepthFade*1000,
    /// SeedPad.w = blendMode | (emissive*255)&lt;&lt;8 | (opacity*255)&lt;&lt;16</item>
    /// </list>
    /// Continuous nozzles keep MaxParticles=1, spawn once, and stay registered so simulate
    /// can snap transform/params from the live spawn request each frame.
    /// </summary>
    public sealed class AfterburnerParticleEmitter : GpuParticleEmitter
    {
        /// <summary>Radius at the nozzle (near engine), meters — typically the wide end.
        /// Prefer <see cref="NozzleSize"/> when sizing for different craft.</summary>
        public float StartRadius { get; set; } = 0.32f;

        /// <summary>Initial nozzle radius (meters). Alias of <see cref="StartRadius"/> for craft attachment.</summary>
        public float NozzleSize
        {
            get => StartRadius;
            set => StartRadius = Math.Max(0.01f, value);
        }

        /// <summary>Radius at the far tip of the plume, meters — typically smaller than StartRadius.</summary>
        public float EndRadius { get; set; } = 0.08f;
        /// <summary>Exhaust length along local -Z, meters.</summary>
        public float Length { get; set; } = 1.8f;

        /// <summary>
        /// Sets nozzle radius and scales tip radius + length by the same factor so the plume
        /// silhouette stays consistent when fitting different craft sizes.
        /// </summary>
        public void SetNozzleSize(float nozzleSize, bool scalePlume = true)
        {
            float next = Math.Max(0.01f, nozzleSize);
            if (scalePlume)
            {
                float prev = Math.Max(0.01f, StartRadius);
                float s = next / prev;
                EndRadius = Math.Max(0.01f, EndRadius * s);
                Length = Math.Max(0f, Length * s);
                RibbonWidth = Math.Max(0.002f, RibbonWidth * s);
                RibbonNodeSpacing = Math.Max(0.01f, RibbonNodeSpacing * s);
                RibbonMaxTrailLength = Math.Max(0.05f, RibbonMaxTrailLength * s);
            }
            StartRadius = next;
        }

        public Vector4 CoreColor { get; set; } = new Vector4(0.95f, 0.92f, 1.0f, 1.0f);
        public Vector4 GlowColor { get; set; } = new Vector4(0.45f, 0.55f, 1.0f, 0.85f);

        public float DiamondCount { get; set; } = 7f;
        /// <summary>Relative shock-ring softness along the plume (maps to sin sharpness).</summary>
        public float DiamondSpacing { get; set; } = 0.08f;
        public float DiamondBrightness { get; set; } = 1.8f;

        public float FlickerSpeed { get; set; } = 12f;
        /// <summary>Overall opacity multiplier (0–1), packed with emissive.</summary>
        public float Opacity { get; set; } = 1f;
        /// <summary>Emissive strength multiplier (0–2 typical).</summary>
        public float EmissiveStrength { get; set; } = 1.75f;

        /// <summary>Soft depth fade distance in meters against scene linear depth.</summary>
        public float SoftDepthFade { get; set; } = 0.1f;

        public ParticleBlendMode BlendMode { get; set; } = ParticleBlendMode.Additive;

        /// <summary>When true, a continuous camera-facing ribbon trails from the plume tip (EndRadius end).</summary>
        public bool EnableRibbon { get; set; } = true;
        /// <summary>Ribbon half-width at the tip (meters).</summary>
        public float RibbonWidth { get; set; } = 0.05f;
        /// <summary>Meters between committed trail samples (smaller = denser, fewer gaps).</summary>
        public float RibbonNodeSpacing { get; set; } = 0.035f;
        /// <summary>Seconds the trail persists / fades after the tip moves on.</summary>
        public float RibbonLifetime { get; set; } = 0.55f;
        /// <summary>Maximum recorded path length in meters for the tip ribbon.</summary>
        public float RibbonMaxTrailLength { get; set; } = 0.7f;
        /// <summary>Ribbon head color (defaults toward glow).</summary>
        public Vector4 RibbonStartColor { get; set; } = new Vector4(1f, 0.55f, 0.2f, 0.75f);
        /// <summary>Ribbon tail color (usually transparent).</summary>
        public Vector4 RibbonEndColor { get; set; } = new Vector4(1f, 0.25f, 0.05f, 0f);

        private bool _shellSpawned;
        private bool _ribbonSpawned;
        private float _renderLength;

        public override ParticleTypeFlags TypeFlags => ParticleTypeFlags.Afterburner;

        protected override void OnFreezeRenderPose() => _renderLength = Length;

        float SpawnLength => RenderPoseFrozen ? _renderLength : Length;

        /// <summary>World exhaust axis (emitter local -Z from the spawn pose).</summary>
        public Vector3 ExhaustAxis
        {
            get
            {
                Vector3 axis = Vector3.TransformVector(-Vector3.UnitZ, SpawnWorldTransform);
                return axis.LengthSquared > 1e-12f ? axis.Normalized() : -Vector3.UnitZ;
            }
        }

        /// <summary>World-space tip of the plume (narrow end along local -Z).</summary>
        public Vector3 TipWorldPosition =>
            Vector3.TransformPosition(new Vector3(0f, 0f, -Math.Max(0f, SpawnLength)), SpawnWorldTransform);

        public override void ResetSpawnState(bool advanceSeed = true)
        {
            base.ResetSpawnState(advanceSeed);
            // Do NOT clear _shellSpawned / _ribbonSpawned here — property-edit PlayOnce would
            // stack additive plumes. Respawn is armed only via NotifyStopped().
        }

        /// <summary>Call when the FX stops so the next PlayOnce can spawn a fresh shell + ribbon.</summary>
        public void NotifyStopped()
        {
            _shellSpawned = false;
            _ribbonSpawned = false;
        }

        protected override void ArmRespawnForGpuPool()
        {
            _shellSpawned = false;
            _ribbonSpawned = false;
        }

        public override ParticleSpawnRequest BuildSpawnRequest(float deltaTime)
        {
            // One nozzle = one GPU particle. Spawn once; keep the emitter active for
            // Continuous/Timed so simulate can snap transform + live params every frame.
            bool trackContinuously =
                SpawnMode == ParticleSpawnMode3D.Constant ||
                SpawnMode == ParticleSpawnMode3D.Timed;

            uint spawnCount = 0;
            if (!_shellSpawned)
            {
                spawnCount = 1;
                _shellSpawned = true;
            }

            if (SpawnMode == ParticleSpawnMode3D.Timed)
            {
                // Mirror timed window without using base Accumulator spam.
                if (SpawnDurationSeconds > 0f)
                {
                    // Use Lifetime window from FX clock via IsActive; TimedDuration still honored.
                }
            }

            if (SpawnMode == ParticleSpawnMode3D.Burst && _shellSpawned)
                IsActive = false;
            else if (trackContinuously)
                IsActive = true;

            Size = Math.Max(0.01f, StartRadius);
            MaxParticles = 1;

            int style = PackStyleBits();
            if (EnableRibbon)
                style |= 1 << 24; // bit 24: tip ribbon enabled (read by spawn/sim)

            Vector3 axis = ExhaustAxis;

            var req = new ParticleSpawnRequest
            {
                PositionSpawnRate = new Vector4(SpawnPosition.X, SpawnPosition.Y, SpawnPosition.Z, Math.Max(0f, SpawnLength)),
                // xyz = world exhaust (local -Z); draw uses WorldTransform, not this axis.
                Rotation = new Vector4(axis.X, axis.Y, axis.Z, 0f),
                IdTypeMaxSpawn = new Vector4i((int)EmitterId, (int)TypeFlags, EnableRibbon ? 2 : 1, (int)spawnCount),
                SeedPad = new Vector4i(
                    (int)RandomSeed,
                    (int)Math.Clamp(FlickerSpeed * 1000f, 0f, 2_000_000f),
                    (int)Math.Clamp(SoftDepthFade * 1000f, 0f, 2_000_000f),
                    style),
                SizeLifeAccDt = new Vector4(
                    Math.Max(0.01f, StartRadius),
                    Math.Max(0.05f, Lifetime),
                    Math.Max(0.002f, RibbonWidth),
                    deltaTime),
                Params0 = CoreColor,
                Params1 = GlowColor,
                Params2 = new Vector4(
                    Math.Max(0.01f, EndRadius),
                    Math.Max(0f, DiamondCount),
                    Math.Clamp(DiamondSpacing, 0.02f, 0.35f),
                    Math.Max(0f, DiamondBrightness)),
                WorldTransform = SpawnWorldTransform,
            };
            return req;
        }

        /// <summary>
        /// Companion tip-ribbon spawn request (same emitter id). Simulate snaps the head to
        /// the plume tip every frame so the trail has no gaps while the nozzle is active.
        /// </summary>
        public ParticleSpawnRequest BuildTipRibbonSpawnRequest(float deltaTime)
        {
            uint spawnCount = 0;
            if (EnableRibbon && !_ribbonSpawned)
            {
                spawnCount = 1;
                _ribbonSpawned = true;
            }

            Vector3 tip = TipWorldPosition;
            Vector4 start = RibbonStartColor;
            if (start.W <= 1e-4f)
                start = new Vector4(GlowColor.X, GlowColor.Y, GlowColor.Z, Math.Clamp(GlowColor.W * 0.85f, 0.15f, 1f));
            Vector4 end = RibbonEndColor;
            if (end.W <= 1e-5f && end.X + end.Y + end.Z < 1e-4f)
                end = new Vector4(start.X * 0.35f, start.Y * 0.35f, start.Z * 0.35f, 0f);

            return new ParticleSpawnRequest
            {
                PositionSpawnRate = new Vector4(tip.X, tip.Y, tip.Z, 0f),
                // Tip-driven marker: Rotation.w = 2 (not a velocity variance).
                Rotation = new Vector4(0f, 0f, 0f, 2f),
                IdTypeMaxSpawn = new Vector4i(
                    (int)EmitterId,
                    (int)ParticleTypeFlags.Ribbon,
                    1,
                    (int)spawnCount),
                SeedPad = new Vector4i(
                    (int)RandomSeed,
                    (int)(0.9f * 1000f), // stiffness
                    (int)(Math.Max(0.02f, RibbonNodeSpacing) * 1000f), // spacing milli (tip-driven reuse)
                    (int)ParticleTextureGpu.DefaultGpuIndex),
                SizeLifeAccDt = new Vector4(
                    Math.Max(0.002f, RibbonWidth),
                    Math.Max(0.08f, RibbonLifetime),
                    Math.Max(0.05f, RibbonMaxTrailLength),
                    deltaTime),
                Params0 = start,
                Params1 = new Vector4(end.X, end.Y, end.Z, Math.Max(0.02f, RibbonNodeSpacing)),
                Params2 = new Vector4(0f, 0f, 2f, 0f), // Params2.z = 2 => tip-driven companion
                WorldTransform = SpawnWorldTransform,
            };
        }

        private int PackStyleBits()
        {
            int blend = BlendMode == ParticleBlendMode.Alpha ? 1 : 0;
            int emissive = (int)Math.Clamp(EmissiveStrength * 255f / 2f, 0f, 255f); // 0–2 → 0–255
            int opacity = (int)Math.Clamp(Opacity * 255f, 0f, 255f);
            return blend | (emissive << 8) | (opacity << 16);
        }

        protected override Vector4 GetParams0() => CoreColor;
        protected override Vector4 GetParams1() => GlowColor;

        protected override bool TrySpawnScrubParticle(in ParticleSpawnRequest req, ref uint seed, out GpuParticle p)
        {
            Vector3 exhaust = req.Rotation.Xyz;
            if (exhaust.LengthSquared < 1e-12f)
                exhaust = -Vector3.UnitZ;
            else
                exhaust.Normalize();

            float startR = Math.Max(0.01f, req.SizeLifeAccDt.X);
            float lengthM = Math.Max(0f, req.PositionSpawnRate.W);
            float endR = Math.Max(0.01f, req.Params2.X);
            float flicker = Math.Max(0f, req.SeedPad.Y * 0.001f);
            float softDepth = Math.Max(0f, req.SeedPad.Z * 0.001f);
            uint stylePacked = (uint)Math.Max(0, req.SeedPad.W) & 0x00FFFFFFu;
            uint softMilli = (uint)Math.Clamp(softDepth * 1000f, 0f, 65535f);
            uint flickMilli = (uint)Math.Clamp(flicker * 1000f, 0f, 65535f);
            uint dCount = (uint)Math.Clamp(req.Params2.Y, 0f, 255f);
            uint dSpace = (uint)Math.Clamp(req.Params2.Z * 1000f, 0f, 65535f);
            float glowA = Math.Clamp(req.Params1.W, 0f, 1f);

            p = new GpuParticle
            {
                Position = new Vector4(req.PositionSpawnRate.Xyz, startR),
                Velocity = new Vector4(exhaust, 0f),
                Color = req.Params0,
                Age = 0f,
                MaxAge = Math.Max(0.05f, req.SizeLifeAccDt.Y),
                Size = endR,
                TypeFlags = ParticleTypeFlags.Afterburner | ParticleTypeFlags.Alive,
                ParentIndex = softMilli | (flickMilli << 16),
                SegmentIndex = stylePacked | ((dCount & 0xFFu) << 24),
                EmitterId = ((uint)req.IdTypeMaxSpawn.X & 0xFFFFu) | (dSpace << 16),
                TextureIndex = (uint)(Math.Clamp(glowA, 0f, 1f) * 65535f), // scrub approx of packHalf2x16
                Extra = new Vector4(req.Params1.Xyz, lengthM),
            };
            return true;
        }
    }

    /// <summary>Lightweight CPU registry used by <see cref="ParticleSystemManager"/> to gather active emitters.</summary>
    public sealed class GpuParticleEmitterRegistry
    {
        private readonly List<GpuParticleEmitter> _emitters = new();
        private readonly HashSet<GpuParticleEmitter> _membership = new();
        private GpuParticleEmitter[] _snapshot = Array.Empty<GpuParticleEmitter>();
        private int _snapshotCount;
        private int _version;
        private int _snapshotVersion = -1;

        public IReadOnlyList<GpuParticleEmitter> Emitters => _emitters;
        public int Count => _emitters.Count;

        /// <summary>True when any emitter is armed to spawn (no allocation).</summary>
        public bool HasActiveEmitter()
        {
            for (int i = 0; i < _emitters.Count; i++)
            {
                if (_emitters[i].IsActive)
                    return true;
            }
            return false;
        }

        public void Add(GpuParticleEmitter emitter)
        {
            if (emitter == null || !_membership.Add(emitter))
                return;
            _emitters.Add(emitter);
            _version++;
        }

        public void Remove(GpuParticleEmitter emitter)
        {
            if (emitter == null || !_membership.Remove(emitter))
                return;
            _emitters.Remove(emitter);
            _version++;
        }

        public void Clear()
        {
            if (_emitters.Count == 0)
                return;
            _emitters.Clear();
            _membership.Clear();
            _version++;
            _snapshotCount = 0;
            _snapshotVersion = _version;
        }

        /// <summary>
        /// Stable snapshot for overlapped render walks. Rebuilds only when the registry
        /// mutates (no per-frame <see cref="List{T}.ToArray"/> alloc).
        /// </summary>
        public ReadOnlySpan<GpuParticleEmitter> SnapshotSpan()
        {
            EnsureSnapshot();
            return _snapshot.AsSpan(0, _snapshotCount);
        }

        /// <summary>Compatibility: returns a copy when callers need a durable array.</summary>
        public GpuParticleEmitter[] Snapshot()
        {
            EnsureSnapshot();
            if (_snapshotCount == 0)
                return Array.Empty<GpuParticleEmitter>();
            var copy = new GpuParticleEmitter[_snapshotCount];
            Array.Copy(_snapshot, copy, _snapshotCount);
            return copy;
        }

        private void EnsureSnapshot()
        {
            if (_snapshotVersion == _version)
                return;
            int n = _emitters.Count;
            if (_snapshot.Length < n)
                _snapshot = new GpuParticleEmitter[Math.Max(16, n * 2)];
            for (int i = 0; i < n; i++)
                _snapshot[i] = _emitters[i];
            _snapshotCount = n;
            _snapshotVersion = _version;
        }

        public void FreezeRenderPoses()
        {
            var snap = SnapshotSpan();
            for (int i = 0; i < snap.Length; i++)
                snap[i].FreezeRenderPose();
        }

        public int CollectActiveSpawnRequests(Span<ParticleSpawnRequest> destination, float deltaTime)
        {
            int count = 0;
            uint fallbackTex = ParticleTextureGpu.DefaultGpuIndex;
            var snap = SnapshotSpan();
            for (int ei = 0; ei < snap.Length; ei++)
            {
                var emitter = snap[ei];
                if (emitter == null || !emitter.IsActive)
                    continue;

                if ((uint)count >= (uint)destination.Length)
                    break;

                // Texture should already be resolved on Register; cheap no-op if so.
                try
                {
                    if (emitter is QuadParticleEmitter quad)
                        quad.EnsureGpuTexture(fallbackTex);
                    else if (emitter is StreakParticleEmitter ribbon)
                        ribbon.EnsureGpuTexture(fallbackTex);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Particles] Collect texture resolve: {ex.Message}");
                    continue;
                }

                ParticleSpawnRequest req;
                try
                {
                    req = emitter.BuildSpawnRequest(deltaTime);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Particles] BuildSpawnRequest: {ex.Message}");
                    continue;
                }

                destination[count] = req;
                // Rain is immortal once filled — skip zero-count uploads so spawn/sim
                // don't pay for three idle emitters every frame at the soft-cap.
                if (destination[count].IdTypeMaxSpawn.W == 0
                    && (destination[count].IdTypeMaxSpawn.Y & (int)ParticleTypeFlags.WeatherRain) != 0)
                {
                    continue;
                }
                count++;

                // World-space quads (missile smoke, etc.) used to dump a whole 16 ms of
                // spawnCount at the *current* origin, which reads as a skip when the parent
                // is moving fast. Spread that batch along last-upload → current origin.
                if (emitter is QuadParticleEmitter)
                    count = SpreadQuadSpawnsAlongMotion(emitter, destination, count);

                // Tip ribbon companion: same frame as the nozzle so simulate can snap both.
                if (emitter is AfterburnerParticleEmitter ab && ab.EnableRibbon
                    && (uint)count < (uint)destination.Length)
                {
                    destination[count++] = ab.BuildTipRibbonSpawnRequest(deltaTime);
                }
            }

            return count;
        }

        /// <summary>
        /// When a moving emitter requests several quads in one GPU step, place them along
        /// the segment since the last upload instead of stacking them at the new origin.
        /// </summary>
        private static int SpreadQuadSpawnsAlongMotion(
            GpuParticleEmitter emitter,
            Span<ParticleSpawnRequest> destination,
            int countAfterWrite)
        {
            int last = countAfterWrite - 1;
            if ((uint)last >= (uint)destination.Length)
                return countAfterWrite;

            var req = destination[last];
            Vector3 curr = req.PositionSpawnRate.Xyz;
            int n = Math.Max(0, req.IdTypeMaxSpawn.W);

            if (n > 1
                && emitter.TryGetPreviousUploadedPosition(out Vector3 prev)
                && (curr - prev).LengthSquared > 1e-8f)
            {
                int room = destination.Length - last;
                if (n > room) n = room;
                for (int i = 0; i < n; i++)
                {
                    float t = (i + 1) / (float)n;
                    Vector3 p = Vector3.Lerp(prev, curr, t);
                    var sliced = req;
                    sliced.PositionSpawnRate = new Vector4(p.X, p.Y, p.Z, req.PositionSpawnRate.W);
                    sliced.IdTypeMaxSpawn = new Vector4i(
                        req.IdTypeMaxSpawn.X,
                        req.IdTypeMaxSpawn.Y,
                        req.IdTypeMaxSpawn.Z,
                        1);
                    destination[last + i] = sliced;
                }
                countAfterWrite = last + n;
            }

            emitter.NoteUploadedPosition(curr);
            return countAfterWrite;
        }
    }
}
