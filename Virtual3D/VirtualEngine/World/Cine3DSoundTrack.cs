using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Snapshot of a <see cref="SoundNode"/> at a cinematic keyframe:
    /// Volume / Pitch / Looping / MaxDistance, plus optional world position.
    /// </summary>
    public struct Cine3DSoundPose
    {
        [Category("3D Sound")] public Vector3 WorldPosition { get; set; }
        [Category("3D Sound")] public float Volume { get; set; }
        [Category("3D Sound")] public float Pitch { get; set; }
        [Category("3D Sound")] public bool Looping { get; set; }
        [Category("3D Sound")] public float MaxDistance { get; set; }

        public static Cine3DSoundPose FromNode(SoundNode node) => new Cine3DSoundPose
        {
            WorldPosition = node.WorldPosition,
            Volume = node.Volume,
            Pitch = node.Pitch,
            Looping = node.Looping,
            MaxDistance = node.MaxDistance
        };

        /// <param name="applyWorldPosition">
        /// When true, overwrite the node's transform from the keyframed world position.
        /// Leave false for sounds parented to moving nodes (e.g. engine on aircraft) so they
        /// keep following the hierarchy instead of staying pinned in world space.
        /// </param>
        public void ApplyTo(SoundNode node, bool applyWorldPosition = false)
        {
            if (applyWorldPosition)
                SetWorldPosition(node, WorldPosition);
            node.Volume = Volume;
            node.Pitch = Math.Max(0.01f, Pitch);
            node.Looping = Looping;
            node.MaxDistance = Math.Max(0.1f, MaxDistance);
            node.SyncSpatialPlayback();
        }

        /// <summary>Sets local transform so the node's world position matches <paramref name="worldPos"/>.</summary>
        public static void SetWorldPosition(SoundNode node, Vector3 worldPos)
        {
            Matrix4 parentWorld = node.Parent is GraphNode parent
                ? parent.WorldMatrix
                : Matrix4.Identity;
            Matrix4 invParent = Matrix4.Invert(parentWorld);
            Vector3 local = Vector3.TransformPosition(worldPos, invParent);
            node.LocalPosition = local;
            node.UpdateWorldTransform(parentWorld);
        }

        public static Cine3DSoundPose Lerp(Cine3DSoundPose a, Cine3DSoundPose b, float t, EasingType easing)
        {
            float e = Easing.Evaluate(easing, t);
            // Bools follow Hold/Step: keep previous until the segment end, then cut.
            bool looping = e >= 1f ? b.Looping : a.Looping;
            return new Cine3DSoundPose
            {
                WorldPosition = a.WorldPosition + (b.WorldPosition - a.WorldPosition) * e,
                Volume = a.Volume + (b.Volume - a.Volume) * e,
                Pitch = a.Pitch + (b.Pitch - a.Pitch) * e,
                Looping = looping,
                MaxDistance = a.MaxDistance + (b.MaxDistance - a.MaxDistance) * e
            };
        }
    }

    /// <summary>Inspector-friendly keyframe for <see cref="Cine3DSoundTrack"/>.</summary>
    public class Cine3DSoundKeyframe : CineKeyframe<Cine3DSoundPose>
    {
        public Cine3DSoundKeyframe() { }

        public Cine3DSoundKeyframe(float time, Cine3DSoundPose value, EasingType easing)
            : base(time, value, easing) { }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Description("World-space position (only applied when the track's Drive World Position is on). Leave Drive off for sounds parented to moving objects.")]
        public Vector3 WorldPosition
        {
            get => Value.WorldPosition;
            set { var v = Value; v.WorldPosition = value; Value = v; }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Range(0f, 4f)]
        public float Volume
        {
            get => Value.Volume;
            set { var v = Value; v.Volume = Math.Max(0f, value); Value = v; }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Range(0.01f, 4f)]
        public float Pitch
        {
            get => Value.Pitch;
            set { var v = Value; v.Pitch = Math.Max(0.01f, value); Value = v; }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Description("When true, the sound loops while this segment is active.")]
        public bool Looping
        {
            get => Value.Looping;
            set { var v = Value; v.Looping = value; Value = v; }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Range(1f, 500f)]
        [Description("Distance at which the sound is fully silent (linear falloff from the cinematic/active camera).")]
        public float MaxDistance
        {
            get => Value.MaxDistance;
            set { var v = Value; v.MaxDistance = Math.Max(0.1f, value); Value = v; }
        }
    }

    /// <summary>
    /// One cinematic track per <see cref="SoundNode"/>: animates volume, pitch, looping, and
    /// max distance. Optionally drives world position (off by default so child sounds follow
    /// their parent). Starts playback on cine play; honors <see cref="StopAtEndOfCine"/>.
    /// </summary>
    public class Cine3DSoundTrack : CineTrack<Cine3DSoundPose>
    {
        private SoundNode? _cachedNode;
        private string? _cachedStableId;
        private string? _cachedName;
        private Cine3DSoundPose _baseline;
        private bool _hasBaseline;
        private bool _begunByTrack;

        [ShowInEditor]
        [Category("3D Sound")]
        [Description("StableId of the SoundNode (preferred when Names collide).")]
        public string NodeStableId { get; set; } = "";

        [ShowInEditor]
        [Category("3D Sound")]
        [Description("Scene node Name used when StableId is empty or unresolved.")]
        public string NodeName { get; set; } = "";

        [ShowInEditor]
        [Category("3D Sound")]
        [Description("When enabled, stop this sound when the cinematic ends.")]
        public bool StopAtEndOfCine { get; set; } = true;

        /// <summary>
        /// When false (default), keyframes do not write WorldPosition — the SoundNode keeps its
        /// hierarchy transform (correct for an engine sound parented to a flying craft).
        /// Enable only for free-floating sounds you want to move via this track.
        /// </summary>
        [ShowInEditor]
        [Category("3D Sound")]
        [DisplayName("Drive World Position")]
        [Description("If off, the sound follows its parent node. If on, keyframed WorldPosition overrides the hierarchy each frame.")]
        public bool DriveWorldPosition { get; set; } = false;

        public Cine3DSoundTrack()
        {
            Name = "3D Sound Track";
            TrackColor = new Vector4(0.55f, 0.35f, 0.9f, 1.0f);
        }

        public override CineKeyframe<Cine3DSoundPose> CreateKeyframe(
            float time, Cine3DSoundPose value, EasingType easing = EasingType.Linear)
            => new Cine3DSoundKeyframe(time, value, easing);

        public override Cine3DSoundPose Evaluate(float time)
        {
            if (Keyframes.Count == 0) return default;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return Cine3DSoundPose.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void OnPlaybackStart(object? context)
        {
            _begunByTrack = false;
            _hasBaseline = false;
            InvalidateCache();

            var node = ResolveNode(context);
            if (node == null)
                return;

            _baseline = Cine3DSoundPose.FromNode(node);
            _hasBaseline = true;

            if (Keyframes.Count > 0 && IsEnabled && !IsMuted)
            {
                Evaluate(0f).ApplyTo(node, DriveWorldPosition);
                node.MixInCineExport = true;
                if (!node.IsSoundPlaying)
                    node.Play();
                _begunByTrack = true;
            }
        }

        public override void OnPlaybackStop(object? context)
        {
            var node = ResolveNode(context);

            if (!GameCine.CommittingFinalState && _hasBaseline && node != null)
                _baseline.ApplyTo(node, DriveWorldPosition);

            if (StopAtEndOfCine || !GameCine.CommittingFinalState)
            {
                node?.StopSound();
                if (node != null)
                    node.MixInCineExport = false;
                _begunByTrack = false;
            }

            _hasBaseline = false;
            InvalidateCache();
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0)
                return;

            var node = ResolveNode(context);
            if (node == null)
                return;

            if (!_hasBaseline)
            {
                _baseline = Cine3DSoundPose.FromNode(node);
                _hasBaseline = true;
            }

            var pose = Evaluate(time);
            pose.ApplyTo(node, DriveWorldPosition);
            node.MixInCineExport = true;

            // Only start OpenAL while the cinematic is actually Playing. Scrub Apply
            // used to call Play() and leave SoundNodes running after mouse-up.
            if (!GameCine.IsAnyPlaying)
                return;

            // Start once per playback session. Non-looping clips that finish stay stopped.
            // Looping clips that drop out are restarted.
            if (!_begunByTrack)
            {
                node.Play();
                _begunByTrack = true;
            }
            else if (pose.Looping && !node.IsSoundPlaying)
            {
                node.Play();
            }
        }

        public override void Stop()
        {
            if (!StopAtEndOfCine && !_begunByTrack)
                return;

            var node = _cachedNode ?? ResolveNode(null);
            node?.StopSound();
            _begunByTrack = false;
        }

        public override void Pause()
        {
            var node = _cachedNode ?? ResolveNode(null);
            node?.PauseSound();
        }

        public override void Resume()
        {
            var node = _cachedNode ?? ResolveNode(null);
            node?.ResumeSound();
        }

        public void RecordKeyframe(float time, SoundNode node, float threshold = 0f)
        {
            AddKeyframe(time, Cine3DSoundPose.FromNode(node), threshold);
        }

        public static Cine3DSoundTrack? TryCreateForGraphNode(GraphNode node)
        {
            if (node is SoundNode sound)
                return CreateForNode(sound);
            return null;
        }

        public static Cine3DSoundTrack CreateForNode(SoundNode node)
        {
            node.EnsureStableId();
            return new Cine3DSoundTrack
            {
                NodeStableId = node.StableId ?? "",
                NodeName = node.Name ?? "",
                Name = "3D Sound: " + (string.IsNullOrWhiteSpace(node.Name) ? "Sound" : node.Name)
            };
        }

        private void InvalidateCache()
        {
            _cachedNode = null;
            _cachedStableId = null;
            _cachedName = null;
        }

        private SoundNode? ResolveNode(object? context)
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

            SoundNode? found = null;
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
                found = CurrentScene.FindNodeByName(NodeName) as SoundNode;

            _cachedNode = found;
            _cachedStableId = NodeStableId;
            _cachedName = NodeName;
            return found;
        }

        private static SoundNode? FindByStableId(GraphNode node, string stableId)
        {
            if (node is SoundNode sound &&
                string.Equals(sound.StableId, stableId, StringComparison.Ordinal))
                return sound;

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

        private static SoundNode? FindByName(GraphNode node, string name)
        {
            if (node is SoundNode sound &&
                string.Equals(sound.Name, name, StringComparison.OrdinalIgnoreCase))
                return sound;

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
