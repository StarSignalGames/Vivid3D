using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public class Frustum
    {
        private Vector4[] _planes = new Vector4[6];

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
            for (int i = 0; i < 6; i++)
            {
                // Distance from center to plane: dot(plane.xyz, center) + plane.w
                // If distance < -radius, the sphere is completely behind the plane.
                if (Vector3.Dot(_planes[i].Xyz, center) + _planes[i].W < -radius)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Checks if an AABB intersects the frustum. Returns false if the AABB is completely outside.
        /// </summary>
        public bool Intersects(BoundingBox aabb)
        {
            for (int i = 0; i < 6; i++)
            {
                // Find the vertex of the AABB that is most "inside" the plane (the positive vertex)
                Vector3 p = new Vector3(
                    _planes[i].X > 0 ? aabb.Max.X : aabb.Min.X,
                    _planes[i].Y > 0 ? aabb.Max.Y : aabb.Min.Y,
                    _planes[i].Z > 0 ? aabb.Max.Z : aabb.Min.Z
                );

                // If the most-inside vertex is behind the plane, the whole AABB is outside
                if (Vector3.Dot(_planes[i].Xyz, p) + _planes[i].W < 0) return false;
            }
            return true;
        }
    }
}
