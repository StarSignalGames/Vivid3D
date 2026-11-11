using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Applies animation clips to a skeleton the same way <see cref="AnimatorComponent"/> does:
    /// iterate channels, resolve bones by name, write local TRS from keys.
    /// </summary>
    public static class AnimationPoseSolver
    {
        public static void ApplyClip(
            AnimationClip clip,
            float time,
            IReadOnlyDictionary<string, GraphNode> boneNodes,
            IReadOnlyDictionary<string, BonePose>? bindPoses = null)
        {
            foreach (var channel in clip.Channels.Values)
            {
                if (!TryResolveBoneNode(channel.NodeName, boneNodes, out var node, out _))
                    continue;

                node.LocalPosition = AnimationBlender.InterpolatePosition(channel, time);
                node.SetLocalRotationFromAnimation(Matrix4.CreateFromQuaternion(
                    AnimationBlender.InterpolateRotation(channel, time)));
                node.LocalScale = AnimationBlender.InterpolateScaling(channel, time);
            }
        }

        public static void ResetToBindPose(
            IReadOnlyDictionary<string, GraphNode> boneNodes,
            IReadOnlyDictionary<string, BonePose> bindPoses)
        {
            foreach (var kvp in boneNodes)
            {
                if (bindPoses.TryGetValue(kvp.Key, out var bind))
                    bind.ApplyTo(kvp.Value);
            }
        }

        public static BonePose SampleBone(
            AnimationClip clip,
            string boneName,
            float time,
            BonePose bindPose)
        {
            var channel = AnimationBlender.FindChannel(clip, boneName);
            if (channel == null)
                return bindPose;

            return new BonePose
            {
                Position = channel.PositionKeys.Count > 0
                    ? AnimationBlender.InterpolatePosition(channel, time)
                    : bindPose.Position,
                Rotation = channel.RotationKeys.Count > 0
                    ? AnimationBlender.InterpolateRotation(channel, time)
                    : bindPose.Rotation,
                Scale = channel.ScalingKeys.Count > 0
                    ? AnimationBlender.InterpolateScaling(channel, time)
                    : bindPose.Scale
            };
        }

        public static bool TryResolveBoneNode(
            string channelName,
            IReadOnlyDictionary<string, GraphNode> boneNodes,
            out GraphNode node,
            out string? boneName)
        {
            string norm = ModelImporter.NormalizeBoneName(channelName);
            if (!string.IsNullOrEmpty(norm) && boneNodes.TryGetValue(norm, out node!))
            {
                boneName = norm;
                return true;
            }

            if (!string.IsNullOrEmpty(channelName) && boneNodes.TryGetValue(channelName, out node!))
            {
                boneName = channelName;
                return true;
            }

            foreach (var kvp in boneNodes)
            {
                if (string.Equals(kvp.Key, norm, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ModelImporter.NormalizeBoneName(kvp.Key), norm, StringComparison.OrdinalIgnoreCase))
                {
                    node = kvp.Value;
                    boneName = kvp.Key;
                    return true;
                }
            }

            boneName = null;
            node = null!;
            return false;
        }
    }
}
