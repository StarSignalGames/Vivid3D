using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.World;
using VirtualEditor.UI;

namespace VirtualEditor
{
    public static class EditorNodeCommands
    {
        public const string NodeClipboardPrefix = "V3DNODE\n";

        public static GraphNode? GetSelectedSceneNode()
        {
            var node = EditorGlobals.SelectedNode;
            if (node == null) return null;
            if (!CanDeleteNode(node)) return null;
            return node;
        }

        public static bool CanDeleteNode(GraphNode? node)
        {
            if (node == null) return false;
            if (string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Translation Gizmo", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Rotation Gizmo", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Omni Gizmo", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Scale Gizmo", StringComparison.Ordinal)) return false;
            if (string.Equals(node.Name, "Align Gizmo", StringComparison.Ordinal)) return false;
            if (node.IsEditorTransient) return false;
            return true;
        }

        public static void RefreshScene(GameGraph? graph = null)
        {
            graph ??= EditorGlobals.CurrentGraph;
            if (graph == null) return;
            graph.IsDirty = true;
            graph.StructureDirty = true;
            graph.InvalidateBVH();
            graph.InvalidateTransformCache();
            GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();

            var sceneView = GlobalWindows.SceneView;
            var renderer = sceneView?.GameRenderer;
            if (renderer is Virtual3D.Draw.GameRenderer csharp && csharp.IsRenderTaskInFlight)
            {
                // Bake no-ops while a frame is in flight — queue for the next idle frame.
                sceneView!.RequestDeferredBake(graph);
            }
            else
            {
                renderer?.Bake(graph);
            }

            GlobalWindows.Properties?.ForceRefresh();
        }

        public static void AddCreatedNode(GraphNode node, GraphNode? parent = null, bool select = true)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null) return;

            HistoryManager.Push(new NodeCreateCommand(graph, node, parent));
            if (select)
            {
                EditorGlobals.SelectedNode = node;
                EditorGlobals.SelectedObject = node;
            }
            RefreshScene(graph);
        }

        public static void ResetSelectedNodeRotation()
        {
            var node = GetSelectedSceneNode();
            if (node == null) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            node.EulerRotation = Vector3.Zero;
            node.UpdateWorldTransform(Matrix4.Identity);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Reset Rotation"));
        }

        public static void AlignSelectedNodeToEditorCamera(SceneView? sceneView)
        {
            var node = GetSelectedSceneNode();
            var cameraNode = sceneView?.EditorCameraNode;
            if (node == null || cameraNode == null) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            ApplyWorldTransform(node, cameraNode.WorldPosition, cameraNode.WorldRotation);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Align To Camera"));
        }

        public static void AlignEditorCameraToSelectedNode(SceneView? sceneView)
        {
            var node = GetSelectedSceneNode();
            var cameraNode = sceneView?.EditorCameraNode;
            if (node == null || cameraNode == null) return;

            SnapEditorCameraToNode(cameraNode, node);
        }

        public static void SnapEditorCameraToNode(GraphNode editorCameraNode, GraphNode source)
        {
            editorCameraNode.LocalPosition = source.WorldPosition;
            editorCameraNode.LocalRotation = source.WorldRotation;
            SyncEditorCameraAnglesFromMatrix(editorCameraNode.LocalRotation);
            editorCameraNode.UpdateWorldTransform(Matrix4.Identity);
        }

        public static bool DeleteSelectedNode()
        {
            return DeleteNode(EditorGlobals.SelectedNode);
        }

        public static bool DeleteNode(GraphNode? node)
        {
            if (!CanDeleteNode(node) || node == null)
                return false;

            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return false;

            HistoryManager.Push(new NodeDeleteCommand(graph, node));

            if (ReferenceEquals(EditorGlobals.SelectedNode, node)
                || ReferenceEquals(EditorGlobals.SelectedObject, node)
                || ReferenceEquals(EditorGlobals.PropertyTarget, node))
            {
                EditorGlobals.ClearSelection();
            }

            RefreshScene(graph);
            GlobalWindows.SceneGraph?.NotifyGraphStructureChanged();
            return true;
        }

        public static bool DuplicateSelectedNode()
        {
            var node = GetSelectedSceneNode();
            if (node == null) return false;

            var clone = SceneSerializer.CloneNode(node);
            if (clone == null) return false;

            clone.Name = UniqueCopyName(node.Name);
            clone.LocalPosition = node.LocalPosition + new Vector3(0.5f, 0f, 0.5f);
            AddCreatedNode(clone, node.Parent as GraphNode);
            return true;
        }

        public static bool CopySelectedNode()
        {
            var node = GetSelectedSceneNode();
            if (node == null) return false;
            GameInput.ClipboardString = NodeClipboardPrefix + SceneSerializer.NodeToJson(node);
            return true;
        }

        public static bool PasteNode()
        {
            string clip = GameInput.ClipboardString ?? "";
            if (!clip.StartsWith(NodeClipboardPrefix, StringComparison.Ordinal))
                return false;

            var node = SceneSerializer.LoadNodeFromJson(clip.Substring(NodeClipboardPrefix.Length), assignNewStableIds: true);
            if (node == null) return false;

            node.LocalPosition += new Vector3(0.5f, 0f, 0.5f);
            AddCreatedNode(node, EditorGlobals.SelectedNode?.Parent as GraphNode);
            return true;
        }

        private static string UniqueCopyName(string name)
        {
            if (name.EndsWith(" Copy", StringComparison.Ordinal))
                return name + " 2";
            return name + " Copy";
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
