using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public class Frustum
    {
        private Vector4[] _planes = new Vector4[6];

        /// <summary>Normalized frustum planes (xyz = normal, w = distance). Length always 6.</summary>
        public Vector4[] Planes => _planes;

        /// <summary>
        /// Copies the six normalized planes into <paramref name="dst"/> (must hold at least 6).
        /// Used for GPU BVH cull push constants (96 bytes).
        /// </summary>
        public void CopyPlanes(Span<Vector4> dst)
        {
            if (dst.Length < 6)
                throw new ArgumentException("Destination must hold at least 6 planes.", nameof(dst));
            for (int i = 0; i < 6; i++)
                dst[i] = _planes[i];
        }

        /// <summary>
        /// Extracts the 6 planes of the frustum from a View-Projection matrix.
        /// </summary>
        public void Extract(Matrix4 viewProj)
        {
            // Left
            _planes[0] = new Vector4(viewProj.M14 + viewProj.M11, viewProj.M24 + viewProj.M21, viewProj.M34 + viewProj.M31, viewProj.M44 + viewProj.M41);
            // Right
            _planes[1] = new Vector4(viewProj.M14 - viewProj.M11, viewProj.M24 - viewProj.M21, viewProj.M34 - viewProj.M31, viewProj.M44 - viewProj.M41);
            // Bottom
            _planes[2] = new Vector4(viewProj.M14 + viewProj.M12, viewProj.M24 + viewProj.M22, viewProj.M34 + viewProj.M32, viewProj.M44 + viewProj.M42);
            // Top
            _planes[3] = new Vector4(viewProj.M14 - viewProj.M12, viewProj.M24 - viewProj.M22, viewProj.M34 - viewProj.M32, viewProj.M44 - viewProj.M42);
            // Near
            _planes[4] = new Vector4(viewProj.M14 + viewProj.M13, viewProj.M24 + viewProj.M23, viewProj.M34 + viewProj.M33, viewProj.M44 + viewProj.M43);
            // Far
            _planes[5] = new Vector4(viewProj.M14 - viewProj.M13, viewProj.M24 - viewProj.M23, viewProj.M34 - viewProj.M33, viewProj.M44 - viewProj.M43);

            // Normalize
            for (int i = 0; i < 6; i++)
            {
                float length = _planes[i].Xyz.Length;
                _planes[i] /= length;
            }
        }

        /// <summary>
        /// Checks if a sphere is at least partially inside the frustum.
        /// Returns false if the sphere is completely outside.
        /// </summary>
        public bool ContainsSphere(Vector3 center, float radius)
        {
            if (Sse.IsSupported)
                return ContainsSphereSimd(center, radius);
            return ContainsSphereScalar(center, radius);
        }

        /// <summary>
        /// Checks if an AABB intersects the frustum. Returns false if the AABB is completely outside.
        /// </summary>
        public bool Intersects(BoundingBox aabb)
        {
            if (Sse.IsSupported)
                return IntersectsSimd(aabb);
            return IntersectsScalar(aabb);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool ContainsSphereScalar(Vector3 center, float radius)
        {
            for (int i = 0; i < 6; i++)
            {
                if (Vector3.Dot(_planes[i].Xyz, center) + _planes[i].W < -radius)
                    return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IntersectsScalar(BoundingBox aabb)
        {
            for (int i = 0; i < 6; i++)
            {
                Vector3 p = new Vector3(
                    _planes[i].X > 0 ? aabb.Max.X : aabb.Min.X,
                    _planes[i].Y > 0 ? aabb.Max.Y : aabb.Min.Y,
                    _planes[i].Z > 0 ? aabb.Max.Z : aabb.Min.Z
                );

                if (Vector3.Dot(_planes[i].Xyz, p) + _planes[i].W < 0) return false;
            }
            return true;
        }

        private bool ContainsSphereSimd(Vector3 center, float radius)
        {
            // center.xyz + 1 for plane.w term
            Vector128<float> c = Vector128.Create(center.X, center.Y, center.Z, 1f);

            for (int i = 0; i < 6; i++)
            {
                ref Vector4 plane = ref _planes[i];
                Vector128<float> p = Vector128.Create(plane.X, plane.Y, plane.Z, plane.W);
                // dot(plane.xyzw, center.xyz1) = distance
                Vector128<float> mul = Sse.Multiply(p, c);
                // horizontal add: x+y, z+w, then those two
                Vector128<float> shuf = Sse.Shuffle(mul, mul, 0b01001110); // z,w,x,y
                Vector128<float> sum = Sse.Add(mul, shuf);
                shuf = Sse.Shuffle(sum, sum, 0b00000001); // y,x,...
                float dist = Sse.Add(sum, shuf).GetElement(0);
                if (dist < -radius)
                    return false;
            }
            return true;
        }

        private bool IntersectsSimd(BoundingBox aabb)
        {
            Vector128<float> min = Vector128.Create(aabb.Min.X, aabb.Min.Y, aabb.Min.Z, 0f);
            Vector128<float> max = Vector128.Create(aabb.Max.X, aabb.Max.Y, aabb.Max.Z, 0f);
            Vector128<float> zero = Vector128<float>.Zero;

            for (int i = 0; i < 6; i++)
            {
                ref Vector4 plane = ref _planes[i];
                Vector128<float> n = Vector128.Create(plane.X, plane.Y, plane.Z, 0f);
                // p-vertex: max where n>0, else min
                Vector128<float> mask = Sse.CompareGreaterThan(n, zero);
                Vector128<float> p = Sse.Or(Sse.And(mask, max), Sse.AndNot(mask, min));
                Vector128<float> mul = Sse.Multiply(n, p);
                Vector128<float> shuf = Sse.Shuffle(mul, mul, 0b01001110);
                Vector128<float> sum = Sse.Add(mul, shuf);
                shuf = Sse.Shuffle(sum, sum, 0b00000001);
                float dist = Sse.Add(sum, shuf).GetElement(0) + plane.W;
                if (dist < 0f)
                    return false;
            }
            return true;
        }
    }
}
