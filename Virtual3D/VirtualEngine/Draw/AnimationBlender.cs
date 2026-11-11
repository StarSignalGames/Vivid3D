using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public struct BonePose
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;

        public static BonePose FromNode(GraphNode node)
        {
            return new BonePose
            {
                Position = node.LocalPosition,
                Rotation = node.LocalRotation.ExtractRotation(),
                Scale = node.LocalScale
            };
        }

        public void ApplyTo(GraphNode node)
        {
            node.LocalPosition = Position;
            node.SetLocalRotationFromAnimation(Matrix4.CreateFromQuaternion(Rotation));
            node.LocalScale = Scale;
        }
    }

    /// <summary>
    /// Shared skeletal pose sampling and N-way blend helpers (blend spaces, anim graphs).
    /// Uses NLERP for rotations — commutative and standard for runtime pose blending.
    /// </summary>
    public static class AnimationBlender
    {
        public static Dictionary<string, BonePose> ExtractBindPoses(GraphNode root)
        {
            var poses = new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in ModelImporter.GetAllNodes(root))
            {
                string key = ModelImporter.NormalizeBoneName(node.Name);
                if (!string.IsNullOrEmpty(key) && !poses.ContainsKey(key))
                    poses[key] = BonePose.FromNode(node);
            }
            return poses;
        }

        /// <summary>
        /// Remap animation channels onto skeleton bone names.
        /// Multiple Assimp FBX pivot channels (Translation/Rotation/Scaling) for one bone are merged.
        /// </summary>
        public static AnimationClip RemapClipToSkeleton(AnimationClip source, Skeleton skeleton)
        {
            var result = new AnimationClip
            {
                Name = source.Name,
                Duration = source.Duration,
                TicksPerSecond = source.TicksPerSecond
            };

            int matchedChannels = 0;

            foreach (var kvp in source.Channels)
            {
                string? boneName = ModelImporter.ResolveSkeletonBoneName(kvp.Key, skeleton);
                if (boneName == null)
                    continue;

                matchedChannels++;
                if (result.Channels.TryGetValue(boneName, out var existing))
                {
                    ModelImporter.MergeAnimationChannelKeys(existing, kvp.Value);
                }
                else
                {
                    result.Channels[boneName] = CloneChannel(kvp.Value, boneName);
                }
            }

            int matchedBones = result.Channels.Count;
            EngineDiagnostics.LogVerbose(
                $"[AnimationBlender] Remapped clip '{source.Name}': {matchedBones}/{skeleton.Bones.Count} bones " +
                $"(from {source.Channels.Count} source channels, {matchedChannels} matched).");

            if (matchedBones < skeleton.Bones.Count / 2)
                LogUnmatchedChannels(source, skeleton);

            return result;
        }

        /// <summary>
        /// Reorient rotation keys from an external file into the mesh graph bind pose.
        /// Mesh target binds must be graph-node locals (what skinning uses), not raw Assimp nodes.
        /// </summary>
        public static AnimationClip RetargetClipRotationsToMesh(
            AnimationClip clip,
            IReadOnlyDictionary<string, BonePose> meshGraphBind,
            IReadOnlyDictionary<string, BonePose> sourceBind)
        {
            int corrected = 0;

            foreach (var kvp in clip.Channels)
            {
                string boneName = kvp.Key;
                var channel = kvp.Value;

                if (!meshGraphBind.TryGetValue(boneName, out var meshPose))
                    continue;
                if (!sourceBind.TryGetValue(boneName, out var sourcePose))
                    continue;
                if (RotationsNearEqual(meshPose.Rotation, sourcePose.Rotation))
                    continue;

                // Map anim-file local rotations into mesh graph bone space:
                // graphLocal = graphBind * inv(animBind) * animLocal
                Quaternion rotFix = Quaternion.Normalize(
                    meshPose.Rotation * Quaternion.Invert(sourcePose.Rotation));

                for (int i = 0; i < channel.RotationKeys.Count; i++)
                {
                    var key = channel.RotationKeys[i];
                    channel.RotationKeys[i] = new QuatKey
                    {
                        Time = key.Time,
                        Value = Quaternion.Normalize(rotFix * key.Value)
                    };
                }

                corrected++;
            }

            if (corrected > 0)
            {
                EngineDiagnostics.LogVerbose(
                    $"[AnimationBlender] Retargeted '{clip.Name}' to graph bind: {corrected}/{clip.Channels.Count} bones.");
            }

            return clip;
        }

        /// <summary>
        /// Rest pose stored in a clip: the first key of each channel.
        /// Bones with no key of a given channel keep <paramref name="meshGraphBind"/>.
        /// </summary>
        public static Dictionary<string, BonePose> BindPoseFromFirstKeys(
            AnimationClip clip,
            IReadOnlyDictionary<string, BonePose> meshGraphBind)
        {
            var source = new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in clip.Channels)
            {
                if (!meshGraphBind.TryGetValue(kvp.Key, out var mesh))
                    continue;
                var channel = kvp.Value;
                source[kvp.Key] = new BonePose
                {
                    Position = channel.PositionKeys.Count > 0 ? channel.PositionKeys[0].Value : mesh.Position,
                    Rotation = channel.RotationKeys.Count > 0 ? channel.RotationKeys[0].Value : mesh.Rotation,
                    Scale = channel.ScalingKeys.Count > 0 ? channel.ScalingKeys[0].Value : mesh.Scale
                };
            }
            return source;
        }

        /// <summary>
        /// Shift translation keys so the clip's first frame matches the imported node position.
        /// Later keys keep their delta from that first frame.
        /// </summary>
        public static void RetargetClipTranslationsToMesh(
            AnimationClip clip,
            IReadOnlyDictionary<string, BonePose> meshGraphBind,
            IReadOnlyDictionary<string, BonePose> sourceBind)
        {
            foreach (var kvp in clip.Channels)
            {
                if (!meshGraphBind.TryGetValue(kvp.Key, out var meshPose))
                    continue;
                if (!sourceBind.TryGetValue(kvp.Key, out var sourcePose))
                    continue;

                Vector3 delta = sourcePose.Position - meshPose.Position;
                if (delta.LengthSquared < 1e-8f)
                    continue;

                var keys = kvp.Value.PositionKeys;
                for (int i = 0; i < keys.Count; i++)
                {
                    var key = keys[i];
                    key.Value -= delta;
                    keys[i] = key;
                }
            }
        }

        private static bool RotationsNearEqual(Quaternion a, Quaternion b)
        {
            float dot = Math.Abs(a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W);
            return dot > 0.999f;
        }

        /// <summary>
        /// Dump key bones to compare the working mesh clip against an external clip + binds.
        /// Call BEFORE retargeting (uses raw external keys).
        /// </summary>
        public static void DiagnoseRetarget(
            AnimationClip externalClip,
            AnimationClip meshReferenceClip,
            IReadOnlyDictionary<string, BonePose> meshGraphBind,
            IReadOnlyDictionary<string, BonePose> sourceBind)
        {
            if (!EngineDiagnostics.EnableVerboseConsole)
                return;

            string[] probes = { "Hips", "Spine", "LeftArm", "LeftUpLeg", "RightForeArm" };

            Console.WriteLine("[Diag] ===== Retarget comparison (raw, t=0) =====");
            foreach (var name in probes)
            {
                var extCh = FindChannel(externalClip, name);
                var refCh = FindChannel(meshReferenceClip, name);
                meshGraphBind.TryGetValue(name, out var gBind);
                sourceBind.TryGetValue(name, out var sBind);

                Quaternion extKey = extCh != null && extCh.RotationKeys.Count > 0
                    ? extCh.RotationKeys[0].Value : Quaternion.Identity;
                Quaternion refKey = refCh != null && refCh.RotationKeys.Count > 0
                    ? refCh.RotationKeys[0].Value : Quaternion.Identity;

                Console.WriteLine($"[Diag] {name}:");
                Console.WriteLine($"   idleKey(t0)  = {Fmt(refKey)}");
                Console.WriteLine($"   runKey(t0)   = {Fmt(extKey)}");
                Console.WriteLine($"   graphBind    = {Fmt(gBind.Rotation)}");
                Console.WriteLine($"   animBind     = {Fmt(sBind.Rotation)}");

                Quaternion fixQ = Quaternion.Normalize(gBind.Rotation * Quaternion.Invert(sBind.Rotation));
                Console.WriteLine($"   parentFix*run= {Fmt(Quaternion.Normalize(fixQ * extKey))}");
                Quaternion fixR = Quaternion.Normalize(Quaternion.Invert(sBind.Rotation) * gBind.Rotation);
                Console.WriteLine($"   run*childFix = {Fmt(Quaternion.Normalize(extKey * fixR))}");
            }
            Console.WriteLine("[Diag] ============================================");
        }

        private static string Fmt(Quaternion q)
            => $"({q.X,7:F3},{q.Y,7:F3},{q.Z,7:F3},{q.W,7:F3})";

        public static NodeAnimation? FindChannel(AnimationClip clip, string boneName)
        {
            if (clip.Channels.TryGetValue(boneName, out var direct))
                return direct;

            string norm = ModelImporter.NormalizeBoneName(boneName);
            foreach (var kvp in clip.Channels)
            {
                if (ModelImporter.NormalizeBoneName(kvp.Key) == norm)
                    return kvp.Value;
            }

            return null;
        }

        /// <summary>
        /// Sample a bone's local TRS at <paramref name="time"/>, using bind pose for missing key tracks.
        /// </summary>
        public static BonePose SamplePose(AnimationClip clip, string boneName, float time, BonePose bindPose)
        {
            var channel = FindChannel(clip, boneName);
            if (channel == null)
                return bindPose;

            return new BonePose
            {
                Position = channel.PositionKeys.Count > 0
                    ? InterpolatePosition(channel, time)
                    : bindPose.Position,
                Rotation = channel.RotationKeys.Count > 0
                    ? InterpolateRotation(channel, time)
                    : bindPose.Rotation,
                Scale = channel.ScalingKeys.Count > 0
                    ? InterpolateScaling(channel, time)
                    : bindPose.Scale
            };
        }

        /// <summary>
        /// Blend absolute local poses (use after clips are already in mesh bind space).
        /// </summary>
        public static BonePose BlendPosesAbsolute(ReadOnlySpan<BonePose> poses, ReadOnlySpan<float> weights)
        {
            if (poses.Length == 0)
                return default;

            Vector3 pos = Vector3.Zero;
            float rotX = 0f, rotY = 0f, rotZ = 0f, rotW = 0f;
            bool hasRotation = false;

            for (int i = 0; i < poses.Length; i++)
            {
                float w = weights[i];
                if (w <= 1e-6f)
                    continue;

                pos += poses[i].Position * w;

                var q = poses[i].Rotation;
                if (!hasRotation)
                {
                    rotX = q.X * w;
                    rotY = q.Y * w;
                    rotZ = q.Z * w;
                    rotW = q.W * w;
                    hasRotation = true;
                }
                else
                {
                    float dot = rotX * q.X + rotY * q.Y + rotZ * q.Z + rotW * q.W;
                    if (dot < 0f)
                        q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);

                    rotX += q.X * w;
                    rotY += q.Y * w;
                    rotZ += q.Z * w;
                    rotW += q.W * w;
                }
            }

            Quaternion rotation = hasRotation
                ? Quaternion.Normalize(new Quaternion(rotX, rotY, rotZ, rotW))
                : Quaternion.Identity;

            return new BonePose { Position = pos, Rotation = rotation, Scale = Vector3.One };
        }

        /// <summary>
        /// Blend poses relative to bind pose (standard same-skeleton blend-space math).
        /// </summary>
        public static BonePose BlendPosesRelative(
            ReadOnlySpan<BonePose> poses,
            ReadOnlySpan<float> weights,
            BonePose bindPose)
        {
            if (poses.Length == 0)
                return bindPose;

            Vector3 posDelta = Vector3.Zero;
            float rotX = 0f, rotY = 0f, rotZ = 0f, rotW = 0f;
            bool hasRotation = false;

            for (int i = 0; i < poses.Length; i++)
            {
                float w = weights[i];
                if (w <= 1e-6f)
                    continue;

                posDelta += w * (poses[i].Position - bindPose.Position);

                Quaternion deltaRot = poses[i].Rotation * Quaternion.Invert(bindPose.Rotation);
                if (!hasRotation)
                {
                    rotX = deltaRot.X * w;
                    rotY = deltaRot.Y * w;
                    rotZ = deltaRot.Z * w;
                    rotW = deltaRot.W * w;
                    hasRotation = true;
                }
                else
                {
                    float dot = rotX * deltaRot.X + rotY * deltaRot.Y + rotZ * deltaRot.Z + rotW * deltaRot.W;
                    if (dot < 0f)
                        deltaRot = new Quaternion(-deltaRot.X, -deltaRot.Y, -deltaRot.Z, -deltaRot.W);

                    rotX += deltaRot.X * w;
                    rotY += deltaRot.Y * w;
                    rotZ += deltaRot.Z * w;
                    rotW += deltaRot.W * w;
                }
            }

            Quaternion blendedDelta = Quaternion.Identity;
            if (hasRotation)
                blendedDelta = Quaternion.Normalize(new Quaternion(rotX, rotY, rotZ, rotW));

            return new BonePose
            {
                Position = bindPose.Position + posDelta,
                Rotation = Quaternion.Normalize(bindPose.Rotation * blendedDelta),
                Scale = bindPose.Scale
            };
        }

        private static NodeAnimation CloneChannel(NodeAnimation src, string boneName)
        {
            var dst = new NodeAnimation { NodeName = boneName };
            foreach (var pk in src.PositionKeys)
                dst.PositionKeys.Add(pk);
            foreach (var rk in src.RotationKeys)
            {
                dst.RotationKeys.Add(new QuatKey
                {
                    Time = rk.Time,
                    Value = Quaternion.Normalize(rk.Value)
                });
            }
            foreach (var sk in src.ScalingKeys)
                dst.ScalingKeys.Add(sk);
            return dst;
        }

        private static void LogUnmatchedChannels(AnimationClip source, Skeleton skeleton)
        {
            if (!EngineDiagnostics.EnableVerboseConsole)
                return;

            Console.WriteLine($"[AnimationBlender] Sample unmatched channels for '{source.Name}':");
            int logged = 0;
            foreach (var kvp in source.Channels)
            {
                if (ModelImporter.ResolveSkeletonBoneName(kvp.Key, skeleton) != null)
                    continue;

                Console.WriteLine($"  channel '{kvp.Key}'");
                if (++logged >= 8)
                    break;
            }
        }

        public static Vector3 InterpolatePosition(NodeAnimation channel, float time)
        {
            if (channel.PositionKeys.Count == 0) return Vector3.Zero;
            if (channel.PositionKeys.Count == 1) return channel.PositionKeys[0].Value;

            int nextIndex = channel.PositionKeys.Count;
            for (int i = 0; i < channel.PositionKeys.Count; i++)
            {
                if (channel.PositionKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }

            if (nextIndex == 0) return channel.PositionKeys[0].Value;
            if (nextIndex >= channel.PositionKeys.Count)
                return channel.PositionKeys[^1].Value;

            var prevKey = channel.PositionKeys[nextIndex - 1];
            var nextKey = channel.PositionKeys[nextIndex];
            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Vector3.Lerp(prevKey.Value, nextKey.Value, factor);
        }

        public static Quaternion InterpolateRotation(NodeAnimation channel, float time)
        {
            if (channel.RotationKeys.Count == 0) return Quaternion.Identity;
            if (channel.RotationKeys.Count == 1) return channel.RotationKeys[0].Value;

            int nextIndex = channel.RotationKeys.Count;
            for (int i = 0; i < channel.RotationKeys.Count; i++)
            {
                if (channel.RotationKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }

            if (nextIndex == 0) return channel.RotationKeys[0].Value;
            if (nextIndex >= channel.RotationKeys.Count)
                return channel.RotationKeys[^1].Value;

            var prevKey = channel.RotationKeys[nextIndex - 1];
            var nextKey = channel.RotationKeys[nextIndex];
            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Quaternion.Slerp(prevKey.Value, nextKey.Value, factor);
        }

        public static Vector3 InterpolateScaling(NodeAnimation channel, float time)
        {
            if (channel.ScalingKeys.Count == 0) return Vector3.One;
            if (channel.ScalingKeys.Count == 1) return channel.ScalingKeys[0].Value;

            int nextIndex = channel.ScalingKeys.Count;
            for (int i = 0; i < channel.ScalingKeys.Count; i++)
            {
                if (channel.ScalingKeys[i].Time > time)
                {
                    nextIndex = i;
                    break;
                }
            }

            if (nextIndex == 0) return channel.ScalingKeys[0].Value;
            if (nextIndex >= channel.ScalingKeys.Count)
                return channel.ScalingKeys[^1].Value;

            var prevKey = channel.ScalingKeys[nextIndex - 1];
            var nextKey = channel.ScalingKeys[nextIndex];
            float diffTime = nextKey.Time - prevKey.Time;
            if (diffTime <= 0) return prevKey.Value;

            float factor = (time - prevKey.Time) / diffTime;
            return Vector3.Lerp(prevKey.Value, nextKey.Value, factor);
        }

        /// <summary>
        /// Inverse-distance-squared weights for a 2D blend space sample position.
        /// </summary>
        public static float[] ComputeBlendWeights(Vector2 samplePos, ReadOnlySpan<Vector2> pointPositions)
        {
            float[] weights = new float[pointPositions.Length];

            for (int i = 0; i < pointPositions.Length; i++)
            {
                float d = Vector2.Distance(samplePos, pointPositions[i]);
                if (d < 0.005f)
                {
                    Array.Fill(weights, 0f);
                    weights[i] = 1.0f;
                    return weights;
                }

                weights[i] = 1.0f / (d * d);
            }

            float sum = 0f;
            for (int i = 0; i < weights.Length; i++)
                sum += weights[i];

            if (sum > 0f)
            {
                for (int i = 0; i < weights.Length; i++)
                    weights[i] /= sum;
            }

            return weights;
        }

        public static bool IsExactSingleWeight(ReadOnlySpan<float> weights)
        {
            int dominant = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                if (weights[i] > 0.999f)
                    return true;
                if (weights[i] > weights[dominant])
                    dominant = i;
            }

            return weights[dominant] > 0.999f;
        }

        public static int IndexOfDominantWeight(ReadOnlySpan<float> weights)
        {
            int best = 0;
            for (int i = 1; i < weights.Length; i++)
            {
                if (weights[i] > weights[best])
                    best = i;
            }

            return best;
        }
    }
}
