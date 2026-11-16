using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vivid3D.UI
{
    /// <summary>A toolbar that holds tool clusters and dividers, with optional docking to the edges of a window.</summary>
    public class IToolBar : UIControl
    {
        /// <summary>Single-row height when docked top/bottom (also one band of a two-row bar).</summary>
        public const float RowHeight = 36f;

        private Vector4? _backgroundColor;
        public Vector4 BackgroundColor
        {
            get => _backgroundColor ?? GameUI.CurrentTheme.ToolBarBgColorTop;
            set => _backgroundColor = value;
        }
        public float PaddingLeft { get; set; } = 5f;
        public float PaddingRight { get; set; } = 5f;
        public float PaddingTop { get; set; } = 5f;
        public float Interval { get; set; } = 8f;
        public bool AutoSizeTools { get; set; } = true;
        /// <summary>When the bar is narrower than its tools, keep the left prefix and park the rest behind More.</summary>
        public bool CollapseOverflow { get; set; }

        public const float DockGrip = 8f;
        /// <summary>Grip can move this bar to the top, left, right, or bottom of the host.</summary>
        public bool AllowEdgeDock { get; set; }
        public ToolBarDockEdge DockEdge { get; private set; } = ToolBarDockEdge.Top;
        public Action? DockEdgeChanged { get; set; }
        /// <summary>Host should relayout because the bar started or stopped floating.</summary>
        public Action? FloatingChanged { get; set; }
        public bool IsFloating { get; private set; }
        public bool IsVertical => !IsFloating && DockEdge is ToolBarDockEdge.Left or ToolBarDockEdge.Right;

        private readonly Dictionary<UIControl, int> _toolRows = new();

        /// <summary>True when any visible tool is assigned to row 1 (optional second strip).</summary>
        public bool HasSecondRow
        {
            get
            {
                foreach (var child in Children)
                {
                    if (ReferenceEquals(child, _more) || !child.IsVisible)
                        continue;
                    if (GetToolRow(child) > 0)
                        return true;
                }
                return false;
            }
        }

        public int GetToolRow(UIControl tool)
            => _toolRows.TryGetValue(tool, out int row) ? Math.Clamp(row, 0, 1) : 0;

        public void SetDockEdge(ToolBarDockEdge edge, bool notify = true)
        {
            if (edge == DockEdge)
                return;
            DockEdge = edge;
            ApplyClusterOrientation();
            LayoutTools();
            if (notify)
                DockEdgeChanged?.Invoke();
        }

        /// <summary>Height when docked top/bottom (1–2 rows), width when docked left/right.</summary>
        public float MeasureDockSpan()
        {
            if (!IsVertical)
                return HasSecondRow ? RowHeight * 2f : RowHeight;
            ApplyClusterOrientation();
            float span = 48f;
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, _more) || !child.IsVisible)
                    continue;
                if (child is ToolCluster cluster)
                    cluster.Relayout();
                float w = child is ToolCluster ? child.GetPreferredSize().X : child.Size.X;
                span = Math.Max(span, w + 16f);
            }
            return Math.Clamp(span, 44f, 56f);
        }

        public override Vector2 DefaultSize => new Vector2(200, 30);

        public IToolBar()
        {
            CanBeEdited = true;
            Size = new Vector2(100, 38); 
            BackgroundColor = Vector4.Zero; // Don't overwrite gradient
        }

        /// <param name="row">0 = primary strip, 1 = optional second strip (e.g. centered playback).</param>
        public void AddTool(UIControl control, int row = 0)
        {
            _toolRows[control] = Math.Clamp(row, 0, 1);
            AddChild(control);
            LayoutTools();
        }

        /// <summary>Rebuild left/center/right tool packing. Call after a child changes preferred size.</summary>
        public void Relayout() => LayoutTools();

        public void AddFlexibleSpace()
        {
            AddChild(new UIControl { IsFlexible = true, IsVisible = false });
            LayoutTools();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutTools();
        }

        private Dictionary<UIControl, float> _toolOffsets = new Dictionary<UIControl, float>();
        private IButton? _more;
        private ToolbarOverflowFlyout? _flyout;
        private bool _layouting;
        private readonly List<UIControl> _hiddenByOverflow = new();

        public void SetToolVerticalOffset(UIControl tool, float offset)
        {
            _toolOffsets[tool] = offset;
            LayoutTools();
        }

        private void LayoutTools()
        {
            if (_layouting)
                return;
            _layouting = true;
            try
            {
                LayoutToolsCore();
            }
            finally
            {
                _layouting = false;
            }
        }

        private void EnsureMore()
        {
            if (_more != null)
                return;
            _more = new IButton
            {
                Text = "···",
                Size = new Vector2(32f, 26f),
                TextScale = 0.8f,
                Tooltip = "More tools"
            };
            _more.OnClick = ToggleOverflow;
            AddChild(_more);
        }

        private GameUI? FindHost() => OwnerUI;

        private void ToggleOverflow()
        {
            if (_flyout != null)
            {
                _flyout.Close();
                return;
            }
            OpenOverflow();
        }

        private void OpenOverflow()
        {
            if (_hiddenByOverflow.Count == 0)
                return;
            GameUI? host = FindHost();
            if (host == null || _more == null)
                return;

            var fly = new ToolbarOverflowFlyout(this);
            foreach (var child in _hiddenByOverflow.ToArray())
            {
                RemoveChild(child);
                child.IsVisible = true;
                fly.Adopt(child);
            }
            _hiddenByOverflow.Clear();
            host.AddOverlay(fly);
            _flyout = fly;
            Vector2 origin = _more.GetAbsolutePosition();
            fly.Place(origin + new Vector2(0f, _more.Size.Y + 4f));
        }

        internal void NotifyFlyoutClosed()
        {
            _flyout = null;
            LayoutTools();
        }

        private void ApplyClusterOrientation()
        {
            foreach (var child in Children)
            {
                if (child is ToolCluster cluster && cluster.StackVertical != IsVertical)
                {
                    cluster.StackVertical = IsVertical;
                    cluster.Relayout();
                }
                if (child is ToolDivider && IsVertical)
                    child.Size = new Vector2(Math.Max(24f, Size.X - 16f), 1f);
                else if (child is ToolDivider)
                    child.Size = new Vector2(1f, 18f);
            }
        }

        private void LayoutToolsCore()
        {
            if (CollapseOverflow)
                EnsureMore();
            ApplyClusterOrientation();
            if (IsVertical)
            {
                LayoutVertical();
                return;
            }

            bool twoRows = HasSecondRow;
            float rowH = twoRows ? Size.Y * 0.5f : Size.Y;

            CollectRowAnchors(0, out List<UIControl> left0, out List<UIControl> center0, out List<UIControl> right0);
            CollectRowAnchors(1, out List<UIControl> left1, out List<UIControl> center1, out List<UIControl> right1);

            // Overflow "More" follows the row that actually has left-anchored tools
            // (playback-only top row has none; editing tools may sit on row 1).
            bool overflowOnRow0 = left0.Count > 0 || !twoRows;
            if (overflowOnRow0)
                ApplyOverflowCollapse(left0, center0, right0);
            else
                ApplyOverflowCollapse(left1, center1, right1);

            LayoutHorizontalRow(0f, rowH, left0, center0, right0, placeMore: overflowOnRow0);
            if (twoRows)
                LayoutHorizontalRow(rowH, rowH, left1, center1, right1, placeMore: !overflowOnRow0);
        }

        private void CollectRowAnchors(int row, out List<UIControl> left, out List<UIControl> center, out List<UIControl> right)
        {
            left = new List<UIControl>();
            center = new List<UIControl>();
            right = new List<UIControl>();
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, _more))
                    continue;
                if (GetToolRow(child) != row)
                    continue;
                if (child.HorizontalAnchor == UIAnchorX.Center) center.Add(child);
                else if (child.HorizontalAnchor == UIAnchorX.Right) right.Add(child);
                else left.Add(child);
            }
        }

        private void ApplyOverflowCollapse(List<UIControl> leftGroup, List<UIControl> centerGroup, List<UIControl> rightGroup)
        {
            if (CollapseOverflow && _flyout == null)
            {
                for (int i = 0; i < _hiddenByOverflow.Count; i++)
                    _hiddenByOverflow[i].IsVisible = true;
                _hiddenByOverflow.Clear();
            }

            if (CollapseOverflow && _more != null && _flyout == null)
            {
                float centerW = centerGroup.Sum(c => (AutoSizeTools ? c.GetPreferredSize().X : c.Size.X) + Interval);
                float rightW = rightGroup.Sum(c => (AutoSizeTools ? c.GetPreferredSize().X : c.Size.X) + Interval);
                float budget = Size.X - PaddingLeft - PaddingRight - centerW - rightW - _more.Size.X - Interval;
                float used = 0f;
                int hideFrom = leftGroup.Count;
                for (int i = 0; i < leftGroup.Count; i++)
                {
                    if (!leftGroup[i].IsVisible)
                        continue;
                    float w = AutoSizeTools ? leftGroup[i].GetPreferredSize().X : leftGroup[i].Size.X;
                    if (used > 0f && used + w > budget)
                    {
                        hideFrom = i;
                        break;
                    }
                    used += w + Interval;
                }
                for (int i = hideFrom; i < leftGroup.Count; i++)
                {
                    if (!leftGroup[i].IsVisible)
                        continue;
                    leftGroup[i].IsVisible = false;
                    _hiddenByOverflow.Add(leftGroup[i]);
                }
                _more.IsVisible = _hiddenByOverflow.Count > 0;
            }
            else if (_more != null)
            {
                _more.IsVisible = false;
            }
        }

        private void LayoutHorizontalRow(
            float rowTop,
            float rowH,
            List<UIControl> leftGroup,
            List<UIControl> centerGroup,
            List<UIControl> rightGroup,
            bool placeMore)
        {
            float curX = AllowEdgeDock ? DockGrip + 4f : PaddingLeft;
            float leftEnd = PaddingLeft;
            foreach (var child in leftGroup)
            {
                if (!child.IsVisible)
                    continue;
                _toolOffsets.TryGetValue(child, out float offset);
                float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                float y = rowTop + (rowH - child.Size.Y) * 0.5f - offset;
                child.Position = new Vector2(curX, y);
                if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                leftEnd = curX + childWidth;
                curX += childWidth + Interval;
            }

            if (placeMore && _more != null && _more.IsVisible)
            {
                float y = rowTop + (rowH - _more.Size.Y) * 0.5f;
                _more.Position = new Vector2(curX, y);
                leftEnd = curX + _more.Size.X;
            }

            curX = Size.X - PaddingRight;
            float rightStart = Size.X - PaddingRight;
            for (int i = rightGroup.Count - 1; i >= 0; i--)
            {
                var child = rightGroup[i];
                if (!child.IsVisible)
                    continue;
                _toolOffsets.TryGetValue(child, out float offset);
                float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                float y = rowTop + (rowH - child.Size.Y) * 0.5f - offset;
                curX -= childWidth;
                child.Position = new Vector2(curX, y);
                if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                rightStart = curX;
                curX -= Interval;
            }

            if (centerGroup.Count == 0)
                return;

            float totalCenterWidth = 0f;
            int visibleCenter = 0;
            for (int i = 0; i < centerGroup.Count; i++)
            {
                if (!centerGroup[i].IsVisible)
                    continue;
                totalCenterWidth += AutoSizeTools ? centerGroup[i].GetPreferredSize().X : centerGroup[i].Size.X;
                if (visibleCenter > 0)
                    totalCenterWidth += Interval;
                visibleCenter++;
            }
            if (visibleCenter == 0)
                return;

            float idealStart = (Size.X - totalCenterWidth) * 0.5f;
            bool anyLeft = leftGroup.Any(c => c.IsVisible) || (placeMore && _more != null && _more.IsVisible);
            bool anyRight = rightGroup.Any(c => c.IsVisible);
            float minStart = anyLeft ? leftEnd + Interval : (AllowEdgeDock ? DockGrip + 4f : PaddingLeft);
            float maxStart = anyRight
                ? rightStart - Interval - totalCenterWidth
                : Size.X - PaddingRight - totalCenterWidth;

            float startX = idealStart;
            if (maxStart < minStart)
                startX = minStart;
            else
                startX = Math.Clamp(idealStart, minStart, maxStart);

            curX = startX;
            foreach (var child in centerGroup)
            {
                if (!child.IsVisible)
                    continue;
                _toolOffsets.TryGetValue(child, out float offset);
                float childWidth = AutoSizeTools ? child.GetPreferredSize().X : child.Size.X;
                float y = rowTop + (rowH - child.Size.Y) * 0.5f - offset;
                child.Position = new Vector2(curX, y);
                if (AutoSizeTools) child.Size = new Vector2(childWidth, child.Size.Y);
                curX += childWidth + Interval;
            }
        }

        public void AddSeparator(float width = 10f)
        {
            AddChild(new UIControl { Size = new Vector2(width, 1), IsVisible = false, IsEnabled = false });
            LayoutTools();
        }

        private void LayoutVertical()
        {
            var stack = new List<UIControl>();
            var center = new List<UIControl>();
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, _more))
                    continue;
                if (child.HorizontalAnchor == UIAnchorX.Center)
                    center.Add(child);
                else
                    stack.Add(child);
            }
            stack.AddRange(center);

            if (CollapseOverflow && _flyout == null)
            {
                for (int i = 0; i < _hiddenByOverflow.Count; i++)
                    _hiddenByOverflow[i].IsVisible = true;
                _hiddenByOverflow.Clear();

                float budget = Size.Y - DockGrip - 8f - (_more?.Size.Y ?? 0f);
                float used = 0f;
                int hideFrom = stack.Count;
                for (int i = 0; i < stack.Count; i++)
                {
                    float h = stack[i] is ToolCluster ? stack[i].GetPreferredSize().Y : stack[i].Size.Y;
                    if (used > 0f && used + h > budget)
                    {
                        hideFrom = i;
                        break;
                    }
                    used += h + Interval;
                }
                for (int i = hideFrom; i < stack.Count; i++)
                {
                    stack[i].IsVisible = false;
                    _hiddenByOverflow.Add(stack[i]);
                }
                if (_more != null)
                    _more.IsVisible = _hiddenByOverflow.Count > 0;
            }

            float y = 6f;
            foreach (var child in stack)
            {
                if (!child.IsVisible)
                    continue;
                float h = child is ToolCluster ? child.GetPreferredSize().Y : child.Size.Y;
                float w = child is ToolCluster ? child.GetPreferredSize().X : child.Size.X;
                w = Math.Min(w, Math.Max(24f, Size.X - 12f));
                child.Size = new Vector2(w, Math.Max(h, 1f));
                float inner = Math.Max(24f, Size.X - DockGrip);
                child.Position = new Vector2(DockGrip + (inner - w) * 0.5f, y);
                y += child.Size.Y + 4f;
            }

            if (_more != null && _more.IsVisible)
                _more.Position = new Vector2((Size.X - _more.Size.X) * 0.5f, Math.Max(DockGrip + 4f, Size.Y - _more.Size.Y - 6f));
        }

        private bool HitGrip(Vector2 local)
        {
            if (!AllowEdgeDock)
                return false;
            const float hit = 12f;
            if (IsVertical)
                return local.X >= 0f && local.X <= hit && local.Y >= 0f && local.Y <= Size.Y;
            return local.X >= 0f && local.X <= hit && local.Y >= 0f && local.Y <= Size.Y;
        }

        private bool _edgeDragging;
        private Vector2 _grabHost;
        private float _sidePreview = 64f;
        private ToolBarDockEdge _pendingEdge = ToolBarDockEdge.Top;

        public override void OnMouseDown(MouseButton button)
        {
            if (button == MouseButton.Left && HitGrip(LocalMouseHit) && OwnerUI != null)
            {
                _edgeDragging = true;
                _grabHost = OwnerUI.LocalMousePosition - Position;
                _pendingEdge = DockEdge;
                IsFloating = true;
                _sidePreview = MeasureSideThickness();
                Vector2 floating = MeasureFloatingSize();
                Size = floating;
                LayoutTools();
                GameUI.MouseLockedControl = this;
                FloatingChanged?.Invoke();
                return;
            }
            base.OnMouseDown(button);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (AllowEdgeDock)
            {
                _gripHot = HitGrip(LocalMouseHit) || _edgeDragging;
                if (_gripHot)
                    CursorKind = UICursorKind.Hand;
                else if (CursorKind == UICursorKind.Hand)
                    CursorKind = null;
            }

            if (!_edgeDragging)
                return;
            if (!GameInput.IsButtonDown((int)MouseButton.Left))
            {
                _edgeDragging = false;
                IsFloating = false;
                if (GameUI.MouseLockedControl == this)
                    GameUI.MouseLockedControl = null;
                if (_pendingEdge != DockEdge)
                    SetDockEdge(_pendingEdge, true);
                else
                    FloatingChanged?.Invoke();
                return;
            }

            if (OwnerUI == null)
                return;
            Vector2 m = OwnerUI.LocalMousePosition;
            Position = m - _grabHost;
            _pendingEdge = NearestEdge(m, OwnerUI.Size);
        }

        private static ToolBarDockEdge NearestEdge(Vector2 m, Vector2 s)
        {
            float top = m.Y;
            float bottom = s.Y - m.Y;
            float left = m.X;
            float right = s.X - m.X;
            float best = top;
            var edge = ToolBarDockEdge.Top;
            if (left < best) { best = left; edge = ToolBarDockEdge.Left; }
            if (right < best) { best = right; edge = ToolBarDockEdge.Right; }
            if (bottom < best) edge = ToolBarDockEdge.Bottom;
            return edge;
        }

        private Vector2 MeasureFloatingSize()
        {
            float width = DockGrip + 12f;
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, _more) || !child.IsVisible)
                    continue;
                if (child is ToolCluster cluster)
                {
                    bool stacked = cluster.StackVertical;
                    cluster.StackVertical = false;
                    cluster.Relayout();
                    width += cluster.GetPreferredSize().X + Interval;
                    cluster.StackVertical = stacked;
                    if (stacked)
                        cluster.Relayout();
                }
                else
                    width += Math.Max(child.Size.X, 24f) + Interval;
            }
            float h = HasSecondRow ? RowHeight * 2f : RowHeight;
            return new Vector2(Math.Clamp(width, 180f, 1200f), h);
        }

        /// <summary>Width of a left or right dock, measured as a stacked strip.</summary>
        public float MeasureSideThickness()
        {
            float span = 48f;
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, _more) || !child.IsVisible)
                    continue;
                if (child is ToolCluster cluster)
                {
                    bool stacked = cluster.StackVertical;
                    cluster.StackVertical = true;
                    cluster.Relayout();
                    span = Math.Max(span, cluster.GetPreferredSize().X + 16f);
                    cluster.StackVertical = stacked;
                    cluster.Relayout();
                }
                else
                    span = Math.Max(span, child.Size.X + 16f);
            }
            return Math.Clamp(span, 44f, 56f);
        }

        private bool _gripHot;

        private void DrawGrip(Draw2D renderer, UITheme theme)
        {
            Vector4 dot = (OwnerUI != null && OwnerUI.UsesShellChrome && DockEdge == ToolBarDockEdge.Top)
                ? theme.ShellToolItemColor
                : theme.TextColor;
            dot.W = _gripHot ? 0.8f : (theme.IsLight || (OwnerUI?.UsesShellChrome == true) ? 0.35f : 0.42f);
            Vector2 c = IsVertical
                ? new Vector2(4.5f, Size.Y * 0.5f)
                : new Vector2(4.5f, Size.Y * 0.5f);
            const float d = 1.15f;
            for (int col = 0; col < 2; col++)
            {
                for (int row = -1; row <= 1; row++)
                {
                    Vector2 at = c + new Vector2((col - 0.5f) * 3.1f, row * 3.4f) - new Vector2(d, d);
                    renderer.DrawRoundedRect(at, new Vector2(d * 2f, d * 2f), dot, d);
                }
            }
        }

        private void DrawDockCue(Draw2D renderer)
        {
            if (!IsFloating || OwnerUI == null)
                return;
            float menu = OwnerUI.MainMenu != null ? OwnerUI.MainMenu.Size.Y : 0f;
            float status = OwnerUI.StatusBar != null ? OwnerUI.StatusBar.Size.Y : 0f;
            Vector2 host = OwnerUI.Size;
            float bodyTop = menu;
            float bodyH = Math.Max(0f, host.Y - menu - status);
            float barH = HasSecondRow ? RowHeight * 2f : RowHeight;
            Vector2 pos;
            Vector2 size;
            switch (_pendingEdge)
            {
                case ToolBarDockEdge.Left:
                    {
                        pos = new Vector2(0f, bodyTop);
                        size = new Vector2(_sidePreview, bodyH);
                        break;
                    }
                case ToolBarDockEdge.Right:
                    {
                        pos = new Vector2(host.X - _sidePreview, bodyTop);
                        size = new Vector2(_sidePreview, bodyH);
                        break;
                    }
                case ToolBarDockEdge.Bottom:
                    pos = new Vector2(0f, host.Y - status - barH);
                    size = new Vector2(host.X, barH);
                    break;
                default:
                    pos = new Vector2(0f, bodyTop);
                    size = new Vector2(host.X, barH);
                    break;
            }

            var accent = GameUI.CurrentTheme.HubAccentColor;
            Vector2 local = pos - Position;
            float radius = Math.Min(8f, Math.Min(size.X, size.Y) * 0.2f);
            renderer.DrawRoundedRect(local, size, new Vector4(accent.X, accent.Y, accent.Z, 0.22f), radius);
            renderer.DrawRoundedRectOutline(local, size, new Vector4(accent.X, accent.Y, accent.Z, 0.9f), radius, 1.5f);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            if (IsFloating)
            {
                renderer.DrawRoundedRect(new Vector2(0f, 3f), Size, new Vector4(0f, 0f, 0f, theme.IsLight ? 0.16f : 0.4f), 8f);
                renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, theme.ToolBarBgColorTop, theme.ToolBarBgColorBottom, 8f);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, theme.HubAccentColor, 8f, 1.25f);
            }
            else
            {
                // Top-docked strip shares GameUI shell gradient; side/bottom keep their own plate.
                bool shellTop = OwnerUI != null && OwnerUI.UsesShellChrome && DockEdge == ToolBarDockEdge.Top;
                if (!shellTop)
                {
                    renderer.DrawRectGradientVertical(Vector2.Zero, Size, theme.ToolBarBgColorTop, theme.ToolBarBgColorBottom, null);
                    renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.ToolBarBorderColor, null);
                }
            }
            DrawDockCue(renderer);
            base.OnRender(renderer, font);
            if (AllowEdgeDock)
                DrawGrip(renderer, theme);
        }
    }

    public enum ToolBarDockEdge
    {
        Top = 0,
        Left = 1,
        Right = 2,
        Bottom = 3
    }

    /// <summary>Holds toolbar clusters that did not fit, until the panel closes.</summary>
    internal sealed class ToolbarOverflowFlyout : UIControl
    {
        private readonly IToolBar _bar;
        private readonly List<UIControl> _adopted = new();

        public ToolbarOverflowFlyout(IToolBar bar)
        {
            _bar = bar;
            ClipsContent = true;
            Size = new Vector2(180f, 40f);
        }

        public void Adopt(UIControl child)
        {
            _adopted.Add(child);
            AddChild(child);
        }

        public void Place(Vector2 screenPos)
        {
            float width = 16f;
            float y = 8f;
            foreach (var child in _adopted)
            {
                float w = Math.Max(child.Size.X, child.GetPreferredSize().X);
                child.Position = new Vector2(8f, y);
                child.Size = new Vector2(w, child.Size.Y);
                width = Math.Max(width, w + 16f);
                y += child.Size.Y + 6f;
            }
            Size = new Vector2(Math.Max(160f, width), Math.Max(36f, y + 4f));
            Vector2 screen = GameManager.ScreenSize;
            float x = screenPos.X;
            float py = screenPos.Y;
            if (screen.X > 1f)
                x = Math.Clamp(x, 8f, Math.Max(8f, screen.X - Size.X - 8f));
            if (screen.Y > 1f)
                py = Math.Clamp(py, 8f, Math.Max(8f, screen.Y - Size.Y - 8f));
            Position = new Vector2(x, py);
        }

        public void Close()
        {
            foreach (var child in _adopted.ToArray())
            {
                RemoveChild(child);
                _bar.AddChild(child);
            }
            _adopted.Clear();
            if (OwnerUI != null)
            {
                OwnerUI.Overlays.Remove(this);
                OwnerUI = null;
            }
            GameUI.RemoveFromParent(this);
            _bar.NotifyFlyoutClosed();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            bool click = GameInput.IsButtonPressed((int)MouseButton.Left)
                || GameInput.IsButtonPressed((int)MouseButton.Right);
            if (!click)
                return;
            if (UpdateLocalMouseHit())
                return;
            Close();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRoundedRect(Vector2.Zero, Size, theme.MenuBgColor, 8f);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, theme.MenuBorderColor, 8f, 1f);
            base.OnRender(renderer, font);
        }
    }
}
