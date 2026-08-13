using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Runtime 2D blend-space sampler for skeletal meshes in the scene graph.
    /// </summary>
    public class BlendSpacePlayer
    {
        public struct BlendPoint
        {
            public string AnimName;
            public Vector2 Position;
        }

        public Vector2 SamplePosition { get; private set; }

        /// <summary>Desired blend-space coordinates; <see cref="SamplePosition"/> eases toward this each frame.</summary>
        public Vector2 TargetSamplePosition { get; set; }

        /// <summary>Blend-space units per second when moving toward <see cref="TargetSamplePosition"/>.</summary>
        public float CoordSmoothSpeed { get; set; } = 8f;

        private readonly List<AnimationClip> _clips = new();
        private readonly List<BlendPoint> _points = new();
        private readonly Dictionary<string, GraphNode> _boneNodes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BonePose> _bindPoses = new(StringComparer.OrdinalIgnoreCase);
        private Skeleton? _skeleton;
        private AnimatorComponent? _animator;
        private float _animPhase;

        public bool IsLoaded => _points.Count > 0 && _boneNodes.Count > 0;

        public bool Load(string blendSpacePath, GraphNode meshRoot)
        {
            _clips.Clear();
            _points.Clear();
            _boneNodes.Clear();
            _bindPoses.Clear();
            _skeleton = null;
            _animator = null;
            _animPhase = 0f;

            var data = BlendSpaceSerializer.LoadFromPath(blendSpacePath);
            if (data == null)
            {
                Console.WriteLine($"[BlendSpacePlayer] Failed to load blend space '{blendSpacePath}'.");
                return false;
            }

            if (!BuildSkeletonMaps(meshRoot))
            {
                Console.WriteLine($"[BlendSpacePlayer] Mesh has no usable skeleton for '{blendSpacePath}'.");
                return false;
            }

            foreach (var anim in data.Animations)
            {
                if (string.IsNullOrEmpty(anim.Name) || string.IsNullOrEmpty(anim.SourcePath))
                    continue;

                if (!ImportAnimationClip(anim.SourcePath, anim.Name))
                {
                    Console.WriteLine(
                        $"[BlendSpacePlayer] Failed to import animation '{anim.Name}' from '{anim.SourcePath}'.");
                }
            }

            SyncAnimatorClips(meshRoot);
            DisableAutoAnimator();

            foreach (var point in data.Points)
            {
                _points.Add(new BlendPoint
                {
                    AnimName = point.AnimName,
                    Position = new Vector2(point.X, point.Y)
                });
            }

            SamplePosition = Vector2.Zero;
            TargetSamplePosition = Vector2.Zero;

            int missing = 0;
            foreach (var point in _points)
            {
                if (FindAnimationClip(point.AnimName) == null)
                {
                    missing++;
                    Console.WriteLine($"[BlendSpacePlayer] Missing clip for blend point '{point.AnimName}'.");
                }
            }

            Console.WriteLine(
                $"[BlendSpacePlayer] Loaded '{blendSpacePath}' ({_points.Count} points, {_clips.Count} clips" +
                (missing > 0 ? $", {missing} missing" : "") + ").");

            return missing == 0 && _points.Count > 0;
        }

        public void ResetToBindPose(GraphNode meshRoot)
        {
            if (!IsLoaded)
                return;

            SamplePosition = Vector2.Zero;
            TargetSamplePosition = Vector2.Zero;
            _animPhase = 0f;
            AnimationPoseSolver.ResetToBindPose(_boneNodes, _bindPoses);
            MarkAnimationDirty(meshRoot);
        }

        public void Update(float dt, GraphNode meshRoot)
        {
            Profiler.ProfileCall("BlendSpacePlayer.Update");
            try
            {
                if (!IsLoaded)
                    return;

                AdvanceSamplePosition(dt);
                DisableAutoAnimator();

                Span<Vector2> positions = stackalloc Vector2[_points.Count];
                for (int i = 0; i < _points.Count; i++)
                    positions[i] = _points[i].Position;

                float[] weights = AnimationBlender.ComputeBlendWeights(SamplePosition, positions);

                float blendedTicksPerSec = 0f;
                float blendedDuration = 0f;
                for (int i = 0; i < _points.Count; i++)
                {
                    var clip = FindAnimationClip(_points[i].AnimName);
                    if (clip == null)
                        continue;

                    blendedTicksPerSec += weights[i] * clip.TicksPerSecond;
                    blendedDuration += weights[i] * clip.Duration;
                }

                if (blendedDuration > 0f)
                {
                    _animPhase += dt * blendedTicksPerSec / blendedDuration;
                    if (_animPhase > 1.0f)
                        _animPhase %= 1.0f;
                }

                if (_points.Count == 1 || AnimationBlender.IsExactSingleWeight(weights))
                {
                    int idx = AnimationBlender.IndexOfDominantWeight(weights);
                    var clip = FindAnimationClip(_points[idx].AnimName);
                    if (clip != null)
                    {
                        float time = _animPhase * clip.Duration;
                        AnimationPoseSolver.ApplyClip(clip, time, _boneNodes, _bindPoses);
                        MarkAnimationDirty(meshRoot);
                        return;
                    }
                }

                Span<BonePose> poseScratch = stackalloc BonePose[_points.Count];
                AnimationPoseSolver.ResetToBindPose(_boneNodes, _bindPoses);

                foreach (var kvp in _boneNodes)
                {
                    string boneName = kvp.Key;
                    GraphNode boneNode = kvp.Value;
                    if (!_bindPoses.TryGetValue(boneName, out var bindPose))
                        continue;

                    for (int i = 0; i < _points.Count; i++)
                    {
                        var clip = FindAnimationClip(_points[i].AnimName);
                        if (clip == null)
                        {
                            poseScratch[i] = bindPose;
                            continue;
                        }

                        float time = _animPhase * clip.Duration;
                        poseScratch[i] = AnimationPoseSolver.SampleBone(clip, boneName, time, bindPose);
                    }

                    BonePose blended = AnimationBlender.BlendPosesAbsolute(poseScratch, weights);
                    blended.Scale = bindPose.Scale;
                    blended.ApplyTo(boneNode);
                }

                MarkAnimationDirty(meshRoot);
            }
            finally
            {
                Profiler.EndCall("BlendSpacePlayer.Update");
            }
        }

        private void AdvanceSamplePosition(float dt)
        {
            if (dt <= 0f)
                return;

            Vector2 delta = TargetSamplePosition - SamplePosition;
            float dist = delta.Length;
            if (dist < 0.0001f)
            {
                SamplePosition = TargetSamplePosition;
                return;
            }

            float maxStep = CoordSmoothSpeed * dt;
            if (dist <= maxStep)
                SamplePosition = TargetSamplePosition;
            else
                SamplePosition += delta / dist * maxStep;
        }

        private bool BuildSkeletonMaps(GraphNode meshRoot)
        {
            SkeletalMeshComponent? skelComp = null;
            foreach (var node in ModelImporter.GetAllNodes(meshRoot))
            {
                skelComp = node.GetComponent<SkeletalMeshComponent>();
                if (skelComp != null)
                    break;
            }

            if (skelComp?.Skeleton == null)
                return false;

            _skeleton = skelComp.Skeleton;
            _animator = meshRoot.GetComponent<AnimatorComponent>();

            foreach (var bone in _skeleton.Bones)
            {
                if (!skelComp.BoneNodes.TryGetValue(bone.Id, out var boneNode))
                    continue;

                _boneNodes[bone.Name] = boneNode;
                _bindPoses[bone.Name] = BonePose.FromNode(boneNode);
            }

            return _boneNodes.Count > 0;
        }

        private bool ImportAnimationClip(string sourcePath, string clipName)
        {
            if (_skeleton == null)
                return false;

            try
            {
                string normalizedSource = ResourceManager.NormalizePath(sourcePath);
                if (!ResourceManager.VFileExists(normalizedSource))
                {
                    Console.WriteLine(
                        $"[BlendSpacePlayer] Animation source not found: '{sourcePath}' (normalized: '{normalizedSource}').");
                    return false;
                }

                var (rawClip, _) = ModelImporter.LoadAnimationSource(normalizedSource, preferredClipName: clipName);
                rawClip.Name = clipName;
                var clip = AnimationBlender.RemapClipToSkeleton(rawClip, _skeleton);

                int existing = FindAnimationClipIndex(clipName);
                if (existing >= 0)
                    _clips[existing] = clip;
                else
                    _clips.Add(clip);

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[BlendSpacePlayer] Failed to import '{clipName}' from '{sourcePath}': {ex.Message}");
                return false;
            }
        }

        private void SyncAnimatorClips(GraphNode meshRoot)
        {
            _animator ??= meshRoot.GetComponent<AnimatorComponent>();
            if (_animator == null)
                return;

            _animator.Animations.Clear();
            _animator.Animations.AddRange(_clips);
        }

        private void DisableAutoAnimator()
        {
            if (_animator == null)
                return;

            _animator.IsPlaying = false;
            _animator.CurrentAnimation = "";
        }

        private static void MarkAnimationDirty(GraphNode meshRoot)
        {
            meshRoot.HasMoved = true;
            meshRoot.Graph?.InvalidateBVH();
        }

        private AnimationClip? FindAnimationClip(string animName)
        {
            int idx = FindAnimationClipIndex(animName);
            return idx >= 0 ? _clips[idx] : null;
        }

        private int FindAnimationClipIndex(string animName)
        {
            for (int i = 0; i < _clips.Count; i++)
            {
                if (string.Equals(_clips[i].Name, animName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }
    }
}
