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
        private float _rowHeight = 24f;
        /// <summary>Base row height; flat (Modern) chrome adds <see cref="FlatRowPadding"/> for roomier lists.</summary>
        public float RowHeight
        {
            get => _rowHeight + (GameUI.CurrentTheme?.FlatChrome == true ? FlatRowPadding : 0f);
            set { _rowHeight = value; _contentHeightDirty = true; }
        }
        public const float FlatRowPadding = 4f;
        private float _measuredRowHeight;
        private T? _paintHover;
        private T? _fadeHover;
        private float _hoverFade;
        private float _selTargetY = -1f;
        private float _selDrawY = -1f;

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = (float)args.Time;

            if (!AreItemsEqual(_fadeHover, _paintHover))
            {
                _fadeHover = _paintHover;
                _hoverFade = 0f;
            }
            _hoverFade = UIAnim.Approach(_hoverFade, _paintHover != null ? 1f : 0f, dt, UIAnim.Fast);

            if (_selTargetY < 0f)
                _selDrawY = -1f;
            else if (_selDrawY < 0f || Math.Abs(_selDrawY - _selTargetY) > RowHeight * 12f)
                _selDrawY = _selTargetY;
            else
                _selDrawY = UIAnim.Approach(_selDrawY, _selTargetY, dt, UIAnim.Medium);
        }

        private float _lastTotalHeight = 0;
        private bool _contentHeightDirty = true;
        private bool _flatDirty = true;
        private readonly List<FlatRow> _flat = new();
        private readonly List<TreeRowPaint> _rowPaint = new();
        /// <summary>DFS ancestor chain for GraphNode Vis/Phys/Update icon display (paint only).</summary>
        private readonly List<(int Depth, bool Vis, bool Phys, bool Upd)> _gnDisplayStack = new();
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
            _flatDirty = true;
        }

        public override float GetContentHeight()
        {
            EnsureFlat();
            return _lastTotalHeight;
        }

        /// <summary>
        /// One row per visible tree entry. Rebuilt when roots or expansion change,
        /// then drawing and hit-testing index into this list so a row cannot be skipped.
        /// </summary>
        private void EnsureFlat()
        {
            if (_measuredRowHeight != RowHeight)
                _contentHeightDirty = true;
            if (!_flatDirty && !_contentHeightDirty)
                return;
            _measuredRowHeight = RowHeight;

            _flat.Clear();
            if (Provider != null)
            {
                for (int i = 0; i < _roots.Count; i++)
                    AppendFlat(_roots[i], 0);
            }

            _flatDirty = false;
            _lastTotalHeight = Math.Max(_flat.Count * RowHeight, MinHeight);
            _contentHeightDirty = false;
        }

        private void AppendFlat(T item, int depth)
        {
            if (Provider == null)
                return;

            bool hasChildren = Provider.HasChildren(item);
            bool expanded = hasChildren && Provider.IsExpanded(item);
            _flat.Add(new FlatRow
            {
                Item = item,
                Depth = depth,
                HasChildren = hasChildren,
                Expanded = expanded
            });

            if (!expanded)
                return;

            foreach (var child in Provider.GetChildren(item))
                AppendFlat(child, depth + 1);
        }

        private bool TryFlatIndex(float localY, out int index)
        {
            EnsureFlat();
            if (localY < 0f || _flat.Count == 0 || RowHeight <= 0f)
            {
                index = -1;
                return false;
            }

            index = (int)(localY / RowHeight);
            if ((uint)index >= (uint)_flat.Count)
            {
                index = -1;
                return false;
            }

            return true;
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            if (Provider == null) return;

            EnsureFlat();
            // Only the scroll viewport is recorded. Walking every row and stopping at the
            // first one past the band used to drop later siblings, so rows vanished until
            // a collapse rebuilt the height.
            float contentHeight = Math.Max(_flat.Count * RowHeight, MinHeight);
            GetVisibleBand(contentHeight, out float bandTop, out float bandBottom);
            float bandHeight = Math.Max(0f, bandBottom - bandTop);
            int firstRow = 0;
            int lastRow = 0;
            if (_flat.Count > 0 && RowHeight > 0f)
            {
                firstRow = Math.Max(0, (int)Math.Floor(bandTop / RowHeight));
                if (firstRow > _flat.Count) firstRow = _flat.Count;
                lastRow = (int)Math.Ceiling(bandBottom / RowHeight);
                if (lastRow > _flat.Count) lastRow = _flat.Count;
                if (lastRow < firstRow) lastRow = firstRow;
            }

            if (SolidBackground)
            {
                var themeBg = GameUI.CurrentTheme.BackgroundColor;
                Vector4 solidColor = new Vector4(themeBg.X * 0.5f, themeBg.Y * 0.5f, themeBg.Z * 0.5f, themeBg.W);
                renderer.DrawRect(new Vector2(0, bandTop), new Vector2(Size.X, bandHeight), solidColor, null);
            }
            else
            {
                for (int i = firstRow; i < lastRow; i++)
                {
                    Vector2 rowPos = new Vector2(0, i * RowHeight);
                    Vector2 rowSize = new Vector2(Size.X, RowHeight);
                    Vector4 rowBg = (i % 2 == 0) ? GameUI.CurrentTheme.TreeBright : GameUI.CurrentTheme.TreeDark;
                    renderer.DrawRect(rowPos, rowSize, rowBg, null);
                }
            }

            // Draw vertical column backgrounds for the 3 toggles (bright/dark/bright)
            if (typeof(T) == typeof(GraphNode) && bandHeight > 0f && !GameUI.CurrentTheme.FlatChrome)
            {
                bool isLightTheme = ThemeFactory.IsLightTheme(GameUI.CurrentTheme);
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

            _rowPaint.Clear();
            _selTargetY = GameUI.CurrentTheme.FlatChrome && SelectedItem != null ? GetItemContentY(SelectedItem) : -1f;
            _paintHover = GameUI.DragData == null && IsHovered && GameUI.CurrentTheme.FlatChrome
                ? GetNodeAtPosition(GetHitLocalMouse())
                : default;
            T? dragHover = null;
            if (GameUI.DragData != null && IsHovered)
            {
                dragHover = GetNodeAtPosition(GetHitLocalMouse());
                // Layers may only nest under layers — suppress highlight on node rows.
                if (GameUI.DragData is SceneFolderNode
                    && dragHover is GraphNode hoverNode
                    && hoverNode is not SceneFolderNode)
                {
                    dragHover = null;
                }
            }

            // Scene Graph: seed ancestor Vis/Phys/Update from rows above the viewport so
            // scrolled children still dim correctly without O(depth) walks per visible row.
            if (typeof(T) == typeof(GraphNode))
            {
                _gnDisplayStack.Clear();
                for (int i = 0; i < lastRow; i++)
                {
                    FlatRow row = _flat[i];
                    while (_gnDisplayStack.Count > 0 && _gnDisplayStack[_gnDisplayStack.Count - 1].Depth >= row.Depth)
                        _gnDisplayStack.RemoveAt(_gnDisplayStack.Count - 1);

                    bool emit = i >= firstRow;
                    if (row.Item is SceneFolderNode layer)
                    {
                        if (emit)
                            _rowPaint.Add(BuildRowPaint(row, i * RowHeight, font, dragHover));
                        continue;
                    }

                    if (row.Item is GraphNode node)
                    {
                        bool parentVis = _gnDisplayStack.Count == 0 || _gnDisplayStack[_gnDisplayStack.Count - 1].Vis;
                        bool parentPhys = _gnDisplayStack.Count == 0 || _gnDisplayStack[_gnDisplayStack.Count - 1].Phys;
                        bool parentUpd = _gnDisplayStack.Count == 0 || _gnDisplayStack[_gnDisplayStack.Count - 1].Upd;

                        bool chainVis = parentVis && node.IsActive && node.IsVisible;
                        bool chainPhys = parentPhys && node.PhysicsEnabled;
                        bool chainUpd = parentUpd && node.UpdateEnabled;
                        _gnDisplayStack.Add((row.Depth, chainVis, chainPhys, chainUpd));

                        if (!emit)
                            continue;

                        var graph = node.Graph;
                        bool dispVis = chainVis && (graph == null || graph.IsNodeLayerVisible(node));
                        bool dispPhys = chainPhys && (graph == null || graph.IsNodeLayerPhysicsEnabled(node));
                        bool dispUpd = chainUpd && (graph == null || graph.IsNodeLayerUpdateEnabled(node));
                        _rowPaint.Add(BuildRowPaint(row, i * RowHeight, font, dragHover, dispVis, dispPhys, dispUpd));
                        continue;
                    }

                    if (emit)
                        _rowPaint.Add(BuildRowPaint(row, i * RowHeight, font, dragHover));
                }
            }
            else
            {
                for (int i = firstRow; i < lastRow; i++)
                    _rowPaint.Add(BuildRowPaint(_flat[i], i * RowHeight, font, dragHover));
            }

            PaintRows(renderer, font);
        }

        private static readonly Vector4 ToggleVisOn = new Vector4(0.35f, 0.65f, 1.0f, 1.0f);
        private static readonly Vector4 TogglePhysOn = new Vector4(0.2f, 0.85f, 0.4f, 1.0f);
        private static readonly Vector4 ToggleUpdOn = new Vector4(1.0f, 0.65f, 0.15f, 1.0f);
        private static readonly Vector4 ToggleOff = new Vector4(0.3f, 0.3f, 0.35f, 0.4f);

        private TreeRowPaint BuildRowPaint(FlatRow row, float y, Virtual3D.Draw.Font? font, T? dragHover,
            bool? dispVis = null, bool? dispPhys = null, bool? dispUpd = null)
        {
            bool isDraggedOver = dragHover != null && AreItemsEqual(dragHover, row.Item);
            Vector4 textColor = GameUI.CurrentTheme.TreeViewTextColor;
            if (isDraggedOver)
                textColor = new Vector4(1.0f, 0.9f, 0.2f, 1.0f);

            float indent = row.Depth * 12.0f;
            float cy = y + (RowHeight / 2.0f);
            float textScale = 0.8f;
            float textY = cy - (font?.Height ?? 14) * textScale / 2.0f + (font?.Ascent ?? 14) * textScale;
            Tex2D? icon = Provider != null ? Provider.GetIcon(row.Item) : null;
            float nameOffset = (icon != null) ? 36.0f : 25.0f;
            bool selected = !isDraggedOver
                && (AreItemsEqual(SelectedItem, row.Item) || (IsItemSelectedExtra?.Invoke(row.Item) ?? false));

            var paint = new TreeRowPaint
            {
                X = 0f,
                Y = y,
                W = Size.X,
                H = RowHeight,
                Indent = indent,
                Cy = cy,
                TextY = textY,
                TextScale = textScale,
                NameOffset = nameOffset,
                Selected = selected,
                PrimarySelected = selected && AreItemsEqual(SelectedItem, row.Item),
                Hovered = !selected && !isDraggedOver && _paintHover != null && AreItemsEqual(_paintHover, row.Item),
                Dragged = isDraggedOver,
                HasChildren = row.HasChildren,
                Expanded = row.Expanded,
                Icon = icon,
                Label = Provider?.GetLabel(row.Item) ?? "",
                TextColor = textColor
            };

            if (row.Item is SceneFolderNode layer)
            {
                // Layer toggles: lit only when this layer and every ancestor are on (off wins).
                paint.HasToggles = true;
                paint.Vis = ProceduralIcons.Eye;
                paint.VisColor = layer.EffectivelyVisible ? ToggleVisOn : ToggleOff;
                paint.ShowVis = paint.Hovered || paint.Selected || !layer.EffectivelyVisible;
                paint.ShowPhys = paint.Hovered || paint.Selected || !layer.EffectivelyPhysicsEnabled;
                paint.ShowUpd = paint.Hovered || paint.Selected || !layer.EffectivelyUpdateEnabled;
                paint.Phys = ProceduralIcons.Physics;
                paint.PhysColor = layer.EffectivelyPhysicsEnabled ? TogglePhysOn : ToggleOff;
                paint.Upd = ProceduralIcons.GraphUpdate;
                paint.UpdColor = layer.EffectivelyUpdateEnabled ? ToggleUpdOn : ToggleOff;
            }
            else if (row.Item is GraphNode node)
            {
                // Icons follow parent node + layer cascade dynamically; child flags stay as-is.
                bool vis = dispVis ?? GraphNode.IsDisplayedVisible(node);
                bool phys = dispPhys ?? GraphNode.IsDisplayedPhysicsEnabled(node);
                bool upd = dispUpd ?? GraphNode.IsDisplayedUpdateEnabled(node);
                paint.HasToggles = true;
                paint.Vis = ProceduralIcons.Eye;
                paint.VisColor = vis ? ToggleVisOn : ToggleOff;
                paint.ShowVis = paint.Hovered || paint.Selected || !vis;
                paint.ShowPhys = paint.Hovered || paint.Selected || !phys;
                paint.ShowUpd = paint.Hovered || paint.Selected || !upd;
                paint.Phys = ProceduralIcons.Physics;
                paint.PhysColor = phys ? TogglePhysOn : ToggleOff;
                paint.Upd = ProceduralIcons.GraphUpdate;
                paint.UpdColor = upd ? ToggleUpdOn : ToggleOff;
            }

            return paint;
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
            if (TryGetScrollAncestor(out IScrollContainer? scroll, out float originY) && scroll != null)
            {
                Vector2 sp = scroll.LocalMouseHit;
                float scrollOffset = scroll.Content != null ? -scroll.Content.Position.Y : 0f;
                return new Vector2(sp.X, sp.Y + scrollOffset - originY);
            }
            return LocalMouseHit;
        }

        public override bool UpdateLocalMouseHit()
        {
            if (TryGetScrollAncestor(out IScrollContainer? scroll, out float originY) && scroll != null)
            {
                if (!IsVisible || !IsEnabled)
                    return false;

                Vector2 sp = scroll.LocalMouseHit;
                float scrollOffset = scroll.Content != null ? -scroll.Content.Position.Y : 0f;
                LocalMouseHit = new Vector2(sp.X, sp.Y + scrollOffset - originY);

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

            if (!TryGetScrollAncestor(out IScrollContainer? scroll, out float originY) || scroll?.Content == null)
                return;

            float scrollOffset = -scroll.Content.Position.Y;
            float viewTop = scrollOffset - originY;
            float viewH = Math.Max(0f, scroll.Size.Y);
            const float overscan = 48f;
            top = Math.Max(0f, viewTop - overscan);
            bottom = Math.Min(contentHeight, viewTop + viewH + overscan);
            if (bottom < top)
                bottom = top;
        }

        /// <summary>
        /// Nearest parent scroller, and this control's Y inside that scroller's content.
        /// The scene graph tree sits under the window content root, not directly on the scroller.
        /// </summary>
        private bool TryGetScrollAncestor(out IScrollContainer? scroll, out float originY)
        {
            originY = 0f;
            scroll = null;
            UIControl? node = this;
            while (node?.Parent is UIControl parent)
            {
                if (parent is IScrollContainer found)
                {
                    scroll = found;
                    return true;
                }

                originY += node.Position.Y;
                node = parent;
            }

            return false;
        }

        private void PaintRows(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            Vector4 indicatorColor = IsLightTreeTheme()
                ? GameUI.CurrentTheme.TreeViewTextColor
                : Vector4.One;
            Tex2D arrowDown = ProceduralIcons.ArrowDown;
            Tex2D arrowRight = ProceduralIcons.ArrowRight;

            UITheme theme = GameUI.CurrentTheme;
            bool flat = theme.FlatChrome;
            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (flat && !row.Dragged)
                {
                    float drawY = row.PrimarySelected && _selDrawY >= 0f ? _selDrawY : row.Y;
                    Vector2 inPos = new Vector2(row.X + 4f, drawY + 1f);
                    Vector2 inSize = new Vector2(Math.Max(0f, row.W - 8f), row.H - 2f);
                    if (row.Selected)
                    {
                        renderer.DrawRoundedRect(inPos, inSize, theme.ContentItemSelectedBgTop, 5f);
                        renderer.DrawRoundedRect(new Vector2(inPos.X, inPos.Y + 5f), new Vector2(3f, Math.Max(0f, inSize.Y - 10f)), theme.ContentItemSelectedOutline, 1.5f);
                    }
                    else if (row.Hovered)
                    {
                        Vector4 h = theme.ContentItemHoverBgTop;
                        renderer.DrawRoundedRect(inPos, inSize, new Vector4(h.X, h.Y, h.Z, h.W * _hoverFade), 5f);
                    }
                    continue;
                }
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
                if (!row.HasToggles || row.Vis == null || !row.ShowVis)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 62, row.Cy - 8), new Vector2(16, 16), row.VisColor, row.Vis);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasToggles || row.Phys == null || !row.ShowPhys)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 42, row.Cy - 8), new Vector2(16, 16), row.PhysColor, row.Phys);
            }

            for (int i = 0; i < _rowPaint.Count; i++)
            {
                TreeRowPaint row = _rowPaint[i];
                if (!row.HasToggles || row.Upd == null || !row.ShowUpd)
                    continue;
                renderer.DrawRect(new Vector2(row.X + row.W - 22, row.Cy - 8), new Vector2(16, 16), row.UpdColor, row.Upd);
            }
        }

        private struct FlatRow
        {
            public T Item;
            public int Depth;
            public bool HasChildren;
            public bool Expanded;
        }

        private struct TreeRowPaint
        {
            public float X, Y, W, H, Indent, Cy, TextY, TextScale, NameOffset;
            public bool Selected, PrimarySelected, Hovered, Dragged, HasChildren, Expanded, HasToggles;
            public bool ShowVis, ShowPhys, ShowUpd;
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
                TryHitRow(localMouse, out T? clickedItem, out bool clickedToggle);

                if (clickedItem != null)
                {
                    float localX = localMouse.X;

                    // Layer root: toggle visibility / physics / graph-update for all members.
                    bool rowReveal = (_paintHover != null && AreItemsEqual(_paintHover, clickedItem))
                        || AreItemsEqual(SelectedItem, clickedItem)
                        || (IsItemSelectedExtra?.Invoke(clickedItem) ?? false);

                    if (clickedItem is SceneFolderNode layer)
                    {
                        if ((rowReveal || !layer.EffectivelyUpdateEnabled) && localX >= Size.X - 22 && localX < Size.X - 6)
                        {
                            layer.ToggleMembersUpdate();
                            if (EditorGlobals.CurrentGraph != null)
                                EditorGlobals.CurrentGraph.IsDirty = true;
                            return;
                        }

                        if ((rowReveal || !layer.EffectivelyPhysicsEnabled) && localX >= Size.X - 42 && localX < Size.X - 26)
                        {
                            layer.ToggleMembersPhysics();
                            if (EditorGlobals.CurrentGraph != null)
                            {
                                EditorGlobals.CurrentGraph.StructureDirty = true;
                                EditorGlobals.CurrentGraph.InvalidateBVH();
                                EditorGlobals.CurrentGraph.IsDirty = true;
                            }
                            return;
                        }

                        if ((rowReveal || !layer.EffectivelyVisible) && localX >= Size.X - 62 && localX < Size.X - 46)
                        {
                            layer.ToggleMembersVisible();
                            return;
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
                        return;
                    }

                    if (clickedItem is GraphNode node)
                    {
                        bool vis = GraphNode.IsDisplayedVisible(node);
                        bool phys = GraphNode.IsDisplayedPhysicsEnabled(node);
                        bool upd = GraphNode.IsDisplayedUpdateEnabled(node);
                        if ((rowReveal || !upd) && localX >= Size.X - 22 && localX < Size.X - 6)
                        {
                            node.UpdateEnabled = !node.UpdateEnabled;
                            if (EditorGlobals.CurrentGraph != null)
                            {
                                EditorGlobals.CurrentGraph.IsDirty = true;
                            }
                            return;
                        }
                        else if ((rowReveal || !phys) && localX >= Size.X - 42 && localX < Size.X - 26)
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
                        else if ((rowReveal || !vis) && localX >= Size.X - 62 && localX < Size.X - 46)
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
                if (TryHitRow(localMouse, out T? clickedItem, out _))
                {
                    // Menu Position is in OwnerUI space (same as ContainsScreenPoint dismiss).
                    Vector2 menuPos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                    OnRightClick?.Invoke(clickedItem!, menuPos);
                }
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            if (_isDragging && _draggedItem != null && GameUI.DragData == null)
            {
                if (Vector2.Distance(position, _dragStart) > 20.0f)
                {
                    var item = _draggedItem;
                    int multiCount = 1;
                    // Layers drag alone; multi-select applies only to real scene nodes.
                    if (item is not SceneFolderNode
                        && item is GraphNode draggedNode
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
                if (TryHitRow(localMouse, out T? clickedItem, out bool clickedToggle) && clickedItem != null && !clickedToggle)
                {
                    OnItemDoubleClicked?.Invoke(clickedItem);
                }
            }
        }

        private bool TryHitRow(Vector2 localMouse, out T? clicked, out bool toggle)
        {
            clicked = null;
            toggle = false;
            if (!TryFlatIndex(localMouse.Y, out int index))
                return false;

            FlatRow row = _flat[index];
            clicked = row.Item;
            float indent = row.Depth * 12.0f;
            if (row.HasChildren && localMouse.X >= indent && localMouse.X < indent + 20f)
                toggle = true;
            return true;
        }

        public T? GetNodeAtPosition(Vector2 localMouse)
        {
            if (Provider == null) return null;
            return TryHitRow(localMouse, out T? item, out _) ? item : null;
        }

        public void SetSelected(T? item)
        {
            SelectedItem = item;
        }

        private static bool IsLightTreeTheme() => ThemeFactory.IsLightTheme(GameUI.CurrentTheme);

        /// <summary>
        /// Y offset of <paramref name="item"/> in tree content space, or -1 if not found / collapsed away.
        /// </summary>
        public float GetItemContentY(T item)
        {
            if (Provider == null || item == null)
                return -1f;

            EnsureFlat();
            for (int i = 0; i < _flat.Count; i++)
            {
                if (AreItemsEqual(_flat[i].Item, item))
                    return i * RowHeight;
            }
            return -1f;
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

        /// <summary>
        /// Nest a layer under another layer, or clear nesting when dropped on empty space.
        /// Layers cannot be dropped onto regular nodes.
        /// </summary>
        private bool TryNestSceneFolder(SceneFolderNode dragged, GraphNode? target)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || Provider is not SceneGraphProvider provider)
                return false;

            // Explicit reject: layers may only nest under layers (or become top-level).
            if (target != null && target is not SceneFolderNode)
                return false;

            if (target is SceneFolderNode parentFolder)
            {
                if (ReferenceEquals(dragged, parentFolder))
                    return false;
                if (!provider.SetFolderParent(dragged.FolderKey, parentFolder.FolderKey))
                    return false;

                provider.SetExpanded(parentFolder, true);
            }
            else
            {
                // Empty area → top-level layer.
                if (!provider.SetFolderParent(dragged.FolderKey, null))
                    return false;
            }

            graph.StructureDirty = true;
            graph.IsDirty = true;
            SetSelected((T)(object)dragged);
            OnItemSelected?.Invoke((T)(object)dragged);
            RequestRebuild();
            return true;
        }

        private bool TryReparentGraphNode(GraphNode dragged, GraphNode? target)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return false;

            if (dragged is SceneFolderNode draggedFolder)
                return TryNestSceneFolder(draggedFolder, target);

            if (IsSceneGraphNodeBlocked(dragged))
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
