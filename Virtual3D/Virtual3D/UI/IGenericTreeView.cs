using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Input;
using Virtual3D.World;
using VirtualEditor.States;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace VirtualEditor.UI
{
    public interface ITreeProvider<T>
    {
        string GetLabel(T item);
        IEnumerable<T> GetChildren(T item);
        bool IsExpanded(T item);
        void SetExpanded(T item, bool expanded);
        bool HasChildren(T item);
        Tex2D? GetIcon(T item);
    }

    public class IGenericTreeView<T> : UIControl where T : class
    {
        private List<T> _roots = new List<T>();
        private readonly List<T> _setRootsScratch = new List<T>();
        private ITreeProvider<T>? _provider;
        
        public ITreeProvider<T>? Provider 
        { 
            get => _provider; 
            set { _provider = value; RequestRebuild(); } 
        }

        public bool SolidBackground { get; set; } = false;

        public Action<T>? OnItemSelected { get; set; }
        public Action<T>? OnItemDoubleClicked { get; set; }
        public Action<T, Vector2>? OnRightClick { get; set; }
        public Action<GraphNode, GraphNode?, GraphNode?>? OnGraphNodeReparented { get; set; }

        /// <summary>
        /// Generic reparent callback. When set, drag/drop reparenting works for any T:
        /// (dragged, newParent) where newParent may be null (become a root).
        /// Return true if the reparent succeeded.
        /// </summary>
        public Func<T, T?, bool>? OnItemReparented { get; set; }

        public T? SelectedItem { get; set; }
        /// <summary>Optional extra multi-select highlight predicate (in addition to <see cref="SelectedItem"/>).</summary>
        public Func<T, bool>? IsItemSelectedExtra { get; set; }
        public float MinHeight { get; set; } = 100f;
        public float RowHeight { get; set; } = 24f;

        private float _lastTotalHeight = 0;
        private bool _contentHeightDirty = true;
        private readonly List<TreeRowPaint> _rowPaint = new();
        private T? _draggedItem;
        private Vector2 _dragStart;
        private bool _isDragging;
        
        private DateTime _lastClickTime = DateTime.MinValue;
        private T? _lastClickedItem;
        // private bool _needsRebuild = true; // Unused, previously causing CS0414 error

        public IGenericTreeView()
        {
            CanBeEdited = false;
        }

        public void SetRoots(IEnumerable<T> roots, bool force = false)
        {
            _setRootsScratch.Clear();
            foreach (var r in roots)
                _setRootsScratch.Add(r);

            if (!force && _setRootsScratch.Count == _roots.Count)
            {
                bool same = true;
                for (int i = 0; i < _roots.Count; i++)
                {
                    if (!ReferenceEquals(_roots[i], _setRootsScratch[i]))
                    {
                        same = false;
                        break;
                    }
                }
                if (same)
                    return;
            }

            _roots.Clear();
            _roots.AddRange(_setRootsScratch);
            RequestRebuild();
        }

        public void RequestRebuild()
        {
            _contentHeightDirty = true;
        }

        public override float GetContentHeight()
        {
            if (!_contentHeightDirty && _lastTotalHeight > 0f)
                return _lastTotalHeight;
            float measured = MeasureContentHeight();
            _lastTotalHeight = Math.Max(measured, MinHeight);
            _contentHeightDirty = false;
            return _lastTotalHeight;
        }

        /// <summary>Walk visible rows to get full tree height (does not depend on last render).</summary>
        private float MeasureContentHeight()
        {
            if (Provider == null) return MinHeight;
            float y = 0f;
            foreach (var root in _roots)
                MeasureNodeRecursive(root, ref y);
            return y;
        }

        private void MeasureNodeRecursive(T item, ref float currentY)
        {
            if (Provider == null) return;
            currentY += RowHeight;
            if (!Provider.IsExpanded(item)) return;
            foreach (var child in Provider.GetChildren(item))
                MeasureNodeRecursive(child, ref currentY);
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            if (Provider == null) return;

            // Prefer measured content height so hit-testing matches scrolled rows.
            // Only the scroll viewport is recorded — a fullscreen scene graph used to emit
            // one command per row for the whole tree and overflow Draw2D on layout restore.
            float contentHeight = GetContentHeight();
            float heightToDraw = Math.Max(contentHeight, MinHeight);
            GetVisibleBand(heightToDraw, out float bandTop, out float bandBottom);
            float bandHeight = Math.Max(0f, bandBottom - bandTop);

            if (SolidBackground)
            {
                var themeBg = GameUI.CurrentTheme.BackgroundColor;
                Vector4 solidColor = new Vector4(themeBg.X * 0.5f, themeBg.Y * 0.5f, themeBg.Z * 0.5f, themeBg.W);
                renderer.DrawRect(new Vector2(0, bandTop), new Vector2(Size.X, bandHeight), solidColor, null);
            }
            else
            {
                int firstRow = Math.Max(0, (int)Math.Floor(bandTop / RowHeight));
                int lastRow = (int)Math.Ceiling(bandBottom / RowHeight);
                int maxRows = heightToDraw > 0f ? (int)Math.Ceiling(heightToDraw / RowHeight) : 0;
                if (lastRow > maxRows) lastRow = maxRows;
                const int maxStripeRows = 512;
                if (lastRow - firstRow > maxStripeRows)
                    lastRow = firstRow + maxStripeRows;

                for (int i = firstRow; i < lastRow; i++)
                {
                    Vector2 rowPos = new Vector2(0, i * RowHeight);
                    Vector2 rowSize = new Vector2(Size.X, RowHeight);
                    Vector4 rowBg = (i % 2 == 0) ? GameUI.CurrentTheme.TreeBright : GameUI.CurrentTheme.TreeDark;
                    renderer.DrawRect(rowPos, rowSize, rowBg, null);
                }
            }

            // Draw vertical column backgrounds for the 3 toggles (bright/dark/bright)
            if (typeof(T) == typeof(GraphNode) && bandHeight > 0f)
            {
                bool isLightTheme = ThemeFactory.KindOf(GameUI.CurrentTheme) is ThemeKind.Light or ThemeKind.LightFlat
                    or ThemeKind.Sky or ThemeKind.One or ThemeKind.Metal;
                Vector4 brightCol = isLightTheme
                    ? new Vector4(0.0f, 0.0f, 0.0f, 0.02f)
                    : new Vector4(1.0f, 1.0f, 1.0f, 0.02f);
                Vector4 darkCol = isLightTheme
                    ? new Vector4(0.0f, 0.0f, 0.0f, 0.06f)
                    : new Vector4(0.0f, 0.0f, 0.0f, 0.15f);

                renderer.DrawRect(new Vector2(Size.X - 62, bandTop), new Vector2(20, bandHeight), brightCol, null);
                renderer.DrawRect(new Vector2(Size.X - 42, bandTop), new Vector2(20, bandHeight), darkCol, null);
                renderer.DrawRect(new Vector2(Size.X - 22, bandTop), new Vector2(20, bandHeight), brightCol, null);
            }

            float currentY = 0;
            _rowPaint.Clear();
            
            foreach (var root in _roots)
            {
                if (!RenderNodeRecursive(renderer, font, root, 0, ref currentY, Vector2.Zero, bandTop, bandBottom))
                    break;
            }

            PaintRows(renderer, font);
        }

        private bool AreItemsEqual(T? a, T? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            
            if (a is FileSystemInfo fsA && b is FileSystemInfo fsB)
            {
                return fsA.FullName.Equals(fsB.FullName, StringComparison.OrdinalIgnoreCase);
            }
            
            return a.Equals(b);
        }

        /// <summary>
        /// Mouse in content-local space. When hosted in <see cref="IScrollContainer"/>,
        /// derive Y from the viewport hit + Content.Position so row picks match the
        /// clipped/scrolled visuals (world-matrix hits can land one row above).
        /// </summary>
        private Vector2 GetHitLocalMouse()
        {
            if (Parent is IScrollContainer scroll)
            {
                Vector2 sp = scroll.LocalMouseHit;
                return new Vector2(sp.X, sp.Y - Position.Y);
            }
            return LocalMouseHit;
        }

        public override bool UpdateLocalMouseHit()
        {
            if (Parent is IScrollContainer scroll)
            {
                if (!IsVisible || !IsEnabled)
                    return false;

                // Parent ProcessInput already refreshed scroll.LocalMouseHit.
                Vector2 sp = scroll.LocalMouseHit;
                LocalMouseHit = new Vector2(sp.X, sp.Y - Position.Y);

                bool inViewport = sp.X >= 0f && sp.X <= scroll.ContentViewportWidth
                    && sp.Y >= 0f && sp.Y <= scroll.Size.Y;
                bool inContent = LocalMouseHit.X >= 0f && LocalMouseHit.X <= Size.X
                    && LocalMouseHit.Y >= 0f && LocalMouseHit.Y <= Size.Y;
                return inViewport && inContent;
            }

            return base.UpdateLocalMouseHit();
        }

        /// <summary>
        /// Content-local Y range that intersects the scroll viewport (plus a small overscan).
        /// Without a scroller, the whole measured tree is the band.
        /// </summary>
        private void GetVisibleBand(float contentHeight, out float top, out float bottom)
        {
            top = 0f;
            bottom = contentHeight;

            float originY = 0f;
            UIControl? node = this;
            IScrollContainer? scroll = null;
            while (node?.Parent is UIControl parent)
            {
                if (parent is IScrollContainer found)
                {
                    scroll = found;
                    break;
                }
                originY += node.Position.Y;
                node = parent;
            }

            if (scroll?.Content == null)
                return;

            float scrollOffset = -scroll.Content.Position.Y;
            float viewTop = scrollOffset - originY;
            float viewBottom = viewTop + Math.Max(0f, scroll.Size.Y);
            const float overscan = 48f;
            top = Math.Max(0f, viewTop - overscan);
            bottom = Math.Min(contentHeight, viewBottom + overscan);
            if (bottom < top)
                bottom = top;
        }

        /// <summary>Returns false once rows fall below the visible band so siblings can stop.</summary>
        private bool RenderNodeRecursive(Draw2D renderer, Virtual3D.Draw.Font? font, T item, int depth, ref float currentY, Vector2 basePos, float visibleTop, float visibleBottom)
        {
            if (Provider == null) return false;
            if (currentY >= visibleBottom)
                return false;

            bool rowVisible = currentY + RowHeight > visibleTop;
            Vector2 nodePos = basePos + new Vector2(0, currentY);
            Vector2 nodeSize = new Vector2(Size.X, RowHeight);

            if (rowVisible)
            {
                bool isDraggedOver = false;
                if (GameUI.DragData != null && IsHovered)
                {
                    var hoveredNode = GetNodeAtPosition(GetHitLocalMouse());
                    if (AreItemsEqual(hoveredNode, item))
                        isDraggedOver = true;
                }

                Vector4 textColor = GameUI.CurrentTheme.TreeViewTextColor;
                if (isDraggedOver)
                    textColor = new Vector4(1.0f, 0.9f, 0.2f, 1.0f);

                float indent = depth * 12.0f;
                float cy = nodePos.Y + (RowHeight / 2.0f);
                float textScale = 0.8f;
                float textY = cy - (font?.Height ?? 14) * textScale / 2.0f + (font?.Ascent ?? 14) * textScale;
                Tex2D? icon = Provider.GetIcon(item);
                float nameOffset = (icon != null) ? 36.0f : 25.0f;
                bool selected = !isDraggedOver
                    && (AreItemsEqual(SelectedItem, item) || (IsItemSelectedExtra?.Invoke(item) ?? false));

                var paint = new TreeRowPaint
                {
                    X = nodePos.X,
                    Y = nodePos.Y,
                    W = nodeSize.X,
                    H = nodeSize.Y,
                    Indent = indent,
                    Cy = cy,
                    TextY = textY,
                    TextScale = textScale,
                    NameOffset = nameOffset,
                    Selected = selected,
                    Dragged = isDraggedOver,
                    HasChildren = Provider.HasChildren(item),
                    Expanded = Provider.IsExpanded(item),
                    Icon = icon,
                    Label = Provider.GetLabel(item),
                    TextColor = textColor
                };

                if (item is GraphNode node && node is not SceneFolderNode)
                {
                    paint.HasToggles = true;
                    paint.Vis = ProceduralIcons.Eye;
                    bool effectivelyVisible = GraphNode.IsEffectivelyVisible(node);
                    paint.VisColor = effectivelyVisible
                        ? new Vector4(0.35f, 0.65f, 1.0f, 1.0f)
                        : new Vector4(0.3f, 0.3f, 0.35f, 0.4f);
                    paint.Phys = ProceduralIcons.Physics;
                    paint.PhysColor = node.PhysicsEnabled
                        ? new Vector4(0.2f, 0.85f, 0.4f, 1.0f)
                        : new Vector4(0.3f, 0.3f, 0.35f, 0.4f);
                    paint.Upd = ProceduralIcons.Play;
                    paint.UpdColor = node.UpdateEnabled
                        ? new Vector4(1.0f, 0.65f, 0.15f, 1.0f)
                        : new Vector4(0.3f, 0.3f, 0.35f, 0.4f);
                }

                _rowPaint.Add(paint);
            }

            currentY += RowHeight;

            if (Provider.IsExpanded(item))
            {
                foreach (var child in Provider.GetChildren(item))
                {
                    if (!RenderNodeRecursive(renderer, font, child, depth + 1, ref currentY, basePos, visibleTop, visibleBottom))
                        return false;
                }
            }

            return true;
        }

        private void PaintRows(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            Vector4 indicatorColor = IsLightTreeTheme()
                ? GameUI.CurrentTheme.TreeViewTextColor
                : Vector4.One;
            Tex2D arrowDown = ProceduralIcons.ArrowDown;
            Tex2D arrowRight = ProceduralIcons.ArrowRight;

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (row.Dragged)
                {
                    renderer.DrawRect(new Vector2(row.X, row.Y), new Vector2(row.W, row.H), new Vector4(0.35f, 0.35f, 0.15f, 0.5f), null);
                    renderer.DrawRectOutline(new Vector2(row.X, row.Y), new Vector2(row.W, row.H), new Vector4(1.0f, 0.9f, 0.2f, 0.8f), 1.0f);
                }
                else if (row.Selected)
                {
                    renderer.DrawRect(new Vector2(row.X, row.Y), new Vector2(row.W, row.H), new Vector4(0.18f, 0.35f, 0.55f, 0.9f), null);
                    renderer.DrawRectOutline(new Vector2(row.X, row.Y), new Vector2(row.W, row.H), new Vector4(0.3f, 0.55f, 0.8f, 0.8f), 1.0f);
                }
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasChildren || !row.Expanded)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.Indent + 3f, row.Cy - 8f), new Vector2(16, 16), indicatorColor, arrowDown);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasChildren || row.Expanded)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.Indent + 3f, row.Cy - 8f), new Vector2(16, 16), indicatorColor, arrowRight);
            }

            _rowPaint.Sort(static (a, b) =>
            {
                int ha = a.Icon == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a.Icon);
                int hb = b.Icon == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b.Icon);
                return ha.CompareTo(hb);
            });

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (row.Icon == null)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.Indent + 16f, row.Cy - 8f), new Vector2(16, 16), indicatorColor, row.Icon);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (string.IsNullOrEmpty(row.Label))
                    continue;
                font?.DrawString(renderer, row.Label, new Vector2(row.X + row.Indent + row.NameOffset, row.TextY), row.TextScale, row.TextColor);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasToggles || row.Vis == null)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 62, row.Cy - 8), new Vector2(16, 16), row.VisColor, row.Vis);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasToggles || row.Phys == null)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 42, row.Cy - 8), new Vector2(16, 16), row.PhysColor, row.Phys);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasToggles || row.Upd == null)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 22, row.Cy - 8), new Vector2(16, 16), row.UpdColor, row.Upd);
            }
        }

        private struct TreeRowPaint
        {
            public float X, Y, W, H, Indent, Cy, TextY, TextScale, NameOffset;
            public bool Selected, Dragged, HasChildren, Expanded, HasToggles;
            public Tex2D? Icon;
            public string Label;
            public Vector4 TextColor;
            public Tex2D? Vis, Phys, Upd;
            public Vector4 VisColor, PhysColor, UpdColor;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (Provider == null) return;

            if (button == MouseButton.Left)
            {
                Vector2 localMouse = GetHitLocalMouse();
                
                float currentY = 0;
                T? clickedItem = null;
                bool clickedToggle = false;

                foreach (var root in _roots)
                {
                    if (FindClickedNode(root, 0, ref currentY, localMouse, out clickedItem, out clickedToggle)) break;
                }

                if (clickedItem != null)
                {
                    if (clickedItem is SceneFolderNode)
                    {
                        // Folder rows: expand chevron or click-to-toggle via OnItemSelected — no property toggles / drag.
                        if (clickedToggle)
                        {
                            Provider.SetExpanded(clickedItem, !Provider.IsExpanded(clickedItem));
                            RequestRebuild();
                        }
                        else
                        {
                            _draggedItem = clickedItem;
                            _dragStart = GameInput.MousePosition;
                            _isDragging = true;
                        }
                        return;
                    }

                    if (clickedItem is GraphNode node)
                    {
                        float localX = localMouse.X;
                        if (localX >= Size.X - 22 && localX < Size.X - 6)
                        {
                            node.UpdateEnabled = !node.UpdateEnabled;
                            if (EditorGlobals.CurrentGraph != null)
                            {
                                EditorGlobals.CurrentGraph.IsDirty = true;
                            }
                            return;
                        }
                        else if (localX >= Size.X - 42 && localX < Size.X - 26)
                        {
                            node.PhysicsEnabled = !node.PhysicsEnabled;
                            if (EditorGlobals.CurrentGraph != null)
                            {
                                EditorGlobals.CurrentGraph.StructureDirty = true;
                                EditorGlobals.CurrentGraph.InvalidateBVH();
                                EditorGlobals.CurrentGraph.IsDirty = true;
                            }
                            return;
                        }
                        else if (localX >= Size.X - 62 && localX < Size.X - 46)
                        {
                            node.IsVisible = !node.IsVisible;
                            return;
                        }
                    }

                    if (clickedToggle)
                    {
                        Provider.SetExpanded(clickedItem, !Provider.IsExpanded(clickedItem));
                        RequestRebuild();
                    }
                    else
                    {
                        _draggedItem = clickedItem;
                        _dragStart = GameInput.MousePosition;
                        _isDragging = true;
                    }
                }
            }
            else if (button == MouseButton.Right)
            {
                Vector2 localMouse = GetHitLocalMouse();
                
                float currentY = 0;
                T? clickedItem = null;
                bool clickedToggle = false;

                foreach (var root in _roots)
                {
                    if (FindClickedNode(root, 0, ref currentY, localMouse, out clickedItem, out clickedToggle)) break;
                }

                if (clickedItem != null)
                {
                    // For right click we still need screen position for the menu
                    OnRightClick?.Invoke(clickedItem, GameInput.MousePosition);
                }
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            if (_isDragging && _draggedItem != null && GameUI.DragData == null)
            {
                if (_draggedItem is SceneFolderNode)
                {
                    // Folder headers are not draggable.
                    return;
                }

                if (Vector2.Distance(position, _dragStart) > 20.0f)
                {
                    var item = _draggedItem;
                    int multiCount = 1;
                    if (item is GraphNode draggedNode
                        && EditorGlobals.SelectedNodes.Count > 1
                        && EditorGlobals.SelectedNodes.Any(n => ReferenceEquals(n, draggedNode)))
                    {
                        multiCount = EditorGlobals.SelectedNodes.Count(n =>
                            n != null && n is not SceneFolderNode && !IsSceneGraphNodeBlocked(n));
                        if (multiCount < 1) multiCount = 1;
                    }

                    string label = Provider?.GetLabel(item) ?? "Node";
                    if (multiCount > 1)
                        label = $"{label} (+{multiCount - 1})";
                    var font = GameUI.CurrentFont;
                    Vector2 textSize = font != null ? font.MeasureString(label, 0.8f) : new Vector2(120, 16);
                    Vector2 previewSize = textSize + new Vector2(36, 20);
                    GameUI.StartDrag(item, this, (r, origin) => {
                        if (font != null && Provider != null) {
                            var size = font.MeasureString(label, 0.8f) + new Vector2(20, 10);
                            r.DrawRect(origin, size, new Vector4(0.12f, 0.12f, 0.15f, 0.85f), null);
                            r.DrawRectOutline(origin, size, new Vector4(0.3f, 0.5f, 1.0f, 0.8f), 1f);
                            font.DrawString(r, label, origin + new Vector2(10, 5 + font.Ascent * 0.8f), 0.8f, Vector4.One);
                        }
                    }, previewSize, new Vector2(16, 16));
                    _isDragging = false;
                    _draggedItem = null;
                }
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                T? clickedItem = null;
                if (_isDragging)
                {
                    _isDragging = false;
                    if (GameUI.DragData == null && _draggedItem != null)
                    {
                        clickedItem = _draggedItem;
                    }
                    _draggedItem = null;
                }
                else if (_draggedItem != null)
                {
                    clickedItem = _draggedItem;
                    _draggedItem = null;
                }
                
                if (clickedItem != null)
                {
                    OnItemSelected?.Invoke(clickedItem);
                }
                
                if (GameUI.DragSource == this)
                {
                    GameUI.EndDrag();
                }
            }
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == MouseButton.Left && Provider != null)
            {
                Vector2 localMouse = GetHitLocalMouse();
                float currentY = 0;
                T? clickedItem = null;
                bool clickedToggle = false;

                foreach (var root in _roots)
                {
                    if (FindClickedNode(root, 0, ref currentY, localMouse, out clickedItem, out clickedToggle)) break;
                }

                if (clickedItem != null && !clickedToggle)
                {
                    OnItemDoubleClicked?.Invoke(clickedItem);
                }
            }
        }

        private bool FindClickedNode(T item, int depth, ref float currentY, Vector2 localMouse, out T? clicked, out bool toggle)
        {
            clicked = null;
            toggle = false;

            if (Provider == null) return false;

            if (localMouse.Y >= currentY && localMouse.Y < currentY + RowHeight)
            {
                clicked = item;
                float indent = depth * 12.0f;
                if (localMouse.X >= indent && localMouse.X < indent + 20) toggle = true;
                return true;
            }
            currentY += RowHeight;

            if (Provider.IsExpanded(item))
            {
                foreach (var child in Provider.GetChildren(item))
                {
                    if (FindClickedNode(child, depth + 1, ref currentY, localMouse, out clicked, out toggle)) return true;
                }
            }
            return false;
        }

        public T? GetNodeAtPosition(Vector2 localMouse)
        {
            if (Provider == null) return null;
            float currentY = 0;
            T? clickedItem = null;
            bool clickedToggle = false;
            foreach (var root in _roots)
            {
                if (FindClickedNode(root, 0, ref currentY, localMouse, out clickedItem, out clickedToggle))
                {
                    return clickedItem;
                }
            }
            return null;
        }

        public void SetSelected(T? item)
        {
            SelectedItem = item;
        }

        private static bool IsLightTreeTheme() =>
            ThemeFactory.KindOf(GameUI.CurrentTheme) is ThemeKind.Light or ThemeKind.LightFlat
                or ThemeKind.Sky or ThemeKind.One or ThemeKind.Metal;

        /// <summary>
        /// Y offset of <paramref name="item"/> in tree content space, or -1 if not found / collapsed away.
        /// </summary>
        public float GetItemContentY(T item)
        {
            if (Provider == null || item == null)
                return -1f;

            float y = 0f;
            foreach (var root in _roots)
            {
                if (TryGetItemContentY(root, item, ref y, out float itemY))
                    return itemY;
            }
            return -1f;
        }

        private bool TryGetItemContentY(T node, T target, ref float currentY, out float itemY)
        {
            itemY = -1f;
            if (Provider == null)
                return false;

            if (AreItemsEqual(node, target))
            {
                itemY = currentY;
                return true;
            }

            currentY += RowHeight;
            if (!Provider.IsExpanded(node))
                return false;

            foreach (var child in Provider.GetChildren(node))
            {
                if (TryGetItemContentY(child, target, ref currentY, out itemY))
                    return true;
            }
            return false;
        }

        public bool TryReparentDroppedNode(GraphNode dragged, Vector2 localMouse)
        {
            if (typeof(T) != typeof(GraphNode))
                return false;

            GraphNode? target = GetNodeAtPosition(localMouse) as GraphNode;
            return TryReparentGraphNode(dragged, target);
        }

        public override void OnDrop(object data)
        {
            Vector2 hit = GetHitLocalMouse();
            if (data is GraphNode dragged && TryReparentDroppedNode(dragged, hit))
                return;

            if (data is T genericDragged && OnItemReparented != null)
            {
                if (TryReparentDroppedItem(genericDragged, hit))
                    return;
            }

            base.OnDrop(data);
        }

        /// <summary>Generic drag-reparent for any tree item type when <see cref="OnItemReparented"/> is set.</summary>
        public bool TryReparentDroppedItem(T dragged, Vector2 localMouse)
        {
            if (OnItemReparented == null)
                return false;

            T? target = GetNodeAtPosition(localMouse);
            if (target != null && AreItemsEqual(dragged, target))
                return false;

            if (!OnItemReparented(dragged, target))
                return false;

            if (target != null)
                Provider?.SetExpanded(target, true);

            SetSelected(dragged);
            OnItemSelected?.Invoke(dragged);
            RequestRebuild();
            return true;
        }

        private static bool IsAncestorOf(GraphNode ancestor, GraphNode node)
        {
            var p = node.Parent as GraphNode;
            while (p != null)
            {
                if (p == ancestor)
                    return true;
                p = p.Parent as GraphNode;
            }
            return false;
        }

        private static bool IsSceneGraphNodeBlocked(GraphNode node)
        {
            return node is SceneFolderNode
                || node.IsEditorTransient
                || string.Equals(node.Name, "Translation Gizmo", StringComparison.Ordinal)
                || string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal);
        }

        /// <summary>
        /// Nodes affected by a folder drop: all current selection if the drag is part of a multi-select,
        /// otherwise just the dragged node.
        /// </summary>
        private static List<GraphNode> CollectNodesForFolderDrop(GraphNode dragged)
        {
            var selected = EditorGlobals.SelectedNodes;
            if (selected.Count > 1 && selected.Any(n => ReferenceEquals(n, dragged)))
            {
                var list = new List<GraphNode>(selected.Count);
                foreach (var n in selected)
                {
                    if (n == null || IsSceneGraphNodeBlocked(n)) continue;
                    if (list.Exists(x => ReferenceEquals(x, n))) continue;
                    list.Add(n);
                }
                if (list.Count > 0)
                    return list;
            }

            return new List<GraphNode> { dragged };
        }

        /// <summary>
        /// Makes <paramref name="node"/> a scene root and sets its FolderName.
        /// Returns the previous parent (if any).
        /// </summary>
        private static GraphNode? AssignNodeToFolder(GameGraph graph, GraphNode node, string folderKey)
        {
            GraphNode? oldParent = node.Parent as GraphNode;
            if (oldParent != null)
                oldParent.RemoveChild(node);
            if (!graph.Roots.Contains(node))
                graph.AddRoot(node);

            if (!string.Equals(SceneGraphProvider.NormalizeFolderName(node.FolderName), folderKey, StringComparison.OrdinalIgnoreCase))
                node.FolderName = folderKey;

            string key = SceneGraphProvider.NormalizeFolderName(folderKey);
            if (!string.IsNullOrEmpty(key))
            {
                if (graph.SceneFolders == null)
                    graph.SceneFolders = new List<string>();
                if (!graph.SceneFolders.Any(f =>
                        string.Equals(SceneGraphProvider.NormalizeFolderName(f), key, StringComparison.OrdinalIgnoreCase)))
                    graph.SceneFolders.Add(key);
            }

            return oldParent;
        }

        /// <summary>
        /// GPU particle emitters cache world pose separately from GraphNode.WorldMatrix.
        /// After scene-tree reparent, force a sync so FX follow the new parent immediately.
        /// </summary>
        private static void SyncParticleFxAfterReparent(GraphNode node)
        {
            void Walk(GraphNode n)
            {
                if (n is ParticleFXNode pfx)
                {
                    foreach (var fx in pfx.Effects)
                        fx.SyncGpuEmitters();
                }
                else if (n is ParticleEffectInstance fx)
                {
                    fx.SyncGpuEmitters();
                }

                foreach (var child in n.Children.OfType<GraphNode>())
                    Walk(child);
            }

            Walk(node);
        }

        private bool TryReparentGraphNode(GraphNode dragged, GraphNode? target)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || dragged is SceneFolderNode || IsSceneGraphNodeBlocked(dragged))
                return false;

            // Drop onto a folder header → assign FolderName and keep/make root (no transform parent).
            // If multiple nodes are selected and the drag includes one of them, apply to all selected.
            if (target is SceneFolderNode folder)
            {
                var nodes = CollectNodesForFolderDrop(dragged);
                GraphNode? lastOldParent = null;
                foreach (var node in nodes)
                {
                    lastOldParent = AssignNodeToFolder(graph, node, folder.FolderKey);
                    SyncParticleFxAfterReparent(node);
                    OnGraphNodeReparented?.Invoke(node, lastOldParent, null);
                }

                graph.StructureDirty = true;
                graph.IsDirty = true;
                graph.InvalidateBVH();
                Provider?.SetExpanded((T)(object)folder, true);

                if (nodes.Count > 1)
                    EditorGlobals.SetNodeSelection(nodes, dragged);
                else
                {
                    EditorGlobals.SelectedNode = dragged;
                    EditorGlobals.SelectedObject = dragged;
                }

                SetSelected((T)(object)dragged);
                VirtualEditor.GlobalWindows.Properties?.ForceRefresh();
                RequestRebuild();
                return true;
            }

            if (target != null && IsSceneGraphNodeBlocked(target))
                return false;

            if (target != null && (ReferenceEquals(dragged, target) || IsAncestorOf(dragged, target)))
                return false;

            GraphNode? prevParent = dragged.Parent as GraphNode;
            bool wasRootNode = dragged.Parent == null && graph.Roots.Contains(dragged);

            if (target == null)
            {
                if (wasRootNode)
                {
                    // Already a root — dropping on empty clears folder grouping.
                    if (!string.IsNullOrWhiteSpace(dragged.FolderName))
                    {
                        dragged.FolderName = "";
                        graph.IsDirty = true;
                        RequestRebuild();
                    }
                    return true;
                }

                if (prevParent != null)
                    prevParent.RemoveChild(dragged);

                graph.AddRoot(dragged);
                dragged.FolderName = "";
            }
            else
            {
                if (wasRootNode)
                    graph.RemoveRoot(dragged);

                target.AttachChildPreserveWorld(dragged);
                Provider?.SetExpanded((T)(object)target, true);
            }

            graph.StructureDirty = true;
            graph.IsDirty = true;
            graph.InvalidateBVH();

            // Particle FX keep a separate GPU emitter pose — re-sync after hierarchy change.
            SyncParticleFxAfterReparent(dragged);

            OnGraphNodeReparented?.Invoke(dragged, prevParent, target);

            EditorGlobals.SelectedNode = dragged;
            EditorGlobals.SelectedObject = dragged;
            SetSelected((T)(object)dragged);
            RequestRebuild();

            return true;
        }
    }
}
