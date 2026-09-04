using System;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// One-shot Particle FX key: when the playhead crosses this time, the referenced
    /// scene <see cref="ParticleFXNode"/> (or layer) plays once via <c>Begin</c>/<c>PlayOnce</c>.
    /// </summary>
    public class CineParticleOneShotKeyframe : CineKeyframe<string>
    {
        private string _nodeName = "";
        private string _hostStableId = "";
        private int _layerIndex = -1;

        public CineParticleOneShotKeyframe()
        {
            Name = "FX One-Shot";
            Easing = EasingType.Step;
        }

        public CineParticleOneShotKeyframe(float time, string nodeStableId, string nodeName,
            string hostStableId = "", int layerIndex = -1)
            : base(time, nodeStableId ?? "", EasingType.Step)
        {
            NodeName = nodeName ?? "";
            HostStableId = hostStableId ?? "";
            LayerIndex = layerIndex;
            Name = string.IsNullOrWhiteSpace(NodeName) ? "FX One-Shot" : "FX: " + NodeName;
        }

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("StableId of the ParticleFXNode or ParticleEffectInstance to Begin.")]
        public string NodeStableId
        {
            get => Value ?? "";
            set => Value = value ?? "";
        }

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Scene node Name used when StableId is empty or unresolved.")]
        public string NodeName
        {
            get => _nodeName;
            set => _nodeName = value ?? "";
        }

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("StableId of the parent ParticleFXNode when targeting a layer.")]
        public string HostStableId
        {
            get => _hostStableId;
            set => _hostStableId = value ?? "";
        }

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Layer index under the host ParticleFXNode (-1 = whole host / standalone).")]
        public int LayerIndex
        {
            get => _layerIndex;
            set => _layerIndex = value;
        }
    }

    /// <summary>
    /// Edge-fired one-shot Particle FX track. Drop ParticleFXNode instances from the Scene Graph
    /// onto this track's timeline to add Begin keys. Does not animate params — use
    /// <see cref="CineParticleTrack"/> for that.
    /// </summary>
    public class CineParticleOneShotTrack : CineEventTrack
    {
        [JsonIgnore]
        private object? _lastContext;
        [JsonIgnore]
        private string? _lastScrubTargetKey;
        [JsonIgnore]
        private float _lastScrubAge = float.NaN;
        /// <summary>True after we've already stopped one-shot FX for a pre-key scrub region.</summary>
        [JsonIgnore]
        private bool _scrubClearedBeforeKeys;
        /// <summary>
        /// Cached emitter spawn poses per one-shot key. Crossing the same key again skips
        /// expensive skeletal dual-pose (the hitch when scrubbing over a key boundary).
        /// </summary>
        [JsonIgnore]
        private readonly Dictionary<string, List<(uint EmitterId, Matrix4 World, Vector3 Position, Quaternion Rotation)>> _scrubSpawnPoseCache = new();

        public CineParticleOneShotTrack()
        {
            Name = "Particle FX One-Shot Track";
            TrackColor = new Vector4(1.0f, 0.72f, 0.28f, 1.0f);
        }

        public override CineKeyframe<string> CreateKeyframe(float time, string value, EasingType easing = EasingType.Linear)
            => new CineParticleOneShotKeyframe(time, value, "") { Easing = EasingType.Step };

        public override void Apply(float time, object? context = null)
        {
            _lastContext = context;
            base.Apply(time, context);
        }

        protected override void FireKeyframe(CineKeyframe<string> kf, object? context)
        {
            bool offlineExport = context is CinePlaybackContext { OfflineExport: true }
                || GameManager.ActiveCinematicContext is CinePlaybackContext { OfflineExport: true };
            if (GameCine.SuppressOneShotEvents && !offlineExport)
                return;
            if (!GameCine.IsAnyPlaying && !offlineExport)
                return;

            var shot = kf as CineParticleOneShotKeyframe
                ?? new CineParticleOneShotKeyframe(kf.Time, kf.Value, kf.Name ?? "");

            GraphNode? target = ResolveTarget(shot, context ?? _lastContext);
            if (target == null)
            {
                Console.WriteLine(
                    $"[CineParticleOneShotTrack] One-shot at {kf.Time:0.###}s: FX not found " +
                    $"(StableId='{shot.NodeStableId}', Name='{shot.NodeName}').");
                return;
            }

            BeginTarget(target);
        }

        /// <summary>
        /// Preview one-shots while dragging the playhead: find the latest key at or before
        /// <paramref name="cineTime"/> and seek that FX to (cineTime - key.Time).
        /// <paramref name="applySceneAtTime"/> should pose skeletal / 3D node tracks so the
        /// FX node's world matrix matches the one-shot key time before seek (particles then
        /// stay at that spawn origin when the scene is restored to <paramref name="cineTime"/>).
        /// </summary>
        public void ScrubPreview(float cineTime, object? context = null, Action<float>? applySceneAtTime = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0)
                return;

            _lastContext = context ?? _lastContext;
            cineTime = Math.Max(0f, cineTime);

            // Latest key at or before the playhead wins (same as Hold semantics).
            CineParticleOneShotKeyframe? active = null;
            foreach (var kf in Keyframes)
            {
                if (kf.Time > cineTime + 1e-4f)
                    break;
                active = kf as CineParticleOneShotKeyframe
                    ?? new CineParticleOneShotKeyframe(kf.Time, kf.Value, kf.Name ?? "");
            }

            if (active == null)
            {
                // Playhead is before every one-shot key — stop once, not every mouse move.
                // Use scrub-stop (unpin only) — RetireParticles scans rain and hitching hard.
                if (!_scrubClearedBeforeKeys)
                {
                    foreach (var kf in Keyframes)
                    {
                        var shot = kf as CineParticleOneShotKeyframe
                            ?? new CineParticleOneShotKeyframe(kf.Time, kf.Value, kf.Name ?? "");
                        GraphNode? other = ResolveTarget(shot, context ?? _lastContext);
                        if (other != null)
                            StopTargetForScrub(other);
                    }
                    _scrubClearedBeforeKeys = true;
                }

                _lastScrubTargetKey = null;
                _lastScrubAge = float.NaN;
                return;
            }

            _scrubClearedBeforeKeys = false;

            // Stop every targeted FX that is not the active scrub key (scrubbing past / before).
            // Only when the active target changes — not every scrub tick.
            string targetKey =
                $"{active.NodeStableId}|{active.HostStableId}|{active.LayerIndex}|{active.NodeName}|{active.Time:0.###}";
            bool targetChanged = !string.Equals(targetKey, _lastScrubTargetKey, StringComparison.Ordinal);
            if (targetChanged)
            {
                foreach (var kf in Keyframes)
                {
                    var shot = kf as CineParticleOneShotKeyframe
                        ?? new CineParticleOneShotKeyframe(kf.Time, kf.Value, kf.Name ?? "");
                    if (string.Equals(shot.NodeStableId, active.NodeStableId, StringComparison.Ordinal)
                        && string.Equals(shot.HostStableId, active.HostStableId, StringComparison.Ordinal)
                        && shot.LayerIndex == active.LayerIndex
                        && string.Equals(shot.NodeName, active.NodeName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    GraphNode? other = ResolveTarget(shot, context ?? _lastContext);
                    if (other != null)
                        StopTargetForScrub(other);
                }
            }

            GraphNode? target = ResolveTarget(active, context ?? _lastContext);
            if (target == null)
                return;

            float age = Math.Max(0f, cineTime - active.Time);

            // Per-frame scrub needs fine age steps; skeletal dual-pose only on cold key enter.
            const float ageEpsilon = 1f / 120f;
            bool ageUnchanged = !float.IsNaN(_lastScrubAge) && Math.Abs(age - _lastScrubAge) < ageEpsilon;
            if (!targetChanged && ageUnchanged)
                return;

            _lastScrubTargetKey = targetKey;
            _lastScrubAge = age;

            if (targetChanged)
            {
                // Re-entering a key whose spawn pose is cached: no skeletal work.
                if (TryApplyCachedSpawnPose(targetKey, target))
                {
                    SimulateTarget(target, age);
                }
                else if (age <= 0.08f)
                {
                    // Crossing the key boundary: playhead ≈ key time, so the live node
                    // pose is already correct — freeze it without dual skeletal Apply.
                    target.UpdateWorldTransform(
                        target.Parent is GraphNode parentNear ? parentNear.WorldMatrix : Matrix4.Identity);
                    ClearScrubSpawnFreeze(target);
                    SimulateTarget(target, age);
                    StoreCachedSpawnPose(targetKey, target);
                }
                else
                {
                    // Deep seek into the FX (playhead far past the key): need the true
                    // key-time spawn origin, then restore the playhead pose.
                    applySceneAtTime?.Invoke(active.Time);
                    target.UpdateWorldTransform(
                        target.Parent is GraphNode parentFar ? parentFar.WorldMatrix : Matrix4.Identity);
                    ClearScrubSpawnFreeze(target);
                    SimulateTarget(target, age);
                    StoreCachedSpawnPose(targetKey, target);
                    applySceneAtTime?.Invoke(cineTime);
                }
            }
            else
            {
                SimulateTarget(target, age);
            }
        }

        private bool TryApplyCachedSpawnPose(string targetKey, GraphNode target)
        {
            if (!_scrubSpawnPoseCache.TryGetValue(targetKey, out var poses) || poses.Count == 0)
                return false;

            if (target is ParticleFXNode pfx)
            {
                bool any = false;
                foreach (var fx in pfx.Effects)
                    any |= fx.ApplyScrubSpawnPoses(poses);
                return any;
            }

            if (target is ParticleEffectInstance fxInst)
                return fxInst.ApplyScrubSpawnPoses(poses);

            return false;
        }

        private void StoreCachedSpawnPose(string targetKey, GraphNode target)
        {
            var poses = new List<(uint EmitterId, Matrix4 World, Vector3 Position, Quaternion Rotation)>(16);
            if (target is ParticleFXNode pfx)
            {
                foreach (var fx in pfx.Effects)
                    fx.CaptureScrubSpawnPoses(poses);
            }
            else if (target is ParticleEffectInstance fxInst)
            {
                fxInst.CaptureScrubSpawnPoses(poses);
            }

            if (poses.Count > 0)
                _scrubSpawnPoseCache[targetKey] = poses;
        }

        private static void ClearScrubSpawnFreeze(GraphNode target)
        {
            if (target is ParticleFXNode pfx)
            {
                foreach (var fx in pfx.Effects)
                    fx.ClearScrubSpawnFreeze();
            }
            else if (target is ParticleEffectInstance fx)
            {
                fx.ClearScrubSpawnFreeze();
            }
        }

        private static void BeginTarget(GraphNode target)
        {
            if (target is ParticleFXNode pfx)
                pfx.Begin();
            else if (target is ParticleEffectInstance fx)
                fx.PlayOnce();
        }

        private static void SimulateTarget(GraphNode target, float ageSeconds)
        {
            if (target is ParticleFXNode pfx)
                pfx.SimulateTo(ageSeconds);
            else if (target is ParticleEffectInstance fx)
                fx.SimulateTo(ageSeconds);
        }

        /// <summary>Scrub leave/switch — unpin overlay only; keep cached spawn freeze.</summary>
        private static void StopTargetForScrub(GraphNode target)
        {
            if (target is ParticleFXNode pfx)
            {
                foreach (var fx in pfx.Effects)
                    fx.StopScrubPreview();
                pfx.Stop();
            }
            else if (target is ParticleEffectInstance fx)
            {
                fx.StopScrubPreview();
            }
        }

        private static void StopTarget(GraphNode target)
        {
            if (target is ParticleFXNode pfx)
            {
                foreach (var fx in pfx.Effects)
                    fx.StopAndClear();
                pfx.Stop();
            }
            else if (target is ParticleEffectInstance fx)
            {
                fx.StopAndClear();
            }
        }

        /// <summary>Add a one-shot Begin key for a scene particle FX node at <paramref name="time"/>.</summary>
        public CineParticleOneShotKeyframe? TryAddOneShot(float time, GraphNode node)
        {
            if (!IsParticleCinematicTarget(node))
                return null;

            time = Math.Max(0f, time);
            node.EnsureStableId();

            string hostId = "";
            int layerIndex = -1;
            string stableId = node.StableId ?? "";
            string name = node.Name ?? "";

            if (node is ParticleEffectInstance fx && !fx.IsGraphRoot && fx.Parent is ParticleFXNode host)
            {
                host.EnsureStableId();
                hostId = host.StableId ?? "";
                layerIndex = host.IndexOfEffect(fx);
                if (string.IsNullOrWhiteSpace(stableId))
                    stableId = fx.StableId ?? "";
            }
            else if (node is ParticleFXNode pfx)
            {
                hostId = pfx.StableId ?? "";
                layerIndex = -1;
            }

            var kf = new CineParticleOneShotKeyframe(time, stableId, name, hostId, layerIndex);
            Keyframes.Add(kf);
            SortKeyframes();
            return kf;
        }

        public static bool IsParticleCinematicTarget(GraphNode node) =>
            node is ParticleFXNode || (node is ParticleEffectInstance fx && !fx.IsGraphRoot);

        public static CineParticleOneShotTrack CreateWithOneShot(GraphNode node, float time)
        {
            var track = new CineParticleOneShotTrack();
            track.TryAddOneShot(time, node);
            if (node != null && !string.IsNullOrWhiteSpace(node.Name))
                track.Name = "FX One-Shot: " + node.Name;
            return track;
        }

        private static GraphNode? ResolveTarget(CineParticleOneShotKeyframe shot, object? context)
        {
            GameGraph? graph = null;
            if (context is CinePlaybackContext playback)
                graph = playback.Graph;
            graph ??= CurrentScene.Graph;
            if (graph == null)
                return null;

            GraphNode? found = null;

            if (!string.IsNullOrWhiteSpace(shot.HostStableId))
            {
                ParticleFXNode? host = null;
                foreach (var root in graph.Roots)
                {
                    host = FindParticleFxHostByStableId(root, shot.HostStableId);
                    if (host != null) break;
                }

                if (host != null)
                {
                    if (shot.LayerIndex >= 0 && shot.LayerIndex < host.Effects.Count)
                        found = host.Effects[shot.LayerIndex];
                    else if (shot.LayerIndex < 0)
                        found = host;
                    else if (!string.IsNullOrWhiteSpace(shot.NodeName))
                    {
                        foreach (var layer in host.Effects)
                        {
                            if (string.Equals(layer.Name, shot.NodeName, StringComparison.OrdinalIgnoreCase))
                            {
                                found = layer;
                                break;
                            }
                        }
                    }
                }
            }

            if (found == null && !string.IsNullOrWhiteSpace(shot.NodeStableId))
            {
                foreach (var root in graph.Roots)
                {
                    found = FindByStableId(root, shot.NodeStableId);
                    if (found != null) break;
                }
            }

            if (found == null && !string.IsNullOrWhiteSpace(shot.NodeName))
            {
                foreach (var root in graph.Roots)
                {
                    found = FindParticleByName(root, shot.NodeName);
                    if (found != null) break;
                }
            }

            return found;
        }

        private static ParticleFXNode? FindParticleFxHostByStableId(GraphNode node, string stableId)
        {
            if (node is ParticleFXNode pfx &&
                string.Equals(pfx.StableId, stableId, StringComparison.Ordinal))
                return pfx;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindParticleFxHostByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static GraphNode? FindByStableId(GraphNode node, string stableId)
        {
            if (IsParticleMatch(node) &&
                string.Equals(node.StableId, stableId, StringComparison.Ordinal))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static GraphNode? FindParticleByName(GraphNode node, string name)
        {
            if (IsParticleMatch(node) &&
                string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindParticleByName(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static bool IsParticleMatch(GraphNode node) =>
            node is ParticleFXNode || (node is ParticleEffectInstance fx && !fx.IsGraphRoot);
    }
}
