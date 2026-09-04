using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Duration block on a <see cref="CineSkeletalAnimTrack"/> that plays a skeletal clip
    /// while the playhead is inside <c>[Time, Time + Duration)</c>.
    /// </summary>
    public class CineSkeletalAnimKeyframe : CineKeyframe
    {
        private float _time;
        private float _duration = 1f;
        private float _playbackSpeed = 1f;
        private string _animationPath = "";
        private string _animationName = "";
        private AnimationPlaybackMode _playbackMode = AnimationPlaybackMode.Once;
        private EasingType _easing = EasingType.Step;

        public CineSkeletalAnimKeyframe()
        {
            Name = "Skeletal Anim";
        }

        public CineSkeletalAnimKeyframe(
            float time,
            string animationPath,
            string animationName,
            float duration,
            AnimationPlaybackMode mode = AnimationPlaybackMode.Once,
            float playbackSpeed = 1f)
        {
            Name = string.IsNullOrWhiteSpace(animationName) ? "Skeletal Anim" : animationName;
            Time = time;
            AnimationPath = animationPath ?? "";
            AnimationName = animationName ?? "";
            Duration = duration;
            PlaybackMode = mode;
            PlaybackSpeed = playbackSpeed;
        }

        [ShowInEditor]
        [Category("Timeline")]
        [Description("Start time of this animation block on the cinematic timeline.")]
        public override float Time
        {
            get => _time;
            set => _time = Math.Max(0f, value);
        }

        [Browsable(false)]
        public override EasingType Easing
        {
            get => _easing;
            set => _easing = value;
        }

        [ShowInEditor]
        [Category("Animation")]
        [Description("FBX (or cooked) path that supplies the clip. Leave empty to use a clip already on the animator by name.")]
        public string AnimationPath
        {
            get => _animationPath;
            set => _animationPath = value ?? "";
        }

        [ShowInEditor]
        [Category("Animation")]
        [Description("Clip name on the AnimatorComponent (defaults to the FBX file name).")]
        public string AnimationName
        {
            get => _animationName;
            set => _animationName = value ?? "";
        }

        [ShowInEditor]
        [Category("Animation")]
        [Description("How long this block lasts on the timeline (seconds). Loop wraps the clip for this whole duration — drag the block edges to stretch it.")]
        public float Duration
        {
            get => _duration;
            set => _duration = Math.Max(0.01f, value);
        }

        [ShowInEditor]
        [Category("Animation")]
        [Description("Once = play through once (hold last frame until block ends). Loop = repeat the clip for the whole block duration.")]
        public AnimationPlaybackMode PlaybackMode
        {
            get => _playbackMode;
            set
            {
                var prev = _playbackMode;
                _playbackMode = value;
                if (value == AnimationPlaybackMode.Loop && prev != AnimationPlaybackMode.Loop)
                    EnsureLoopBlockDuration();
            }
        }

        [ShowInEditor]
        [Category("Animation")]
        [Range(0.01f, 4f)]
        [Description("Playback speed multiplier for this clip.")]
        public float PlaybackSpeed
        {
            get => _playbackSpeed;
            set => _playbackSpeed = Math.Clamp(value, 0.01f, 4f);
        }

        [Browsable(false)]
        [JsonIgnore]
        public float EndTime => Time + Duration;

        public bool ContainsTime(float time)
            => time >= Time && time < EndTime;

        /// <summary>Clip-local time in seconds for a cinematic playhead time.</summary>
        public float LocalTimeSeconds(float cineTime)
            => Math.Max(0f, (cineTime - Time) * PlaybackSpeed);

        /// <summary>
        /// When switching to Loop with a one-cycle block, stretch Duration so the
        /// timeline block covers multiple cycles and stays edge-resizable.
        /// </summary>
        public void EnsureLoopBlockDuration()
        {
            if (_playbackMode != AnimationPlaybackMode.Loop) return;
            float clipLen = CineSkeletalAnimTrack.ResolveClipDurationSeconds(AnimationPath, AnimationName);
            if (clipLen < 0.01f) clipLen = Math.Max(0.01f, _duration);
            if (_duration <= clipLen * 1.25f)
                _duration = Math.Max(clipLen * 8f, 8f);
        }
    }

    /// <summary>
    /// Cinematic track that drives <see cref="AnimatorComponent"/> clip playback on a scene skeletal mesh.
    /// Transform is handled separately by <see cref="Cine3DNodeTrack"/>.
    /// </summary>
    public class CineSkeletalAnimTrack : CineTrackBase, IJsonOnDeserialized
    {
        private GraphNode? _cachedNode;
        private string? _cachedStableId;
        private string? _cachedName;

        private string _baselineAnim = "";
        private float _baselineTime;
        private bool _baselinePlaying;
        private AnimationPlaybackMode _baselineMode;
        private bool _hasBaseline;

        private readonly List<(BlendSpaceComponent Comp, bool WasEnabled)> _blendSpaceSnapshot = new();
        private bool _driving;
        private CineSkeletalAnimKeyframe? _activeKeyframe;

        public List<CineSkeletalAnimKeyframe> Keyframes { get; set; } = new();

        [ShowInEditor]
        [Category("Skeletal")]
        [Description("StableId of the GraphNode that owns AnimatorComponent (preferred when Names collide).")]
        public string NodeStableId { get; set; } = "";

        [ShowInEditor]
        [Category("Skeletal")]
        [Description("Scene node Name used when StableId is empty or unresolved.")]
        public string NodeName { get; set; } = "";

        public CineSkeletalAnimTrack()
        {
            Name = "Skeletal Anim Track";
            TrackColor = new Vector4(0.3f, 0.85f, 0.55f, 1.0f);
        }

        public void OnDeserialized()
        {
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (kf.Duration < 0.01f) kf.Duration = 1f;
                if (kf.PlaybackSpeed < 0.01f) kf.PlaybackSpeed = 1f;
                if (string.IsNullOrWhiteSpace(kf.AnimationName) && !string.IsNullOrWhiteSpace(kf.AnimationPath))
                    kf.AnimationName = Path.GetFileNameWithoutExtension(kf.AnimationPath);
                // Loop + one-cycle Duration: stretch once so the block is editable and keeps looping.
                if (kf.PlaybackMode == AnimationPlaybackMode.Loop)
                    kf.EnsureLoopBlockDuration();
            }
            SortKeyframes();
        }

        public override int KeyframeCount => Keyframes.Count;

        public override float Duration
        {
            get
            {
                float max = 0f;
                foreach (var kf in Keyframes)
                {
                    if (kf == null) continue;
                    float end = kf.EndTime;
                    if (end > max) max = end;
                }
                return max;
            }
        }

        public override float GetLastKeyframeTime() => Duration;

        public override float GetKeyframeTime(int index) => Keyframes[index].Time;

        public override void SetKeyframeTime(int index, float newTime)
        {
            Keyframes[index].Time = newTime;
            SortKeyframes();
        }

        public override void RemoveKeyframe(int index)
        {
            if (index >= 0 && index < Keyframes.Count)
                Keyframes.RemoveAt(index);
        }

        public override void ClearKeyframes() => Keyframes.Clear();

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Math.Abs(Keyframes[i].Time - time) <= tolerance) return i;
            }
            return -1;
        }

        public override void SortKeyframes()
        {
            Keyframes.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            foreach (var kf in Keyframes)
                visitor(this, kf, kf.Time);
        }

        public CineSkeletalAnimKeyframe? FindActiveKeyframe(float time)
        {
            CineSkeletalAnimKeyframe? best = null;
            foreach (var kf in Keyframes)
            {
                if (kf == null || !kf.ContainsTime(time)) continue;
                if (best == null || kf.Time >= best.Time)
                    best = kf;
            }
            return best;
        }

        /// <summary>Earliest keyframe that starts at or after <paramref name="time"/>.</summary>
        public CineSkeletalAnimKeyframe? FindNextKeyframe(float time)
        {
            CineSkeletalAnimKeyframe? best = null;
            foreach (var kf in Keyframes)
            {
                if (kf == null || kf.Time < time) continue;
                if (best == null || kf.Time < best.Time)
                    best = kf;
            }
            return best;
        }

        /// <summary>Latest keyframe whose block ended at or before <paramref name="time"/>.</summary>
        public CineSkeletalAnimKeyframe? FindPreviousKeyframe(float time)
        {
            CineSkeletalAnimKeyframe? best = null;
            foreach (var kf in Keyframes)
            {
                if (kf == null || kf.EndTime > time) continue;
                if (best == null || kf.EndTime > best.EndTime)
                    best = kf;
            }
            return best;
        }

        public CineSkeletalAnimKeyframe AddClipKeyframe(
            float time,
            string animationPath,
            AnimationPlaybackMode mode = AnimationPlaybackMode.Once,
            float? durationOverride = null,
            float playbackSpeed = 1f)
        {
            string path = ResourceManager.NormalizePath(animationPath ?? "");
            string animName = Path.GetFileNameWithoutExtension(path);
            float duration = durationOverride ?? ResolveClipDurationSeconds(path, animName);
            if (duration < 0.01f) duration = 1f;

            var kf = new CineSkeletalAnimKeyframe(time, path, animName, duration, mode, playbackSpeed);
            Keyframes.Add(kf);
            SortKeyframes();
            return kf;
        }

        public override void OnPlaybackStart(object? context)
        {
            _activeKeyframe = null;
            _driving = false;
            InvalidateCache();
            CaptureBaseline(context);
            BeginCineDrive(context);
        }

        public override void OnPlaybackStop(object? context)
        {
            EndCineDrive(context);
            if (!GameCine.CommittingFinalState)
                RestoreBaseline(context);
            _hasBaseline = false;
            _activeKeyframe = null;
            InvalidateCache();
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted)
                return;

            var node = ResolveAnimatorNode(context);
            if (node == null) return;

            // Mesh-only FBX (no embedded clips) never gets an Animator in PostLoadSetup —
            // create one so external animation keyframes can drive the skeleton.
            var animator = EnsureAnimator(node);
            if (animator == null) return;

            if (!_hasBaseline)
                CaptureBaseline(context);

            BeginCineDrive(context);

            var kf = FindActiveKeyframe(time);
            float seekLocal = 0f;
            if (kf != null)
            {
                seekLocal = kf.LocalTimeSeconds(time);
            }
            else
            {
                // BeginCineDrive disables blend-space for the whole cine. Gaps before the first
                // clip (or between clips) must not fall through to bind pose / T-pose — hold the
                // upcoming first frame or the previous clip's last frame (pre-roll / post-roll).
                var next = FindNextKeyframe(time);
                if (next != null)
                {
                    kf = next;
                    seekLocal = 0f;
                }
                else
                {
                    var prev = FindPreviousKeyframe(time);
                    if (prev == null)
                    {
                        if (_activeKeyframe != null)
                        {
                            animator.Stop();
                            _activeKeyframe = null;
                        }
                        return;
                    }

                    kf = prev;
                    float clipLen = Math.Max(0.01f, prev.Duration);
                    seekLocal = prev.PlaybackMode == AnimationPlaybackMode.Loop
                        ? clipLen
                        : Math.Max(0f, (prev.EndTime - prev.Time) * prev.PlaybackSpeed - 1e-3f);
                }
            }

            if (!EnsureClipReady(animator, kf))
                return;

            // Cine owns timing — do not let AnimatorComponent.OnUpdate advance.
            animator.IsPlaying = false;
            animator.PlaybackMode = kf.PlaybackMode;
            animator.CurrentAnimation = ResolveClipName(kf);
            animator.Seek(seekLocal);
            _activeKeyframe = kf;

            RefreshSkinning(node, context);
        }

        public override void Stop()
        {
            var node = _cachedNode ?? ResolveAnimatorNode(null);
            node?.GetComponent<AnimatorComponent>()?.Stop();
            _activeKeyframe = null;
        }

        /// <summary>
        /// Ensures an <see cref="AnimatorComponent"/> exists on a skeletal mesh root.
        /// Pure mesh assets (no embedded animations) are imported without one.
        /// </summary>
        private static AnimatorComponent? EnsureAnimator(GraphNode node)
        {
            var existing = node.GetComponent<AnimatorComponent>();
            if (existing != null)
                return existing;

            if (!HasSkeletalMeshInSubtree(node))
                return null;

            var animator = node.AddComponent<AnimatorComponent>();
            animator.IsPlaying = false;
            animator.CurrentAnimation = "";
            Console.WriteLine($"[CineSkeletalAnimTrack] Added AnimatorComponent to '{node.Name}' for cinematic clip playback.");
            return animator;
        }

        private static bool HasSkeletalMeshInSubtree(GraphNode node)
        {
            if (HasSkeletalMesh(node)) return true;
            foreach (var n in ModelImporter.GetAllNodes(node))
            {
                if (n != node && HasSkeletalMesh(n)) return true;
            }
            return false;
        }

        private static void RefreshSkinning(GraphNode node, object? context)
        {
            GameGraph? graph = node.Graph;
            if (graph == null && context is CinePlaybackContext playback)
                graph = playback.Graph;
            graph ??= CurrentScene.Graph;
            // Animator.Seek() only updates bone locals — force a full bone-matrix pass even when
            // the model root HasMoved is false (common for in-place skeletal clips).
            graph?.InvalidateTransformCache();
            graph?.UpdateAnimationMatrices();
        }

        public static CineSkeletalAnimTrack? TryCreateForGraphNode(GraphNode node)
        {
            var owner = FindAnimatorOwner(node);
            if (owner == null) return null;
            EnsureAnimator(owner);
            return CreateForNode(owner);
        }

        public static bool IsSkeletalCinematicTarget(GraphNode node)
            => FindAnimatorOwner(node) != null;

        public static CineSkeletalAnimTrack CreateForNode(GraphNode animatorOwner)
        {
            animatorOwner.EnsureStableId();
            return new CineSkeletalAnimTrack
            {
                NodeStableId = animatorOwner.StableId ?? "",
                NodeName = animatorOwner.Name ?? "",
                Name = "Skeletal: " + (string.IsNullOrWhiteSpace(animatorOwner.Name) ? "Mesh" : animatorOwner.Name)
            };
        }

        /// <summary>
        /// Prefer the <see cref="SkeletalMeshComponent.ModelRoot"/> (skinned mesh renders from that).
        /// Falls back to Animator owner, then any skeletal mesh node.
        /// </summary>
        public static GraphNode? FindAnimatorOwner(GraphNode node)
        {
            var modelRoot = FindModelRoot(node);
            if (modelRoot != null)
                return modelRoot;

            if (node.GetComponent<AnimatorComponent>() != null)
                return node;

            foreach (var n in ModelImporter.GetAllNodes(node))
            {
                if (n != node && n.GetComponent<AnimatorComponent>() != null)
                    return n;
            }

            if (HasSkeletalMesh(node))
                return node;

            foreach (var n in ModelImporter.GetAllNodes(node))
            {
                if (n != node && HasSkeletalMesh(n))
                    return n;
            }

            return null;
        }

        /// <summary>
        /// Returns the import ModelRoot for any skeletal mesh under <paramref name="node"/>
        /// (self or descendants). Skinned drawing uses this transform.
        /// </summary>
        public static GraphNode? FindModelRoot(GraphNode node)
        {
            foreach (var n in ModelImporter.GetAllNodes(node))
            {
                foreach (var comp in n.Components)
                {
                    if (comp is SkeletalMeshComponent sk && sk.ModelRoot != null)
                        return sk.ModelRoot;
                }
            }

            // Climb parents in case a mesh child was dropped but ModelRoot is an ancestor.
            for (GraphNode? p = node; p != null; p = p.Parent as GraphNode)
            {
                foreach (var comp in p.Components)
                {
                    if (comp is SkeletalMeshComponent sk && sk.ModelRoot != null)
                        return sk.ModelRoot;
                }
            }

            return null;
        }

        /// <summary>Node used for <see cref="Cine3DNodeTrack"/> when pairing with skeletal anim.</summary>
        public static GraphNode ResolveTransformTarget(GraphNode dropped)
            => FindAnimatorOwner(dropped) ?? dropped;

        private static bool HasSkeletalMesh(GraphNode node)
        {
            foreach (var comp in node.Components)
            {
                if (comp is SkeletalMeshComponent) return true;
            }
            return false;
        }

        private static readonly Dictionary<string, float> _clipDurationCache = new(StringComparer.OrdinalIgnoreCase);

        public static float ResolveClipDurationSeconds(string animationPath, string? preferredName = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(animationPath))
                    return 1f;

                string path = ResourceManager.NormalizePath(animationPath);
                string cacheKey = path + "\0" + (preferredName ?? "");
                if (_clipDurationCache.TryGetValue(cacheKey, out float cached))
                    return cached;

                var (clip, _) = ModelImporter.LoadAnimationSource(path, preferredClipName: preferredName);
                float secs = 1f;
                if (clip != null && clip.TicksPerSecond > 0.0001f)
                {
                    secs = clip.Duration / clip.TicksPerSecond;
                    if (secs < 0.01f) secs = 1f;
                }
                _clipDurationCache[cacheKey] = secs;
                return secs;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineSkeletalAnimTrack] ResolveClipDuration failed: {ex.Message}");
                return 1f;
            }
        }

        private bool EnsureClipReady(AnimatorComponent animator, CineSkeletalAnimKeyframe kf)
        {
            string clipName = ResolveClipName(kf);
            if (string.IsNullOrEmpty(clipName))
                return false;

            var existing = animator.FindClip(clipName);
            // Prefer (re)loading from AnimationPath so external idle/walk FBXs always win
            // over an empty or unrelated embedded clip that happens to share the file name.
            bool needsLoad = !string.IsNullOrWhiteSpace(kf.AnimationPath)
                && (existing == null || existing.Channels.Count == 0);

            if (!needsLoad && existing != null)
                return existing.Channels.Count > 0;

            if (string.IsNullOrWhiteSpace(kf.AnimationPath))
            {
                if (existing != null && existing.Channels.Count > 0)
                    return true;
                Console.WriteLine($"[CineSkeletalAnimTrack] No AnimationPath and clip '{clipName}' missing on animator.");
                return false;
            }

            try
            {
                string path = ResourceManager.NormalizePath(kf.AnimationPath);
                var (rawClip, _) = ModelImporter.LoadAnimationSource(path, preferredClipName: clipName);
                rawClip.Name = clipName;

                var skeleton = FindSkeleton(animator.Owner);
                var clip = skeleton != null
                    ? AnimationBlender.RemapClipToSkeleton(rawClip, skeleton)
                    : rawClip;
                clip.Name = clipName;

                if (clip.Channels.Count == 0)
                {
                    Console.WriteLine(
                        $"[CineSkeletalAnimTrack] Clip '{clipName}' from '{path}' remapped to 0 bones — check skeleton match.");
                    return false;
                }

                animator.UpsertClip(clip);
                Console.WriteLine(
                    $"[CineSkeletalAnimTrack] Loaded '{clipName}' ({clip.Channels.Count} bones) onto '{animator.Owner?.Name}'.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineSkeletalAnimTrack] Failed to load clip '{kf.AnimationPath}': {ex.Message}");
                return false;
            }
        }

        private static string ResolveClipName(CineSkeletalAnimKeyframe kf)
        {
            if (!string.IsNullOrWhiteSpace(kf.AnimationName))
                return kf.AnimationName;
            if (!string.IsNullOrWhiteSpace(kf.AnimationPath))
                return Path.GetFileNameWithoutExtension(kf.AnimationPath);
            return "";
        }

        private static Skeleton? FindSkeleton(GraphNode? root)
        {
            if (root == null) return null;
            foreach (var n in ModelImporter.GetAllNodes(root))
            {
                var sk = n.GetComponent<SkeletalMeshComponent>()?.Skeleton;
                if (sk != null) return sk;
            }
            return null;
        }

        private void CaptureBaseline(object? context)
        {
            _blendSpaceSnapshot.Clear();
            var node = ResolveAnimatorNode(context);
            if (node != null)
                EnsureAnimator(node);
            var animator = node?.GetComponent<AnimatorComponent>();
            if (animator != null)
            {
                _baselineAnim = animator.CurrentAnimation ?? "";
                _baselineTime = animator.CurrentTime;
                _baselinePlaying = animator.IsPlaying;
                _baselineMode = animator.PlaybackMode;
                _hasBaseline = true;
            }
            else
            {
                _hasBaseline = false;
            }

            // Snapshot blend spaces on animator owner and ancestors (GameNode hosts the component).
            for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
            {
                var bs = n.GetComponent<BlendSpaceComponent>();
                if (bs != null)
                    _blendSpaceSnapshot.Add((bs, bs.IsEnabled));
            }
        }

        private void RestoreBaseline(object? context)
        {
            var node = ResolveAnimatorNode(context);
            var animator = node?.GetComponent<AnimatorComponent>();
            if (animator != null && _hasBaseline)
            {
                animator.CurrentAnimation = _baselineAnim;
                animator.CurrentTime = _baselineTime;
                animator.PlaybackMode = _baselineMode;
                animator.IsPlaying = _baselinePlaying;
                if (!string.IsNullOrEmpty(_baselineAnim))
                    animator.SamplePose();
            }

            foreach (var (comp, wasEnabled) in _blendSpaceSnapshot)
                comp.IsEnabled = wasEnabled;
            _blendSpaceSnapshot.Clear();
            _driving = false;
        }

        private void BeginCineDrive(object? context)
        {
            if (_driving) return;
            _driving = true;

            // Disable blend-space so it does not fight cine clip posing.
            foreach (var (comp, _) in _blendSpaceSnapshot)
                comp.IsEnabled = false;

            // If we captured late (scrub without Play), still disable any live blend spaces.
            if (_blendSpaceSnapshot.Count == 0)
            {
                var node = ResolveAnimatorNode(context);
                for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
                {
                    var bs = n.GetComponent<BlendSpaceComponent>();
                    if (bs == null) continue;
                    _blendSpaceSnapshot.Add((bs, bs.IsEnabled));
                    bs.IsEnabled = false;
                }
            }
        }

        private void EndCineDrive(object? context)
        {
            Stop();
            _driving = false;
        }

        private void InvalidateCache()
        {
            _cachedNode = null;
            _cachedStableId = null;
            _cachedName = null;
        }

        private GraphNode? ResolveAnimatorNode(object? context)
        {
            if (_cachedNode != null &&
                string.Equals(_cachedStableId, NodeStableId, StringComparison.Ordinal) &&
                string.Equals(_cachedName, NodeName, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedNode;
            }

            GameGraph? graph = null;
            if (context is CinePlaybackContext playback)
                graph = playback.Graph;
            graph ??= CurrentScene.Graph;

            GraphNode? found = null;
            if (graph != null)
            {
                if (!string.IsNullOrWhiteSpace(NodeStableId))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindByStableId(root, NodeStableId);
                        if (found != null) break;
                    }
                }

                if (found == null && !string.IsNullOrWhiteSpace(NodeName))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindByName(root, NodeName);
                        if (found != null) break;
                    }
                }
            }

            if (found == null && !string.IsNullOrWhiteSpace(NodeName))
                found = CurrentScene.FindNodeByName(NodeName);

            // If the bound node is a wrapper, prefer the animator owner under it.
            if (found != null)
                found = FindAnimatorOwner(found) ?? found;

            _cachedNode = found;
            _cachedStableId = NodeStableId;
            _cachedName = NodeName;
            return found;
        }

        private static GraphNode? FindByStableId(GraphNode node, string stableId)
        {
            if (string.Equals(node.StableId, stableId, StringComparison.Ordinal))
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

        private static GraphNode? FindByName(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindByName(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }
    }
}
