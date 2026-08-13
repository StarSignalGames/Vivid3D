using Virtual3D.World;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw.Raycast
{
    [StructLayout(LayoutKind.Sequential, Pack = 16)]
    public struct LightSnapshot
    {
        public Vector2 Position; // 8 bytes
        public float Z;          // 4 bytes
        public float Padding1;   // 4 bytes -> 16 offset

        public Vector4 Color;    // 16 bytes -> 32 offset

        public float Intensity;  // 4
        public float Range;      // 4
        public Virtual3D.World.LightType Type; // 4
        public float Direction;  // 4 -> 48 offset

        public float SpotAngle;  // 4
        public float Padding2;   // 4
        public float Padding3;   // 4
        public float Padding4;   // 4 -> 64 Total
    }

    public abstract class RCRenderer : System.IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        
        protected GameMap? _map;

        protected RCRenderer(int width, int height)
        {
            Width = width;
            Height = height;
        }

        public virtual void SetMap(GameMap map)
        {
            _map = map;
        }

        public abstract void Render(Vector2 camPos, float camRot, byte[] outputBuffer, List<LightSnapshot> lights);

        public virtual void Dispose() { }

        protected Vector2 RotateVec(Vector2 v, float angle)
        {
            float cos = (float)System.Math.Cos(angle);
            float sin = (float)System.Math.Sin(angle);
            return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
        }
    }
}
