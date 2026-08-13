using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public struct OdoGroup
    {
        public int Depth;
        public int ClusterStart;
        public int ClusterCount;
        public float Error;
    }

    /// <summary>
    /// One cluster in the crack-free ODO hierarchy.
    /// Clusters belong to exactly one group and may reference a more refined group that
    /// replaces them once its projected error exceeds the selection threshold.
    /// </summary>
    public struct OdoCluster
    {
        public int GroupIndex;
        public int RefinedGroupIndex;
        public int LocalFirstIndex;
        public int IndexCount;
        public int VertexStart;
        public int VertexCount;
        public Vector3 LocalCenter;
        public float LocalRadius;
    }

    public struct OdoClusterVertex
    {
        public uint SourceVertexIndex;
        public Vector3 Position;
        public Vector3 MorphTargetPosition;
        public uint PackedNormal;
        public Vector2 UV;
        public uint PackedTangent;
        public uint PackedColor;
        public Vector2 LightmapUV;
    }

    /// <summary>
    /// Mesh-attached continuous LOD payload for ODO ("changlings").
    /// Phase 1 owns its own simplified level meshes so ODO can function even when
    /// the legacy CPU-selected MeshLodGroup path is absent or disabled.
    /// </summary>
    public sealed class OdoAsset
    {
        public const int CurrentVersion = 14;

        public int Version { get; init; } = CurrentVersion;
        public int MaxDepth { get; init; }
        public int[] RootGroupIndices { get; init; } = Array.Empty<int>();
        public OdoGroup[] Groups { get; init; } = Array.Empty<OdoGroup>();
        public OdoCluster[] Clusters { get; init; } = Array.Empty<OdoCluster>();
        public OdoClusterVertex[] Vertices { get; init; } = Array.Empty<OdoClusterVertex>();
        public uint[] Indices { get; init; } = Array.Empty<uint>();

        public bool IsValid =>
            Version == CurrentVersion &&
            RootGroupIndices.Length > 0 &&
            Groups.Length > 0 &&
            Clusters.Length > 0 &&
            Vertices.Length > 0 &&
            Indices.Length > 0;

        public void DisposeOwnedMeshes(Mesh owner)
        {
            _ = owner;
        }
    }
}
