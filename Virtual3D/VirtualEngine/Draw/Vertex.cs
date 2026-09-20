using OpenTK.Mathematics;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex
    {
        public Vector3 Position;
        public uint PackedNormal;
        public Vector2 UV;
        public uint PackedTangent;
        public uint PackedColor;
        public Vector4i BoneIndices;
        public Vector4 BoneWeights;

        public static int SizeInBytes => 64; // Explicitly 64 bytes to match shader

        public Vertex(Vector3 position, Vector3 normal, Vector2 uv, Vector3 tangent, Vector4 color)
        {
            Position = position;
            PackedNormal = PackNormal(normal);
            UV = uv;
            PackedTangent = PackNormal(tangent);
            PackedColor = PackColor(color);
            BoneIndices = Vector4i.Zero;
            BoneWeights = Vector4.Zero;
        }

        public Vertex(Vector3 position, Vector3 normal, Vector2 uv, Vector3 tangent, Vector4 color, Vector4i boneIndices, Vector4 boneWeights)
        {
            Position = position;
            PackedNormal = PackNormal(normal);
            UV = uv;
            PackedTangent = PackNormal(tangent);
            PackedColor = PackColor(color);
            BoneIndices = boneIndices;
            BoneWeights = boneWeights;
        }

        public static uint PackNormal(Vector3 n)
        {
            n.Normalize();
            uint x = (uint)((n.X * 0.5f + 0.5f) * 1023.0f);
            uint y = (uint)((n.Y * 0.5f + 0.5f) * 1023.0f);
            uint z = (uint)((n.Z * 0.5f + 0.5f) * 1023.0f);
            return x | (y << 10) | (z << 20);
        }

        public static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023u) / 1023f) * 2f - 1f;
            float y = (((packed >> 10) & 1023u) / 1023f) * 2f - 1f;
            float z = (((packed >> 20) & 1023u) / 1023f) * 2f - 1f;
            var n = new Vector3(x, y, z);
            return n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitZ;
        }

        private static uint PackColor(Vector4 c)
        {
            uint r = (uint)(MathHelper.Clamp(c.X, 0, 1) * 255.0f);
            uint g = (uint)(MathHelper.Clamp(c.Y, 0, 1) * 255.0f);
            uint b = (uint)(MathHelper.Clamp(c.Z, 0, 1) * 255.0f);
            uint a = (uint)(MathHelper.Clamp(c.W, 0, 1) * 255.0f);
            return r | (g << 8) | (b << 16) | (a << 24);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Tri
    {
        public uint v1, v2, v3;

        public Tri(uint v1, uint v2, uint v3)
        {
            this.v1 = v1;
            this.v2 = v2;
            this.v3 = v3;
        }
    }
}
