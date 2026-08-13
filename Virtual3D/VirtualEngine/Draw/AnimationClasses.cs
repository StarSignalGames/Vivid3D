using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public class Bone
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
        public Matrix4 InverseBindMatrix { get; set; } = Matrix4.Identity;
    }

    public class Skeleton
    {
        public List<Bone> Bones { get; } = new List<Bone>();
        public Dictionary<string, int> BoneMapping { get; } = new Dictionary<string, int>();

        public void AddBone(string name, Matrix4 offset)
        {
            if (!BoneMapping.ContainsKey(name))
            {
                int id = Bones.Count;
                Bones.Add(new Bone { Name = name, Id = id, InverseBindMatrix = offset });
                BoneMapping[name] = id;
            }
        }
    }

    public struct VectorKey
    {
        public float Time;
        public Vector3 Value;
    }

    public struct QuatKey
    {
        public float Time;
        public Quaternion Value;
    }

    public class NodeAnimation
    {
        public string NodeName { get; set; } = "";
        public List<VectorKey> PositionKeys { get; } = new List<VectorKey>();
        public List<QuatKey> RotationKeys { get; } = new List<QuatKey>();
        public List<VectorKey> ScalingKeys { get; } = new List<VectorKey>();
    }

    public class AnimationClip
    {
        public string Name { get; set; } = "";
        public float Duration { get; set; }
        public float TicksPerSecond { get; set; } = 25.0f;
        public Dictionary<string, NodeAnimation> Channels { get; } = new Dictionary<string, NodeAnimation>();
    }
}
