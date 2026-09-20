using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor
{
    /// <summary>Undoable mesh-vertex edit from Mesh Edit gizmos (optional mesh unique).</summary>
    public sealed class MeshEditGeomCommand : ICommand
    {
        private readonly NodeComponent _comp;
        private readonly Mesh? _previousMesh;
        private readonly Mesh _workingMesh;
        private readonly Vertex[] _oldVerts;
        private readonly Vertex[] _newVerts;
        private readonly string _member;

        public string Description => $"{_member} mesh";

        public MeshEditGeomCommand(
            NodeComponent comp,
            Mesh? previousMesh,
            Mesh workingMesh,
            Vertex[] oldVerts,
            Vertex[] newVerts,
            string member)
        {
            _comp = comp;
            _previousMesh = previousMesh;
            _workingMesh = workingMesh;
            _oldVerts = oldVerts;
            _newVerts = newVerts;
            _member = member;
        }

        public void Execute() => Apply(_workingMesh, _newVerts);

        public void Undo()
        {
            if (_previousMesh != null)
                AssignMesh(_comp, _previousMesh);
            else
                Apply(_workingMesh, _oldVerts);
        }

        private void Apply(Mesh mesh, Vertex[] verts)
        {
            AssignMesh(_comp, mesh);
            var copy = (Vertex[])verts.Clone();
            var inds = mesh.Indices ?? Array.Empty<uint>();
            mesh.ReplaceGeometry(copy, inds);
            MeshEditTransform.NotifyMeshGpu(mesh);
        }

        private static void AssignMesh(NodeComponent comp, Mesh mesh)
        {
            if (comp is StaticMeshComponent sm)
            {
                sm.Mesh = mesh;
                sm.EntityID = -1;
            }
            else if (comp is SkeletalMeshComponent sk)
            {
                sk.Mesh = mesh;
                sk.EntityID = -1;
            }

            if (comp.Owner != null)
                comp.Owner.HasMoved = true;
        }
    }
}
