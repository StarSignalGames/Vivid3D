using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public sealed class MeshLodGroup
    {
        public Mesh[] Levels { get; init; } = Array.Empty<Mesh>();
        public float[] DistanceThresholds { get; init; } = Array.Empty<float>();
        public Vector3 LocalCenter { get; init; }
        /// <summary>Max local AABB half-extent; LOD thresholds are multiples of this beyond the mesh bounds.</summary>
        public float BoundingRadius { get; init; }

        public int LevelCount => Levels.Length;
        public int MaxLevelIndex => Math.Max(0, Levels.Length - 1);

        public Mesh SelectMesh(Matrix4 worldMatrix, Vector3 cameraWorldPos)
        {
            return Levels[EvaluateSelection(worldMatrix, cameraWorldPos).LevelIndex];
        }

        public int SelectLevelIndex(Matrix4 worldMatrix, Vector3 cameraWorldPos)
        {
            return EvaluateSelection(worldMatrix, cameraWorldPos).LevelIndex;
        }

        public LodSelectionInfo EvaluateSelection(Matrix4 worldMatrix, Vector3 cameraWorldPos)
        {
            if (Levels.Length <= 1)
            {
                return new LodSelectionInfo
                {
                    LevelIndex = 0,
                    CameraWorldPos = cameraWorldPos
                };
            }

            GetLocalAabb(out Vector3 localMin, out Vector3 localMax);
            ComputeWorldAabb(worldMatrix, localMin, localMax, out Vector3 worldMin, out Vector3 worldMax);

            Vector3 worldCenter = (worldMin + worldMax) * 0.5f;
            float distToCenter = (cameraWorldPos - worldCenter).Length;
            float distBeyondBounds = DistancePointToAabb(cameraWorldPos, worldMin, worldMax);
            float referenceExtent = ComputeWorldReferenceExtent(worldMin, worldMax, worldMatrix, localMin, localMax);
            float normalizedDistance = distBeyondBounds / Math.Max(referenceExtent, 1e-4f);

            int levelIndex = 0;
            int stepCount = Math.Min(Levels.Length - 1, MeshLodGenerator.DefaultDistanceThresholds.Length);
            for (int i = stepCount - 1; i >= 0; i--)
            {
                if (normalizedDistance >= MeshLodGenerator.DefaultDistanceThresholds[i])
                {
                    levelIndex = i + 1;
                    break;
                }
            }

            levelIndex = Math.Clamp(levelIndex, 0, Math.Max(0, Levels.Length - 1));

            return new LodSelectionInfo
            {
                LevelIndex = levelIndex,
                WorldCenter = worldCenter,
                WorldBoundsMin = worldMin,
                WorldBoundsMax = worldMax,
                CameraWorldPos = cameraWorldPos,
                DistToCenter = distToCenter,
                DistBeyondBounds = distBeyondBounds,
                SurfaceDistance = distBeyondBounds,
                NormalizedDistance = normalizedDistance,
                ReferenceExtent = referenceExtent,
                WorldRadius = referenceExtent,
                LocalRadius = ComputeLocalReferenceExtent(localMin, localMax)
            };
        }

        private void GetLocalAabb(out Vector3 localMin, out Vector3 localMax)
        {
            Mesh reference = Levels[0];
            localMin = reference.AABBMin;
            localMax = reference.AABBMax;

            Vector3 size = localMax - localMin;
            if (size.LengthSquared < 1e-8f && BoundingRadius > 1e-4f)
            {
                localMin = LocalCenter - new Vector3(BoundingRadius);
                localMax = LocalCenter + new Vector3(BoundingRadius);
            }
        }

        private static float ComputeLocalReferenceExtent(Vector3 localMin, Vector3 localMax)
        {
            Vector3 halfExtents = (localMax - localMin) * 0.5f;
            return Math.Max(halfExtents.X, Math.Max(halfExtents.Y, halfExtents.Z));
        }

        private static float ComputeWorldReferenceExtent(
            Vector3 worldMin,
            Vector3 worldMax,
            Matrix4 worldMatrix,
            Vector3 localMin,
            Vector3 localMax)
        {
            Vector3 worldHalfExtents = (worldMax - worldMin) * 0.5f;
            float fromWorldAabb = Math.Max(worldHalfExtents.X, Math.Max(worldHalfExtents.Y, worldHalfExtents.Z));
            if (fromWorldAabb > 1e-4f)
                return fromWorldAabb;

            float localReference = ComputeLocalReferenceExtent(localMin, localMax);
            if (localReference <= 1e-4f)
                return 1f;

            Vector3 localCenter = (localMin + localMax) * 0.5f;
            Vector3 px = Vector3.TransformPosition(localCenter + new Vector3(localReference, 0, 0), worldMatrix);
            Vector3 py = Vector3.TransformPosition(localCenter + new Vector3(0, localReference, 0), worldMatrix);
            Vector3 pz = Vector3.TransformPosition(localCenter + new Vector3(0, 0, localReference), worldMatrix);
            Vector3 worldCenter = Vector3.TransformPosition(localCenter, worldMatrix);
            float sx = (px - worldCenter).Length;
            float sy = (py - worldCenter).Length;
            float sz = (pz - worldCenter).Length;
            return Math.Max(sx, Math.Max(sy, sz));
        }

        private static void ComputeWorldAabb(
            Matrix4 worldMatrix,
            Vector3 localMin,
            Vector3 localMax,
            out Vector3 worldMin,
            out Vector3 worldMax)
        {
            worldMin = new Vector3(float.MaxValue);
            worldMax = new Vector3(float.MinValue);

            for (int xi = 0; xi < 2; xi++)
            {
                for (int yi = 0; yi < 2; yi++)
                {
                    for (int zi = 0; zi < 2; zi++)
                    {
                        var corner = new Vector3(
                            xi == 0 ? localMin.X : localMax.X,
                            yi == 0 ? localMin.Y : localMax.Y,
                            zi == 0 ? localMin.Z : localMax.Z);

                        Vector3 worldCorner = Vector3.TransformPosition(corner, worldMatrix);
                        worldMin = Vector3.ComponentMin(worldMin, worldCorner);
                        worldMax = Vector3.ComponentMax(worldMax, worldCorner);
                    }
                }
            }
        }

        /// <summary>Distance from point to axis-aligned box. Zero when the point is inside the box.</summary>
        public static float DistancePointToAabb(Vector3 point, Vector3 boundsMin, Vector3 boundsMax)
        {
            Vector3 closest = new Vector3(
                Math.Clamp(point.X, boundsMin.X, boundsMax.X),
                Math.Clamp(point.Y, boundsMin.Y, boundsMax.Y),
                Math.Clamp(point.Z, boundsMin.Z, boundsMax.Z));

            return (point - closest).Length;
        }

        public static MeshLodGroup Create(Mesh lod0, Mesh[] allLevels, float[] distanceThresholds, Vector3 localCenter, float boundingRadius)
        {
            return new MeshLodGroup
            {
                Levels = allLevels,
                DistanceThresholds = distanceThresholds,
                LocalCenter = localCenter,
                BoundingRadius = boundingRadius
            };
        }
    }
}
