using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.World.Csg;

namespace VirtualEditor
{
    public readonly struct CsgProcessResult
    {
        public bool Success { get; init; }
        public string Message { get; init; }

        public static CsgProcessResult Ok(string message) => new() { Success = true, Message = message };
        public static CsgProcessResult Fail(string message) => new() { Success = false, Message = message };
    }

    public static class CsgProcessor
    {
        public static CsgProcessResult Process(GraphNode editNode, GraphNode toolNode, CsgOperation operation)
        {
            var result = MeshCsg.Process(editNode, toolNode, MapOperation(operation));
            if (!result.Success || result.Mesh == null)
                return CsgProcessResult.Fail(result.Message);

            ApplyMeshToNode(editNode, result.Mesh);
            return CsgProcessResult.Ok(
                $"{result.Message} on '{editNode.Name}' using '{toolNode.Name}'.");
        }

        private static MeshCsgOperation MapOperation(CsgOperation operation) => operation switch
        {
            CsgOperation.Cut => MeshCsgOperation.Cut,
            CsgOperation.Add => MeshCsgOperation.Add,
            CsgOperation.Intersect => MeshCsgOperation.Intersect,
            CsgOperation.Split => MeshCsgOperation.Split,
            CsgOperation.Carve => MeshCsgOperation.Carve,
            _ => MeshCsgOperation.Cut
        };

        private static void ApplyMeshToNode(GraphNode editNode, Virtual3D.Draw.Mesh mesh)
        {
            StaticMeshComponent? target = null;
            foreach (var comp in editNode.Components)
            {
                if (comp is StaticMeshComponent sm)
                {
                    target = sm;
                    break;
                }
            }

            Material? material = target?.Material ?? new MaterialPBR();
            target?.Mesh?.Dispose();

            if (target == null)
            {
                target = new StaticMeshComponent
                {
                    Mesh = mesh,
                    Material = material
                };
                editNode.AddComponent(target);
            }
            else
            {
                target.Mesh = mesh;
                if (target.Material == null)
                    target.Material = material;
            }

            ClearChildMeshes(editNode);

            if (target != null)
                target.EntityID = -1;

            editNode.HasMoved = true;
            if (editNode.Graph != null)
            {
                editNode.Graph.StructureDirty = true;
                editNode.Graph.IsDirty = true;
            }
        }

        private static void ClearChildMeshes(GraphNode node)
        {
            foreach (var child in node.Children)
            {
                if (child is not GraphNode childNode) continue;
                foreach (var comp in childNode.Components)
                {
                    if (comp is StaticMeshComponent sm)
                    {
                        sm.Mesh?.Dispose();
                        sm.Mesh = null;
                    }
                    else if (comp is SkeletalMeshComponent sk)
                    {
                        sk.Mesh?.Dispose();
                        sk.Mesh = null;
                    }
                }
                ClearChildMeshes(childNode);
            }
        }
    }
}
