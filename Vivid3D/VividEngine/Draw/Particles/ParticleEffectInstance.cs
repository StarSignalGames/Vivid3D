using System.ComponentModel;
using System.Linq;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;
using Vivid3D.World;

namespace Vivid3D.Draw.Particles
{
    /// <summary>
    /// Runtime / authored particle FX instance. Inherits <see cref="GameNode"/> so FX can be
    /// parented under scene actors in S3DEditor / game output. Also acts as nodes in the FX
    /// editor hierarchy (root + nested FX children).
    /// </summary>
    public class ParticleEffectInstance : GameNode
    {
        private readonly List<GpuParticleEmitter> _emitters = new();
        private Vector3 _lastSyncedWorldPos;
        private Quaternion _lastSyncedWorldRot = Quaternion.Identity;
        private float _lastSyncedScale = 1f;
        /// <summary>True after a successful scene-graph hide retired + unregistered GPU emitters.</summary>
        private bool _sceneGraphGpuCleared;

        /// <summary>
        /// Seconds since this FX was last (re)triggered — reset in <see cref="PlayOnce"/>.
        /// Used as a CPU-side stand-in for the ForceField shield particle's GPU-side Age
        /// (which isn't readable from the CPU) so companion layers like the electric-static
        /// lightning can track the ripple wavefront's progress across the sphere.
        /// </summary>
        private float _elapsedSincePlay;
        /// <summary>
        /// Latest wall-clock time at which any spawned GPU particle (quad/ribbon/lightning)
        /// is still expected to be visible. Extended while emitters are actively spawning.
        /// </summary>
        private float _displayUntil;
        private bool _isPlaying;
        private ParticleSystemManager? _playbackParticles;

        public string TemplateId { get; set; } = "";

        /// <summary>
        /// Once = fire and stop when nothing is left to display. Loop = restart at that
        /// moment (composite = every layer finished spawning and fully faded out).
        /// IdleShell / Constant layers never auto-complete.
        /// </summary>
        public ParticleFxPlaybackMode PlaybackMode { get; set; } = ParticleFxPlaybackMode.Once;

        /// <summary>
        /// Begin = play automatically when the scene/node starts (uses <see cref="PlaybackMode"/>).
        /// Wait = do not play until started from code (e.g. <see cref="PlayOnce"/>).
        /// The FX editor Play button always starts playback regardless of this setting.
        /// </summary>
        public ParticleFxSceneBeginMode SceneBeginMode { get; set; } = ParticleFxSceneBeginMode.Begin;

        /// <summary>True while this FX is in an active playback cycle (Once or Loop).</summary>
        [Browsable(false)]
        public bool IsPlaying => _isPlaying;

        [Browsable(false)]
        public string TemplateName
        {
            get => Name;
            set => Name = string.IsNullOrWhiteSpace(value) ? Name : value;
        }

        /// <summary>True for the edited-graph container node (no emitters of its own).</summary>
        [Browsable(false)]
        public bool IsGraphRoot { get; private set; }

        [Browsable(false)]
        public Vector3 FxWorldPosition => WorldPosition;

        [Browsable(false)]
        public Quaternion FxWorldRotation => WorldMatrix.ExtractRotation();

        /// <summary>FX children only (filters out mesh/component children if any).</summary>
        [Browsable(false)]
        public IEnumerable<ParticleEffectInstance> FxChildren =>
            Children.OfType<ParticleEffectInstance>();

        [Browsable(false)]
        public ParticleEffectInstance? FxParent => Parent as ParticleEffectInstance;

        [Browsable(false)]
        public IReadOnlyList<GpuParticleEmitter> Emitters => _emitters;

        /// <summary>Alias kept for call sites that still refer to Position.</summary>
        [Browsable(false)]
        public Vector3 Position => WorldPosition;

        [Browsable(false)]
        public Quaternion Rotation => FxWorldRotation;

        public ParticleEffectInstance(string templateId, string templateName, Vector3 position, IEnumerable<GpuParticleEmitter> emitters)
        {
            TemplateId = templateId ?? "";
            Name = string.IsNullOrWhiteSpace(templateName) ? "Particle FX" : templateName;
            IsGraphRoot = false;
            IsEditorTransient = false;
            LocalPosition = position;
            LocalRotation = Matrix4.Identity;
            if (emitters != null)
                _emitters.AddRange(emitters);

            SyncEmittersFromWorldTransform(force: true);
        }

        private ParticleEffectInstance(string rootName)
        {
            TemplateId = "fx.root";
            Name = string.IsNullOrWhiteSpace(rootName) ? "FX Root" : rootName;
            IsGraphRoot = true;
            IsEditorTransient = true;
            LocalPosition = Vector3.Zero;
            LocalRotation = Matrix4.Identity;
            SyncEmittersFromWorldTransform(force: true);
        }

        /// <summary>Creates the hierarchy root for an edited FX graph (no GPU emitters).</summary>
        public static ParticleEffectInstance CreateGraphRoot(string name = "FX Root") =>
            new ParticleEffectInstance(name);

        public void Register(ParticleSystemManager particles)
        {
            if (particles == null) return;
            // Cinematic export temporarily registers onto an isolated pool; drop the prior
            // registry entry so emitters are not dual-listed across managers.
            if (_playbackParticles != null && !ReferenceEquals(_playbackParticles, particles))
            {
                foreach (var e in _emitters)
                    _playbackParticles.UnregisterEmitter(e);
            }
            _playbackParticles = particles;
            foreach (var e in _emitters)
                particles.RegisterEmitter(e);
        }

        public void Unregister(ParticleSystemManager particles)
        {
            if (particles == null) return;
            particles.RetireParticlesForEmitters(_emitters);
            foreach (var e in _emitters)
                particles.UnregisterEmitter(e);
        }

        /// <summary>
        /// Apply scene-graph eye / active state: stop + unregister when hidden (self or ancestor),
        /// re-register and optionally resume when shown again.
        /// </summary>
        public void ApplySceneGraphVisibility(
            ParticleSystemManager? particles,
            bool effectivelyVisible,
            bool forceGpuClear = false)
        {
            var mgr = particles
                ?? _playbackParticles
                ?? CurrentScene.ParticleSystem
                ?? GameRenderer.Current?.RasterManager?.ParticleSystem;

            if (!effectivelyVisible)
            {
                Stop();
                if (forceGpuClear)
                    _sceneGraphGpuCleared = false;

                // Already retired/unregistered — avoid scanning the full particle pool every frame
                // unless callers force a clear (parent deactivate) or emitters reappeared.
                if (_sceneGraphGpuCleared && !AnyEmitterRegistered(mgr))
                    return;

                // Retire live GPU particles AND drop registry entries — Stop alone leaves
                // billboards/ribbons drawing until MaxAge.
                if (mgr == null)
                    return;

                StopAndClear(mgr);
                foreach (var e in _emitters)
                    mgr.UnregisterEmitter(e);
                _sceneGraphGpuCleared = true;
                return;
            }

            _sceneGraphGpuCleared = false;

            if (mgr != null)
                Register(mgr);

            // Play starts the authored begin mode. The scene editor only keeps
            // constant streams alive so they can be placed without firing bursts.
            if (SceneBeginMode == ParticleFxSceneBeginMode.Wait)
                return;
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                PlayOnce(mgr);
            else
                BeginEditorConstantPreview(mgr);
        }

        private bool AnyEmitterRegistered(ParticleSystemManager? mgr)
        {
            if (mgr == null || _emitters.Count == 0)
                return false;
            var list = mgr.Emitters.Emitters;
            for (int i = 0; i < _emitters.Count; i++)
            {
                if (list.Contains(_emitters[i]))
                    return true;
            }
            return false;
        }

        public void UnregisterRecursive(ParticleSystemManager particles)
        {
            foreach (var child in FxChildren.ToArray())
                child.UnregisterRecursive(particles);
            Unregister(particles);
        }

        /// <summary>Stop playback and drop the GPU particle-system bind (scene clear / node destroy).</summary>
        public void DetachFromParticleSystem()
        {
            Stop();
            if (_playbackParticles == null)
                return;
            UnregisterRecursive(_playbackParticles);
            _playbackParticles = null;
        }

        /// <summary>
        /// Scene/node start hook. <see cref="ParticleFxSceneBeginMode.Begin"/> auto-plays
        /// when the run mode is Playing; <see cref="ParticleFxSceneBeginMode.Wait"/> stays
        /// idle until <see cref="PlayOnce"/> is invoked from code or the FX editor.
        /// </summary>
        public override void OnInit()
        {
            base.OnInit();
            if (IsGraphRoot)
                return;

            // Scene wrapper owns Begin/Stop — do not auto-play as a nested child.
            if (Parent is ParticleFXNode)
                return;

            if (SceneBeginMode == ParticleFxSceneBeginMode.Wait)
            {
                Stop();
                return;
            }

            if (ProjectInfo.CurrentRunMode != RunMode.Playing)
            {
                BeginEditorConstantPreview(_playbackParticles);
                return;
            }

            PlayOnce(_playbackParticles);
        }

        /// <summary>
        /// Scene-editor preview: keep Constant (and idle-shell) emitters spawning
        /// without re-firing Burst/Timed layers. Safe to call every frame.
        /// </summary>
        public void BeginEditorConstantPreview(ParticleSystemManager? particles = null)
        {
            if (IsGraphRoot || SceneBeginMode == ParticleFxSceneBeginMode.Wait)
                return;

            if (particles != null)
            {
                _playbackParticles = particles;
                Register(particles);
            }

            bool any = false;
            bool armed = false;
            foreach (var e in _emitters)
            {
                bool continuous = e.SpawnMode == ParticleSpawnMode3D.Constant
                    || (e is ForceFieldParticleEmitter field && field.IdleShell);
                if (!continuous)
                    continue;
                any = true;
                if (e.IsActive)
                    continue;
                e.UnfreezeRenderPose();
                e.IsActive = true;
                e.ResetSpawnState(advanceSeed: false);
                armed = true;
            }

            if (!any)
                return;

            _isPlaying = true;
            if (!armed)
                return;

            SyncEmittersFromWorldTransform(force: true);
            _playbackParticles?.ForceNextSimStep();
        }

        public void PlayOnce(ParticleSystemManager? particles = null)
        {
            if (particles != null)
                _playbackParticles = particles;

            if (_playbackParticles != null)
            {
                _playbackParticles.HoldSimulation = false;
                _playbackParticles.ClearPinnedScrubParticles();
            }

            _elapsedSincePlay = 0f;
            _displayUntil = 0f;
            _isPlaying = true;
            bool needsForce = false;
            foreach (var e in _emitters)
            {
                e.UnfreezeRenderPose();
                e.IsActive = true;
                e.ResetSpawnState(advanceSeed: true);
                if (e is ForceFieldParticleEmitter field)
                    field.PlaybackAge = 0f;
                if (e is StreakParticleEmitter streak)
                    streak.NotifyStopped();
                if (e.SpawnMode == ParticleSpawnMode3D.Burst || e.SpawnMode == ParticleSpawnMode3D.Timed)
                    needsForce = true;
            }

            // Re-anchor ripple-following companions at the impact pole before the first spawn.
            SyncEmittersFromWorldTransform(force: true);

            // Burst layers deactivate on the same GPU step as their spawn — seed the full
            // display horizon up front so playback does not complete on the next tick.
            SeedDisplayUntilForPlayback();

            // Afterburners / bursts need an immediate sim step so shells appear on scene load
            // and editor preview without waiting on the fixed-step accumulator.
            bool hasAfterburner = false;
            foreach (var e in _emitters)
            {
                if (e is AfterburnerParticleEmitter) { hasAfterburner = true; break; }
            }
            if (needsForce || hasAfterburner)
                _playbackParticles?.ForceNextSimStep();
        }

        /// <summary>
        /// Deterministic cinematic scrub: rebuild this FX from scratch at the frozen spawn pose
        /// and accelerate every emitter to <paramref name="ageSeconds"/> with fixed substeps
        /// (same spawn rules + ballistics as play). Caller must pose the FX node at the
        /// one-shot key time before calling. Particles stay in world space afterward.
        /// Forward scrub reuses the last result when the spawn pose is already frozen.
        /// </summary>
        public void SimulateTo(float ageSeconds, ParticleSystemManager? particles = null)
        {
            if (particles != null)
                _playbackParticles = particles;

            ageSeconds = Math.Max(0f, ageSeconds);
            var mgr = _playbackParticles;
            if (mgr == null)
                return;

            // If spawn pose is already frozen (cinematic scrub age-only update), keep it.
            // Re-Sync+Freeze would capture the playhead pose and slide the one-shot origin.
            bool keepFrozenSpawn = false;
            foreach (var e in _emitters)
            {
                if (e.RenderPoseFrozen)
                {
                    keepFrozenSpawn = true;
                    break;
                }
            }

            if (!keepFrozenSpawn)
            {
                SyncEmittersFromWorldTransform(force: true);
                foreach (var e in _emitters)
                {
                    e.FreezeRenderPose();
                    if (e is StreakParticleEmitter streak)
                        streak.NotifyStopped();
                }
            }
            else
            {
                foreach (var e in _emitters)
                {
                    if (e is StreakParticleEmitter streak)
                        streak.NotifyStopped();
                }
            }

            float prevAge = _elapsedSincePlay;
            bool advanceForward = keepFrozenSpawn
                && prevAge > 1e-4f
                && ageSeconds >= prevAge - 1e-4f
                && (ageSeconds - prevAge) < 0.4f
                && mgr.CanAdvanceScrubEmitters(_emitters);

            var gravity = new Vector3(0f, -9.81f, 0f);
            const float drag = 0.05f;

            if (advanceForward)
            {
                foreach (var e in _emitters)
                    e.IsActive = true;
                mgr.SimulateEmittersAdvance(_emitters, prevAge, ageSeconds, gravity, drag);
            }
            else
            {
                _elapsedSincePlay = 0f;
                _displayUntil = 0f;
                _isPlaying = true;
                foreach (var e in _emitters)
                {
                    e.IsActive = true;
                    e.ResetSpawnState(advanceSeed: false);
                    if (e is ForceFieldParticleEmitter field)
                        field.PlaybackAge = 0f;
                }

                SeedDisplayUntilForPlayback();
                mgr.SimulateEmittersTo(_emitters, ageSeconds, gravity, drag);
            }

            _elapsedSincePlay = ageSeconds;
            _isPlaying = true;
            foreach (var e in _emitters)
            {
                if (e is ForceFieldParticleEmitter field)
                    field.PlaybackAge = ageSeconds;

                if (e.SpawnMode == ParticleSpawnMode3D.Timed)
                {
                    float dur = e.SpawnDurationSeconds > 0.01f ? e.SpawnDurationSeconds : 1f;
                    e.SyncTimedSpawnElapsed(dur, ageSeconds);
                }

                // No new GPU spawns until Play — scrub particles are pinned for draw only.
                e.IsActive = false;
            }

            SeedDisplayUntilForPlayback();
            ExtendDisplayUntilFromActiveEmitters();

            if (PlaybackMode == ParticleFxPlaybackMode.Once
                && _displayUntil > 1e-4f
                && !float.IsInfinity(_displayUntil)
                && ageSeconds >= _displayUntil - 1e-4f)
            {
                _isPlaying = false;
            }
        }

        /// <summary>
        /// Seek this FX to <paramref name="ageSeconds"/> after Begin / PlayOnce.
        /// Prefer <see cref="SimulateTo"/> for cinematic scrubbing (accurate reconstruct).
        /// </summary>
        public void SeekPlayback(float ageSeconds, ParticleSystemManager? particles = null)
            => SimulateTo(ageSeconds, particles);

        /// <summary>Drop a frozen scrub spawn pose so the next <see cref="SimulateTo"/> re-captures.</summary>
        public void ClearScrubSpawnFreeze()
        {
            foreach (var e in _emitters)
                e.UnfreezeRenderPose();
        }

        /// <summary>True when emitters hold a frozen cinematic scrub spawn pose.</summary>
        public bool HasFrozenScrubSpawn
        {
            get
            {
                foreach (var e in _emitters)
                {
                    if (e.RenderPoseFrozen)
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// End scrub preview without scanning rain alive lists or clearing the frozen
        /// spawn pose — re-entering the same one-shot key can skip skeletal re-pose.
        /// </summary>
        public void StopScrubPreview(ParticleSystemManager? particles = null)
        {
            particles ??= _playbackParticles;
            particles?.UnpinScrubEmitters(_emitters);
            Stop();
        }

        public void CaptureScrubSpawnPoses(List<(uint EmitterId, Matrix4 World, Vector3 Position, Quaternion Rotation)> dst)
        {
            foreach (var e in _emitters)
            {
                if (!e.RenderPoseFrozen)
                    continue;
                dst.Add((e.EmitterId, e.RenderWorldTransform, e.RenderPosition, e.RenderRotation));
            }
        }

        public bool ApplyScrubSpawnPoses(IReadOnlyList<(uint EmitterId, Matrix4 World, Vector3 Position, Quaternion Rotation)> poses)
        {
            if (poses == null || poses.Count == 0 || _emitters.Count == 0)
                return false;

            int applied = 0;
            foreach (var pose in poses)
            {
                foreach (var e in _emitters)
                {
                    if (e.EmitterId != pose.EmitterId)
                        continue;
                    e.FreezeRenderPoseAt(pose.World, pose.Position, pose.Rotation);
                    applied++;
                    break;
                }
            }

            return applied > 0;
        }

        /// <summary>
        /// Advances playback time for ripple-following companion layers. The particle FX
        /// editor keeps FX instances outside the preview scene graph, so this must be
        /// called explicitly each frame (see <c>S3DParticleFX</c>) — otherwise
        /// <see cref="_elapsedSincePlay"/> never moves and shield-linked lightning stays
        /// frozen at the impact point.
        /// </summary>
        public void TickPlayback(float dt, ParticleSystemManager? particles = null)
        {
            if (dt <= 0f)
                return;

            if (particles != null)
                _playbackParticles = particles;

            if (!_isPlaying)
            {
                // Still sync transforms while idle so gizmo edits stay live.
                SyncEmittersFromWorldTransform(force: false);
                return;
            }

            _elapsedSincePlay += dt;
            foreach (var e in _emitters)
            {
                if (e is ForceFieldParticleEmitter field)
                    field.PlaybackAge = _elapsedSincePlay;
            }
            SyncEmittersFromWorldTransform(force: false);

            // Any emitter still spawning this step may create particles that live until
            // now + lifetime — keep the display window pushed out.
            ExtendDisplayUntilFromActiveEmitters();

            if (!IsPlaybackCycleComplete())
                return;

            if (PlaybackMode == ParticleFxPlaybackMode.Loop)
                PlayOnce(_playbackParticles);
            else
            {
                _isPlaying = false;
                foreach (var e in _emitters)
                    e.IsActive = false;
            }
        }

        /// <summary>
        /// True when every layer has finished spawning and has nothing left to show
        /// (shield ripple fully faded, last GPU particles expired). Constant / idle-shell
        /// FX never complete.
        /// </summary>
        public bool IsPlaybackCycleComplete()
        {
            if (_emitters.Count == 0)
                return true;

            foreach (var e in _emitters)
            {
                if (IsIndefiniteEmitter(e))
                    return false;

                // Still spawning → something will (or does) display.
                if (e.IsActive)
                    return false;

                if (e is ForceFieldParticleEmitter field && IsForceFieldStillVisible(field))
                    return false;
            }

            // Wait out the last spawned GPU particle's remaining lifetime.
            if (_displayUntil <= 1e-4f && _emitters.Count > 0)
                return false;

            return _elapsedSincePlay >= _displayUntil - 1e-4f;
        }

        /// <summary>
        /// Seeds <see cref="_displayUntil"/> from every emitter layer (not only currently active
        /// ones). Burst emitters go inactive immediately after spawning, so inferring the window
        /// from <see cref="GpuParticleEmitter.IsActive"/> alone completes playback in one tick.
        /// </summary>
        private void SeedDisplayUntilForPlayback()
        {
            float until = 0f;
            bool anyIndefinite = false;
            foreach (var e in _emitters)
            {
                if (IsIndefiniteEmitter(e))
                {
                    anyIndefinite = true;
                    break;
                }

                if (e is ForceFieldParticleEmitter field)
                {
                    until = Math.Max(until,
                        _elapsedSincePlay + ComputeShieldRippleSpawnDuration(field.Lifetime, field.RippleSpeed));
                    continue;
                }

                float spawnEnd = e.SpawnMode switch
                {
                    ParticleSpawnMode3D.Timed => Math.Max(0f, e.SpawnDurationSeconds),
                    _ => 0f,
                };
                until = Math.Max(until, _elapsedSincePlay + spawnEnd + GetParticleDisplayLifetime(e));
            }

            if (anyIndefinite)
                _displayUntil = float.PositiveInfinity;
            else if (until > _displayUntil)
                _displayUntil = until;
        }

        private void ExtendDisplayUntilFromActiveEmitters()
        {
            foreach (var e in _emitters)
            {
                if (!e.IsActive)
                    continue;
                // Mesh / procedural shields are tracked via IsForceFieldStillVisible, not
                // a Lifetime-based display window (shader fades with the ripple).
                if (e is ForceFieldParticleEmitter)
                    continue;

                float life = GetParticleDisplayLifetime(e);
                float until = _elapsedSincePlay + life;
                if (until > _displayUntil)
                    _displayUntil = until;
            }
        }

        /// <summary>
        /// Matches <c>particle_forcefield.frag</c>: non-idle shields are fully faded once
        /// the ripple reaches the far pole (<c>travel → 1</c>) or life ends — not the full
        /// authored Lifetime after the reveal is already invisible.
        /// </summary>
        private bool IsForceFieldStillVisible(ForceFieldParticleEmitter field)
        {
            if (field.IdleShell)
                return true;

            float life = Math.Max(0.01f, field.Lifetime);
            float lifeT = Math.Clamp(_elapsedSincePlay / life, 0f, 1f);
            if (lifeT >= 1f - 1e-3f)
                return false;

            float travel = ComputeShieldRippleTravel(lifeT, field.RippleSpeed);
            if (travel >= 1f - 1e-3f)
                return false;

            if (field.HasShieldMesh)
                return field.IsMeshShieldVisible();

            // Procedural GPU shield particle: treat as visible until ripple/life fade-out.
            return true;
        }

        private static float GetParticleDisplayLifetime(GpuParticleEmitter e)
        {
            if (e is LightningParticleEmitter bolt)
            {
                float grow = Math.Max(0.01f, bolt.BranchGrowDuration);
                float hold = Math.Max(0f, bolt.HoldDuration);
                float fade = Math.Max(0.05f, bolt.FadeOutDuration);
                return grow + hold + fade;
            }

            return Math.Max(0.01f, e.Lifetime);
        }

        /// <summary>
        /// Conservative upper bound for tooling / serialization hints. Playback itself
        /// completes via <see cref="IsPlaybackCycleComplete"/> (display-based).
        /// </summary>
        public float EstimatePlaybackCycleDuration()
        {
            float maxEnd = 0f;
            bool anyFinite = false;
            foreach (var e in _emitters)
            {
                if (IsIndefiniteEmitter(e))
                    return float.PositiveInfinity;

                float end;
                if (e is ForceFieldParticleEmitter field)
                {
                    // Ripple reaches far pole at life / max(rippleSpeed, ε) (clamped to life).
                    end = ComputeShieldRippleSpawnDuration(field.Lifetime, field.RippleSpeed);
                }
                else
                {
                    float life = GetParticleDisplayLifetime(e);
                    end = e.SpawnMode switch
                    {
                        ParticleSpawnMode3D.Burst => life,
                        ParticleSpawnMode3D.Timed => Math.Max(0f, e.SpawnDurationSeconds) + life,
                        _ => float.PositiveInfinity,
                    };
                }

                if (float.IsPositiveInfinity(end))
                    return float.PositiveInfinity;

                anyFinite = true;
                if (end > maxEnd)
                    maxEnd = end;
            }

            return anyFinite ? maxEnd : 0f;
        }

        private static bool IsIndefiniteEmitter(GpuParticleEmitter e)
        {
            if (e.SpawnMode == ParticleSpawnMode3D.Constant)
                return true;
            if (e is ForceFieldParticleEmitter { IdleShell: true })
                return true;
            return false;
        }

        /// <summary>Recursive playback tick for an FX graph root.</summary>
        public void TickPlaybackRecursive(float dt, ParticleSystemManager? particles = null)
        {
            if (!IsGraphRoot)
                TickPlayback(dt, particles);
            foreach (var child in FxChildren)
                child.TickPlaybackRecursive(dt, particles);
        }

        public void PlayOnceRecursive(ParticleSystemManager? particles = null)
        {
            if (!IsGraphRoot)
                PlayOnce(particles);
            foreach (var child in FxChildren)
                child.PlayOnceRecursive(particles);
        }

        /// <summary>Start playback using each FX's configured <see cref="PlaybackMode"/>.</summary>
        public void StartPlaybackRecursive(ParticleSystemManager? particles = null) =>
            PlayOnceRecursive(particles);

        public void Stop()
        {
            _isPlaying = false;
            foreach (var e in _emitters)
            {
                e.IsActive = false;
                e.Accumulator = 0f;
                if (e is AfterburnerParticleEmitter ab)
                    ab.NotifyStopped();
                if (e is StreakParticleEmitter streak)
                    streak.NotifyStopped();
            }
        }

        /// <summary>Stop playback and immediately retire live GPU particles (scrub / hide).</summary>
        public void StopAndClear(ParticleSystemManager? particles = null)
        {
            particles ??= _playbackParticles;
            particles?.UnpinScrubEmitters(_emitters);
            particles?.RetireParticlesForEmitters(_emitters);
            foreach (var e in _emitters)
                e.UnfreezeRenderPose();
            Stop();
        }

        public void StopRecursive()
        {
            if (!IsGraphRoot)
                Stop();
            foreach (var child in FxChildren)
                child.StopRecursive();
        }

        public override void Update(float dt)
        {
            base.Update(dt);
            // Playback clock is advanced only in TickPlayback (sim step). Do not
            // double-count elapsed here if this node is also in a scene graph Update.
            SyncEmittersFromWorldTransform(force: false);
        }

        /// <summary>
        /// Hierarchy world matrix changed (gizmo, parent move, reparent, animation bake).
        /// Push the new pose into GPU emitters immediately so afterburners/etc. follow.
        /// </summary>
        protected override void OnWorldMatrixUpdated()
        {
            base.OnWorldMatrixUpdated();
            SyncEmittersFromWorldTransform(force: true);
        }

        /// <summary>Moves this FX in world space (updates GameNode transform + emitters + FX children).</summary>
        public void SetPosition(Vector3 worldPos)
        {
            if (Parent is GraphNode parentNode)
            {
                Matrix4 inv = Matrix4.Invert(parentNode.WorldMatrix);
                LocalPosition = Vector3.TransformPosition(worldPos, inv);
            }
            else
            {
                LocalPosition = worldPos;
            }

            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            SyncEmittersFromWorldTransform(force: true);

            foreach (var child in FxChildren)
                child.SyncEmittersFromWorldTransform(force: true);
        }

        /// <summary>Sets world rotation (updates GameNode transform + emitters + FX children).</summary>
        public void SetRotation(Quaternion worldRot)
        {
            Quaternion prev = FxWorldRotation;
            worldRot = worldRot.Normalized();
            if (Parent is GraphNode parentNode)
            {
                Quaternion parentRot = parentNode.WorldMatrix.ExtractRotation();
                Quaternion local = parentRot.Inverted() * worldRot;
                LocalRotation = Matrix4.CreateFromQuaternion(local);
            }
            else
            {
                LocalRotation = Matrix4.CreateFromQuaternion(worldRot);
            }

            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);

            // Quad velocities stay in emitter local space and are rotated at spawn via WorldTransform.
            // Only bake non-quad authored vectors that are not transformed that way.
            Quaternion delta = (worldRot * prev.Inverted()).Normalized();
            if (Math.Abs(QuaternionDot(delta, Quaternion.Identity) - 1f) > 1e-5f)
            {
                foreach (var e in _emitters)
                {
                    if (e is StreakParticleEmitter streak)
                        streak.InitialVelocity = Vector3.Transform(streak.InitialVelocity, delta);
                    else if (e is LightningParticleEmitter bolt)
                        bolt.TargetOffset = Vector3.Transform(bolt.TargetOffset, delta);
                }
            }

            SyncEmittersFromWorldTransform(force: true);

            foreach (var child in FxChildren)
                child.SyncEmittersFromWorldTransform(force: true);
        }

        /// <summary>Push GameNode world transform into GPU emitter spawn origins.</summary>
        public void SyncGpuEmitters() => SyncEmittersFromWorldTransform(force: true);

        /// <summary>
        /// When true, emitter spawn offsets and velocities use a world matrix with the parent chain's scale removed,
        /// so the FX is measured in world units even when attached under a heavily scaled model hierarchy.
        /// </summary>
        public bool IgnoreWorldScale { get; set; }

        private void SyncEmittersFromWorldTransform(bool force)
        {
            Vector3 worldPos = WorldPosition;
            Quaternion worldRot = RotationFromWorldMatrix(WorldMatrix, _lastSyncedWorldRot);
            float scaleAvg = (Math.Abs(LocalScale.X) + Math.Abs(LocalScale.Y) + Math.Abs(LocalScale.Z)) / 3f;
            if (scaleAvg < 1e-4f) scaleAvg = 1f;

            // Radius-linked companion layers (impact sparks, electric static, ...) must
            // track their ForceField sibling's *live* Radius even when the FX itself
            // hasn't moved/rotated/rescaled — e.g. the user just dragged the "Radius"
            // slider in the properties panel. Runs unconditionally (not gated by the
            // early-return below), but SyncRadiusScale itself is a no-op unless the
            // ratio actually changed, so this is cheap on the common case.
            ForceFieldParticleEmitter? forceFieldSibling = null;
            foreach (var e in _emitters)
            {
                if (e is ForceFieldParticleEmitter ff) { forceFieldSibling = ff; break; }
            }
            if (forceFieldSibling != null)
            {
                forceFieldSibling.EnsureShieldMeshLoaded();
                bool meshShield = forceFieldSibling.HasShieldMesh;
                float liveRadius = Math.Max(0.001f, forceFieldSibling.Radius);
                float companionScale = meshShield
                    ? Math.Max(0.05f, forceFieldSibling.MeshCharacteristicSize)
                    : liveRadius;

                foreach (var e in _emitters)
                {
                    if (!ReferenceEquals(e, forceFieldSibling) && e.RadiusScaleReference > 1e-5f)
                    {
                        // Mesh shields: skip radius rescale of LocalSpawnOffset — sparks /
                        // bolts get explicit mesh apex / edge samples below instead.
                        if (meshShield)
                            continue;

                        if (e.SyncRadiusScale(liveRadius / e.RadiusScaleReference))
                            force = true;
                    }
                }

                // Electric-static lightning: spawn on the hex ripple wavefront.
                // Sphere → latitude ring. Mesh → edge crossings at the front's Z plane.
                float shieldLifeT = Math.Clamp(_elapsedSincePlay / Math.Max(0.01f, forceFieldSibling.Lifetime), 0f, 1f);
                float rippleFrontRad = ComputeShieldRippleFrontRad(shieldLifeT, forceFieldSibling.RippleSpeed);
                float ripW = Math.Max(0.02f, forceFieldSibling.RippleWidth);
                float travel = ComputeShieldRippleTravel(shieldLifeT, forceFieldSibling.RippleSpeed);
                float rippleSpawnDuration = ComputeShieldRippleSpawnDuration(
                    forceFieldSibling.Lifetime, forceFieldSibling.RippleSpeed);
                ComputeShieldRippleBoltColors(forceFieldSibling, shieldLifeT, out Vector4 boltCore, out Vector4 boltGlow);

                Vector3 meshApex = forceFieldSibling.MeshApexLocal;

                foreach (var e in _emitters)
                {
                    if (ReferenceEquals(e, forceFieldSibling))
                        continue;

                    // Impact sparks / other radius-anchored quads: sit on the mesh apex
                    // (+Z front), not the old sphere radius along +Z.
                    if (meshShield
                        && e.RadiusScaleReference > 1e-5f
                        && e is not LightningParticleEmitter { FollowShieldRippleFront: true })
                    {
                        e.LocalSpawnOffset = meshApex;
                        force = true;
                    }

                    if (e is not LightningParticleEmitter bolt || !bolt.FollowShieldRippleFront)
                        continue;

                    bolt.SpawnDurationSeconds = rippleSpawnDuration;
                    bolt.SyncTimedSpawnElapsed(rippleSpawnDuration, _elapsedSincePlay);
                    if (travel >= 1f - 1e-4f)
                    {
                        bolt.IsActive = false;
                        continue;
                    }

                    bolt.CoreColor = boltCore;
                    bolt.GlowColor = boltGlow;

                    Vector3 localSurface;
                    Vector3 surfaceNormalLocal;
                    float reachScale = bolt.RadiusScaleReference > 1e-5f
                        ? companionScale / bolt.RadiusScaleReference
                        : 1f;

                    if (meshShield
                        && forceFieldSibling.TrySampleMeshRippleFront(travel, ripW, out localSurface, out _))
                    {
                        e.LocalSpawnOffset = localSurface;
                        // Radial pseudo-normal from mesh centre → spawn point (outward),
                        // not the authored face normal (which often aims "forward" on
                        // flat/arbitrary meshes).
                        surfaceNormalLocal = localSurface.LengthSquared > 1e-8f
                            ? localSurface.Normalized()
                            : Vector3.UnitZ;
                    }
                    else
                    {
                        double azimuth = Random.Shared.NextDouble() * Math.PI * 2.0;
                        float angJitter = (float)(Random.Shared.NextDouble() * 2.0 - 1.0) * ripW * 0.35f;
                        float colatitude = Math.Clamp(rippleFrontRad + angJitter, 0f, MathF.PI);
                        float targetZ = liveRadius * MathF.Cos(colatitude);

                        localSurface = ShieldSurfacePointOnZRing(targetZ, liveRadius, (float)azimuth);
                        surfaceNormalLocal = localSurface / liveRadius;
                        e.LocalSpawnOffset = localSurface;
                    }

                    Vector3 worldOutward = Vector3.Transform(surfaceNormalLocal, worldRot);
                    if (worldOutward.LengthSquared > 1e-8f)
                        worldOutward = worldOutward.Normalized();
                    bolt.TargetOffset = worldOutward * (bolt.RippleFollowReach * reachScale);

                    force = true;
                }
            }

            if (!force &&
                (worldPos - _lastSyncedWorldPos).LengthSquared < 1e-12f &&
                Math.Abs(QuaternionDot(_lastSyncedWorldRot, worldRot) - 1f) < 1e-5f &&
                Math.Abs(_lastSyncedScale - scaleAvg) < 1e-5f)
                return;

            // Same matrix the mesh path uploads (Local * Parent). Do not rebuild pose
            // from an extracted quaternion — that slides attached VFX along local Z.
            Matrix4 fxWorld = WorldMatrix;
            if (IgnoreWorldScale)
            {
                // Authored in world units: drop the scale inherited from the parent chain (an FX under a model
                // scaled 600x would otherwise scatter its spawns 600x further). Keep this FX's own LocalScale.
                fxWorld = Matrix4.CreateScale(LocalScale) * Matrix4.CreateFromQuaternion(worldRot) * Matrix4.CreateTranslation(worldPos);
            }
            foreach (var e in _emitters)
            {
                Matrix4 world = e.LocalSpawnOffset.LengthSquared > 1e-12f
                    ? Matrix4.CreateTranslation(e.LocalSpawnOffset) * fxWorld
                    : fxWorld;
                e.WorldTransform = world;
                e.Position = world.ExtractTranslation();
                e.Rotation = worldRot;
                if (e is QuadParticleEmitter quadEmitter)
                    quadEmitter.SizeScale = scaleAvg;   // an FX scaled up/down scales its sprites too, not just offsets
                if (e is ForceFieldParticleEmitter field)
                    field.WorldScale = scaleAvg;
            }

            _lastSyncedWorldPos = worldPos;
            _lastSyncedWorldRot = worldRot;
            _lastSyncedScale = scaleAvg;
        }

        private static float QuaternionDot(Quaternion a, Quaternion b) =>
            a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

        /// <summary>
        /// Orthonormal rotation from the world matrix 3x3, preserving local -Z (afterburner
        /// exhaust). ExtractRotation on a slightly non-orthogonal parent*mesh product can
        /// flip that axis frame-to-frame. Quaternion double-cover is locked to <paramref name="previous"/>.
        /// </summary>
        private static Quaternion RotationFromWorldMatrix(Matrix4 m, Quaternion previous)
        {
            Vector3 z = m.Row2.Xyz;
            if (z.LengthSquared > 1e-12f) z.Normalize();
            else z = Vector3.UnitZ;

            Vector3 x = m.Row0.Xyz - z * Vector3.Dot(m.Row0.Xyz, z);
            if (x.LengthSquared > 1e-12f) x.Normalize();
            else
            {
                x = MathF.Abs(z.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
                x = Vector3.Cross(x, z);
                if (x.LengthSquared > 1e-12f) x.Normalize();
                else x = Vector3.UnitX;
            }

            Vector3 y = Vector3.Cross(z, x);
            if (y.LengthSquared > 1e-12f) y.Normalize();
            else y = Vector3.UnitY;
            x = Vector3.Cross(y, z);
            if (x.LengthSquared > 1e-12f) x.Normalize();

            var rot = new Matrix4(
                new Vector4(x, 0f),
                new Vector4(y, 0f),
                new Vector4(z, 0f),
                Vector4.UnitW);
            Quaternion q = rot.ExtractRotation();
            if (q.LengthSquared > 1e-12f)
                q.Normalize();
            else
                q = Quaternion.Identity;

            if (QuaternionDot(q, previous) < 0f)
                q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
            return q;
        }

        /// <summary>
        /// Angular ripple-front distance from the impact pole (radians). Matches
        /// <c>particle_forcefield.frag</c>: <c>rippleFront = lifeT * RippleSpeed * PI</c>.
        /// </summary>
        internal static float ComputeShieldRippleFrontRad(float lifeT, float rippleSpeed) =>
            Math.Min(MathF.PI, Math.Clamp(lifeT, 0f, 1f) * Math.Max(0f, rippleSpeed) * MathF.PI);

        /// <summary>Matches <c>particle_forcefield.frag</c> travel = rippleFront / PI.</summary>
        internal static float ComputeShieldRippleTravel(float lifeT, float rippleSpeed) =>
            Math.Clamp(lifeT * Math.Max(0.01f, rippleSpeed), 0f, 1f);

        /// <summary>Wall-clock seconds until the hex ripple reaches the far pole.</summary>
        internal static float ComputeShieldRippleSpawnDuration(float lifetime, float rippleSpeed) =>
            Math.Min(Math.Max(0.01f, lifetime), Math.Max(0.01f, lifetime) / Math.Max(0.01f, rippleSpeed));

        /// <summary>
        /// Approximates the shield's visible hex/shell colour at the ripple wavefront
        /// (matches the key terms in <c>particle_forcefield.frag</c>).
        /// </summary>
        internal static void ComputeShieldRippleBoltColors(
            ForceFieldParticleEmitter field, float lifeT, out Vector4 core, out Vector4 glow)
        {
            float travel = ComputeShieldRippleTravel(lifeT, field.RippleSpeed);
            float intensity = Math.Max(0f, field.ImpactIntensity);

            float fadeIn = SmoothStep(0f, 0.10f, travel);
            float globalTravelFade = 1f - travel;
            float deathFade = lifeT < 0.92f
                ? 1f
                : Math.Clamp(1f - SmoothStep(0.92f, 1f, lifeT), 0f, 1f);
            float lifeFade = fadeIn * globalTravelFade * deathFade;

            // Wavefront hotspot: band + revealed ≈ 1 at the spawn ring.
            const float band = 1f;
            const float revealed = 1f;
            float outlineVis = (0.20f + revealed * 0.55f + band * 1.25f) * intensity;
            float shellVis = 0.32f + revealed * 0.32f;

            Vector3 shellRgb = field.ShellColor.Xyz * (0.40f + 0.65f * 0.45f);
            Vector3 edgeRgb = Vector3.Lerp(field.ShellColor.Xyz * 1.8f, field.RippleColor.Xyz, 0.55f)
                * (1.1f + band * 1.6f);

            float shell = shellVis * Math.Max(0f, field.ShellColor.W) * lifeFade * 0.75f;
            float grid = outlineVis * lifeFade;

            Vector3 rgb = shellRgb * shell + edgeRgb * grid;
            float alpha = Math.Clamp(shell * 1.25f + grid * 1.55f, 0f, 1f);

            float internalStrength = Math.Clamp(field.InternalHexStrength, 0f, 1f);
            if (internalStrength > 0.01f)
            {
                float fillT = internalStrength * lifeFade;
                rgb = Vector3.Lerp(rgb, field.InternalHexColor, fillT);
                alpha = Math.Clamp(alpha + fillT * (1f - alpha), 0f, 1f);
            }

            rgb = Vector3.ComponentMin(rgb, Vector3.One);
            core = new Vector4(rgb, Math.Clamp(alpha, 0.05f, 1f));
            glow = new Vector4(
                Vector3.Lerp(field.ShellColor.Xyz, field.RippleColor.Xyz, 0.72f),
                core.W * 0.42f);
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / Math.Max(1e-5f, edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Point on the shield sphere at a fixed local-Z slice (centered on FX origin).
        /// <paramref name="targetZ"/> is the desired Z coordinate; <paramref name="azimuthRad"/>
        /// picks X/Y on the latitude circle at that height.
        /// </summary>
        private static Vector3 ShieldSurfacePointOnZRing(float targetZ, float radius, float azimuthRad)
        {
            float rxy = MathF.Sqrt(Math.Max(0f, radius * radius - targetZ * targetZ));
            if (rxy < 1e-5f)
                return new Vector3(0f, 0f, targetZ >= 0f ? radius : -radius);

            return new Vector3(
                rxy * MathF.Cos(azimuthRad),
                rxy * MathF.Sin(azimuthRad),
                targetZ);
        }

        /// <summary>
        /// Attach another FX under this node while preserving the child's world transform
        /// (GameNode parenting + GPU emitter sync).
        /// </summary>
        public bool AttachChildPreserveWorld(ParticleEffectInstance child)
        {
            if (child == null || ReferenceEquals(child, this) || child.IsGraphRoot)
                return false;
            // Cycle: cannot parent under a descendant of the dragged child.
            if (IsDescendantOf(child))
                return false;

            base.AttachChildPreserveWorld(child);
            child.SyncEmittersFromWorldTransform(force: true);
            return true;
        }

        public bool DetachFromParent()
        {
            if (Parent is not GraphNode parentNode)
                return false;
            parentNode.RemoveChild(this);
            SyncEmittersFromWorldTransform(force: true);
            return true;
        }

        public bool IsDescendantOf(ParticleEffectInstance ancestor)
        {
            var p = FxParent;
            while (p != null)
            {
                if (ReferenceEquals(p, ancestor))
                    return true;
                p = p.FxParent;
            }
            return false;
        }

        public IEnumerable<ParticleEffectInstance> EnumerateSelfAndDescendants()
        {
            yield return this;
            foreach (var child in FxChildren)
            {
                foreach (var n in child.EnumerateSelfAndDescendants())
                    yield return n;
            }
        }

        public IEnumerable<ParticleEffectInstance> EnumerateEffects()
        {
            foreach (var n in EnumerateSelfAndDescendants())
            {
                if (!n.IsGraphRoot)
                    yield return n;
            }
        }
    }

    /// <summary>
    /// Edited FX document: one hierarchy root whose children are placed particle effects
    /// (each of which may itself be a multi-emitter composite template instance).
    /// </summary>
    public sealed class ParticleFxGraph
    {
        public ParticleEffectInstance Root { get; }
        public ParticleEffectInstance? Selected { get; set; }
        public string Name { get; set; }

        public ParticleFxGraph(string name = "Untitled FX")
        {
            Name = name;
            Root = ParticleEffectInstance.CreateGraphRoot(name);
        }

        public void AddEffect(ParticleEffectInstance fx, ParticleEffectInstance? parent = null)
        {
            if (fx == null || fx.IsGraphRoot) return;
            var host = parent ?? Root;
            if (host.IsDescendantOf(fx) || ReferenceEquals(host, fx))
                host = Root;
            host.AttachChildPreserveWorld(fx);
        }

        public bool TryReparent(ParticleEffectInstance dragged, ParticleEffectInstance? newParent)
        {
            if (dragged == null || dragged.IsGraphRoot)
                return false;

            newParent ??= Root;
            if (!newParent.IsGraphRoot && newParent.IsDescendantOf(dragged))
                return false;
            if (ReferenceEquals(dragged, newParent))
                return false;

            return newParent.AttachChildPreserveWorld(dragged);
        }

        public IEnumerable<ParticleEffectInstance> EnumerateEffects() => Root.EnumerateEffects();
    }

    /// <summary>Builds collapsible per-emitter property rows for the FX properties panel.</summary>
    public static class ParticleFxPropertyBuilder
    {
        /// <summary>
        /// Optional hook invoked after any emitter property is written from the properties panel.
        /// Used by the FX editor to re-arm burst/timed emitters so changes are visible immediately.
        /// </summary>
        public static Action? AfterPropertyChanged { get; set; }

        public static List<CustomProperty> Build(ParticleEffectInstance? fx)
        {
            var list = new List<CustomProperty>();
            if (fx == null)
                return list;

            // Document container (FX Scene Graph root) — name only; emitters live on child effects.
            if (fx.IsGraphRoot)
            {
                list.Add(new CustomProperty
                {
                    Category = "Particle FX Document",
                    Name = "Name",
                    PropertyType = typeof(string),
                    Getter = () => fx.Name ?? "",
                    Setter = v =>
                    {
                        fx.Name = string.IsNullOrWhiteSpace(v?.ToString()) ? "Untitled FX" : v!.ToString()!;
                    }
                });
                return list;
            }

            const string controlCat = "Particle FX Control";
            const string transformCat = "Transform";
            list.Add(new CustomProperty
            {
                Category = controlCat,
                Name = "Name",
                PropertyType = typeof(string),
                Getter = () => fx.Name ?? "",
                Setter = v =>
                {
                    fx.Name = string.IsNullOrWhiteSpace(v?.ToString()) ? "Particle FX" : v!.ToString()!;
                    if (fx.Parent is ParticleFXNode host)
                    {
                        host.CaptureLayerDisplayNames();
                        host.CaptureSceneFxOverrides();
                    }
                }
            });
            list.Add(new CustomProperty
            {
                Category = transformCat,
                Name = "Local Position",
                PropertyType = typeof(Vector3),
                Getter = () => fx.LocalPosition,
                Setter = v =>
                {
                    if (v is Vector3 p)
                        fx.LocalPosition = p;
                    fx.UpdateWorldTransform(fx.Parent is GraphNode parent ? parent.WorldMatrix : Matrix4.Identity);
                    fx.SyncGpuEmitters();
                    AfterPropertyChanged?.Invoke();
                }
            });
            list.Add(new CustomProperty
            {
                Category = transformCat,
                Name = "Euler Rotation",
                PropertyType = typeof(Vector3),
                Getter = () => fx.EulerRotation,
                Setter = v =>
                {
                    if (v is Vector3 e)
                        fx.EulerRotation = e;
                    fx.UpdateWorldTransform(fx.Parent is GraphNode parent ? parent.WorldMatrix : Matrix4.Identity);
                    fx.SyncGpuEmitters();
                    AfterPropertyChanged?.Invoke();
                }
            });
            // Playback / scene-begin only — do not re-arm emitters (that is the toolbar Play job).
            list.Add(new CustomProperty
            {
                Category = controlCat,
                Name = "Playback",
                PropertyType = typeof(ParticleFxPlaybackMode),
                Getter = () => fx.PlaybackMode,
                Setter = v =>
                {
                    if (v is ParticleFxPlaybackMode mode)
                        fx.PlaybackMode = mode;
                    else if (v != null)
                        fx.PlaybackMode = (ParticleFxPlaybackMode)Convert.ToInt32(v);
                    if (fx.Parent is ParticleFXNode host)
                        host.CaptureSceneFxOverrides();
                }
            });
            list.Add(new CustomProperty
            {
                Category = controlCat,
                Name = "Scene Begin Mode",
                PropertyType = typeof(ParticleFxSceneBeginMode),
                Getter = () => fx.SceneBeginMode,
                Setter = v =>
                {
                    if (v is ParticleFxSceneBeginMode mode)
                        fx.SceneBeginMode = mode;
                    else if (v != null)
                        fx.SceneBeginMode = (ParticleFxSceneBeginMode)Convert.ToInt32(v);
                    if (fx.Parent is ParticleFXNode host)
                        host.CaptureSceneFxOverrides();
                }
            });

            int index = 0;
            foreach (var emitter in fx.Emitters)
            {
                index++;
                string cat = ResolveEmitterCategory(emitter, index);
                AddEmitterProperties(list, fx, emitter, cat);
            }

            return list;
        }

        private static string ResolveEmitterCategory(GpuParticleEmitter emitter, int index)
        {
            if (!string.IsNullOrWhiteSpace(emitter.DisplayName))
                return emitter.DisplayName;

            string kind = emitter switch
            {
                QuadParticleEmitter => "Quad",
                StreakParticleEmitter => "Ribbon",
                LightningParticleEmitter => "Lightning",
                ForceFieldParticleEmitter => "Force Field",
                AfterburnerParticleEmitter => "Afterburner",
                _ => "Emitter"
            };
            return $"{kind} {index}";
        }

        private static void AddEmitterProperties(
            List<CustomProperty> list,
            ParticleEffectInstance fx,
            GpuParticleEmitter emitter,
            string cat)
        {
            // Shared spawn / lifetime (affects visible output)
            Add(list, fx, cat, "Spawn Mode", typeof(ParticleSpawnMode3D),
                () => emitter.SpawnMode, v =>
                {
                    if (v is ParticleSpawnMode3D mode) emitter.SpawnMode = mode;
                    else if (v != null) emitter.SpawnMode = (ParticleSpawnMode3D)Convert.ToInt32(v);
                    ArmEmitterForSceneEdit(fx, emitter);
                });
            Add(list, fx, cat, "Spawn Rate", typeof(float),
                () => emitter.SpawnRate, v =>
                {
                    emitter.SpawnRate = ToFloat(v);
                    ArmEmitterForSceneEdit(fx, emitter);
                }, (0f, 2000f));
            Add(list, fx, cat, "Burst Count", typeof(int),
                () => (int)emitter.BurstSpawnCount,
                v =>
                {
                    emitter.BurstSpawnCount = (uint)Math.Max(0, ToInt(v));
                    ArmEmitterForSceneEdit(fx, emitter);
                }, (0f, 4096f));
            Add(list, fx, cat, "Timed Duration", typeof(float),
                () => emitter.SpawnDurationSeconds, v =>
                {
                    emitter.SpawnDurationSeconds = Math.Max(0f, ToFloat(v));
                    ArmEmitterForSceneEdit(fx, emitter);
                }, (0f, 60f));
            Add(list, fx, cat, "Lifetime", typeof(float),
                () => emitter.Lifetime, v =>
                {
                    emitter.Lifetime = Math.Max(0.01f, ToFloat(v));
                    ArmEmitterForSceneEdit(fx, emitter);
                }, (0.01f, 30f));
            Add(list, fx, cat, "Max Particles", typeof(int),
                () => (int)emitter.MaxParticles,
                v => emitter.MaxParticles = (uint)Math.Max(1, ToInt(v)), (1f, 65536f));
            Add(list, fx, cat, "Spawn Radius", typeof(float),
                () => emitter.SpawnRadius,
                v => emitter.SpawnRadius = Math.Max(0f, ToFloat(v)), (0f, 50f));

            switch (emitter)
            {
                case QuadParticleEmitter quad:
                    // Size = initial size at birth (also StartSize alias).
                    Add(list, fx, cat, "Initial Size", typeof(float),
                        () => emitter.Size, v => emitter.Size = Math.Max(0.001f, ToFloat(v)), (0.001f, 10f));
                    Add(list, fx, cat, "End Size", typeof(float),
                        () => quad.EndSize, v => quad.EndSize = Math.Max(0f, ToFloat(v)), (0f, 10f));
                    Add(list, fx, cat, "Size Inertia", typeof(float),
                        () => quad.SizeInertia, v => quad.SizeInertia = Math.Max(0.01f, ToFloat(v)), (0.01f, 8f));
                    Add(list, fx, cat, "Speed Multiplier", typeof(float),
                        () => quad.SpeedMultiplier, v => quad.SpeedMultiplier = Math.Max(0f, ToFloat(v)), (0f, 20f));
                    Add(list, fx, cat, "Orientation Mode", typeof(ParticleBillboardOrientation),
                        () => quad.OrientationMode, v =>
                        {
                            if (v is ParticleBillboardOrientation mode) quad.OrientationMode = mode;
                            else if (v != null) quad.OrientationMode = (ParticleBillboardOrientation)Convert.ToInt32(v);
                        });
                    Add(list, fx, cat, "Billboard Euler", typeof(Vector3),
                        () => quad.StaticEulerDegrees, v => quad.StaticEulerDegrees = (Vector3)v!);
                    Add(list, fx, cat, "Gravity", typeof(bool),
                        () => quad.GravityEnabled, v => quad.GravityEnabled = v is bool gb && gb);
                    Add(list, fx, cat, "Gravity Scale", typeof(float),
                        () => emitter.GravityScale,
                        v => emitter.GravityScale = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    Add(list, fx, cat, "Particle Image", typeof(string),
                        () => quad.TexturePath,
                        v =>
                        {
                            string path = v?.ToString() ?? ParticleTextureGpu.DefaultPath;
                            if (string.IsNullOrWhiteSpace(path))
                                path = ParticleTextureGpu.DefaultPath;
                            quad.SetParticleImage(path);
                        });
                    Add(list, fx, cat, "Start Color", typeof(Vector4), () => quad.StartColor, v => quad.StartColor = (Vector4)v!);
                    Add(list, fx, cat, "End Color", typeof(Vector4), () => quad.EndColor, v => quad.EndColor = (Vector4)v!);
                    Add(list, fx, cat, "Velocity Min", typeof(Vector3),
                        () => quad.InitialVelocityMin, v => quad.InitialVelocityMin = (Vector3)v!);
                    Add(list, fx, cat, "Velocity Max", typeof(Vector3),
                        () => quad.InitialVelocityMax, v => quad.InitialVelocityMax = (Vector3)v!);
                    Add(list, fx, cat, "Collide With Scene", typeof(bool),
                        () => quad.CollideWithScene, v => quad.CollideWithScene = v is bool b && b);
                    Add(list, fx, cat, "Collision Response", typeof(ParticleCollisionResponse),
                        () => quad.CollisionResponse, v =>
                        {
                            if (v is ParticleCollisionResponse mode) quad.CollisionResponse = mode;
                            else if (v != null) quad.CollisionResponse = (ParticleCollisionResponse)Convert.ToInt32(v);
                        });
                    Add(list, fx, cat, "Collision Friction", typeof(float),
                        () => quad.CollisionFriction, v => quad.CollisionFriction = Math.Clamp(ToFloat(v), 0f, 1f), (0f, 1f));
                    Add(list, fx, cat, "Collision Restitution", typeof(float),
                        () => quad.CollisionRestitution, v => quad.CollisionRestitution = Math.Clamp(ToFloat(v), 0f, 1f), (0f, 1f));
                    Add(list, fx, cat, "Collision Radius", typeof(float),
                        () => quad.CollisionRadius, v => quad.CollisionRadius = Math.Max(0.001f, ToFloat(v)), (0.001f, 2f));
                    break;

                case StreakParticleEmitter ribbon:
                    Add(list, fx, cat, "Gravity Scale", typeof(float),
                        () => emitter.GravityScale,
                        v => emitter.GravityScale = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    // RibbonWidth maps to SizeLifeAccDt.x; avoid a duplicate "Size" that gets overwritten.
                    Add(list, fx, cat, "Particle Image", typeof(string),
                        () => ribbon.TexturePath,
                        v =>
                        {
                            string path = v?.ToString() ?? ParticleTextureGpu.DefaultPath;
                            if (string.IsNullOrWhiteSpace(path))
                                path = ParticleTextureGpu.DefaultPath;
                            ribbon.SetParticleImage(path);
                        });
                    Add(list, fx, cat, "Tip Driven", typeof(bool),
                        () => ribbon.TipDriven, v => ribbon.TipDriven = v is bool b && b);
                    Add(list, fx, cat, "Start Color", typeof(Vector4), () => ribbon.StartColor, v => ribbon.StartColor = (Vector4)v!);
                    Add(list, fx, cat, "End Color", typeof(Vector4), () => ribbon.EndColor, v => ribbon.EndColor = (Vector4)v!);
                    Add(list, fx, cat, "Ribbon Width", typeof(float),
                        () => ribbon.RibbonWidth, v =>
                        {
                            ribbon.RibbonWidth = Math.Max(0.001f, ToFloat(v));
                            ribbon.Size = ribbon.RibbonWidth;
                        }, (0.001f, 5f));
                    Add(list, fx, cat, "Node Spacing", typeof(float),
                        () => ribbon.NodeSpacing, v => ribbon.NodeSpacing = Math.Max(0.001f, ToFloat(v)), (0.001f, 2f));
                    if (ribbon.TipDriven)
                    {
                        Add(list, fx, cat, "Max Trail Length", typeof(float),
                            () => ribbon.MaxTrailLength,
                            v => ribbon.MaxTrailLength = Math.Max(0.05f, ToFloat(v)), (0.05f, 8f));
                    }
                    Add(list, fx, cat, "Stiffness", typeof(float),
                        () => ribbon.Stiffness, v => ribbon.Stiffness = Math.Clamp(ToFloat(v), 0f, 1f), (0f, 1f));
                    if (!ribbon.TipDriven)
                    {
                        Add(list, fx, cat, "Trail Drag", typeof(float),
                            () => ribbon.TrailDrag, v => ribbon.TrailDrag = Math.Max(0f, ToFloat(v)), (0f, 20f));
                        Add(list, fx, cat, "Initial Velocity", typeof(Vector3), () => ribbon.InitialVelocity, v => ribbon.InitialVelocity = (Vector3)v!);
                        Add(list, fx, cat, "Velocity Variance", typeof(float),
                            () => ribbon.VelocityVariance, v => ribbon.VelocityVariance = Math.Max(0f, ToFloat(v)), (0f, 20f));
                    }
                    break;

                case LightningParticleEmitter bolt:
                    Add(list, fx, cat, "Gravity Scale", typeof(float),
                        () => emitter.GravityScale,
                        v => emitter.GravityScale = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    Add(list, fx, cat, "Size", typeof(float),
                        () => emitter.Size, v => emitter.Size = Math.Max(0.001f, ToFloat(v)), (0.001f, 10f));
                    Add(list, fx, cat, "Core Color", typeof(Vector4), () => bolt.CoreColor, v => bolt.CoreColor = (Vector4)v!);
                    Add(list, fx, cat, "Glow Color", typeof(Vector4), () => bolt.GlowColor, v => bolt.GlowColor = (Vector4)v!);
                    Add(list, fx, cat, "Branch Count", typeof(int),
                        () => (int)bolt.BranchCount,
                        v => bolt.BranchCount = (uint)Math.Max(1, ToInt(v)), (1f, 16f));
                    Add(list, fx, cat, "Branch Grow", typeof(float),
                        () => bolt.BranchGrowDuration, v => bolt.BranchGrowDuration = Math.Max(0.01f, ToFloat(v)), (0.01f, 2f));
                    Add(list, fx, cat, "Hold Duration", typeof(float),
                        () => bolt.HoldDuration, v => bolt.HoldDuration = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    Add(list, fx, cat, "Fade Out", typeof(float),
                        () => bolt.FadeOutDuration, v => bolt.FadeOutDuration = Math.Max(0.05f, ToFloat(v)), (0.05f, 3f));
                    Add(list, fx, cat, "Displacement", typeof(float),
                        () => bolt.DisplacementScale, v => bolt.DisplacementScale = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    Add(list, fx, cat, "Chaos", typeof(float),
                        () => bolt.Chaos, v => bolt.Chaos = Math.Max(0f, ToFloat(v)), (0f, 30f));
                    Add(list, fx, cat, "Segment Length", typeof(float),
                        () => bolt.SegmentLength, v => bolt.SegmentLength = Math.Max(0.01f, ToFloat(v)), (0.01f, 2f));
                    Add(list, fx, cat, "Target Offset", typeof(Vector3), () => bolt.TargetOffset, v => bolt.TargetOffset = (Vector3)v!);
                    Add(list, fx, cat, "Direction Spread", typeof(float),
                        () => bolt.DirectionSpreadDegrees, v => bolt.DirectionSpreadDegrees = Math.Clamp(ToFloat(v), 0f, 179f), (0f, 179f));
                    Add(list, fx, cat, "Ripple Reach", typeof(float),
                        () => bolt.RippleFollowReach, v => bolt.RippleFollowReach = Math.Max(0f, ToFloat(v)), (0f, 10f));
                    break;

                case ForceFieldParticleEmitter field:
                    Add(list, fx, cat, "Shield Mesh", typeof(string),
                        () => field.MeshPath,
                        v => field.SetShieldMesh(v as string ?? ""));
                    Add(list, fx, cat, "Radius", typeof(float),
                        () => field.Radius, v =>
                        {
                            field.Radius = Math.Max(0.05f, ToFloat(v));
                        }, (0.05f, 50f));
                    Add(list, fx, cat, "Shell Color", typeof(Vector4), () => field.ShellColor, v => field.ShellColor = (Vector4)v!);
                    Add(list, fx, cat, "Ripple Color", typeof(Vector4), () => field.RippleColor, v => field.RippleColor = (Vector4)v!);
                    Add(list, fx, cat, "Hex Size", typeof(float),
                        () => field.HexSize, v => field.HexSize = Math.Clamp(ToFloat(v), 0.08f, 1.5f), (0.08f, 1.5f));
                    Add(list, fx, cat, "Hex Line Width", typeof(float),
                        () => field.LineWidth, v => field.LineWidth = Math.Clamp(ToFloat(v), 0.02f, 0.45f), (0.02f, 0.45f));
                    Add(list, fx, cat, "Shield Speed", typeof(float),
                        () => field.RippleSpeed, v => field.RippleSpeed = Math.Max(0f, ToFloat(v)), (0f, 12f));
                    Add(list, fx, cat, "Ripple Width", typeof(float),
                        () => field.RippleWidth, v => field.RippleWidth = Math.Clamp(ToFloat(v), 0.02f, 1f), (0.02f, 1f));
                    Add(list, fx, cat, "Impact Intensity", typeof(float),
                        () => field.ImpactIntensity, v => field.ImpactIntensity = Math.Clamp(ToFloat(v), 0f, 2f), (0f, 2f));
                    Add(list, fx, cat, "Idle Shell", typeof(bool),
                        () => field.IdleShell, v => field.IdleShell = v is bool b && b);
                    Add(list, fx, cat, "Internal Hex Strength", typeof(float),
                        () => field.InternalHexStrength, v => field.InternalHexStrength = Math.Clamp(ToFloat(v), 0f, 1f), (0f, 1f));
                    Add(list, fx, cat, "Internal Hex Color", typeof(Vector3), () => field.InternalHexColor, v => field.InternalHexColor = (Vector3)v!);
                    break;

                case AfterburnerParticleEmitter ab:
                    // Primary craft-fit control: scales tip + length with nozzle so silhouette holds.
                    Add(list, fx, cat, "Nozzle Size", typeof(float),
                        () => ab.NozzleSize,
                        v => ab.SetNozzleSize(ToFloat(v), scalePlume: true),
                        (0.01f, 20f));
                    Add(list, fx, cat, "Tip Radius", typeof(float),
                        () => ab.EndRadius, v => ab.EndRadius = Math.Max(0.01f, ToFloat(v)), (0.01f, 8f));
                    Add(list, fx, cat, "Length", typeof(float),
                        () => ab.Length, v => ab.Length = Math.Max(0f, ToFloat(v)), (0f, 40f));
                    Add(list, fx, cat, "Core Color", typeof(Vector4), () => ab.CoreColor, v => ab.CoreColor = (Vector4)v!);
                    Add(list, fx, cat, "Glow Color", typeof(Vector4), () => ab.GlowColor, v => ab.GlowColor = (Vector4)v!);
                    Add(list, fx, cat, "Diamond Count", typeof(float),
                        () => ab.DiamondCount, v => ab.DiamondCount = Math.Clamp(ToFloat(v), 0f, 16f), (0f, 16f));
                    Add(list, fx, cat, "Diamond Width", typeof(float),
                        () => ab.DiamondSpacing, v => ab.DiamondSpacing = Math.Clamp(ToFloat(v), 0.02f, 0.25f), (0.02f, 0.25f));
                    Add(list, fx, cat, "Diamond Brightness", typeof(float),
                        () => ab.DiamondBrightness, v => ab.DiamondBrightness = Math.Max(0f, ToFloat(v)), (0f, 4f));
                    Add(list, fx, cat, "Flicker Speed", typeof(float),
                        () => ab.FlickerSpeed, v => ab.FlickerSpeed = Math.Max(0f, ToFloat(v)), (0f, 60f));
                    Add(list, fx, cat, "Opacity", typeof(float),
                        () => ab.Opacity, v => ab.Opacity = Math.Clamp(ToFloat(v), 0f, 1f), (0f, 1f));
                    Add(list, fx, cat, "Emissive Strength", typeof(float),
                        () => ab.EmissiveStrength, v => ab.EmissiveStrength = Math.Clamp(ToFloat(v), 0f, 4f), (0f, 4f));
                    Add(list, fx, cat, "Soft Depth Fade", typeof(float),
                        () => ab.SoftDepthFade, v => ab.SoftDepthFade = Math.Max(0f, ToFloat(v)), (0f, 5f));
                    Add(list, fx, cat, "Blend Mode", typeof(ParticleBlendMode),
                        () => ab.BlendMode, v =>
                        {
                            if (v is ParticleBlendMode mode) ab.BlendMode = mode;
                            else if (v != null) ab.BlendMode = (ParticleBlendMode)Convert.ToInt32(v);
                        });
                    Add(list, fx, cat, "Enable Tip Ribbon", typeof(bool),
                        () => ab.EnableRibbon, v => ab.EnableRibbon = v is bool b && b);
                    Add(list, fx, cat, "Ribbon Width", typeof(float),
                        () => ab.RibbonWidth, v => ab.RibbonWidth = Math.Max(0.002f, ToFloat(v)), (0.002f, 2f));
                    Add(list, fx, cat, "Ribbon Spacing", typeof(float),
                        () => ab.RibbonNodeSpacing, v => ab.RibbonNodeSpacing = Math.Clamp(ToFloat(v), 0.01f, 0.5f), (0.01f, 0.5f));
                    Add(list, fx, cat, "Ribbon Lifetime", typeof(float),
                        () => ab.RibbonLifetime, v => ab.RibbonLifetime = Math.Max(0.08f, ToFloat(v)), (0.08f, 4f));
                    Add(list, fx, cat, "Ribbon Max Length", typeof(float),
                        () => ab.RibbonMaxTrailLength,
                        v => ab.RibbonMaxTrailLength = Math.Max(0.05f, ToFloat(v)), (0.05f, 8f));
                    Add(list, fx, cat, "Ribbon Start Color", typeof(Vector4),
                        () => ab.RibbonStartColor, v => ab.RibbonStartColor = (Vector4)v!);
                    Add(list, fx, cat, "Ribbon End Color", typeof(Vector4),
                        () => ab.RibbonEndColor, v => ab.RibbonEndColor = (Vector4)v!);
                    break;
            }
        }

        // Properties UI may box ints from sliders as float — never unbox with a hard cast.
        private static int ToInt(object? v) => v == null ? 0 : Convert.ToInt32(Convert.ToSingle(v));
        private static float ToFloat(object? v) => v == null ? 0f : Convert.ToSingle(v);

        /// <summary>
        /// Scene editor OnInit Stops FX when not Playing; cinematic Stop does the same.
        /// Property edits must re-arm Constant/Timed emitters or SpawnRate changes are invisible
        /// (registry skips <c>!IsActive</c>). Eye-toggle works because it calls PlayOnce.
        /// </summary>
        private static void ArmEmitterForSceneEdit(ParticleEffectInstance fx, GpuParticleEmitter emitter)
        {
            if (emitter.SpawnMode == ParticleSpawnMode3D.Burst)
                return;

            emitter.IsActive = true;
            if (!fx.IsPlaying)
                fx.PlayOnce();
        }

        private static void Add(
            List<CustomProperty> list,
            ParticleEffectInstance fx,
            string category,
            string name,
            Type type,
            Func<object?> getter,
            Action<object?> setter,
            (float min, float max)? range = null)
        {
            list.Add(new CustomProperty
            {
                Category = category,
                Name = name,
                PropertyType = type,
                Getter = getter,
                Setter = v =>
                {
                    setter(v);
                    if (fx.Parent is ParticleFXNode host)
                        host.CaptureSceneFxOverrides();
                    AfterPropertyChanged?.Invoke();
                },
                Range = range
            });
        }
    }
}
