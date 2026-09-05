using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Live decal stamp preview that follows the mouse in Decal Painter mode.
    /// Uses OBB-clipped mesh projection so the preview wraps over edges.
    /// </summary>
    public sealed class DecalBrushPreview
    {
        private GraphNode? _node;
        private StaticMeshComponent? _meshComp;
        private string _lastAlbedo = "";
        private string _lastNormal = "";
        private float _lastSize = -1f;
        private Vector2 _lastScreen;
        private bool _visible;

        public void Update(
            GameGraph graph,
            CameraComponent camera,
            Vector2 viewportSize,
            Vector2 centerScreen,
            string albedoPath,
            string? normalPath,
            float size,
            IEnumerable<GraphNode>? ignoreNodes)
        {
            if (graph == null || camera == null || string.IsNullOrWhiteSpace(albedoPath))
            {
                Hide(graph);
                return;
            }

            EnsureNode(graph);

            bool needRebuild =
                !_visible
                || MathF.Abs(size - _lastSize) > 0.001f
                || (centerScreen - _lastScreen).LengthSquared > 4f // ~2px
                || !string.Equals(albedoPath, _lastAlbedo, StringComparison.Ordinal)
                || !string.Equals(normalPath ?? "", _lastNormal, StringComparison.Ordinal);

            if (needRebuild)
            {
                if (!DecalMeshProjector.TryProjectFromScreen(
                        graph, camera, viewportSize, centerScreen, size, DecalComponent.NormalBias,
                        ignoreNodes, out Vertex[] verts, out uint[] inds,
                        out Vector3 center, out Vector3 normal, out Vector3 tangent, out Vector3 bitangent))
                {
                    Hide(graph);
                    return;
                }

                _meshComp!.Mesh?.Dispose();
                _meshComp.Mesh = new Mesh(verts, inds);
                _meshComp.CastShadows = false;
                _meshComp.HasCustomMaterial = true;

                _node!.LocalPosition = center;
                _node.LocalRotation = DecalMeshProjector.BuildBasisMatrix(tangent, normal, bitangent);
                _node.LocalScale = Vector3.One;
                _node.UpdateWorldTransform(Matrix4.Identity);

                ApplyMaterial(albedoPath, normalPath);
                _lastScreen = centerScreen;
                _lastSize = size;
                _lastAlbedo = albedoPath;
                _lastNormal = normalPath ?? "";
                graph.StructureDirty = true;
            }

            if (!graph.Roots.Contains(_node!))
            {
                graph.AddRoot(_node!);
                graph.StructureDirty = true;
            }
            _visible = true;
            graph.IsDirty = true;
        }

        public void Hide(GameGraph? graph)
        {
            if (_node == null)
                return;
            graph?.Roots.Remove(_node);
            graph?.GizmoRoots.Remove(_node);
            _visible = false;
            if (graph != null)
            {
                graph.IsDirty = true;
                graph.StructureDirty = true;
            }
        }

        public void Dispose(GameGraph? graph)
        {
            Hide(graph);
            if (_meshComp?.Mesh != null)
            {
                _meshComp.Mesh.Dispose();
                _meshComp.Mesh = null;
            }
            _node = null;
            _meshComp = null;
        }

        private void EnsureNode(GameGraph graph)
        {
            if (_node != null)
                return;

            _node = new GraphNode
            {
                Name = "Decal Preview",
                IsEditorTransient = true
            };
            _meshComp = new StaticMeshComponent { CastShadows = false, HasCustomMaterial = true };
            _node.AddComponent(_meshComp);
        }

        private void ApplyMaterial(string albedoPath, string? normalPath)
        {
            if (_meshComp == null)
                return;

            var mat = _meshComp.Material as MaterialPBR ?? new MaterialPBR();
            mat.AlbedoColor = Vector4.One;
            mat.Metallic = 0f;
            mat.Roughness = 1f;
            mat.DisableCulling = true;
            mat.AlbedoMap = ResourceManager.LoadTexture(ResourceManager.NormalizePath(albedoPath));
            if (!string.IsNullOrWhiteSpace(normalPath))
                mat.NormalMap = ResourceManager.LoadTexture(ResourceManager.NormalizePath(normalPath));
            else
                mat.NormalMap = GameManager.BlankNormal;
            _meshComp.Material = mat;
            _meshComp.HasCustomMaterial = true;
        }
    }
}
