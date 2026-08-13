using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World.Csg
{
    public enum MeshCsgOperation
    {
        Cut,
        Add,
        Intersect,
        Split,
        Carve
    }

    public readonly struct MeshCsgResult
    {
        public bool Success { get; init; }
        public string Message { get; init; }
        public Mesh? Mesh { get; init; }

        public static MeshCsgResult Ok(Mesh mesh, string message) =>
            new() { Success = true, Mesh = mesh, Message = message };

        public static MeshCsgResult Fail(string message) =>
            new() { Success = false, Message = message };
    }

    public static class MeshCsg
    {
        public static MeshCsgResult Process(GraphNode editNode, GraphNode toolNode, MeshCsgOperation operation)
        {
            if (editNode == null || toolNode == null)
                return MeshCsgResult.Fail("Select both nodes before processing.");

            if (editNode == toolNode)
                return MeshCsgResult.Fail("Node to Edit and Node to Use must be different.");

            try
            {
                editNode.Graph?.UpdateAnimationMatrices();

                if (Math.Abs(editNode.WorldMatrix.Determinant) < 1e-8f)
                    return MeshCsgResult.Fail("Edit node transform is not invertible (check scale).");

                Matrix4 editLocalFromWorld = editNode.WorldMatrix.Inverted();

                var editSolid = CsgMeshBuilder.FromGraphNode(editNode, editLocalFromWorld);
                var toolSolid = CsgMeshBuilder.FromGraphNode(toolNode, editLocalFromWorld);

                if (editSolid.ToPolygons().Count == 0)
                    return MeshCsgResult.Fail("Edit node has no mesh geometry.");
                if (toolSolid.ToPolygons().Count == 0)
                    return MeshCsgResult.Fail("Tool node has no mesh geometry.");

                CsgLibrary.CsgSolid resultSolid = operation switch
                {
                    MeshCsgOperation.Cut => editSolid.Subtract(toolSolid),
                    MeshCsgOperation.Add => editSolid.MergeUnion(toolSolid),
                    MeshCsgOperation.Intersect => editSolid.MergeIntersect(toolSolid),
                    MeshCsgOperation.Split => editSolid.Subtract(toolSolid),
                    MeshCsgOperation.Carve => editSolid.Subtract(toolSolid),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
                };

                Mesh mesh = CsgMeshBuilder.ToMesh(resultSolid.ToPolygons());
                return MeshCsgResult.Ok(mesh,
                    $"{operation} completed ({mesh.TriangleCount} triangles).");
            }
            catch (Exception ex)
            {
                return MeshCsgResult.Fail(ex.Message);
            }
        }
    }
}
