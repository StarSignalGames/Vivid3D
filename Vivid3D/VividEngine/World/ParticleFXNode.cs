using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using Vivid3D.UI;

namespace Vivid3D.World
{
    /// <summary>
    /// Scene node that hosts a 3D particle FX document (<c>*.particlefx.json</c>).
    /// This node's transform is the FX origin (position, rotation, scale).
    /// Call <see cref="Begin"/> from scripts to start; <see cref="Stop"/> stops FX and
    /// clears the node play flag. Scene start respects each layer's
    /// <see cref="ParticleFxSceneBeginMode"/>.
    /// </summary>
    public class ParticleFXNode : GameNode
    {
        private string _fxAssetPath = "";
        private string _sceneFxOverrides = "";
        private string _pendingLegacyAfterburnerLengths = "";
        private readonly List<ParticleEffectInstance> _effects = new();
        private ParticleSystemManager? _particles;
        private bool _loaded;
        /// <summary>
        /// Set when <see cref="Begin"/> is invoked during the current Play sweep.
        /// Wait-mode <see cref="OnInit"/> must not <see cref="Stop"/> after a script on an
        /// earlier sibling has already started this node (root order is not guaranteed).
        /// </summary>
        private bool _begunThisPlay;
        private bool _visibilitySuspended;
        private bool _applyingOverrides;

        /// <summary>
        /// Pipe-separated scene overrides for layer display names (asset layers are
        /// recreated on load and would otherwise always show the template name).
        /// Empty entries keep the name from the FX asset.
        /// </summary>
        [Browsable(false)]
        public string LayerDisplayNames { get; set; } = "";

        /// <summary>
        /// JSON snapshot of per-layer emitter parameters authored on this placed node.
        /// Survives Play (asset reload) and scene save/load. Empty = use the FX asset as-is.
        /// </summary>
        [Browsable(false)]
        public string SceneFxOverrides
        {
            get => _sceneFxOverrides;
            set
            {
                string next = value ?? "";
                if (string.Equals(_sceneFxOverrides, next, StringComparison.Ordinal))
                    return;
                _sceneFxOverrides = next;
                if (_loaded && !_applyingOverrides)
                    ApplySceneFxOverrides();
            }
        }

        /// <summary>
        /// Legacy Length-only overrides from older scenes. Applied once after asset load when
        /// <see cref="SceneFxOverrides"/> is empty, then promoted into full FX overrides.
        /// Getter always null so it is not re-saved.
        /// </summary>
        [Browsable(false)]
        public string? LayerAfterburnerLengths
        {
            get => null;
            set
            {
                _pendingLegacyAfterburnerLengths = value ?? "";
                if (_loaded)
                    ApplyLegacyAfterburnerLengths();
            }
        }

        public ParticleFXNode()
        {
            Name = "Particle FX";
        }

        /// <summary>Project-relative or absolute path to a <c>*.particlefx.json</c> document.</summary>
        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Path to the .particlefx.json asset this node plays.")]
        public string FxAssetPath
        {
            get => _fxAssetPath;
            set
            {
                string next = value ?? "";
                if (string.Equals(_fxAssetPath, next, StringComparison.OrdinalIgnoreCase))
                    return;
                // Only drop overrides when the user swaps to a different asset.
                // First assign (scene deserialize / initial bind) must keep SceneFxOverrides.
                bool replacingExistingAsset = !string.IsNullOrWhiteSpace(_fxAssetPath);
                _fxAssetPath = next;
                if (replacingExistingAsset)
                    _sceneFxOverrides = "";
                _loaded = false;
                ReloadFromAsset();
            }
        }

        /// <summary>Live FX instances owned by this node (not separately serialized).</summary>
        [Browsable(false)]
        public IReadOnlyList<ParticleEffectInstance> Effects => _effects;

        /// <summary>
        /// When true, destroy this node after a begun one-shot finishes (used by
        /// <see cref="CurrentScene.PlayFX"/> so transient explosions leave no empty roots).
        /// </summary>
        [Browsable(false)]
        public bool AutoDestroyWhenFinished { get; set; }

        /// <summary>True if this path is a 3D particle FX document.</summary>
        public static bool IsParticleFxPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            return path.EndsWith(ParticleFxDocumentSerializer.FileExtension, StringComparison.OrdinalIgnoreCase);
        }

        public static string SuggestNodeName(string assetPath)
        {
            string name = Path.GetFileName(assetPath) ?? "Particle FX";
            if (name.EndsWith(".particlefx.json", StringComparison.OrdinalIgnoreCase))
                name = name[..^".particlefx.json".Length];
            else
                name = Path.GetFileNameWithoutExtension(name);
            return string.IsNullOrWhiteSpace(name) ? "Particle FX" : name;
        }

        /// <summary>Start (or restart) playback for every hosted FX layer.</summary>
        public void Begin()
        {
            EnsureReady();
            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            _begunThisPlay = true;
            bool renderable = IsEffectivelyRenderable();
            if (LogBegin)
            {
                Console.WriteLine($"[ParticleFXNode] Begin '{Name}': asset='{_fxAssetPath}' effects={_effects.Count} " +
                    $"particleSystem={(_particles != null ? "bound" : "NULL")} renderable={renderable} " +
                    $"worldPos={WorldPosition}");
            }
            if (!renderable)
                return;
            foreach (var fx in _effects)
            {
                if (_particles != null)
                    fx.Register(_particles);
                fx.PlayOnce(_particles);
            }
        }

        /// <summary>Print one line each time <see cref="Begin"/> runs (diagnostics for scripted FX).</summary>
        public static bool LogBegin { get; set; } = false;

        private float _diagTimer;
        private uint _diagLastSteps;
        private ulong _diagLastSpawned;
        private int _updateTicks;

        /// <summary>One status line per second while emitting: GPU alive count + every emitter's state (diagnostics).</summary>
        private void LogEmitterStatus(float dt)
        {
            _updateTicks++;
            if (!LogBegin || !IsEmitting || !Name.EndsWith("_L", StringComparison.Ordinal))
                return;
            _diagTimer += dt;
            if (_diagTimer < 1f)
                return;
            _diagTimer = 0f;
            DumpStatus();
        }

        /// <summary>Print this FX's live state now (diagnostics; scripts may call it on their own timer).</summary>
        public void DumpStatus()
        {
            string gpu = "no particle system";
            if (_particles != null)
            {
                uint steps = _particles.DiagSimSteps;
                ulong spawned = _particles.DiagSpawnTotal;
                gpu += $" spawnedTotal={spawned} (+{spawned - _diagLastSpawned} since last)";
                _diagLastSpawned = spawned;
                gpu = $"registered={_particles.RegisteredEmitterCount} enabled={_particles.Enabled} " +
                      $"capacity={_particles.DiagCapacity} lastStepDt={_particles.DiagLastStepDelta:F4}s " +
                      $"simSteps={steps} (+{steps - _diagLastSteps} since last)";
                _diagLastSteps = steps;
                if (_particles.TryGetCounters(out var c))
                    gpu += $" aliveQuads={c.AliveQuadCount} prevAliveQuads={c.PrevAliveQuadCount}";
                else
                    gpu += " counters=unavailable";
            }

            Console.WriteLine($"[ParticleFXNode] '{Name}' status: {gpu} | nodeUpdateTicks={_updateTicks} " +
                $"visible={IsEffectivelyRenderable()} updateEnabled={IsEffectivelyUpdateEnabled(this)} suspended={_visibilitySuspended}");
            foreach (var fx in _effects)
            {
                foreach (var e in fx.Emitters)
                {
                    string tex = "";
                    if (e is QuadParticleEmitter q)
                        tex = $" tex='{q.TexturePath}' {q.Texture?.Width}x{q.Texture?.Height} loading={q.Texture?.IsLoading} gpuIdx={q.GpuTextureIndex}";
                    Console.WriteLine($"    {e.GetType().Name} '{e.DisplayName}' active={e.IsActive} rate={e.SpawnRate} size={e.Size} " +
                        $"life={e.Lifetime} pos={e.Position}{tex}");
                }
            }
        }

        /// <summary>
        /// Uniform scale of every hosted FX (positions, velocities, spawn radius and sprite sizes). Lets an FX authored
        /// at editor scale be used on a large object. Runtime setting; 1 = as authored.
        /// </summary>
        [Browsable(false)]
        public float FxScale
        {
            get => _fxScale;
            set
            {
                _fxScale = MathF.Max(0.0001f, value);
                ApplyFxScale();
            }
        }

        private float _fxScale = 1f;

        private void ApplyFxScale()
        {
            foreach (var fx in _effects)
            {
                fx.LocalScale = new Vector3(_fxScale);
                fx.SyncGpuEmitters();
            }
        }

        private bool _ignoreParentScale;

        /// <summary>
        /// Measure this FX in world units: ignore the scale inherited from parent nodes (e.g. an engine exhaust under
        /// a model scaled 600x). Off by default. Runtime setting; set it from a script before the FX first begins.
        /// </summary>
        [Browsable(false)]
        public bool IgnoreParentScale
        {
            get => _ignoreParentScale;
            set
            {
                _ignoreParentScale = value;
                ApplyIgnoreParentScale();
            }
        }

        private void ApplyIgnoreParentScale()
        {
            foreach (var fx in _effects)
            {
                fx.IgnoreWorldScale = _ignoreParentScale;
                fx.SyncGpuEmitters();
            }
        }

        /// <summary>
        /// Aim every billboard layer's emission along a WORLD-space direction (e.g. exhaust opposite a ship's nose),
        /// whatever this node's own rotation is. Each layer keeps its authored speed (its SpeedMultiplier scales the
        /// unit direction) and gets a box spread of <paramref name="spread"/> (0 = a laser-straight jet, ~0.2 = a
        /// narrow cone). Call every frame while the direction changes.
        /// </summary>
        public void SetEmissionDirection(Vector3 worldDirection, float spread)
        {
            if (worldDirection.LengthSquared < 1e-10f)
                return;
            worldDirection.Normalize();
            Vector3 box = new Vector3(MathF.Max(0f, spread));
            foreach (var fx in _effects)
            {
                foreach (var e in fx.Emitters)
                {
                    if (e is not QuadParticleEmitter q)
                        continue;
                    // Velocities are authored in emitter-local space and rotated by the emitter's world transform at
                    // spawn, so convert the wanted world direction back into that local space.
                    Matrix4 world = q.WorldTransform;
                    if (MathF.Abs(world.Determinant) < 1e-12f)
                        continue;
                    Vector3 local = Vector3.TransformVector(worldDirection, Matrix4.Invert(world));
                    if (local.LengthSquared < 1e-12f)
                        continue;
                    local.Normalize();
                    q.InitialVelocityMin = local - box;
                    q.InitialVelocityMax = local + box;
                }
            }
        }

        /// <summary>True while any hosted layer is spawning (between <see cref="Begin"/> and <see cref="StopEmitting"/>).</summary>
        [Browsable(false)]
        public bool IsEmitting
        {
            get
            {
                foreach (var fx in _effects)
                {
                    if (fx.IsPlaying)
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Stop spawning new particles but let the ones already in flight live out their lifetime (an engine
        /// throttling down, not a switch-off). Unlike <see cref="Stop"/> it leaves the node's play flag alone, so
        /// <see cref="Begin"/> can restart it any time. No-op when nothing is emitting.
        /// </summary>
        public void StopEmitting()
        {
            _begunThisPlay = false;
            foreach (var fx in _effects)
            {
                if (fx.IsPlaying)
                    fx.Stop();
            }
        }

        /// <summary>
        /// Seek every hosted layer to <paramref name="ageSeconds"/> after Begin.
        /// Used by cinematic timeline scrubbing of one-shot FX keys.
        /// </summary>
        public void SeekPlayback(float ageSeconds) => SimulateTo(ageSeconds);

        /// <summary>
        /// Reconstruct every hosted layer from scratch and accelerate to
        /// <paramref name="ageSeconds"/> (deterministic cinematic scrub).
        /// </summary>
        public void SimulateTo(float ageSeconds)
        {
            EnsureReady();
            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            _begunThisPlay = true;
            if (!IsEffectivelyRenderable())
                return;
            foreach (var fx in _effects)
            {
                if (_particles != null)
                    fx.Register(_particles);
                fx.SimulateTo(ageSeconds, _particles);
            }
        }

        /// <summary>
        /// Stop playback and unregister GPU emitters (e.g. when a host node is destroyed mid-flight).
        /// </summary>
        public void Shutdown()
        {
            _begunThisPlay = false;
            foreach (var fx in _effects)
            {
                fx.Stop();
                if (_particles != null)
                    fx.Unregister(_particles);
            }
        }

        /// <summary>
        /// Stop FX playback. Also ends this node's GraphNode play flag (same as scene Stop).
        /// </summary>
        public override void Stop()
        {
            _begunThisPlay = false;
            foreach (var fx in _effects)
                fx.Stop();
            base.Stop();
        }

        /// <summary>Bind to the active GPU particle system (call from SceneView / game on spawn).</summary>
        public void BindParticleSystem(ParticleSystemManager? particles)
        {
            if (_particles != null)
            {
                foreach (var fx in _effects)
                    fx.Unregister(_particles);
            }

            _particles = particles;
            if (_particles == null)
                return;

            // Keep inspector edits across Play: snapshot live layers (if any), reload asset,
            // then reapply SceneFxOverrides (from capture or from scene deserialize).
            if (_effects.Count > 0)
                CaptureSceneFxOverrides();
            _loaded = false;
            ReloadFromAsset();
            SyncVisibilityFromSceneGraph(immediate: true);
        }

        /// <summary>Clear per-Play bookkeeping before the graph's Play/OnInit sweep.</summary>
        public void PrepareForScenePlay()
        {
            _begunThisPlay = false;
        }

        /// <summary>
        /// Bind every <see cref="ParticleFXNode"/> in <paramref name="graph"/> to the GPU particle system.
        /// Must run after Bake (so the raster particle system exists) and before <see cref="GameGraph.Play"/>.
        /// </summary>
        public static void BindAllInGraph(GameGraph? graph, ParticleSystemManager? particles)
        {
            if (graph == null) return;

            void Walk(GraphNode node)
            {
                if (node is ParticleFXNode pfx)
                {
                    pfx.PrepareForScenePlay();
                    pfx.BindParticleSystem(particles);
                }
                foreach (var child in node.GraphChildren.ToList())
                    Walk(child);
            }

            foreach (var root in graph.Roots.ToList())
                Walk(root);
        }

        /// <summary>
        /// Register existing GPU emitters onto another particle system without reloading assets.
        /// Used by cinematic video export, which rasterizes on an isolated RT/manager.
        /// </summary>
        public static void RegisterAllEmittersInGraph(GameGraph? graph, ParticleSystemManager? particles)
        {
            if (graph == null || particles == null)
                return;

            void Walk(GraphNode node)
            {
                if (!GraphNode.IsEffectivelyVisible(node))
                    return;

                if (node is ParticleFXNode pfx)
                {
                    foreach (var fx in pfx._effects)
                    {
                        if (GraphNode.IsEffectivelyVisible(fx))
                            fx.Register(particles);
                    }
                }
                else if (node is ParticleEffectInstance fx)
                {
                    fx.Register(particles);
                }

                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in graph.Roots)
                Walk(root);
        }

        /// <summary>Advance CPU FX playback (loops / one-shots) without a full graph Update.</summary>
        public static void TickAllPlaybackInGraph(GameGraph? graph, float dt, ParticleSystemManager? particles)
        {
            if (graph == null || dt <= 0f)
                return;

            void Walk(GraphNode node)
            {
                // Skip inactive / hidden subtrees — no CPU or GPU FX work.
                if (!GraphNode.IsEffectivelyVisible(node))
                    return;

                if (node is ParticleFXNode pfx)
                {
                    foreach (var fx in pfx.Effects)
                    {
                        if (fx.IsPlaying && GraphNode.IsEffectivelyVisible(fx))
                            fx.TickPlayback(dt, particles ?? pfx._particles);
                    }
                }
                else if (node is ParticleEffectInstance fx &&
                         fx.IsPlaying &&
                         node.Parent is not ParticleFXNode)
                {
                    fx.TickPlayback(dt, particles);
                }

                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in graph.Roots.ToList())
                Walk(root);
        }

        /// <summary>
        /// Stop and unregister every Particle FX node (and standalone FX instances) in the graph.
        /// Call before <see cref="GameGraph.Roots"/> is cleared so GPU emitters do not keep firing.
        /// </summary>
        public static void UnbindAllInGraph(GameGraph? graph)
        {
            if (graph == null) return;

            void Walk(GraphNode node)
            {
                if (node is ParticleFXNode pfx)
                {
                    pfx.Shutdown();
                    pfx.BindParticleSystem(null);
                }
                else if (node is ParticleEffectInstance fx)
                {
                    fx.DetachFromParticleSystem();
                }

                foreach (var child in node.GraphChildren.ToList())
                    Walk(child);
            }

            foreach (var root in graph.Roots.ToList())
                Walk(root);
        }

        /// <summary>
        /// Push every visible FX node's current <see cref="GraphNode.WorldMatrix"/> into GPU
        /// spawn origins. Call immediately before particle compute so attachments parented
        /// under a moving craft/missile match the pose that was just baked to the mesh.
        /// Also force-hides FX under inactive/hidden ancestors so GPU particles cannot linger.
        /// </summary>
        public static void SyncAllGpuEmittersInGraph(GameGraph? graph)
        {
            if (graph == null) return;

            void Walk(GraphNode node)
            {
                if (node is ParticleFXNode pfx)
                {
                    if (!pfx.IsEffectivelyRenderable())
                        pfx.SyncVisibilityFromSceneGraph(immediate: true);
                    else
                        pfx.SyncAttachedGpuEmitters();
                }
                else if (node is ParticleEffectInstance fx)
                {
                    if (!GraphNode.IsEffectivelyVisible(fx))
                        fx.ApplySceneGraphVisibility(null, effectivelyVisible: false);
                    else
                        fx.SyncGpuEmitters();
                }

                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in graph.Roots)
                Walk(root);
        }

        /// <summary>Copy this node's live world transform into registered GPU emitters.</summary>
        public void SyncAttachedGpuEmitters()
        {
            if (_visibilitySuspended || !IsEffectivelyRenderable())
                return;
            foreach (var fx in _effects)
            {
                if (GraphNode.IsEffectivelyVisible(fx))
                    fx.SyncGpuEmitters();
            }
        }

        /// <summary>
        /// Scene-graph eye / active toggle entry point — apply visibility immediately.
        /// When <paramref name="root"/> (or its ancestors) are off, every Particle FX under
        /// that subtree is force-suspended so parent toggles hide child FX the same as
        /// toggling the FX node itself.
        /// </summary>
        public static void NotifyVisibilityChanged(GraphNode root)
        {
            // If the toggled node is effectively off, the whole subtree must drop GPU FX.
            // Do not rely on each child's cached IsEffectivelyVisible alone.
            bool rootBranchLive = GraphNode.IsEffectivelyVisible(root);

            void Walk(GraphNode n)
            {
                if (n is ParticleFXNode pfx)
                {
                    if (!rootBranchLive)
                        pfx.ForceSuspendGpu();
                    else
                        pfx.SyncVisibilityFromSceneGraph(immediate: true);
                }
                else if (n is ParticleEffectInstance fx)
                {
                    if (!rootBranchLive)
                        fx.ApplySceneGraphVisibility(null, effectivelyVisible: false, forceGpuClear: true);
                    else
                        fx.ApplySceneGraphVisibility(null, GraphNode.IsEffectivelyVisible(fx));
                }

                foreach (var child in n.GraphChildren)
                    Walk(child);
            }

            Walk(root);
        }

        /// <summary>Stop + retire + unregister hosted FX layers (parent / self deactivated).</summary>
        public void ForceSuspendGpu()
        {
            _visibilitySuspended = true;
            var mgr = ResolveParticleManager();
            var seen = new HashSet<ParticleEffectInstance>();
            foreach (var fx in _effects)
            {
                seen.Add(fx);
                fx.ApplySceneGraphVisibility(mgr, effectivelyVisible: false, forceGpuClear: true);
            }

            // Sweep graph children too — covers _effects desync after reload / overrides.
            foreach (var child in GraphChildren)
            {
                if (child is ParticleEffectInstance fx && seen.Add(fx))
                    fx.ApplySceneGraphVisibility(mgr, effectivelyVisible: false, forceGpuClear: true);
            }
        }

        public override void OnInit()
        {
            base.OnInit();
            EnsureReady();

            if (!IsEffectivelyRenderable())
            {
                SyncVisibilityFromSceneGraph(immediate: true);
                return;
            }

            // Each authored FX layer keeps its own Scene Begin Mode.
            foreach (var fx in _effects)
            {
                if (fx.SceneBeginMode == ParticleFxSceneBeginMode.Wait)
                {
                    if (!_begunThisPlay)
                        fx.Stop();
                    continue;
                }

                if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                    fx.PlayOnce(_particles);
                else
                    fx.BeginEditorConstantPreview(_particles);
            }
        }

        public override void Update(float dt)
        {
            // Visibility must run even when UpdateEnabled is false on an ancestor that still
            // reaches us via NotifyVisibilityChanged — but if we are ticked, keep in sync.
            SyncVisibilityFromSceneGraph(immediate: false);

            // Inactive / hidden (self or ancestor): no child ticks, no GPU sync / playback.
            if (!IsEffectivelyRenderable() || !IsEffectivelyUpdateEnabled(this))
                return;

            base.Update(dt);

            if (_visibilitySuspended)
                return;

            LogEmitterStatus(dt);

            bool editorPreview = ProjectInfo.CurrentRunMode != RunMode.Playing
                && ProjectInfo.CurrentRunMode != RunMode.Paused;

            foreach (var fx in _effects)
            {
                if (!GraphNode.IsEffectivelyVisible(fx))
                    continue;
                if (editorPreview)
                    fx.BeginEditorConstantPreview(_particles);
                fx.SyncGpuEmitters();
                if (fx.IsPlaying)
                    fx.TickPlayback(dt, _particles);
            }

            if (AutoDestroyWhenFinished && _begunThisPlay && _effects.Count > 0)
            {
                bool anyPlaying = false;
                foreach (var fx in _effects)
                {
                    if (fx.IsPlaying)
                    {
                        anyPlaying = true;
                        break;
                    }
                }
                if (!anyPlaying)
                {
                    // Weapon / impact one-shots: recycle into PlayFX pool (keep loaded layers).
                    if (CurrentScene.TryRecyclePlayFx(this))
                        return;
                    ClearEffects();
                    CurrentScene.Destroy(this);
                }
            }
        }

        /// <summary>True when spawned via <see cref="CurrentScene.PlayFX"/> and eligible for pooling.</summary>
        internal bool IsPlayFxPooled { get; set; }

        /// <summary>Park for PlayFX reuse: unregister GPU emitters, keep loaded FX layers.</summary>
        internal void ParkForPlayFxPool()
        {
            _begunThisPlay = false;
            Shutdown();
            IsActive = false;
            IsVisible = false;
        }

        /// <summary>Re-arm a pooled PlayFX node at a new world position without reloading the asset.</summary>
        internal void ReactivateFromPlayFxPool(Vector3 worldPosition, ParticleSystemManager? particles)
        {
            LocalPosition = worldPosition;
            IsActive = true;
            IsVisible = true;
            AutoDestroyWhenFinished = true;
            IsPlayFxPooled = true;
            if (!ReferenceEquals(_particles, particles))
            {
                BindParticleSystem(particles);
            }
            else
            {
                UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
                foreach (var fx in _effects)
                    fx.SyncGpuEmitters();
            }
        }

        protected override void OnWorldMatrixUpdated()
        {
            base.OnWorldMatrixUpdated();
            SyncAttachedGpuEmitters();
        }

        /// <summary>True when this node and all GraphNode ancestors are active + visible.</summary>
        public bool IsEffectivelyRenderable() => GraphNode.IsEffectivelyVisible(this);

        public void SyncVisibilityFromSceneGraph(bool immediate)
        {
            bool wantVisible = IsEffectivelyRenderable();
            var mgr = ResolveParticleManager();

            if (!wantVisible)
            {
                // Always re-apply hide: a prior suspend that failed to resolve the particle
                // manager (or missed Retire) must not early-out and leave GPU particles up.
                _visibilitySuspended = true;
                foreach (var fx in _effects)
                    fx.ApplySceneGraphVisibility(mgr, effectivelyVisible: false);
                return;
            }

            if (!_visibilitySuspended && !immediate)
                return;

            _visibilitySuspended = false;
            foreach (var fx in _effects)
            {
                bool layerVisible = GraphNode.IsEffectivelyVisible(fx);
                fx.ApplySceneGraphVisibility(mgr, layerVisible);
            }
        }

        private ParticleSystemManager? ResolveParticleManager()
        {
            if (_particles != null)
                return _particles;
            if (CurrentScene.ParticleSystem != null)
                return CurrentScene.ParticleSystem;

            // Match SceneView.TryGetParticleSystem — editor may wrap GameRendererRust.
            IGameRenderer? host = GameRenderer.Current;
            GameRenderer? legacy = GameRendererRust.ResolveLegacy(host) ?? host as GameRenderer;
            return legacy?.RasterManager?.ParticleSystem;
        }

        /// <summary>Build inspector properties for this placed FX (transform + all layers).</summary>
        public List<CustomProperty> BuildEditorProperties()
        {
            var list = new List<CustomProperty>
            {
                new CustomProperty
                {
                    Category = "Transform",
                    Name = "Name",
                    PropertyType = typeof(string),
                    Getter = () => Name ?? "",
                    Setter = v => Name = v?.ToString() ?? ""
                },
                new CustomProperty
                {
                    Category = "Transform",
                    Name = "Position",
                    PropertyType = typeof(Vector3),
                    Getter = () => LocalPosition,
                    Setter = v => { if (v is Vector3 p) LocalPosition = p; }
                },
                new CustomProperty
                {
                    Category = "Transform",
                    Name = "Rotation",
                    PropertyType = typeof(Vector3),
                    Getter = () => EulerRotation,
                    Setter = v => { if (v is Vector3 e) EulerRotation = e; }
                },
                new CustomProperty
                {
                    Category = "Transform",
                    Name = "Scale",
                    PropertyType = typeof(Vector3),
                    Getter = () => LocalScale,
                    Setter = v => { if (v is Vector3 s) LocalScale = s; }
                },
                new CustomProperty
                {
                    Category = "Particle FX",
                    Name = "FX Asset",
                    PropertyType = typeof(string),
                    Getter = () => FxAssetPath,
                    Setter = v => FxAssetPath = v?.ToString() ?? ""
                }
            };

            int layer = 0;
            foreach (var fx in _effects)
            {
                layer++;
                var built = ParticleFxPropertyBuilder.Build(fx);
                if (_effects.Count > 1)
                {
                    string prefix = string.IsNullOrWhiteSpace(fx.Name) ? $"Layer {layer}" : fx.Name;
                    foreach (var p in built)
                        p.Category = $"{prefix} / {p.Category}";
                }
                list.AddRange(built);
            }

            return list;
        }

        private void EnsureReady()
        {
            if (!_loaded)
                ReloadFromAsset();
        }

        /// <summary>Force reload of <see cref="FxAssetPath"/> (used after Clone/Duplicate).</summary>
        public void ReloadAsset()
        {
            _loaded = false;
            ReloadFromAsset();
        }

        private void ReloadFromAsset()
        {
            ClearEffects();
            _loaded = true;

            if (string.IsNullOrWhiteSpace(_fxAssetPath))
                return;

            try
            {
                var graph = ParticleFxDocumentSerializer.LoadFromFile(_fxAssetPath);
                if (graph == null)
                {
                    Console.WriteLine($"[ParticleFXNode] FX asset not found or invalid: {_fxAssetPath}");
                    return;
                }

                foreach (var fx in graph.Root.FxChildren.ToArray())
                {
                    fx.DetachFromParent();
                    fx.IsEditorTransient = true;
                    fx.IgnoreWorldScale = _ignoreParentScale;
                    if (MathF.Abs(_fxScale - 1f) > 1e-6f)
                        fx.LocalScale = new Vector3(_fxScale);
                    AddChild(fx, preserveWorldTransform: false);
                    fx.SyncGpuEmitters();
                    _effects.Add(fx);
                }

                // Placement overrides win over the freshly loaded asset (Play + scene load).
                if (!ApplySceneFxOverrides())
                    ApplyLayerDisplayNames();
                ApplyLegacyAfterburnerLengths();

                SyncVisibilityFromSceneGraph(immediate: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleFXNode] Reload error: {ex.Message}");
            }
        }

        /// <summary>Apply <see cref="LayerDisplayNames"/> overrides onto current FX layers.</summary>
        public void ApplyLayerDisplayNames()
        {
            if (string.IsNullOrEmpty(LayerDisplayNames) || _effects.Count == 0)
                return;

            string[] parts = LayerDisplayNames.Split('|');
            for (int i = 0; i < _effects.Count && i < parts.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(parts[i]))
                    _effects[i].Name = parts[i];
            }
        }

        /// <summary>Capture current layer names into <see cref="LayerDisplayNames"/> for scene save.</summary>
        public void CaptureLayerDisplayNames()
        {
            if (_effects.Count == 0)
            {
                LayerDisplayNames = "";
                return;
            }

            var parts = new string[_effects.Count];
            for (int i = 0; i < _effects.Count; i++)
                parts[i] = _effects[i].Name ?? "";
            LayerDisplayNames = string.Join("|", parts);
        }

        /// <summary>
        /// Snapshot every hosted FX layer's emitters + playback into <see cref="SceneFxOverrides"/>.
        /// Called on inspector edits and before Play reloads the asset.
        /// </summary>
        public void CaptureSceneFxOverrides()
        {
            if (_applyingOverrides)
                return;

            // Never wipe a deserialized snapshot just because layers are not loaded yet.
            if (_effects.Count == 0)
                return;

            var captured = new List<ParticleFxDocumentSerializer.ParticleFxNodeData>(_effects.Count);
            foreach (var fx in _effects)
                captured.Add(ParticleFxDocumentSerializer.CaptureEffect(fx));

            _sceneFxOverrides = ParticleFxDocumentSerializer.SerializeEffectOverrides(captured);
            CaptureLayerDisplayNames();
        }

        /// <summary>
        /// Replace loaded asset layers with <see cref="SceneFxOverrides"/> when present.
        /// Returns true when overrides were applied.
        /// </summary>
        public bool ApplySceneFxOverrides()
        {
            if (string.IsNullOrWhiteSpace(_sceneFxOverrides))
                return false;

            var overrides = ParticleFxDocumentSerializer.DeserializeEffectOverrides(_sceneFxOverrides);
            if (overrides == null || overrides.Count == 0)
                return false;

            _applyingOverrides = true;
            try
            {
                ClearEffects();
                foreach (var data in overrides)
                {
                    if (data == null)
                        continue;
                    var fx = ParticleFxDocumentSerializer.RebuildEffect(data);
                    fx.IsEditorTransient = true;
                    AddChild(fx, preserveWorldTransform: false);
                    fx.SyncGpuEmitters();
                    _effects.Add(fx);
                }

                ApplyLayerDisplayNames();
                SyncVisibilityFromSceneGraph(immediate: true);
                return _effects.Count > 0;
            }
            finally
            {
                _applyingOverrides = false;
            }
        }

        /// <summary>
        /// One-shot migration from older Length-only scene data into <see cref="SceneFxOverrides"/>.
        /// </summary>
        private void ApplyLegacyAfterburnerLengths()
        {
            if (string.IsNullOrWhiteSpace(_pendingLegacyAfterburnerLengths) || _effects.Count == 0)
                return;

            // Full overrides already own emitter state — do not clobber.
            if (!string.IsNullOrWhiteSpace(_sceneFxOverrides))
            {
                _pendingLegacyAfterburnerLengths = "";
                return;
            }

            string[] parts = _pendingLegacyAfterburnerLengths.Split('|');
            bool any = false;
            for (int i = 0; i < _effects.Count && i < parts.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(parts[i]))
                    continue;
                if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float length))
                    continue;

                length = Math.Max(0f, length);
                foreach (var emitter in _effects[i].Emitters)
                {
                    if (emitter is AfterburnerParticleEmitter ab)
                    {
                        ab.Length = length;
                        any = true;
                    }
                }
            }

            _pendingLegacyAfterburnerLengths = "";
            if (any)
                CaptureSceneFxOverrides();
        }

        /// <summary>Index of <paramref name="fx"/> in <see cref="Effects"/>, or -1.</summary>
        public int IndexOfEffect(ParticleEffectInstance fx)
        {
            for (int i = 0; i < _effects.Count; i++)
            {
                if (ReferenceEquals(_effects[i], fx))
                    return i;
            }
            return -1;
        }

        private void ClearEffects()
        {
            foreach (var fx in _effects.ToArray())
            {
                if (_particles != null)
                    fx.Unregister(_particles);
                fx.Stop();
                if (ReferenceEquals(fx.Parent, this))
                    RemoveChild(fx);
            }
            _effects.Clear();
        }
    }
}
