using Vivid3D.Draw;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System;
using System.ComponentModel;
using Vivid3D.UI;
using Vivid3D.Core;

namespace Vivid3D.World
{
    /// <summary>How a skeletal clip advances when time exceeds its length.</summary>
    public enum AnimationPlaybackMode
    {
        /// <summary>Wrap time and keep playing.</summary>
        Loop = 0,
        /// <summary>Play through once, then hold the last frame and stop advancing.</summary>
        Once = 1
    }

    public class AnimatorComponent : NodeComponent
    {
        [Browsable(false)]
        public List<AnimationClip> Animations { get; } = new List<AnimationClip>();

        [ShowInEditor]
        [Category("Animation")]
        public string CurrentAnimation { get; set; } = "";

        [Browsable(false)]
        public float CurrentTime { get; set; } = 0.0f;

        [ShowInEditor]
        [Category("Animation")]
        public bool IsPlaying { get; set; } = true;

        /// <summary>Loop (default) or play once and hold the last pose.</summary>
        [ShowInEditor]
        [Category("Animation")]
        public AnimationPlaybackMode PlaybackMode { get; set; } = AnimationPlaybackMode.Loop;

        /// <summary>
        /// When set, <see cref="OnUpdate"/> does not advance time. The owner samples via <see cref="Advance"/>.
        /// </summary>
        [Browsable(false)]
        public bool ManualAdvance { get; set; }

        private Dictionary<string, GraphNode> _nodeCache = new Dictionary<string, GraphNode>();

        /// <summary>Playback speed multiplier (1 = authored speed).</summary>
        [ShowInEditor]
        [Category("Animation")]
        public float Speed { get; set; } = 1f;

        /// <summary>True when the current clip loops.</summary>
        [Browsable(false)]
        public bool Loop
        {
            get => PlaybackMode == AnimationPlaybackMode.Loop;
            set => PlaybackMode = value ? AnimationPlaybackMode.Loop : AnimationPlaybackMode.Once;
        }

        /// <summary>True once a non-looping clip has reached its last frame. Always false while looping.</summary>
        [Browsable(false)]
        public bool IsFinished { get; private set; }

        /// <summary>Raised once when a non-looping clip reaches its end.</summary>
        public event Action<AnimatorComponent, string>? Finished;

        [Browsable(false)]
        public bool HasClips => Animations.Count > 0;

        /// <summary>Length of the current clip in seconds (0 if none).</summary>
        [Browsable(false)]
        public float DurationSeconds => GetClipDurationSeconds();

        /// <summary>Playback position of the current clip in seconds.</summary>
        [Browsable(false)]
        public float TimeSeconds
        {
            get
            {
                var clip = FindClip(CurrentAnimation);
                if (clip == null || clip.TicksPerSecond <= 0.0001f) return 0f;
                return CurrentTime / clip.TicksPerSecond;
            }
        }

        /// <summary>0..1 progress through the current clip.</summary>
        [Browsable(false)]
        public float NormalizedTime
        {
            get
            {
                var clip = FindClip(CurrentAnimation);
                if (clip == null || clip.Duration <= 0.0001f) return 0f;
                return Math.Clamp(CurrentTime / clip.Duration, 0f, 1f);
            }
        }

        public bool HasAnimation(string? name) => FindClip(name) != null;

        /// <summary>
        /// Start a clip from frame 0. <paramref name="loop"/> true loops it; false plays once and holds the last frame
        /// (<see cref="IsFinished"/> becomes true). Returns false if no clip matches the name.
        /// </summary>
        public bool SetAnimation(string name, bool loop)
        {
            var clip = FindClip(name);
            if (clip == null)
            {
                EngineDiagnostics.PrintEditorWarning($"[Animator] clip '{name}' not found on '{Owner?.Name}' ({Animations.Count} clips)");
                return false;
            }

            CurrentAnimation = clip.Name;
            CurrentTime = 0f;
            Loop = loop;
            IsFinished = false;
            IsPlaying = true;
            SamplePose();
            return true;
        }

        /// <summary>Rewind the current clip to frame 0 and resume playing.</summary>
        public void Restart()
        {
            CurrentTime = 0f;
            IsFinished = false;
            IsPlaying = !string.IsNullOrEmpty(CurrentAnimation);
            SamplePose();
        }

        public void Pause() => IsPlaying = false;

        public void Resume()
        {
            if (!IsFinished && !string.IsNullOrEmpty(CurrentAnimation))
                IsPlaying = true;
        }

        public void PlayAnimation(string name)
            => PlayAnimation(name, PlaybackMode);

        public void PlayAnimation(string name, AnimationPlaybackMode mode)
        {
            CurrentAnimation = name;
            CurrentTime = 0.0f;
            PlaybackMode = mode;
            IsFinished = false;
            IsPlaying = true;
            SamplePose();
        }

        /// <summary>Stop advancing time (pose is left as-is).</summary>
        public void Stop()
        {
            IsPlaying = false;
        }

        /// <summary>Duration of a clip in seconds, or 0 if missing.</summary>
        public float GetClipDurationSeconds(string? name = null)
        {
            var clip = FindClip(string.IsNullOrEmpty(name) ? CurrentAnimation : name);
            if (clip == null || clip.TicksPerSecond <= 0.0001f)
                return 0f;
            return clip.Duration / clip.TicksPerSecond;
        }

        /// <summary>
        /// Seek to a time in seconds and sample the pose.
        /// Loop wraps; Once clamps to the last frame.
        /// </summary>
        public void Seek(float timeInSeconds)
        {
            var clip = FindClip(CurrentAnimation);
            if (clip == null) return;

            float ticks = timeInSeconds * clip.TicksPerSecond;
            CurrentTime = NormalizeTime(ticks, clip);
            SamplePose();
        }

        /// <summary>Sample the current clip at <see cref="CurrentTime"/> without advancing.</summary>
        public void SamplePose()
        {
            if (string.IsNullOrEmpty(CurrentAnimation)) return;

            var clip = FindClip(CurrentAnimation);
            if (clip == null) return;

            ApplyClipAtTime(clip, CurrentTime);
        }

        public override void OnUpdate(float dt)
        {
            if (ManualAdvance) return;
            Advance(dt);
        }

        /// <summary>Advance and sample the current clip. Used by <see cref="OnUpdate"/> and by owners that clock the clip themselves.</summary>
        public void Advance(float dt)
        {
            if (!IsPlaying || string.IsNullOrEmpty(CurrentAnimation)) return;

            var clip = FindClip(CurrentAnimation);
            if (clip == null) return;

            float tps = clip.TicksPerSecond > 0.0001f ? clip.TicksPerSecond : 30f;
            CurrentTime += Math.Max(dt, 0f) * Speed * tps;
            bool justFinished = false;
            if (PlaybackMode == AnimationPlaybackMode.Loop)
            {
                if (clip.Duration > 0.0001f && CurrentTime > clip.Duration)
                    CurrentTime %= clip.Duration;
            }
            else
            {
                if (CurrentTime >= clip.Duration)
                {
                    CurrentTime = clip.Duration;
                    IsPlaying = false;
                    IsFinished = true;
                    justFinished = true;
                }
            }

            ApplyClipAtTime(clip, CurrentTime);
            if (justFinished)
                Finished?.Invoke(this, clip.Name);
        }

        public AnimationClip? FindClip(string? name)
        {
            if (string.IsNullOrEmpty(name) || Animations.Count == 0) return null;

            var exact = Animations.Find(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            string tail = name;
            int bar = name.LastIndexOf('|');
            int colon = name.LastIndexOf(':');
            int cut = Math.Max(bar, colon);
            if (cut >= 0 && cut + 1 < name.Length)
                tail = name[(cut + 1)..];

            return Animations.Find(a =>
                string.Equals(a.Name, tail, StringComparison.OrdinalIgnoreCase)
                || a.Name.EndsWith("|" + tail, StringComparison.OrdinalIgnoreCase)
                || a.Name.EndsWith(":" + tail, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Add or replace a clip by name.</summary>
        public void UpsertClip(AnimationClip clip)
        {
            if (clip == null || string.IsNullOrEmpty(clip.Name)) return;
            int idx = Animations.FindIndex(a => string.Equals(a.Name, clip.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) Animations[idx] = clip;
            else Animations.Add(clip);
            _nodeCache.Clear();
        }

        private float NormalizeTime(float ticks, AnimationClip clip)
        {
            if (clip.Duration <= 0.0001f) return 0f;

            if (PlaybackMode == AnimationPlaybackMode.Loop)
            {
                float t = ticks % clip.Duration;
                if (t < 0f) t += clip.Duration;
                return t;
            }

            return Math.Clamp(ticks, 0f, clip.Duration);
        }

        private void ApplyClipAtTime(AnimationClip clip, float time)
        {
            // Prefer BoneNodes from the skinned mesh (same path as blend space) — covers cases
            // where the Animator lives on ModelRoot but channels must hit armature children.
            if (TryBuildBoneNodeMap(Owner, out var boneMap) && boneMap.Count > 0)
            {
                AnimationPoseSolver.ApplyClip(clip, time, boneMap);
                RefreshSkin();
                return;
            }

            foreach (var channel in clip.Channels.Values)
            {
                var node = FindNode(channel.NodeName);
                if (node != null)
                {
                    node.LocalPosition = InterpolatePosition(channel, time);
                    node.SetLocalRotationFromAnimation(Matrix4.CreateFromQuaternion(InterpolateRotation(channel, time)));
                    node.LocalScale = InterpolateScaling(channel, time);
                }
            }
        }

        /// <summary>
        /// Host-driven animators (<see cref="ManualAdvance"/>) are not followed by the graph's skin pass
        /// in every update path, so push bone matrices here and drop any frozen bind-pose skin.
        /// </summary>
        private void RefreshSkin()
        {
            if (!ManualAdvance || Owner == null) return;

            Matrix4 parent = Owner.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity;
            Owner.UpdateWorldTransform(parent);
            foreach (var node in ModelImporter.GetAllNodes(Owner))
            {
                foreach (var comp in node.Components)
                {
                    if (comp is SkeletalMeshComponent skel)
                        skel.UpdateBoneMatrices();
                }
            }
            VulkanRTManager.Current?.InvalidateFrozenBindPoseSkin();
        }

        private static bool TryBuildBoneNodeMap(GraphNode? root, out Dictionary<string, GraphNode> map)
        {
            map = new Dictionary<string, GraphNode>(StringComparer.OrdinalIgnoreCase);
            if (root == null) return false;

            SkeletalMeshComponent? skel = null;
            foreach (var n in ModelImporter.GetAllNodes(root))
            {
                skel = n.GetComponent<SkeletalMeshComponent>();
                if (skel?.Skeleton != null && skel.BoneNodes.Count > 0)
                    break;
                skel = null;
            }

            if (skel?.Skeleton == null || skel.BoneNodes.Count == 0)
                return false;

            foreach (var bone in skel.Skeleton.Bones)
            {
                if (skel.BoneNodes.TryGetValue(bone.Id, out var boneNode) && boneNode != null)
                    map[bone.Name] = boneNode;
            }

            return map.Count > 0;
        }

        private GraphNode? FindNode(string name)
        {
            if (_nodeCache.TryGetValue(name, out var cached)) return cached;

            var node = FindNodeFuzzy(Owner, name);
            if (node != null)
            {
                _nodeCache[name] = node;
            }
            return node;
        }

        private GraphNode? FindNodeFuzzy(GraphNode? root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name)) return null;

            // Prefer the same resolution path used when linking BoneNodes at import time.
            var match = ModelImporter.FindNodeFuzzy(ModelImporter.GetAllNodes(root), name);
            if (match != null) return match;

            string normTarget = ModelImporter.NormalizeBoneName(name);
            if (string.Equals(ModelImporter.NormalizeBoneName(root.Name), normTarget, StringComparison.OrdinalIgnoreCase))
                return root;

            foreach (var child in root.Children)
            {
                if (child is GraphNode childNode)
                {
                    var found = FindNodeFuzzy(childNode, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private Vector3 InterpolatePosition(NodeAnimation channel, float time)
        {
            if (channel.PositionKeys.Count == 0) return Vector3.Zero;
            if (channel.PositionKeys.Count == 1) return channel.PositionKeys[0].Value;

            int nextIndex = 0;
            for (int i = 0; i < channel.PositionKeys.Count; i++)
            {
                if (channel.PositionKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }
            if (nextIndex == 0) return channel.PositionKeys[0].Value;

            var prevKey = channel.PositionKeys[nextIndex - 1];
            var nextKey = channel.PositionKeys[nextIndex];

            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Vector3.Lerp(prevKey.Value, nextKey.Value, factor);
        }

        private Quaternion InterpolateRotation(NodeAnimation channel, float time)
        {
            if (channel.RotationKeys.Count == 0) return Quaternion.Identity;
            if (channel.RotationKeys.Count == 1) return channel.RotationKeys[0].Value;

            int nextIndex = 0;
            for (int i = 0; i < channel.RotationKeys.Count; i++)
            {
                if (channel.RotationKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }
            if (nextIndex == 0) return channel.RotationKeys[0].Value;

            var prevKey = channel.RotationKeys[nextIndex - 1];
            var nextKey = channel.RotationKeys[nextIndex];

            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Quaternion.Slerp(prevKey.Value, nextKey.Value, factor);
        }

        private Vector3 InterpolateScaling(NodeAnimation channel, float time)
        {
            if (channel.ScalingKeys.Count == 0) return Vector3.One;
            if (channel.ScalingKeys.Count == 1) return channel.ScalingKeys[0].Value;

            int nextIndex = 0;
            for (int i = 0; i < channel.ScalingKeys.Count; i++)
            {
                if (channel.ScalingKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }
            if (nextIndex == 0) return channel.ScalingKeys[0].Value;

            var prevKey = channel.ScalingKeys[nextIndex - 1];
            var nextKey = channel.ScalingKeys[nextIndex];

            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Vector3.Lerp(prevKey.Value, nextKey.Value, factor);
        }
    }
}
