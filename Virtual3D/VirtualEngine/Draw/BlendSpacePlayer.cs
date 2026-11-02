using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Runtime 2D blend-space sampler for skeletal meshes in the scene graph.
    /// Samples clips into skin matrices directly (no per-bone GraphNode TRS writes).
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
        private readonly Dictionary<string, int> _boneIndexByName = new(StringComparer.OrdinalIgnoreCase);

        private Skeleton? _skeleton;
        private SkeletalMeshComponent? _skelComp;
        private AnimatorComponent? _animator;
        private float _animPhase;
        private bool _debugBindPoseResetDone;

        // Compact FK tables (skeleton bone index space).
        private int[] _parentBoneIndex = Array.Empty<int>();
        private int[] _topoOrder = Array.Empty<int>();
        private BonePose[] _localPoses = Array.Empty<BonePose>();
        private Matrix4[] _boneWorld = Array.Empty<Matrix4>();
        private Matrix4[] _bindLocal = Array.Empty<Matrix4>();
        private bool _directFkReady;

        public bool IsLoaded => _points.Count > 0 && _boneNodes.Count > 0;

        public bool Load(string blendSpacePath, GraphNode meshRoot)
        {
            _clips.Clear();
            _points.Clear();
            _boneNodes.Clear();
            _bindPoses.Clear();
            _boneIndexByName.Clear();
            _skeleton = null;
            _skelComp = null;
            _animator = null;
            _animPhase = 0f;
            _directFkReady = false;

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
                (missing > 0 ? $", {missing} missing" : "") +
                $", directFk={_directFkReady}).");

            return missing == 0 && _points.Count > 0;
        }

        public void ResetToBindPose(GraphNode meshRoot)
        {
            if (!IsLoaded)
                return;

            SamplePosition = Vector2.Zero;
            TargetSamplePosition = Vector2.Zero;
            _animPhase = 0f;

            if (_directFkReady && _skelComp != null)
            {
                for (int i = 0; i < _localPoses.Length; i++)
                    _localPoses[i] = PoseFromBindLocal(i);
                FinalizeDirectSkin();
                return;
            }

            AnimationPoseSolver.ResetToBindPose(_boneNodes, _bindPoses);
            MarkAnimationDirty(meshRoot);
        }

        public void Update(float dt, GraphNode meshRoot)
        {
            if (!IsLoaded)
                return;

            // Debug: snap to bind once, then freeze (GPU skins once into rest pose).
            if (GameRenderer.DebugBindPoseNoSkinning)
            {
                DisableAutoAnimator();
                if (!_debugBindPoseResetDone)
                {
                    ResetToBindPose(meshRoot);
                    _debugBindPoseResetDone = true;
                }
                return;
            }
            _debugBindPoseResetDone = false;

            long tAll = SkeletalSkinningProfiler.Begin();
            SkeletalSkinningProfiler.NoteBlendSpacePlayer();
            try
            {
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

                if (_directFkReady && _skelComp != null)
                {
                    if (_points.Count == 1 || AnimationBlender.IsExactSingleWeight(weights))
                    {
                        int idx = AnimationBlender.IndexOfDominantWeight(weights);
                        var clip = FindAnimationClip(_points[idx].AnimName);
                        if (clip != null)
                        {
                            float time = _animPhase * clip.Duration;
                            long tClip = SkeletalSkinningProfiler.Begin();
                            SampleClipIntoLocals(clip, time);
                            FinalizeDirectSkin();
                            SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.BlendSpaceApplyClip, tClip);
                            SkeletalSkinningProfiler.NoteBlendSingleClip();
                            return;
                        }
                    }

                    long tMulti = SkeletalSkinningProfiler.Begin();
                    SampleBlendedIntoLocals(weights);
                    FinalizeDirectSkin();
                    SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.BlendSpaceMultiBlend, tMulti);
                    SkeletalSkinningProfiler.NoteBlendMulti();
                    return;
                }

                // Fallback: legacy GraphNode writes (hierarchy map failed).
                if (_points.Count == 1 || AnimationBlender.IsExactSingleWeight(weights))
                {
                    int idx = AnimationBlender.IndexOfDominantWeight(weights);
                    var clip = FindAnimationClip(_points[idx].AnimName);
                    if (clip != null)
                    {
                        float time = _animPhase * clip.Duration;
                        long tClip = SkeletalSkinningProfiler.Begin();
                        AnimationPoseSolver.ApplyClip(clip, time, _boneNodes, _bindPoses);
                        SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.BlendSpaceApplyClip, tClip);
                        SkeletalSkinningProfiler.NoteBlendSingleClip();
                        MarkAnimationDirty(meshRoot);
                        return;
                    }
                }

                long tMultiLegacy = SkeletalSkinningProfiler.Begin();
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

                SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.BlendSpaceMultiBlend, tMultiLegacy);
                SkeletalSkinningProfiler.NoteBlendMulti();
                MarkAnimationDirty(meshRoot);
            }
            finally
            {
                SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.BlendSpaceUpdate, tAll);
            }
        }

        private void SampleClipIntoLocals(AnimationClip clip, float time)
        {
            for (int i = 0; i < _localPoses.Length; i++)
                _localPoses[i] = PoseFromBindLocal(i);

            foreach (var channel in clip.Channels.Values)
            {
                if (!_boneIndexByName.TryGetValue(ModelImporter.NormalizeBoneName(channel.NodeName), out int bi)
                    && !_boneIndexByName.TryGetValue(channel.NodeName, out bi))
                    continue;

                BonePose bind = PoseFromBindLocal(bi);
                _localPoses[bi] = new BonePose
                {
                    Position = channel.PositionKeys.Count > 0
                        ? AnimationBlender.InterpolatePosition(channel, time)
                        : bind.Position,
                    Rotation = channel.RotationKeys.Count > 0
                        ? AnimationBlender.InterpolateRotation(channel, time)
                        : bind.Rotation,
                    Scale = channel.ScalingKeys.Count > 0
                        ? AnimationBlender.InterpolateScaling(channel, time)
                        : bind.Scale
                };
            }
        }

        private void SampleBlendedIntoLocals(float[] weights)
        {
            int boneCount = _localPoses.Length;
            Span<BonePose> scratch = stackalloc BonePose[_points.Count];

            for (int bi = 0; bi < boneCount; bi++)
            {
                BonePose bind = PoseFromBindLocal(bi);
                string? name = null;
                if (_skeleton != null && bi < _skeleton.Bones.Count)
                    name = _skeleton.Bones[bi].Name;

                for (int p = 0; p < _points.Count; p++)
                {
                    var clip = FindAnimationClip(_points[p].AnimName);
                    if (clip == null || name == null)
                    {
                        scratch[p] = bind;
                        continue;
                    }

                    float time = _animPhase * clip.Duration;
                    scratch[p] = AnimationPoseSolver.SampleBone(clip, name, time, bind);
                }

                BonePose blended = AnimationBlender.BlendPosesAbsolute(scratch, weights);
                blended.Scale = bind.Scale;
                _localPoses[bi] = blended;
            }
        }

        private void FinalizeDirectSkin()
        {
            if (_skelComp == null || _skeleton == null)
                return;

            GraphNode root = _skelComp.ModelRoot ?? _skelComp.Owner!;
            Matrix4 rootWorld = root.WorldMatrix;
            if (!TryInvertAffine(rootWorld, out Matrix4 invRoot))
                invRoot = Matrix4.Identity;

            // FK: local → world in parent-before-child order.
            for (int o = 0; o < _topoOrder.Length; o++)
            {
                int i = _topoOrder[o];
                Matrix4 local = LocalMatrixFromPose(_localPoses[i]);
                int parent = _parentBoneIndex[i];
                _boneWorld[i] = parent >= 0
                    ? local * _boneWorld[parent]
                    : local * rootWorld;
            }

            var boneMats = _skelComp.BoneMatrices;
            var joints = _skelComp.EnsureJointWorldPositions(_skeleton.Bones.Count);
            int n = Math.Min(_skeleton.Bones.Count, Math.Min(boneMats.Length, 100));
            for (int i = 0; i < n; i++)
            {
                boneMats[i] = _skeleton.Bones[i].InverseBindMatrix * _boneWorld[i] * invRoot;
                joints[i] = _boneWorld[i].ExtractTranslation();
            }

            _skelComp.DirectSkinPoseFrame = Renderer.FrameCount;
            _skelComp.JointWorldPositionsFrame = Renderer.FrameCount;
        }

        private BonePose PoseFromBindLocal(int boneIndex)
        {
            Matrix4 m = _bindLocal[boneIndex];
            return new BonePose
            {
                Position = m.ExtractTranslation(),
                Rotation = m.ExtractRotation(),
                Scale = m.ExtractScale()
            };
        }

        private static Matrix4 LocalMatrixFromPose(in BonePose pose)
        {
            return Matrix4.CreateScale(pose.Scale)
                * Matrix4.CreateFromQuaternion(pose.Rotation)
                * Matrix4.CreateTranslation(pose.Position);
        }

        private static bool TryInvertAffine(Matrix4 m, out Matrix4 inverse)
        {
            float det = m.Determinant;
            if (float.IsNaN(det) || float.IsInfinity(det) || Math.Abs(det) < 1e-12f)
            {
                inverse = Matrix4.Identity;
                return false;
            }

            inverse = m.Inverted();
            if (float.IsNaN(inverse.M11) || float.IsInfinity(inverse.M11))
            {
                inverse = Matrix4.Identity;
                return false;
            }

            return true;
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
            _skelComp = skelComp;
            _animator = meshRoot.GetComponent<AnimatorComponent>();

            foreach (var bone in _skeleton.Bones)
            {
                if (!skelComp.BoneNodes.TryGetValue(bone.Id, out var boneNode))
                    continue;

                _boneNodes[bone.Name] = boneNode;
                _bindPoses[bone.Name] = BonePose.FromNode(boneNode);
                _boneIndexByName[ModelImporter.NormalizeBoneName(bone.Name)] = bone.Id;
                _boneIndexByName[bone.Name] = bone.Id;
            }

            if (_boneNodes.Count == 0)
                return false;

            BuildDirectFkTables(skelComp);
            return true;
        }

        private void BuildDirectFkTables(SkeletalMeshComponent skelComp)
        {
            _directFkReady = false;
            if (_skeleton == null)
                return;

            int n = _skeleton.Bones.Count;
            if (n <= 0 || n > 100)
                return;

            _parentBoneIndex = new int[n];
            _localPoses = new BonePose[n];
            _boneWorld = new Matrix4[n];
            _bindLocal = new Matrix4[n];
            var depth = new int[n];

            GraphNode modelRoot = skelComp.ModelRoot ?? skelComp.Owner!;

            for (int i = 0; i < n; i++)
            {
                _parentBoneIndex[i] = -1;
                depth[i] = 0;
                _bindLocal[i] = Matrix4.Identity;

                if (!skelComp.BoneNodes.TryGetValue(_skeleton.Bones[i].Id, out var boneNode))
                    continue;

                _bindLocal[i] = boneNode.LocalMatrix;

                // Nearest ancestor that is also a skeleton bone.
                for (GraphNode? p = boneNode.Parent as GraphNode; p != null && p != modelRoot; p = p.Parent as GraphNode)
                {
                    int parentId = -1;
                    foreach (var kv in skelComp.BoneNodes)
                    {
                        if (ReferenceEquals(kv.Value, p))
                        {
                            parentId = kv.Key;
                            break;
                        }
                    }

                    if (parentId >= 0 && parentId < n)
                    {
                        _parentBoneIndex[i] = parentId;
                        break;
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                int d = 0;
                int p = _parentBoneIndex[i];
                int guard = 0;
                while (p >= 0 && guard++ < n)
                {
                    d++;
                    p = _parentBoneIndex[p];
                }
                depth[i] = d;
            }

            _topoOrder = new int[n];
            for (int i = 0; i < n; i++)
                _topoOrder[i] = i;
            Array.Sort(_topoOrder, (a, b) => depth[a].CompareTo(depth[b]));

            _directFkReady = true;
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
            // Legacy GraphNode path only — direct FK does not touch scene-graph locals.
            meshRoot.HasMoved = true;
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
