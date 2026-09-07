using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Dropdown picker for scene nodes that carry static mesh geometry.
    /// </summary>
    public class ISceneNodeSelector : UIControl
    {
        public string FieldLabel { get; set; } = "Pick";
        public GraphNode? SelectedNode { get; private set; }
        public Action<GraphNode?>? OnNodeChanged { get; set; }

        private readonly List<GraphNode?> _nodes = new();
        private Dropdown? _activeDropdown;

        public ISceneNodeSelector()
        {
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(200, 24);
            TextScale = 0.72f;
        }

        public void SetSelectedNode(GraphNode? node, bool notify = true)
        {
            if (node != null && !HasMeshGeometry(node))
                node = FindMeshNodeInSubtree(node);

            SelectedNode = node;
            if (notify)
                OnNodeChanged?.Invoke(node);
        }

        public bool TryUseEditorSelection()
        {
            if (EditorGlobals.SelectedNode == null)
                return false;

            SetSelectedNode(EditorGlobals.SelectedNode);
            return SelectedNode != null;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left) return;

            if (_activeDropdown != null && _activeDropdown.Parent == this)
            {
                _activeDropdown.Close();
                _activeDropdown = null;
                return;
            }

            OpenDropdown();
        }

        private void OpenDropdown()
        {
            RefreshNodeList();

            var labels = _nodes.Select(GetNodeLabel).ToList();
            bool hasMeshNodes = _nodes.Count > 1;
            if (!hasMeshNodes)
                labels.Add("(no mesh nodes in scene)");

            float initialHeight = Math.Min(280, labels.Count * 30 + 2);
            int selectedIdx = -1;
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (ReferenceEquals(_nodes[i], SelectedNode))
                {
                    selectedIdx = i;
                    break;
                }
            }

            _activeDropdown = new Dropdown
            {
                Position = new Vector2(0, Size.Y),
                Size = new Vector2(Math.Max(Size.X, 220), initialHeight),
                Items = labels,
                TextScale = TextScale,
                SuppressOutsideClickOnce = true,
                SelectedIndex = selectedIdx
            };
            _activeDropdown.ScrollToIndex(selectedIdx);

            _activeDropdown.OnItemSelected = index =>
            {
                if (index >= 0 && index < _nodes.Count)
                    SetSelectedNode(_nodes[index]);
                _activeDropdown = null;
            };

            if (OwnerUI != null)
            {
                OwnerUI.AddOverlay(_activeDropdown);
                _activeDropdown.Parent = this;
            }
            else
            {
                AddChild(_activeDropdown);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            Vector4 topColor = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
            Vector4 bottomColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            if (IsHovered)
            {
                topColor *= 1.2f;
                bottomColor *= 1.2f;
            }

            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, topColor, bottomColor, null);

            Vector4 borderColor = IsHovered
                ? new Vector4(0.35f, 0.55f, 0.95f, 1.0f)
                : new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
            renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2, borderColor, 1.0f);

            if (font == null) return;

            string text = GetNodeLabel(SelectedNode);
            float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
            float textX = 8f;
            if (!string.IsNullOrEmpty(FieldLabel))
            {
                string prefix = FieldLabel + ": ";
                font.DrawString(renderer, prefix, new Vector2(textX, textY), TextScale, new Vector4(1, 1, 1, 0.5f));
                textX += font.MeasureString(prefix, TextScale).X;
            }

            font.DrawString(renderer, text, new Vector2(textX, textY), TextScale, Vector4.One);

            float arrowX = Size.X - 14;
            float arrowY = Size.Y * 0.5f;
            renderer.DrawLine(new Vector2(arrowX - 4, arrowY - 2), new Vector2(arrowX, arrowY + 2), Vector4.One * 0.6f, 1.5f);
            renderer.DrawLine(new Vector2(arrowX, arrowY + 2), new Vector2(arrowX + 4, arrowY - 2), Vector4.One * 0.6f, 1.5f);
        }

        private void RefreshNodeList()
        {
            _nodes.Clear();
            _nodes.Add(null);

            var graph = EditorGlobals.CurrentGraph;
            if (graph == null) return;

            foreach (var root in graph.Roots)
                CollectMeshNodes(root);
        }

        private void CollectMeshNodes(GraphNode node)
        {
            if (IsExcludedNode(node))
            {
                foreach (var child in node.Children.OfType<GraphNode>())
                    CollectMeshNodes(child);
                return;
            }

            if (node.IsActive && HasMeshGeometry(node))
                _nodes.Add(node);

            foreach (var child in node.Children.OfType<GraphNode>())
                CollectMeshNodes(child);
        }

        public static bool HasStaticMesh(GraphNode node) => HasMeshGeometry(node);

        public static bool HasMeshGeometry(GraphNode node)
        {
            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled) continue;
                if (comp is StaticMeshComponent sm && HasMeshData(sm.Mesh)) return true;
                if (comp is SkeletalMeshComponent sk && HasMeshData(sk.Mesh)) return true;
            }
            return false;
        }

        private static bool HasMeshData(Mesh? mesh) =>
            mesh?.Vertices != null && mesh.Vertices.Length > 0;

        public static GraphNode? FindStaticMeshInSubtree(GraphNode node) => FindMeshNodeInSubtree(node);

        public static GraphNode? FindMeshNodeInSubtree(GraphNode node)
        {
            if (HasMeshGeometry(node)) return node;
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var found = FindMeshNodeInSubtree(child);
                if (found != null) return found;
            }
            return null;
        }

        private static bool IsExcludedNode(GraphNode node)
        {
            if (EditorGlobals.CurrentGraph?.GizmoRoots.Contains(node) == true)
                return true;
            if (string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal))
                return true;
            return string.Equals(node.Name, VirtualEditor.Navigation.NavigationEditor.DebugNodeName, StringComparison.Ordinal);
        }

        public static string GetDisplayName(GraphNode? node) => GetNodeLabel(node);

        private static string GetNodeLabel(GraphNode? node)
        {
            if (node == null) return "(none)";

            var parts = new List<string>();
            GraphNode? curr = node;
            while (curr != null)
            {
                if (!IsExcludedNode(curr))
                    parts.Insert(0, string.IsNullOrEmpty(curr.Name) ? "Node" : curr.Name);
                curr = curr.Parent as GraphNode;
            }

            return parts.Count > 0 ? string.Join("/", parts) : (string.IsNullOrEmpty(node.Name) ? "Node" : node.Name);
        }
    }
}
