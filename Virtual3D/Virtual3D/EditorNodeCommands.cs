using System;
using OpenTK.Mathematics;
using Virtual3D.World;
using VirtualEditor.UI;

namespace VirtualEditor
{
    public static class EditorNodeCommands
    {
        public static GraphNode? GetSelectedSceneNode()
        {
            var node = EditorGlobals.SelectedNode;
            if (node == null) return null;
            if (!CanDeleteNode(node)) return null;
            return node;
        }

        /// <summary>True if the node may be deleted from the scene (not editor camera / transient FX layers).</summary>
        public static bool CanDeleteNode(GraphNode? node)
        {
            if (node == null) return false;
            if (string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Translation Gizmo", StringComparison.Ordinal)) return false;
            if (node.IsEditorTransient) return false;
            return true;
        }

        public static void ResetSelectedNodeRotation()
        {
            var node = GetSelectedSceneNode();
            if (node == null) return;

            node.EulerRotation = Vector3.Zero;
            node.UpdateWorldTransform(Matrix4.Identity);
        }

        public static void AlignSelectedNodeToEditorCamera(SceneView? sceneView)
        {
            var node = GetSelectedSceneNode();
            var cameraNode = sceneView?.EditorCameraNode;
            if (node == null || cameraNode == null) return;

            ApplyWorldTransform(node, cameraNode.WorldPosition, cameraNode.WorldRotation);
        }

        public static void AlignEditorCameraToSelectedNode(SceneView? sceneView)
        {
            var node = GetSelectedSceneNode();
            var cameraNode = sceneView?.EditorCameraNode;
            if (node == null || cameraNode == null) return;

            SnapEditorCameraToNode(cameraNode, node);
        }

        /// <summary>
        /// Moves the editor camera to match <paramref name="source"/>'s world pose and syncs orbit pitch/yaw.
        /// </summary>
        public static void SnapEditorCameraToNode(GraphNode editorCameraNode, GraphNode source)
        {
            editorCameraNode.LocalPosition = source.WorldPosition;
            editorCameraNode.LocalRotation = source.WorldRotation;
            SyncEditorCameraAnglesFromMatrix(editorCameraNode.LocalRotation);
            editorCameraNode.UpdateWorldTransform(Matrix4.Identity);
        }

        /// <summary>Deletes the current selection from the scene graph (same as RMB Delete Node).</summary>
        public static bool DeleteSelectedNode()
        {
            return DeleteNode(EditorGlobals.SelectedNode);
        }

        /// <summary>Removes <paramref name="node"/> from its parent or graph roots and refreshes the renderer.</summary>
        public static bool DeleteNode(GraphNode? node)
        {
            if (!CanDeleteNode(node) || node == null)
                return false;

            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return false;

            if (node is ParticleFXNode pfx)
            {
                pfx.Stop();
                pfx.BindParticleSystem(null);
            }

            if (node.Parent is GraphNode parent)
                parent.RemoveChild(node);
            else
                graph.RemoveRoot(node);

            if (ReferenceEquals(EditorGlobals.SelectedNode, node)
                || ReferenceEquals(EditorGlobals.SelectedObject, node)
                || ReferenceEquals(EditorGlobals.PropertyTarget, node))
            {
                EditorGlobals.ClearSelection();
            }

            graph.IsDirty = true;
            graph.StructureDirty = true;
            graph.InvalidateBVH();

            GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
            GlobalWindows.SceneView?.GameRenderer?.Bake(graph);
            GlobalWindows.Properties?.ForceRefresh();
            return true;
        }

        private static void ApplyWorldTransform(GraphNode node, Vector3 worldPosition, Matrix4 worldRotation)
        {
            if (node.Parent is GraphNode parent)
            {
                Matrix4 invParentWorld = Matrix4.Invert(parent.WorldMatrix);
                Matrix4 newWorld = Matrix4.CreateScale(node.LocalScale)
                    * Matrix4.CreateFromQuaternion(worldRotation.ExtractRotation())
                    * Matrix4.CreateTranslation(worldPosition);
                Matrix4 newLocal = newWorld * invParentWorld;
                node.LocalPosition = newLocal.ExtractTranslation();
                node.LocalRotation = Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
            }
            else
            {
                node.LocalPosition = worldPosition;
                node.LocalRotation = worldRotation;
            }

            node.UpdateWorldTransform(Matrix4.Identity);
        }

        private static void SyncEditorCameraAnglesFromMatrix(Matrix4 rotation)
        {
            float pitch = MathF.Asin(-Math.Clamp(rotation.M32, -1f, 1f));
            float yaw = MathF.Abs(rotation.M32) < 0.99999f
                ? MathF.Atan2(rotation.M31, rotation.M33)
                : MathF.Atan2(-rotation.M13, rotation.M11);

            EditorGlobals.EditorCameraPitch = pitch;
            EditorGlobals.EditorCameraYaw = yaw;
        }
    }
}
