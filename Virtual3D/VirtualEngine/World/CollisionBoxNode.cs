using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Collision / interaction volume authored as a wireframe box.
    /// Half-extents are in local space (before <see cref="GraphNode.LocalScale"/>).
    /// Editor outline is drawn by CollisionBoxOverlay (depth-tested).
    /// </summary>
    public class CollisionBoxNode : GameNode
    {
        public const float DefaultHalfExtent = 0.5f;
        private const float MinHalfExtent = 0.05f;

        private Vector3 _halfExtents = new Vector3(DefaultHalfExtent);

        [ShowInEditor]
        [Category("Collision")]
        [Description("Half-size of the box along local X/Y/Z (meters).")]
        public Vector3 HalfExtents
        {
            get => _halfExtents;
            set
            {
                _halfExtents = new Vector3(
                    MathF.Max(MinHalfExtent, value.X),
                    MathF.Max(MinHalfExtent, value.Y),
                    MathF.Max(MinHalfExtent, value.Z));
            }
        }

        public CollisionBoxNode()
        {
            Name = "Collision Box";
            PhysicsType = PhysicsType.Cube;
            PhysicsEnabled = true;
            IsStatic = true;
            Interaction = true;
            InteractionCollision = InteractionCollisionType.Cube;
            InteractionRange = 8.0f;
        }

        /// <summary>World-space half extents including local scale.</summary>
        public Vector3 GetWorldHalfExtents()
        {
            Vector3 scale = WorldMatrix.ExtractScale();
            return new Vector3(
                MathF.Max(MinHalfExtent, _halfExtents.X * MathF.Abs(scale.X)),
                MathF.Max(MinHalfExtent, _halfExtents.Y * MathF.Abs(scale.Y)),
                MathF.Max(MinHalfExtent, _halfExtents.Z * MathF.Abs(scale.Z)));
        }

        /// <summary>Eight world-space corners (oriented-box corner order).</summary>
        public void GetWorldCorners(Span<Vector3> corners)
        {
            if (corners.Length < 8)
                throw new ArgumentException("Need 8 corner slots.", nameof(corners));

            Vector3 he = _halfExtents;
            Matrix4 world = WorldMatrix;
            int i = 0;
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
            {
                corners[i++] = Vector3.TransformPosition(new Vector3(x * he.X, y * he.Y, z * he.Z), world);
            }
        }

        /// <summary>Twelve world-space edges as (start, end) pairs.</summary>
        public void GetWorldEdges(Span<(Vector3 A, Vector3 B)> edges)
        {
            if (edges.Length < 12)
                throw new ArgumentException("Need 12 edge slots.", nameof(edges));

            Span<Vector3> c = stackalloc Vector3[8];
            GetWorldCorners(c);
            edges[0] = (c[0], c[1]);
            edges[1] = (c[1], c[3]);
            edges[2] = (c[3], c[2]);
            edges[3] = (c[2], c[0]);
            edges[4] = (c[4], c[5]);
            edges[5] = (c[5], c[7]);
            edges[6] = (c[7], c[6]);
            edges[7] = (c[6], c[4]);
            edges[8] = (c[0], c[4]);
            edges[9] = (c[1], c[5]);
            edges[10] = (c[2], c[6]);
            edges[11] = (c[3], c[7]);
        }

        /// <summary>Face centers in world space (+X,-X,+Y,-Y,+Z,-Z).</summary>
        public void GetFaceCenters(Span<Vector3> faces)
        {
            if (faces.Length < 6)
                throw new ArgumentException("Need 6 face slots.", nameof(faces));

            Vector3 he = GetWorldHalfExtents();
            Vector3 c = WorldPosition;
            Matrix4 rot = WorldRotation;
            Vector3 ax = Vector3.Normalize(rot.Row0.Xyz);
            Vector3 ay = Vector3.Normalize(rot.Row1.Xyz);
            Vector3 az = Vector3.Normalize(rot.Row2.Xyz);

            faces[0] = c + ax * he.X;
            faces[1] = c - ax * he.X;
            faces[2] = c + ay * he.Y;
            faces[3] = c - ay * he.Y;
            faces[4] = c + az * he.Z;
            faces[5] = c - az * he.Z;
        }

        /// <summary>Unit face normals in world space (+X,-X,+Y,-Y,+Z,-Z).</summary>
        public void GetFaceNormals(Span<Vector3> normals)
        {
            if (normals.Length < 6)
                throw new ArgumentException("Need 6 normal slots.", nameof(normals));

            Matrix4 rot = WorldRotation;
            Vector3 ax = Vector3.Normalize(rot.Row0.Xyz);
            Vector3 ay = Vector3.Normalize(rot.Row1.Xyz);
            Vector3 az = Vector3.Normalize(rot.Row2.Xyz);

            normals[0] = ax;
            normals[1] = -ax;
            normals[2] = ay;
            normals[3] = -ay;
            normals[4] = az;
            normals[5] = -az;
        }

        /// <summary>
        /// Resize one face along its normal by <paramref name="delta"/> meters while keeping
        /// the opposite face fixed (updates half-extents and local position).
        /// </summary>
        public void ResizeFace(int faceIndex, float delta)
        {
            if (faceIndex < 0 || faceIndex > 5)
                return;

            int axis = faceIndex / 2;
            bool positive = (faceIndex % 2) == 0;

            Vector3 he = _halfExtents;
            float old = axis switch { 0 => he.X, 1 => he.Y, _ => he.Z };
            float neu = MathF.Max(MinHalfExtent, old + delta * 0.5f);
            float applied = (neu - old) * 2f;
            if (MathF.Abs(applied) < 1e-6f)
                return;

            switch (axis)
            {
                case 0: he.X = neu; break;
                case 1: he.Y = neu; break;
                default: he.Z = neu; break;
            }
            _halfExtents = he;

            Vector3 localAxis = axis switch
            {
                0 => Vector3.UnitX,
                1 => Vector3.UnitY,
                _ => Vector3.UnitZ
            };
            float sign = positive ? 1f : -1f;
            LocalPosition += localAxis * (applied * 0.5f * sign);
        }

        /// <summary>
        /// Screen-space pick against the twelve outline edges.
        /// Returns true when the cursor is within <paramref name="maxPixels"/> of an edge.
        /// </summary>
        public bool TryPickEdge(
            Vector2 mousePos,
            CameraComponent camera,
            Vector2 viewportSize,
            float maxPixels,
            out float bestPixelDist,
            out float bestWorldDist)
        {
            bestPixelDist = float.MaxValue;
            bestWorldDist = float.MaxValue;
            Span<(Vector3 A, Vector3 B)> edges = stackalloc (Vector3, Vector3)[12];
            GetWorldEdges(edges);

            Vector3 camPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            bool any = false;
            for (int i = 0; i < 12; i++)
            {
                if (!TryProject(edges[i].A, camera, viewportSize, out Vector2 sa))
                    continue;
                if (!TryProject(edges[i].B, camera, viewportSize, out Vector2 sb))
                    continue;

                float d = DistancePointToSegment2D(mousePos, sa, sb);
                if (d > maxPixels || d >= bestPixelDist)
                    continue;

                Vector3 mid = (edges[i].A + edges[i].B) * 0.5f;
                bestPixelDist = d;
                bestWorldDist = (mid - camPos).Length;
                any = true;
            }

            return any;
        }

        public bool ContainsPoint(Vector3 worldPoint)
        {
            Matrix4 inv = WorldMatrix.Inverted();
            Vector3 local = Vector3.TransformPosition(worldPoint, inv);
            Vector3 he = _halfExtents;
            return MathF.Abs(local.X) <= he.X
                && MathF.Abs(local.Y) <= he.Y
                && MathF.Abs(local.Z) <= he.Z;
        }

        public bool OverlapsSphere(Vector3 worldCenter, float radius)
        {
            Matrix4 inv = WorldMatrix.Inverted();
            Vector3 local = Vector3.TransformPosition(worldCenter, inv);
            Vector3 he = _halfExtents;
            Vector3 closest = new Vector3(
                Math.Clamp(local.X, -he.X, he.X),
                Math.Clamp(local.Y, -he.Y, he.Y),
                Math.Clamp(local.Z, -he.Z, he.Z));
            float distSq = (local - closest).LengthSquared;

            Vector3 scale = WorldMatrix.ExtractScale();
            float s = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
            if (s < 1e-4f) s = 1f;
            float localRadius = radius / s;
            return distSq <= localRadius * localRadius;
        }

        public bool TryRaycast(Vector3 worldOrigin, Vector3 worldDir, float maxDist, out float distance, out Vector3 hitPosition)
        {
            distance = float.MaxValue;
            hitPosition = Vector3.Zero;

            Matrix4 inv = WorldMatrix.Inverted();
            Vector3 localOrigin = Vector3.TransformPosition(worldOrigin, inv);
            Vector3 localDir = Vector3.TransformVector(worldDir, inv);
            float localLen = localDir.Length;
            if (localLen < 1e-8f)
                return false;
            localDir /= localLen;
            float localMax = maxDist * localLen;

            Vector3 he = _halfExtents;
            if (!GameMaths.RayAABBIntersect(localOrigin, localDir, new BoundingBox(-he, he), out float t)
                || t < 0f || t > localMax)
                return false;

            distance = t / localLen;
            hitPosition = worldOrigin + worldDir * distance;
            return true;
        }

        private static bool TryProject(Vector3 world, CameraComponent camera, Vector2 viewportSize, out Vector2 screen)
        {
            screen = default;
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(world, 1f) * view * proj;
            if (clip.W <= 1e-5f)
                return false;
            Vector3 ndc = clip.Xyz / clip.W;
            if (ndc.Z < -1f || ndc.Z > 1f)
                return false;
            screen = new Vector2(
                (ndc.X * 0.5f + 0.5f) * viewportSize.X,
                (1f - (ndc.Y * 0.5f + 0.5f)) * viewportSize.Y);
            return true;
        }

        private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.LengthSquared;
            if (lenSq < 1e-6f)
                return (p - a).Length;
            float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
            return (p - (a + ab * t)).Length;
        }
    }
}
