using System;
using System.Collections.Generic;
using System.Linq;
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
            => ResetNodeRotation(GetSelectedSceneNode());

        public static void ResetNodeRotation(GraphNode? node)
        {
            if (node == null || !CanDeleteNode(node)) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            node.EulerRotation = Vector3.Zero;
            node.UpdateWorldTransform(Matrix4.Identity);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Reset Rotation"));
        }

        public static void ResetNodeTransform(GraphNode? node)
        {
            if (node == null || !CanDeleteNode(node)) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            node.LocalPosition = Vector3.Zero;
            node.EulerRotation = Vector3.Zero;
            node.LocalScale = Vector3.One;
            node.UpdateWorldTransform(Matrix4.Identity);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Reset Transform"));
        }

        public static void SnapNodeToGround(GraphNode? node)
        {
            if (node == null || !CanDeleteNode(node)) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            Vector3 world = node.WorldPosition;
            world.Y = 0f;
            ApplyWorldTransform(node, world, node.WorldRotation);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Snap To Ground"));
        }

        private static Vector3? _copiedWorldPosition;
        private static Matrix4? _copiedWorldRotation;
        private static Vector3? _copiedLocalScale;

        public static void CopyNodeWorldTransform(GraphNode? node)
        {
            if (node == null) return;
            _copiedWorldPosition = node.WorldPosition;
            _copiedWorldRotation = node.WorldRotation;
            _copiedLocalScale = node.LocalScale;
        }

        public static bool CanPasteWorldTransform => _copiedWorldPosition.HasValue;

        public static void PasteNodeWorldTransform(GraphNode? node)
        {
            if (node == null || !CanDeleteNode(node) || !_copiedWorldPosition.HasValue) return;

            Vector3 oldPos = node.LocalPosition;
            Matrix4 oldRot = node.LocalRotation;
            Vector3 oldScale = node.LocalScale;
            ApplyWorldTransform(node, _copiedWorldPosition.Value, _copiedWorldRotation ?? node.WorldRotation);
            if (_copiedLocalScale.HasValue)
                node.LocalScale = _copiedLocalScale.Value;
            node.UpdateWorldTransform(Matrix4.Identity);
            HistoryManager.PushExecuted(new NodeTransformCommand(
                node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Paste World Transform"));
        }

        public static void RenameNode(GraphNode? node, string newName)
        {
            if (node == null || !CanDeleteNode(node)) return;
            string trimmed = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(node.Name, trimmed, StringComparison.Ordinal))
                return;
            node.Name = trimmed;
            var graph = EditorGlobals.CurrentGraph;
            if (graph != null)
            {
                graph.IsDirty = true;
                GlobalWindows.SceneGraph?.NotifyGraphStructureChanged();
                GlobalWindows.Properties?.ForceRefresh();
            }
        }

        public static void SetNodeVisible(GraphNode? node, bool visible)
        {
            if (node == null || !CanDeleteNode(node)) return;
            if (node.IsVisible == visible) return;
            node.IsVisible = visible;
            RefreshScene();
        }

        public static void ToggleNodeVisible(GraphNode? node)
            => SetNodeVisible(node, node != null && !node.IsVisible);

        public static void SetNodeStatic(GraphNode? node, bool isStatic)
        {
            if (node == null || !CanDeleteNode(node)) return;
            if (node.IsStatic == isStatic) return;
            node.IsStatic = isStatic;
            RefreshScene();
            GlobalWindows.Properties?.ForceRefresh();
        }

        public static void SetNodeCastShadows(GraphNode? node, bool cast)
        {
            if (node == null || !CanDeleteNode(node)) return;
            if (node.CastShadows == cast) return;
            node.CastShadows = cast;
            RefreshScene();
            GlobalWindows.Properties?.ForceRefresh();
        }

        public static void SetNodeActive(GraphNode? node, bool active)
        {
            if (node == null || !CanDeleteNode(node)) return;
            if (node.IsActive == active) return;
            node.IsActive = active;
            RefreshScene();
            GlobalWindows.Properties?.ForceRefresh();
        }

        private static readonly List<(GraphNode Node, bool WasVisible)> _hideOthersBackup = new();

        public static void HideUnselected(GraphNode? keep)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || keep == null) return;

            var keepSet = new HashSet<GraphNode>(EditorGlobals.SelectedNodes ?? Array.Empty<GraphNode>());
            if (keepSet.Count == 0)
                keepSet.Add(keep);

            _hideOthersBackup.Clear();
            void Walk(GraphNode n)
            {
                if (CanDeleteNode(n) && !keepSet.Contains(n) && n.IsVisible)
                {
                    _hideOthersBackup.Add((n, true));
                    n.IsVisible = false;
                }
                foreach (var c in n.Children)
                {
                    if (c is GraphNode gn) Walk(gn);
                }
            }
            foreach (var root in graph.Roots)
            {
                if (root is GraphNode gn) Walk(gn);
            }
            RefreshScene(graph);
        }

        public static void RestoreHiddenFromHideOthers()
        {
            if (_hideOthersBackup.Count == 0) return;
            foreach (var (n, was) in _hideOthersBackup)
            {
                if (n != null) n.IsVisible = was;
            }
            _hideOthersBackup.Clear();
            RefreshScene();
        }

        public static void ShowAllNodes()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null) return;
            void Walk(GraphNode n)
            {
                if (CanDeleteNode(n) && !n.IsVisible)
                    n.IsVisible = true;
                foreach (var c in n.Children)
                {
                    if (c is GraphNode gn) Walk(gn);
                }
            }
            foreach (var root in graph.Roots)
            {
                if (root is GraphNode gn) Walk(gn);
            }
            _hideOthersBackup.Clear();
            RefreshScene(graph);
        }

        public static bool MakeNodeRoot(GraphNode? node)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || node == null || !CanDeleteNode(node)) return false;
            if (node.Parent == null && graph.Roots.Contains(node)) return true;

            if (node.Parent is GraphNode parent)
                parent.RemoveChild(node);
            graph.AddRoot(node);
            node.FolderName = "";
            RefreshScene(graph);
            GlobalWindows.SceneGraph?.NotifyGraphStructureChanged();
            return true;
        }

        public static bool ParentNodeUnder(GraphNode? child, GraphNode? newParent)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || child == null || newParent == null || !CanDeleteNode(child) || !CanDeleteNode(newParent))
                return false;
            if (ReferenceEquals(child, newParent) || IsAncestorOf(child, newParent))
                return false;

            bool wasRoot = child.Parent == null && graph.Roots.Contains(child);
            if (wasRoot)
                graph.RemoveRoot(child);
            else if (child.Parent is GraphNode oldParent)
                oldParent.RemoveChild(child);

            newParent.AttachChildPreserveWorld(child);
            RefreshScene(graph);
            GlobalWindows.SceneGraph?.NotifyGraphStructureChanged();
            return true;
        }

        public static bool ParentSelectionUnder(GraphNode? newParent)
        {
            if (newParent == null || !CanDeleteNode(newParent)) return false;
            var selected = EditorGlobals.SelectedNodes;
            if (selected == null || selected.Count == 0) return false;

            bool any = false;
            foreach (var n in selected.ToArray())
            {
                if (ReferenceEquals(n, newParent)) continue;
                if (ParentNodeUnder(n, newParent))
                    any = true;
            }
            return any;
        }

        public static void SelectParent(GraphNode? node)
        {
            if (node?.Parent is GraphNode parent && CanDeleteNode(parent))
            {
                EditorGlobals.SetSelection(parent, parent, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
            }
        }

        public static void SelectChildren(GraphNode? node)
        {
            if (node == null) return;
            var kids = new List<GraphNode>();
            foreach (var c in node.Children)
            {
                if (c is GraphNode gn && CanDeleteNode(gn))
                    kids.Add(gn);
            }
            if (kids.Count == 0) return;
            EditorGlobals.SetNodeSelection(kids, kids[0]);
            GlobalWindows.Properties?.ForceRefresh();
        }

        private static bool IsAncestorOf(GraphNode ancestor, GraphNode descendant)
        {
            GraphNode? p = descendant.Parent as GraphNode;
            while (p != null)
            {
                if (ReferenceEquals(p, ancestor)) return true;
                p = p.Parent as GraphNode;
            }
            return false;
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

        public static bool MergeSelectedNodes()
            => EditorNodeMerge.MergeSelectedNodes();

        public static bool CanMergeSelectedNodes()
            => EditorNodeMerge.CanMergeSelected();

        public static bool DuplicateSelectedNode()
        {
            var node = GetSelectedSceneNode();
            if (node == null) return false;

            var clone = SceneSerializer.CloneNode(node);
            if (clone == null) return false;

            clone.Name = UniqueCopyName(node.Name);
            clone.LocalPosition = node.LocalPosition + new Vector3(0.5f, 0f, 0.5f);

            // ParticleFX layers are transient children — ensure asset path + GPU bind after clone.
            if (clone is ParticleFXNode clonedFx)
                FinalizeClonedParticleFx(clonedFx, node as ParticleFXNode);

            AddCreatedNode(clone, node.Parent as GraphNode);
            return true;
        }

        private static void FinalizeClonedParticleFx(ParticleFXNode clone, ParticleFXNode? source)
        {
            if (source != null && string.IsNullOrWhiteSpace(clone.FxAssetPath)
                && !string.IsNullOrWhiteSpace(source.FxAssetPath))
            {
                clone.SceneFxOverrides = source.SceneFxOverrides;
                clone.LayerDisplayNames = source.LayerDisplayNames;
                clone.FxAssetPath = source.FxAssetPath;
            }
            else if (clone.Effects.Count == 0 && !string.IsNullOrWhiteSpace(clone.FxAssetPath))
            {
                clone.ReloadAsset();
            }

            var particles = ResolveEditorParticleSystem();
            if (particles != null)
                clone.BindParticleSystem(particles);
        }

        private static Virtual3D.Draw.Particles.ParticleSystemManager? ResolveEditorParticleSystem()
        {
            try
            {
                var legacy = Virtual3D.Draw.GameRendererRust.ResolveLegacy(GlobalWindows.SceneView?.GameRenderer);
                return legacy?.RasterManager?.ParticleSystem;
            }
            catch
            {
                return null;
            }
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
            if (node is ParticleFXNode pastedFx)
                FinalizeClonedParticleFx(pastedFx, source: null);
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
