using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Virtual3D.UI
{
    public enum DockArea
    {
        Center,
        Left,
        Right,
        Top,
        Bottom
    }

    public enum CompassTarget
    {
        None,
        Center,
        Left,
        Right,
        Top,
        Bottom
    }

    public class HoveredZone
    {
        public EditorTabGroup? TabGroup { get; set; }
        public ISplitter? Splitter { get; set; }
        public int SlotIndex { get; set; } // 1 for Control1, 2 for Control2
        public Vector2 Position { get; set; }
        public Vector2 Size { get; set; }
    }

    public class WindowDockManager : UIControl
    {
        public IWindow? CenterWindow => FindFirstWindow(RootNode);
        public IWindow? LeftWindow => null;
        public IWindow? RightWindow => null;
        public IWindow? TopWindow => null;
        public IWindow? BottomWindow => null;

        // Widths/Heights of the docking zones for code-based and outer edge docking
        public float LeftWidth { get; set; } = 250f;
        public float RightWidth { get; set; } = 300f;
        public float TopHeight { get; set; } = 180f;
        public float BottomHeight { get; set; } = 200f;
        public float MinChildSize { get; set; } = 80f;
        public float MinDockSize { get; set; } = 180f;

        /// <summary>Optional gizmo / editor-mode snapshot stored with dock layouts.</summary>
        public static Func<LayoutEditorStateDto?>? CaptureEditorLayoutState { get; set; }

        /// <summary>Optional apply of <see cref="LayoutEditorStateDto"/> after a layout is restored.</summary>
        public static Action<LayoutEditorStateDto>? ApplyEditorLayoutState { get; set; }

        /// <summary>Fired after dock windows have been reconstructed (and editor state applied).</summary>
        public static Action? AfterLayoutApplied { get; set; }

        private float GetHorizontalPercentage(float pixelWidth)
        {
            return Size.X > 0.001f ? MathHelper.Clamp(pixelWidth / Size.X, 0.0f, 1.0f) : 0.25f;
        }

        private float GetVerticalPercentage(float pixelHeight)
        {
            return Size.Y > 0.001f ? MathHelper.Clamp(pixelHeight / Size.Y, 0.0f, 1.0f) : 0.25f;
        }

        private bool _isLayoutDirty = false;
        public void FlagLayoutDirty()
        {
            if (SuspendLayoutAutosave)
                return;
            _isLayoutDirty = true;
        }

        /// <summary>
        /// When true, dirty layout flags and autosave are ignored (panel Space-solo mode).
        /// </summary>
        public bool SuspendLayoutAutosave { get; set; }

        private UIControl? _rootNode;
        public UIControl? RootNode
        {
            get => _rootNode;
            set
            {
                if (ReferenceEquals(_rootNode, value)) return;

                var previous = _rootNode;
                _rootNode = value;

                var childList = ((Virtual3D.World.GameObject)this).Children;
                if (previous != null && !ReferenceEquals(previous, _rootNode))
                {
                    if (previous.Parent == this)
                        base.RemoveChild(previous);
                    else
                        childList.Remove(previous);
                }

                // A replaced solo root can stay in Children when its Parent pointer was
                // already cleared. That draws the fullscreen panel and the restored dock.
                for (int i = childList.Count - 1; i >= 0; i--)
                {
                    var child = childList[i];
                    if (ReferenceEquals(child, _rootNode))
                        continue;
                    if (child.Parent == this)
                        base.RemoveChild(child);
                    else
                        childList.RemoveAt(i);
                }

                if (_rootNode != null && !childList.Contains(_rootNode))
                    base.AddChild(_rootNode, false);

                RecalculateLayout();
            }
        }

        // Drag State
        private DockArea? _hoveredDockArea;
        private DockArea? _hoveredOuterGuide;
        private HoveredZone? _hoveredZone;
        private CompassTarget _hoveredCompassTarget = CompassTarget.None;
        private bool _showEmptyCompass;
        private float _dropFraction = 0.34f;
        private float _compassReveal;
        private float _compassDt;
        private long _compassStamp;
        private Vector2 _previewAnimPos;
        private Vector2 _previewAnimSize;
        private bool _previewAnimReady;

        // Serialization State
        private string? _lastSavedJson;
        private bool _hasAttemptedLoad = false;

        public WindowDockManager()
        {
            AcceptsChildren = true;
            CanBeEdited = false;
        }

        public void DockWindow(IWindow window, DockArea area, float fraction = 0.34f)
        {
            if (window == null || window.NoDockingAllowed) return;

            GameUI.EnsureFullyUndocked(window);

            EditorTabGroup CreateGroup()
            {
                var g = new EditorTabGroup();
                g.AddWindow(window);
                FinalizeGroup(g);
                return g;
            }

            float f = Math.Clamp(fraction, 0.18f, 0.55f);
            if (RootNode == null)
            {
                switch (area)
                {
                    case DockArea.Center:
                        RootNode = CreateGroup();
                        break;
                    case DockArea.Left:
                        {
                            var newSplit = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = f, MinChildSize = MinChildSize };
                            RootNode = newSplit;
                            newSplit.Control1 = CreateGroup();
                            newSplit.Control2 = null;
                        }
                        break;
                    case DockArea.Right:
                        {
                            var newSplit = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = 1f - f, MinChildSize = MinChildSize };
                            RootNode = newSplit;
                            newSplit.Control1 = null;
                            newSplit.Control2 = CreateGroup();
                        }
                        break;
                    case DockArea.Top:
                        {
                            var newSplit = new ISplitter { Orientation = SplitterOrientation.Vertical, SplitPoint = f, MinChildSize = MinChildSize };
                            RootNode = newSplit;
                            newSplit.Control1 = CreateGroup();
                            newSplit.Control2 = null;
                        }
                        break;
                    case DockArea.Bottom:
                        {
                            var newSplit = new ISplitter { Orientation = SplitterOrientation.Vertical, SplitPoint = 1f - f, MinChildSize = MinChildSize };
                            RootNode = newSplit;
                            newSplit.Control1 = null;
                            newSplit.Control2 = CreateGroup();
                        }
                        break;
                }
                FlagLayoutDirty();
                NormalizeDockTree();
                return;
            }

            switch (area)
            {
                case DockArea.Center:
                    EditorTabGroup? leafGroup = FindFirstTabGroup(RootNode);
                    if (leafGroup != null)
                    {
                        leafGroup.AddWindow(window);
                        FinalizeGroup(leafGroup);
                    }
                    else
                    {
                        RootNode = CreateGroup();
                    }
                    break;

                case DockArea.Left:
                    {
                        var oldRoot = RootNode;
                        var newSplit = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = f, MinChildSize = MinChildSize };
                        RootNode = newSplit;
                        newSplit.Control1 = CreateGroup();
                        newSplit.Control2 = oldRoot;
                    }
                    break;

                case DockArea.Right:
                    {
                        var oldRoot = RootNode;
                        var newSplit = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = 1f - f, MinChildSize = MinChildSize };
                        RootNode = newSplit;
                        newSplit.Control1 = oldRoot;
                        newSplit.Control2 = CreateGroup();
                    }
                    break;

                case DockArea.Top:
                    {
                        var oldRoot = RootNode;
                        var newSplit = new ISplitter { Orientation = SplitterOrientation.Vertical, SplitPoint = f, MinChildSize = MinChildSize };
                        RootNode = newSplit;
                        newSplit.Control1 = CreateGroup();
                        newSplit.Control2 = oldRoot;
                    }
                    break;

                case DockArea.Bottom:
                    {
                        var oldRoot = RootNode;
                        var newSplit = new ISplitter { Orientation = SplitterOrientation.Vertical, SplitPoint = 1f - f, MinChildSize = MinChildSize };
                        RootNode = newSplit;
                        newSplit.Control1 = oldRoot;
                        newSplit.Control2 = CreateGroup();
                    }
                    break;
            }
            FlagLayoutDirty();
            NormalizeDockTree();
        }

        private void FinalizeGroup(EditorTabGroup group)
        {
            if (group.OwnerUI == null && OwnerUI != null)
                group.OwnerUI = OwnerUI;

            foreach (var win in group.Windows)
            {
                win.IsExternalFloating = false;
                if (win.OwnerUI == null)
                    win.OwnerUI = group.OwnerUI ?? OwnerUI;
            }

            group.RefreshAfterDock();
        }

        public bool TryDropWindow(IWindow window, Vector2 dockLocalMouse)
        {
            UpdateDockHover(window, dockLocalMouse);
            return ExecutePendingDrop(window);
        }

        private void UpdateDockHover(IWindow draggedWindow, Vector2 mMouse)
        {
            _hoveredDockArea = null;
            _hoveredOuterGuide = null;
            _hoveredCompassTarget = CompassTarget.None;
            _hoveredZone = null;
            _showEmptyCompass = false;

            float w = Size.X;
            float h = Size.Y;
            if (mMouse.X < 0 || mMouse.X > w || mMouse.Y < 0 || mMouse.Y > h)
                return;

            float midX = w / 2f;
            float midY = h / 2f;

            bool overLeftOuter = mMouse.X >= 12f && mMouse.X <= 48f && mMouse.Y >= midY - 18f && mMouse.Y <= midY + 18f;
            bool overRightOuter = mMouse.X >= w - 48f && mMouse.X <= w - 12f && mMouse.Y >= midY - 18f && mMouse.Y <= midY + 18f;
            bool overTopOuter = mMouse.X >= midX - 18f && mMouse.X <= midX + 18f && mMouse.Y >= 12f && mMouse.Y <= 48f;
            bool overBottomOuter = mMouse.X >= midX - 18f && mMouse.X <= midX + 18f && mMouse.Y >= h - 48f && mMouse.Y <= h - 12f;

            bool canLeftOuter = (w * 0.5f) >= MinDockSize;
            bool canRightOuter = (w * 0.5f) >= MinDockSize;
            bool canTopOuter = (h * 0.5f) >= MinDockSize;
            bool canBottomOuter = (h * 0.5f) >= MinDockSize;

            if (overTopOuter && canTopOuter)
            {
                _hoveredDockArea = DockArea.Top;
                _hoveredOuterGuide = DockArea.Top;
                _dropFraction = OuterFraction(mMouse.Y);
            }
            else if (overBottomOuter && canBottomOuter)
            {
                _hoveredDockArea = DockArea.Bottom;
                _hoveredOuterGuide = DockArea.Bottom;
                _dropFraction = OuterFraction(h - mMouse.Y);
            }
            else if (overLeftOuter && canLeftOuter)
            {
                _hoveredDockArea = DockArea.Left;
                _hoveredOuterGuide = DockArea.Left;
                _dropFraction = OuterFraction(mMouse.X);
            }
            else if (overRightOuter && canRightOuter)
            {
                _hoveredDockArea = DockArea.Right;
                _hoveredOuterGuide = DockArea.Right;
                _dropFraction = OuterFraction(w - mMouse.X);
            }

            if (!_hoveredDockArea.HasValue && RootNode != null)
            {
                HoveredZone? zone = FindHoveredZone(RootNode, mMouse);
                if (zone != null)
                {
                    bool isValid = (zone.TabGroup != null && !zone.TabGroup.Windows.Contains(draggedWindow))
                        || zone.Splitter != null;

                    if (isValid)
                    {
                        _hoveredZone = zone;

                        Vector2 targetMouse = mMouse - zone.Position;
                        float cx = zone.Size.X / 2f;
                        float cy = zone.Size.Y / 2f;
                        float rx = targetMouse.X - cx;
                        float ry = targetMouse.Y - cy;

                        bool canLeftInner = (zone.Size.X - 6f) * 0.5f >= MinDockSize;
                        bool canRightInner = (zone.Size.X - 6f) * 0.5f >= MinDockSize;
                        bool canTopInner = (zone.Size.Y - 6f) * 0.5f >= MinDockSize;
                        bool canBottomInner = (zone.Size.Y - 6f) * 0.5f >= MinDockSize;

                        // Entire tab strip merges as a Center tab (not only the empty residual after tabs).
                        if (zone.TabGroup != null && targetMouse.Y >= 0 && targetMouse.Y <= 28f
                            && targetMouse.X >= 0 && targetMouse.X <= zone.Size.X)
                        {
                            _hoveredCompassTarget = CompassTarget.Center;
                        }
                        else
                        {
                            _hoveredCompassTarget = HitTestCompass(
                                rx, ry, canLeftInner, canRightInner, canTopInner, canBottomInner);
                            if (_hoveredCompassTarget is CompassTarget.Left or CompassTarget.Right or CompassTarget.Top or CompassTarget.Bottom)
                                _dropFraction = SideFraction(rx, ry, _hoveredCompassTarget);
                        }
                    }
                }
            }
            else if (!_hoveredDockArea.HasValue && RootNode == null)
            {
                _showEmptyCompass = true;

                float cx = w / 2f;
                float cy = h / 2f;
                float rx = mMouse.X - cx;
                float ry = mMouse.Y - cy;

                bool canLeftEmpty = (w * 0.5f) >= MinDockSize;
                bool canRightEmpty = (w * 0.5f) >= MinDockSize;
                bool canTopEmpty = (h * 0.5f) >= MinDockSize;
                bool canBottomEmpty = (h * 0.5f) >= MinDockSize;

                _hoveredCompassTarget = HitTestCompass(
                    rx, ry, canLeftEmpty, canRightEmpty, canTopEmpty, canBottomEmpty);
                if (_hoveredCompassTarget is CompassTarget.Left or CompassTarget.Right or CompassTarget.Top or CompassTarget.Bottom)
                    _dropFraction = SideFraction(rx, ry, _hoveredCompassTarget);
                if (_hoveredCompassTarget != CompassTarget.None)
                {
                    _hoveredDockArea = _hoveredCompassTarget switch
                    {
                        CompassTarget.Left => DockArea.Left,
                        CompassTarget.Right => DockArea.Right,
                        CompassTarget.Top => DockArea.Top,
                        CompassTarget.Bottom => DockArea.Bottom,
                        _ => DockArea.Center
                    };
                }
            }
        }

        /// <summary>
        /// Diamond compass. Cardinal arms first, then the center tab target, then the rest of the plate.
        /// </summary>
        private static CompassTarget HitTestCompass(
            float rx, float ry, bool canLeft, bool canRight, bool canTop, bool canBottom)
        {
            if (rx >= -62 && rx <= -22 && ry >= -18 && ry <= 18 && canLeft)
                return CompassTarget.Left;
            if (rx >= 22 && rx <= 62 && ry >= -18 && ry <= 18 && canRight)
                return CompassTarget.Right;
            if (rx >= -18 && rx <= 18 && ry >= -62 && ry <= -22 && canTop)
                return CompassTarget.Top;
            if (rx >= -18 && rx <= 18 && ry >= 22 && ry <= 62 && canBottom)
                return CompassTarget.Bottom;
            if (rx >= -20 && rx <= 20 && ry >= -20 && ry <= 20)
                return CompassTarget.Center;
            if (rx >= -70 && rx <= 70 && ry >= -70 && ry <= 70)
                return CompassTarget.Center;
            return CompassTarget.None;
        }

        private static float OuterFraction(float distanceFromEdge) =>
            MathHelper.Lerp(0.46f, 0.24f, Math.Clamp(distanceFromEdge / 72f, 0f, 1f));

        private static float SideFraction(float rx, float ry, CompassTarget target)
        {
            float reach = target switch
            {
                CompassTarget.Left => (-rx - 18f) / 44f,
                CompassTarget.Right => (rx - 18f) / 44f,
                CompassTarget.Top => (-ry - 18f) / 44f,
                CompassTarget.Bottom => (ry - 18f) / 44f,
                _ => 0.45f
            };
            return MathHelper.Lerp(0.26f, 0.5f, Math.Clamp(reach, 0f, 1f));
        }

        private bool ExecutePendingDrop(IWindow window)
        {
            if (window.NoDockingAllowed) return false;

            if (_hoveredDockArea.HasValue)
            {
                DockWindow(window, _hoveredDockArea.Value, _dropFraction);
                ClearDockHover();
                return true;
            }

            if (_hoveredZone != null)
            {
                bool didDock = false;

                if (_hoveredZone.TabGroup != null && _hoveredCompassTarget != CompassTarget.None)
                {
                    switch (_hoveredCompassTarget)
                    {
                        case CompassTarget.Center:
                            _hoveredZone.TabGroup.AddWindow(window);
                            FinalizeGroup(_hoveredZone.TabGroup);
                            didDock = true;
                            break;
                        case CompassTarget.Left:
                            SplitWindow(_hoveredZone.TabGroup, window, SplitterOrientation.Horizontal, true, _dropFraction);
                            didDock = true;
                            break;
                        case CompassTarget.Right:
                            SplitWindow(_hoveredZone.TabGroup, window, SplitterOrientation.Horizontal, false, _dropFraction);
                            didDock = true;
                            break;
                        case CompassTarget.Top:
                            SplitWindow(_hoveredZone.TabGroup, window, SplitterOrientation.Vertical, true, _dropFraction);
                            didDock = true;
                            break;
                        case CompassTarget.Bottom:
                            SplitWindow(_hoveredZone.TabGroup, window, SplitterOrientation.Vertical, false, _dropFraction);
                            didDock = true;
                            break;
                    }
                }
                else if (_hoveredZone.Splitter != null && _hoveredCompassTarget != CompassTarget.None)
                {
                    bool slotEmpty = (_hoveredZone.SlotIndex == 1 && _hoveredZone.Splitter.Control1 == null)
                        || (_hoveredZone.SlotIndex == 2 && _hoveredZone.Splitter.Control2 == null);

                    if (slotEmpty)
                    {
                        GameUI.EnsureFullyUndocked(window);
                        var group = new EditorTabGroup();
                        group.AddWindow(window);
                        FinalizeGroup(group);
                        if (_hoveredZone.SlotIndex == 1)
                            _hoveredZone.Splitter.Control1 = group;
                        else
                            _hoveredZone.Splitter.Control2 = group;
                        didDock = true;
                    }
                    else
                    {
                        CompassTarget target = _hoveredCompassTarget;
                        UIControl? existing = _hoveredZone.SlotIndex == 1
                            ? _hoveredZone.Splitter.Control1
                            : _hoveredZone.Splitter.Control2;

                        switch (target)
                        {
                            case CompassTarget.Center:
                                GameUI.EnsureFullyUndocked(window);
                                if (existing is EditorTabGroup existingGroup)
                                {
                                    existingGroup.AddWindow(window);
                                    FinalizeGroup(existingGroup);
                                }
                                else
                                {
                                    var group = new EditorTabGroup();
                                    group.AddWindow(window);
                                    FinalizeGroup(group);
                                    if (_hoveredZone.SlotIndex == 1)
                                        _hoveredZone.Splitter.Control1 = group;
                                    else
                                        _hoveredZone.Splitter.Control2 = group;
                                }
                                didDock = true;
                                break;
                            case CompassTarget.Left:
                                SplitEmptySlot(_hoveredZone.Splitter, _hoveredZone.SlotIndex, window, SplitterOrientation.Horizontal, true, _dropFraction);
                                didDock = true;
                                break;
                            case CompassTarget.Right:
                                SplitEmptySlot(_hoveredZone.Splitter, _hoveredZone.SlotIndex, window, SplitterOrientation.Horizontal, false, _dropFraction);
                                didDock = true;
                                break;
                            case CompassTarget.Top:
                                SplitEmptySlot(_hoveredZone.Splitter, _hoveredZone.SlotIndex, window, SplitterOrientation.Vertical, true, _dropFraction);
                                didDock = true;
                                break;
                            case CompassTarget.Bottom:
                                SplitEmptySlot(_hoveredZone.Splitter, _hoveredZone.SlotIndex, window, SplitterOrientation.Vertical, false, _dropFraction);
                                didDock = true;
                                break;
                        }
                    }
                }

                if (didDock)
                {
                    ClearDockHover();
                    FlagLayoutDirty();
                    NormalizeDockTree();
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Collapses null splitter children and empty tab groups left by partial docks or layout restore.
        /// </summary>
        private void NormalizeDockTree()
        {
            if (RootNode == null) return;

            UIControl? normalized = NormalizeNode(RootNode);
            if (normalized != RootNode)
            {
                if (normalized == null)
                    RootNode = null;
                else
                    RootNode = normalized;
            }
            else
            {
                PropagateLayoutTree(RootNode);
            }

            RecalculateLayout();
        }

        private static UIControl? NormalizeNode(UIControl? node)
        {
            if (node == null) return null;

            if (node is ISplitter splitter)
            {
                splitter.Control1 = NormalizeNode(splitter.Control1);
                splitter.Control2 = NormalizeNode(splitter.Control2);

                if (splitter.Control1 == null && splitter.Control2 == null)
                    return null;
                if (splitter.Control1 == null)
                    return splitter.Control2;
                if (splitter.Control2 == null)
                    return splitter.Control1;

                splitter.RecalculateLayout();
                return splitter;
            }

            if (node is EditorTabGroup group)
            {
                // The bottom reveal strip stays after its last tab is closed so
                // another window can still be dropped onto it.
                if (group.Windows.Count == 0 && !group.AutoHideBottom)
                    return null;
                group.RecalculateLayout();
                return group;
            }

            return node;
        }

        private static void PropagateLayoutTree(UIControl? node)
        {
            if (node == null) return;

            if (node is ISplitter splitter)
            {
                splitter.RecalculateLayout();
                PropagateLayoutTree(splitter.Control1);
                PropagateLayoutTree(splitter.Control2);
            }
            else if (node is EditorTabGroup group)
            {
                group.RecalculateLayout();
            }
        }

        private void ClearDockHover()
        {
            _hoveredDockArea = null;
            _hoveredOuterGuide = null;
            _hoveredCompassTarget = CompassTarget.None;
            _hoveredZone = null;
            _showEmptyCompass = false;
        }

        private EditorTabGroup? FindFirstTabGroup(UIControl? node)
        {
            if (node == null) return null;
            if (node is EditorTabGroup group) return group;
            if (node is ISplitter splitter)
            {
                var g1 = FindFirstTabGroup(splitter.Control1);
                if (g1 != null) return g1;
                return FindFirstTabGroup(splitter.Control2);
            }
            return null;
        }

        public void SplitWindow(EditorTabGroup target, IWindow dragged, SplitterOrientation orientation, bool draggedFirst, float fraction = 0.34f)
        {
            GameUI.EnsureFullyUndocked(dragged);

            var draggedGroup = new EditorTabGroup();
            draggedGroup.AddWindow(dragged);
            FinalizeGroup(draggedGroup);

            var splitter = new ISplitter { Orientation = orientation, MinChildSize = MinChildSize };
            splitter.Size = target.Size;
            float f = Math.Clamp(fraction, 0.18f, 0.55f);
            splitter.SplitPoint = draggedFirst ? f : 1f - f;

            var parent = target.Parent;

            if (parent is WindowDockManager manager)
            {
                manager.RemoveChild(target);
                if (draggedFirst)
                {
                    splitter.Control1 = draggedGroup;
                    splitter.Control2 = target;
                }
                else
                {
                    splitter.Control1 = target;
                    splitter.Control2 = draggedGroup;
                }
                manager.RootNode = splitter;
            }
            else if (parent is ISplitter parentSplitter)
            {
                bool isControl1 = (parentSplitter.Control1 == target);
                if (isControl1) parentSplitter.Control1 = null;
                else parentSplitter.Control2 = null;

                if (draggedFirst)
                {
                    splitter.Control1 = draggedGroup;
                    splitter.Control2 = target;
                }
                else
                {
                    splitter.Control1 = target;
                    splitter.Control2 = draggedGroup;
                }

                if (isControl1) parentSplitter.Control1 = splitter;
                else parentSplitter.Control2 = splitter;
            }
            FlagLayoutDirty();
            NormalizeDockTree();
        }

        public void SplitEmptySlot(ISplitter parentSplitter, int slotIndex, IWindow dragged, SplitterOrientation orientation, bool draggedFirst, float fraction = 0.34f)
        {
            GameUI.EnsureFullyUndocked(dragged);

            var draggedGroup = new EditorTabGroup();
            draggedGroup.AddWindow(dragged);
            FinalizeGroup(draggedGroup);

            var newSplitter = new ISplitter { Orientation = orientation, MinChildSize = MinChildSize };
            
            float parentAbsSplit = parentSplitter.SplitPoint * ((parentSplitter.Orientation == SplitterOrientation.Horizontal) ? parentSplitter.Size.X : parentSplitter.Size.Y);

            if (slotIndex == 1)
            {
                newSplitter.Size = (parentSplitter.Orientation == SplitterOrientation.Horizontal) 
                    ? new Vector2(parentAbsSplit, parentSplitter.Size.Y)
                    : new Vector2(parentSplitter.Size.X, parentAbsSplit);
            }
            else
            {
                float paneSize = 6f;
                newSplitter.Size = (parentSplitter.Orientation == SplitterOrientation.Horizontal)
                    ? new Vector2(parentSplitter.Size.X - parentAbsSplit - paneSize, parentSplitter.Size.Y)
                    : new Vector2(parentSplitter.Size.X, parentSplitter.Size.Y - parentAbsSplit - paneSize);
            }
            
            float slotFraction = Math.Clamp(fraction, 0.18f, 0.55f);
            newSplitter.SplitPoint = draggedFirst ? slotFraction : 1f - slotFraction;

            if (draggedFirst)
            {
                newSplitter.Control1 = draggedGroup;
                newSplitter.Control2 = null;
            }
            else
            {
                newSplitter.Control1 = null;
                newSplitter.Control2 = draggedGroup;
            }

            if (slotIndex == 1)
                parentSplitter.Control1 = newSplitter;
            else
                parentSplitter.Control2 = newSplitter;

            FlagLayoutDirty();
            NormalizeDockTree();
        }

        public void UndockWindow(IWindow window)
        {
            EditorTabGroup? group = FindGroupContainingWindow(RootNode, window);
            if (group != null)
            {
                group.RemoveWindow(window);
                if (group.Windows.Count == 0 && !group.AutoHideBottom)
                {
                    RemoveNode(group);
                }
                else
                {
                    FlagLayoutDirty();
                    if (group.AutoHideBottom)
                        group.PinChanged?.Invoke();
                }
            }

            window.IsDraggable = true;
            window.IsResizable = true;
            window.IsTabbed = false;
            window.ShowTitleBar = true;
            window.IsInternal = false;
            window.ApplyExternalFloatingSize();

            // Keep the current dock-cell size; callers that want DefaultSize can set it explicitly.
        }

        public void RemoveNode(UIControl node)
        {
            if (node == RootNode)
            {
                RootNode = null;
                RemoveChild(node);
                RescueWindowsFrom(node);
                node.Dispose();
                FlagLayoutDirty();
                return;
            }

            var parent = node.Parent;
            if (parent is ISplitter splitter)
            {
                UIControl? sibling = (splitter.Control1 == node) ? splitter.Control2 : splitter.Control1;
                
                // Detach both children from the splitter first so they are clean
                splitter.Control1 = null;
                splitter.Control2 = null;

                var grandParent = splitter.Parent;
                if (grandParent is WindowDockManager manager)
                {
                    manager.RootNode = sibling;
                    manager.RemoveChild(splitter);
                }
                else if (grandParent is ISplitter parentSplitter)
                {
                    if (parentSplitter.Control1 == splitter)
                        parentSplitter.Control1 = sibling;
                    else
                        parentSplitter.Control2 = sibling;

                    parentSplitter.RemoveChild(splitter);
                }

                RescueWindowsFrom(node);
                node.Dispose();
                RescueWindowsFrom(splitter);
                splitter.Dispose();
                FlagLayoutDirty();
                NormalizeDockTree();
            }
        }

        /// <summary>
        /// Empty dock nodes are disposed. Any window still parented to them must stay
        /// floating — disposing the node used to destroy the panel the user just undocked.
        /// </summary>
        private void RescueWindowsFrom(UIControl node)
        {
            if (node is EditorTabGroup group)
            {
                foreach (var win in group.Windows.ToList())
                {
                    group.RemoveWindow(win);
                    KeepRescuedFloating(win);
                }
            }

            foreach (var child in node.Children.ToList())
            {
                if (child is IWindow win)
                {
                    node.RemoveChild(win);
                    KeepRescuedFloating(win);
                }
                else if (child is UIControl ui)
                    RescueWindowsFrom(ui);
            }
        }

        private void KeepRescuedFloating(IWindow win)
        {
            win.IsTabbed = false;
            win.IsVisible = true;
            win.IsEnabled = true;
            win.ShowTitleBar = true;
            win.IsDraggable = true;
            win.IsResizable = true;
            win.IsInternal = false;
            win.Parent = null;
            if (OwnerUI == null)
                return;
            if (!OwnerUI.Roots.Contains(win) && !OwnerUI.EditorRoots.Contains(win))
                OwnerUI.AddEditorControl(win);
        }

        private EditorTabGroup? FindGroupContainingWindow(UIControl? node, IWindow window)
        {
            if (node == null) return null;
            if (node is EditorTabGroup group)
            {
                if (group.Windows.Contains(window)) return group;
                return null;
            }
            if (node is ISplitter splitter)
            {
                var g1 = FindGroupContainingWindow(splitter.Control1, window);
                if (g1 != null) return g1;
                return FindGroupContainingWindow(splitter.Control2, window);
            }
            return null;
        }

        public void RecalculateLayout()
        {
            if (RootNode != null)
            {
                RootNode.Position = Vector2.Zero;
                RootNode.Size = Size;
            }
        }

        /// <summary>In-memory dock + floating layout snapshot (same DTO as layout_*.json).</summary>
        public SavedLayoutDto CaptureLayoutSnapshot() => SerializeCurrentLayout();

        private IReadOnlyList<IWindow>? _restoreWindows;

        /// <summary>
        /// Restore a snapshot without marking the disk layout dirty.
        /// <paramref name="knownWindows"/> are the instances that were undocked for a temporary solo
        /// (they are no longer in the UI tree, so a fresh collect would construct duplicates).
        /// </summary>
        public void RestoreLayoutSnapshot(SavedLayoutDto snapshot, IReadOnlyList<IWindow>? knownWindows = null)
        {
            if (snapshot == null) return;
            _restoreWindows = knownWindows;
            try
            {
                ApplySavedLayout(snapshot, markDirty: false, sourceJson: null);
            }
            finally
            {
                _restoreWindows = null;
            }
        }

        /// <summary>All persistable <see cref="IWindow"/>s known to this dock / host UI.</summary>
        public void CollectAllLayoutWindows(List<IWindow> list)
        {
            if (OwnerUI == null) return;
            CollectIWindowsFromUI(OwnerUI, list);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            VerifyDockedReferences();
            RecalculateLayout();

            if (!_hasAttemptedLoad)
            {
                _hasAttemptedLoad = true;
                LoadLayout();
            }

            if (_isLayoutDirty)
            {
                if (GameUI.DragData == null && !SuspendLayoutAutosave)
                {
                    CheckAndSaveLayout();
                    _isLayoutDirty = false;
                }
            }

            base.OnUpdate(args);
        }

        private void VerifyDockedReferences()
        {
            if (RootNode == null) return;

            List<IWindow> dockedWins = new List<IWindow>();
            CollectIWindows(RootNode, dockedWins);

            foreach (var win in dockedWins)
            {
                EditorTabGroup? group = FindGroupContainingWindow(RootNode, win);
                if (group == null) continue;

                if (win.OwnerUI == null)
                    win.OwnerUI = group.OwnerUI ?? OwnerUI;

                int idx = group.Windows.IndexOf(win);
                if (idx < 0) continue;

                if (idx == group.ActiveTabIndex && !win.IsVisible)
                {
                    win.IsVisible = true;
                    group.RecalculateLayout();
                }
            }
        }

        private void CollectIWindows(UIControl? node, List<IWindow> list)
        {
            if (node == null) return;
            if (node is EditorTabGroup group)
            {
                list.AddRange(group.Windows);
            }
            else if (node is ISplitter splitter)
            {
                CollectIWindows(splitter.Control1, list);
                CollectIWindows(splitter.Control2, list);
            }
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            RecalculateLayout();
        }

        public override void RemoveChild(UIControl child)
        {
            if (child == RootNode) RootNode = null;
            base.RemoveChild(child);
            RecalculateLayout();
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            UpdateLocalMouseHit();

            _hoveredDockArea = null;
            _hoveredOuterGuide = null;
            _hoveredCompassTarget = CompassTarget.None;
            _hoveredZone = null;
            _showEmptyCompass = false;

            if (GameUI.DragData is IWindow draggedWindow && draggedWindow != (UIControl)this && !draggedWindow.NoDockingAllowed)
            {
                UpdateDockHover(draggedWindow, LocalMouseHit);
            }

            return base.ProcessInput(inputConsumed);
        }

        public override void OnDrop(object data)
        {
            if (data is IWindow window)
                ExecutePendingDrop(window);
            base.OnDrop(data);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
        }

        public void RenderCompassOverlay(Draw2D renderer, Font? font)
        {
            bool dragging = GameUI.DragData is IWindow draggedWindow && draggedWindow != (UIControl)this && !draggedWindow.NoDockingAllowed;
            TickCompass(dragging);
            if (!dragging || _compassReveal < 0.02f)
                return;

            {
                float midX = Size.X / 2f;
                float midY = Size.Y / 2f;
                Vector2 mouse = LocalMouseHit;
                float reveal = _compassReveal;

                bool canLeftOuter = (Size.X * 0.5f) >= MinDockSize;
                bool canRightOuter = (Size.X * 0.5f) >= MinDockSize;
                bool canTopOuter = (Size.Y * 0.5f) >= MinDockSize;
                bool canBottomOuter = (Size.Y * 0.5f) >= MinDockSize;

                DrawEdgeGuide(renderer, DockArea.Left, new Vector2(12f, midY - 16f), mouse, _hoveredOuterGuide == DockArea.Left, canLeftOuter, reveal);
                DrawEdgeGuide(renderer, DockArea.Right, new Vector2(Size.X - 44f, midY - 16f), mouse, _hoveredOuterGuide == DockArea.Right, canRightOuter, reveal);
                DrawEdgeGuide(renderer, DockArea.Top, new Vector2(midX - 16f, 12f), mouse, _hoveredOuterGuide == DockArea.Top, canTopOuter, reveal);
                DrawEdgeGuide(renderer, DockArea.Bottom, new Vector2(midX - 16f, Size.Y - 44f), mouse, _hoveredOuterGuide == DockArea.Bottom, canBottomOuter, reveal);

                if (_hoveredDockArea.HasValue)
                {
                    float w = Size.X;
                    float h = Size.Y;
                    float f = Math.Clamp(_dropFraction, 0.18f, 0.55f);
                    Vector2 pos = Vector2.Zero;
                    Vector2 size = Vector2.Zero;

                    switch (_hoveredDockArea.Value)
                    {
                        case DockArea.Left:
                            pos = Vector2.Zero;
                            size = new Vector2(w * f, h);
                            break;
                        case DockArea.Right:
                            pos = new Vector2(w * (1f - f), 0);
                            size = new Vector2(w * f, h);
                            break;
                        case DockArea.Top:
                            pos = Vector2.Zero;
                            size = new Vector2(w, h * f);
                            break;
                        case DockArea.Bottom:
                            pos = new Vector2(0, h * (1f - f));
                            size = new Vector2(w, h * f);
                            break;
                        case DockArea.Center:
                            pos = Vector2.Zero;
                            size = new Vector2(w, h);
                            break;
                    }
                    DrawZonePreview(renderer, pos, size, true);
                }

                // Inner compass for the mouse-hovered pane only (other panes stay hidden).
                if (_hoveredZone != null)
                {
                    Vector2 targetPos = _hoveredZone.Position;
                    Vector2 targetSize = _hoveredZone.Size;
                    float cx = targetPos.X + targetSize.X / 2f;
                    float cy = targetPos.Y + targetSize.Y / 2f;

                    // 1. Draw preview highlight
                    if (_hoveredCompassTarget != CompassTarget.None)
                    {
                        float f = Math.Clamp(_dropFraction, 0.18f, 0.55f);
                        Vector2 previewPos = targetPos;
                        Vector2 previewSize = targetSize;

                        switch (_hoveredCompassTarget)
                        {
                            case CompassTarget.Left:
                                previewSize = new Vector2(targetSize.X * f, targetSize.Y);
                                break;
                            case CompassTarget.Right:
                                previewPos = targetPos + new Vector2(targetSize.X * (1f - f), 0);
                                previewSize = new Vector2(targetSize.X * f, targetSize.Y);
                                break;
                            case CompassTarget.Top:
                                previewSize = new Vector2(targetSize.X, targetSize.Y * f);
                                break;
                            case CompassTarget.Bottom:
                                previewPos = targetPos + new Vector2(0, targetSize.Y * (1f - f));
                                previewSize = new Vector2(targetSize.X, targetSize.Y * f);
                                break;
                        }
                        DrawZonePreview(renderer, previewPos, previewSize, true);
                    }
                    else if (_hoveredZone.Splitter != null)
                    {
                        DrawZonePreview(renderer, targetPos, targetSize, false);
                    }

                    bool canLeftInner = (targetSize.X - 6f) * 0.5f >= MinDockSize;
                    bool canRightInner = (targetSize.X - 6f) * 0.5f >= MinDockSize;
                    bool canTopInner = (targetSize.Y - 6f) * 0.5f >= MinDockSize;
                    bool canBottomInner = (targetSize.Y - 6f) * 0.5f >= MinDockSize;
                    DrawDiamond(renderer, new Vector2(cx, cy), canLeftInner, canRightInner, canTopInner, canBottomInner, _compassReveal);
                }
                else if (_showEmptyCompass)
                {
                    float cx = Size.X / 2f;
                    float cy = Size.Y / 2f;
                    bool canLeftEmpty = (Size.X * 0.5f) >= MinDockSize;
                    bool canRightEmpty = (Size.X * 0.5f) >= MinDockSize;
                    bool canTopEmpty = (Size.Y * 0.5f) >= MinDockSize;
                    bool canBottomEmpty = (Size.Y * 0.5f) >= MinDockSize;
                    DrawDiamond(renderer, new Vector2(cx, cy), canLeftEmpty, canRightEmpty, canTopEmpty, canBottomEmpty, _compassReveal);
                }
            }
        }

        private void TickCompass(bool show)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            float dt = _compassStamp == 0 ? 0.016f : (now - _compassStamp) / (float)System.Diagnostics.Stopwatch.Frequency;
            _compassStamp = now;
            _compassDt = Math.Clamp(dt, 0f, 0.05f);
            _compassReveal = UIAnim.Approach(_compassReveal, show ? 1f : 0f, _compassDt, 14f);
            if (!show)
                _previewAnimReady = false;
        }

        private void DrawEdgeGuide(Draw2D renderer, DockArea area, Vector2 pos, Vector2 mouse, bool hovered, bool enabled, float reveal)
        {
            Vector2 center = pos + new Vector2(16f, 16f);
            float dist = (mouse - center).Length;
            float near = 1f - Math.Clamp(dist / 220f, 0f, 1f);
            float nudge = (hovered ? 3f : near * 4f) * reveal;
            Vector2 shift = area switch
            {
                DockArea.Left => new Vector2(nudge, 0f),
                DockArea.Right => new Vector2(-nudge, 0f),
                DockArea.Top => new Vector2(0f, nudge),
                _ => new Vector2(0f, -nudge)
            };
            DrawNode(renderer, pos + shift, new Vector2(32f, 32f), area, hovered, enabled, reveal * (0.55f + 0.45f * near), false);
        }

        private void DrawDiamond(Draw2D renderer, Vector2 center, bool canLeft, bool canRight, bool canTop, bool canBottom, float reveal)
        {
            var theme = GameUI.CurrentTheme;
            float plate = 148f * (0.9f + 0.1f * reveal);
            Vector2 origin = center - new Vector2(plate * 0.5f);
            Vector4 shadow = new Vector4(0f, 0f, 0f, (theme.IsLight ? 0.12f : 0.35f) * reveal);
            Vector4 plateFill = theme.IsLight
                ? new Vector4(1f, 1f, 1f, 0.94f * reveal)
                : new Vector4(theme.WindowBgColorTop.X, theme.WindowBgColorTop.Y, theme.WindowBgColorTop.Z, 0.94f * reveal);
            Vector4 plateLine = new Vector4(theme.HubAccentColor.X, theme.HubAccentColor.Y, theme.HubAccentColor.Z, 0.28f * reveal);
            renderer.DrawRoundedRect(origin + new Vector2(0f, 3f), new Vector2(plate, plate), shadow, 22f);
            renderer.DrawRoundedRect(origin, new Vector2(plate, plate), plateFill, 20f);
            renderer.DrawRoundedRectOutline(origin, new Vector2(plate, plate), plateLine, 20f, 1f);

            DrawNode(renderer, center + new Vector2(-56f, -16f) - new Vector2((1f - reveal) * 8f, 0f), new Vector2(34f, 32f), DockArea.Left, _hoveredCompassTarget == CompassTarget.Left, canLeft, reveal, false);
            DrawNode(renderer, center + new Vector2(22f, -16f) + new Vector2((1f - reveal) * 8f, 0f), new Vector2(34f, 32f), DockArea.Right, _hoveredCompassTarget == CompassTarget.Right, canRight, reveal, false);
            DrawNode(renderer, center + new Vector2(-16f, -56f) - new Vector2(0f, (1f - reveal) * 8f), new Vector2(32f, 34f), DockArea.Top, _hoveredCompassTarget == CompassTarget.Top, canTop, reveal, false);
            DrawNode(renderer, center + new Vector2(-16f, 22f) + new Vector2(0f, (1f - reveal) * 8f), new Vector2(32f, 34f), DockArea.Bottom, _hoveredCompassTarget == CompassTarget.Bottom, canBottom, reveal, false);
            DrawNode(renderer, center + new Vector2(-16f, -16f), new Vector2(32f, 32f), DockArea.Center, _hoveredCompassTarget == CompassTarget.Center, true, reveal, true);
        }

        private void DrawNode(Draw2D renderer, Vector2 pos, Vector2 size, DockArea area, bool hovered, bool enabled, float reveal, bool centerTab)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme.HubAccentColor;
            float radius = centerTab ? 8f : 7f;
            Vector4 fill;
            Vector4 line;
            Vector4 glyph;
            if (!enabled)
            {
                fill = new Vector4(0.5f, 0.5f, 0.5f, 0.08f * reveal);
                line = new Vector4(0.5f, 0.5f, 0.5f, 0.18f * reveal);
                glyph = new Vector4(0.55f, 0.55f, 0.58f, 0.35f * reveal);
            }
            else if (hovered)
            {
                fill = new Vector4(accent.X, accent.Y, accent.Z, 0.95f * reveal);
                line = new Vector4(Math.Min(1f, accent.X + 0.25f), Math.Min(1f, accent.Y + 0.25f), Math.Min(1f, accent.Z + 0.25f), reveal);
                glyph = new Vector4(1f, 1f, 1f, reveal);
                pos -= new Vector2(1f, 1f);
                size += new Vector2(2f, 2f);
            }
            else
            {
                fill = theme.IsLight
                    ? new Vector4(0.93f, 0.94f, 0.96f, 0.95f * reveal)
                    : new Vector4(1f, 1f, 1f, 0.06f * reveal);
                line = new Vector4(accent.X, accent.Y, accent.Z, 0.35f * reveal);
                glyph = theme.IsLight
                    ? new Vector4(0.2f, 0.24f, 0.3f, 0.9f * reveal)
                    : new Vector4(0.9f, 0.92f, 0.96f, 0.9f * reveal);
            }

            renderer.DrawRoundedRect(pos, size, fill, radius);
            renderer.DrawRoundedRectOutline(pos, size, line, radius, hovered ? 1.5f : 1f);
            Vector2 c = pos + size * 0.5f;
            if (centerTab)
            {
                renderer.DrawRoundedRect(c + new Vector2(-7f, -6f), new Vector2(14f, 9f), glyph, 2f);
                renderer.DrawRoundedRect(c + new Vector2(-5f, -1f), new Vector2(12f, 7f), new Vector4(glyph.X, glyph.Y, glyph.Z, glyph.W * 0.55f), 2f);
            }
            else
            {
                DrawChevron(renderer, c, area, glyph);
            }
        }

        private static void DrawChevron(Draw2D renderer, Vector2 c, DockArea area, Vector4 color)
        {
            Vector2 tip, a, b;
            const float s = 5.5f;
            switch (area)
            {
                case DockArea.Left:
                    tip = c + new Vector2(-s, 0f); a = c + new Vector2(s, -s); b = c + new Vector2(s, s); break;
                case DockArea.Right:
                    tip = c + new Vector2(s, 0f); a = c + new Vector2(-s, -s); b = c + new Vector2(-s, s); break;
                case DockArea.Top:
                    tip = c + new Vector2(0f, -s); a = c + new Vector2(-s, s); b = c + new Vector2(s, s); break;
                default:
                    tip = c + new Vector2(0f, s); a = c + new Vector2(-s, -s); b = c + new Vector2(s, -s); break;
            }
            renderer.DrawLine(a, tip, color, 2f);
            renderer.DrawLine(tip, b, color, 2f);
        }

        private void DrawZonePreview(Draw2D renderer, Vector2 pos, Vector2 size, bool isHovered)
        {
            if (size.X <= 1f || size.Y <= 1f) return;

            float dt = _compassDt;
            if (!_previewAnimReady || (pos - _previewAnimPos).Length > 240f)
            {
                _previewAnimPos = pos;
                _previewAnimSize = size;
                _previewAnimReady = true;
            }
            else
            {
                _previewAnimPos = new Vector2(
                    UIAnim.Approach(_previewAnimPos.X, pos.X, dt, 18f),
                    UIAnim.Approach(_previewAnimPos.Y, pos.Y, dt, 18f));
                _previewAnimSize = new Vector2(
                    UIAnim.Approach(_previewAnimSize.X, size.X, dt, 18f),
                    UIAnim.Approach(_previewAnimSize.Y, size.Y, dt, 18f));
            }

            var accent = GameUI.CurrentTheme.HubAccentColor;
            float radius = Math.Min(10f, Math.Min(_previewAnimSize.X, _previewAnimSize.Y) * 0.08f);
            Vector4 fill = new Vector4(accent.X, accent.Y, accent.Z, isHovered ? 0.22f : 0.08f);
            Vector4 stroke = new Vector4(accent.X, accent.Y, accent.Z, isHovered ? 0.85f : 0.28f);
            renderer.DrawRoundedRect(_previewAnimPos, _previewAnimSize, fill, radius);
            renderer.DrawRoundedRectOutline(_previewAnimPos, _previewAnimSize, stroke, radius, isHovered ? 1.5f : 1f);
        }

        private HoveredZone? FindHoveredZone(UIControl node, Vector2 mousePos)
        {
            if (node == null || !node.IsVisible) return null;

            Vector2 local = mousePos - node.Position;
            if (local.X < 0 || local.X > node.Size.X || local.Y < 0 || local.Y > node.Size.Y)
                return null;

            if (node is EditorTabGroup group)
            {
                return new HoveredZone
                {
                    TabGroup = group,
                    Position = group.GetAbsolutePosition() - GetAbsolutePosition(),
                    Size = group.Size
                };
            }
            else if (node is ISplitter splitter)
            {
                float minSplit = splitter.MinChildSize;
                float totalSize = (splitter.Orientation == SplitterOrientation.Horizontal) ? splitter.Size.X : splitter.Size.Y;
                float absoluteSplit = splitter.SplitPoint * totalSize;
                float paneSize = 6f;

                if (splitter.Orientation == SplitterOrientation.Horizontal)
                {
                    if (splitter.Size.X > minSplit + paneSize + minSplit)
                    {
                        float maxSplit = Math.Max(minSplit, splitter.Size.X - minSplit - paneSize);
                        absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                    }
                }
                else
                {
                    if (splitter.Size.Y > minSplit + paneSize + minSplit)
                    {
                        float maxSplit = Math.Max(minSplit, splitter.Size.Y - minSplit - paneSize);
                        absoluteSplit = MathHelper.Clamp(absoluteSplit, minSplit, maxSplit);
                    }
                }

                // Check if mouse is over Control1's area
                Vector2 p1 = Vector2.Zero;
                Vector2 s1 = (splitter.Orientation == SplitterOrientation.Horizontal) ? new Vector2(absoluteSplit, splitter.Size.Y) : new Vector2(splitter.Size.X, absoluteSplit);
                if (local.X >= p1.X && local.X <= p1.X + s1.X && local.Y >= p1.Y && local.Y <= p1.Y + s1.Y)
                {
                    if (splitter.Control1 != null)
                    {
                        return FindHoveredZone(splitter.Control1, local);
                    }
                    else
                    {
                        return new HoveredZone
                        {
                            Splitter = splitter,
                            SlotIndex = 1,
                            Position = p1 + (splitter.GetAbsolutePosition() - GetAbsolutePosition()),
                            Size = s1
                        };
                    }
                }

                // Check if mouse is over Control2's area
                Vector2 p2_offset = (splitter.Orientation == SplitterOrientation.Horizontal) ? new Vector2(absoluteSplit + paneSize, 0) : new Vector2(0, absoluteSplit + paneSize);
                Vector2 s2 = (splitter.Orientation == SplitterOrientation.Horizontal) ? new Vector2(splitter.Size.X - absoluteSplit - paneSize, splitter.Size.Y) : new Vector2(splitter.Size.X, splitter.Size.Y - absoluteSplit - paneSize);
                
                if (local.X >= p2_offset.X && local.X <= p2_offset.X + s2.X && local.Y >= p2_offset.Y && local.Y <= p2_offset.Y + s2.Y)
                {
                    if (splitter.Control2 != null)
                    {
                        return FindHoveredZone(splitter.Control2, local);
                    }
                    else
                    {
                        return new HoveredZone
                        {
                            Splitter = splitter,
                            SlotIndex = 2,
                            Position = p2_offset + (splitter.GetAbsolutePosition() - GetAbsolutePosition()),
                            Size = s2
                        };
                    }
                }
            }
            return null;
        }

        private IWindow? FindFirstWindow(UIControl? node)
        {
            if (node == null) return null;
            if (node is IWindow win) return win;
            if (node is EditorTabGroup group)
            {
                return group.ActiveWindow ?? group.Windows.FirstOrDefault();
            }
            if (node is ISplitter splitter)
            {
                var w1 = splitter.Control1 != null ? FindFirstWindow(splitter.Control1) : null;
                if (w1 != null) return w1;
                return splitter.Control2 != null ? FindFirstWindow(splitter.Control2) : null;
            }
            return null;
        }

        private string? GetActiveStateName()
        {
            var state = Virtual3D.Core.GameManager.StateHost?.GetCurrentState();
            return state?.GetType().Name;
        }

        private void CollectIWindowsFromUI(GameUI ui, List<IWindow> list)
        {
            foreach (var root in ui.Roots) CollectIWindowsRecursive(root, list);
            foreach (var root in ui.EditorRoots) CollectIWindowsRecursive(root, list);
            foreach (var root in ui.Overlays) CollectIWindowsRecursive(root, list);
            if (ui.Dock != null) CollectIWindowsRecursive(ui.Dock, list);
        }

        private void CollectIWindowsRecursive(UIControl control, List<IWindow> list)
        {
            if (control is IWindow win)
            {
                if (!list.Contains(win)) list.Add(win);
            }
            foreach (var child in control.Children)
            {
                CollectIWindowsRecursive(child, list);
            }
        }

        private static readonly JsonSerializerOptions LayoutJsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// Bump when the default S3DEditor dock tree changes (e.g. graph+properties on the right).
        /// Saved layouts with a lower revision are ignored so the new default can take effect.
        /// </summary>
        public const int S3DEditorLayoutRevision = 3;

        private static int RequiredLayoutRevision(string? stateName) => stateName switch
        {
            "S3DEditor" => S3DEditorLayoutRevision,
            "SGUIDesigner" => SGUIDesignerLayoutRevision,
            "SMaterialEditor" => SMaterialEditorLayoutRevision,
            _ => 0
        };
        /// <summary>GUI designer dock: content peeks from the bottom strip; UI tree sits under properties.</summary>
        public const int SGUIDesignerLayoutRevision = 2;
        /// <summary>Material editor: preview left of the graph, properties on the right, content strip.</summary>
        public const int SMaterialEditorLayoutRevision = 2;

        public static string LayoutsDirectory =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Layouts");

        public static string CustomLayoutsDirectory =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom_Layout");

        public const string CustomLayoutExtension = ".layout";

        public static string EnsureCustomLayoutsDirectory()
        {
            string dir = CustomLayoutsDirectory;
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            return dir;
        }

        public static string[] ListCustomLayoutFiles(string? editorName)
        {
            if (string.IsNullOrWhiteSpace(editorName))
                return Array.Empty<string>();

            string dir = CustomLayoutsDirectory;
            if (!Directory.Exists(dir))
                return Array.Empty<string>();

            try
            {
                return Directory.GetFiles(dir, "*" + CustomLayoutExtension)
                    .Where(path => LayoutBelongsToEditor(path, editorName))
                    .OrderBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        public static bool LayoutBelongsToEditor(string path, string? editorName)
        {
            if (string.IsNullOrWhiteSpace(editorName))
                return false;

            string? parent = ReadCustomLayoutParent(path);
            return !string.IsNullOrEmpty(parent)
                && string.Equals(parent, editorName, StringComparison.OrdinalIgnoreCase);
        }

        public static string? ReadCustomLayoutParent(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("Parent", out JsonElement parentProp))
                {
                    string? parent = parentProp.GetString();
                    if (!string.IsNullOrWhiteSpace(parent))
                        return parent.Trim();
                }
            }
            catch
            {
                // Not a valid layout JSON.
            }

            return null;
        }

        public string? ActiveEditorName => GetActiveStateName();

        private void LoadLayout()
        {
            if (OwnerUI == null) return;
            string? stateName = GetActiveStateName();
            if (string.IsNullOrEmpty(stateName)) return;

            // Check if initial layout file exists. If not, serialize and save the current layout as the initial layout.
            string initialPath = Path.Combine(LayoutsDirectory, $"initial_layout_{stateName}.json");
            if (!File.Exists(initialPath))
            {
                try
                {
                    var dto = SerializeCurrentLayout();
                    string json = JsonSerializer.Serialize(dto, LayoutJsonOptions);
                    string dir = Path.GetDirectoryName(initialPath)!;
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.WriteAllText(initialPath, json);
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Created initial layout file: {initialPath}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[WindowDockManager] Error creating initial layout: {ex.Message}");
                }
            }

            string path = Path.Combine(LayoutsDirectory, $"layout_{stateName}.json");
            if (!File.Exists(path)) return;

            try
            {
                string json = File.ReadAllText(path);
                var savedLayout = JsonSerializer.Deserialize<SavedLayoutDto>(json, LayoutJsonOptions);
                if (savedLayout == null) return;

                int requiredRevision = RequiredLayoutRevision(stateName);
                if (requiredRevision > 0 && savedLayout.LayoutRevision < requiredRevision)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Skipping stale {stateName} layout (rev {savedLayout.LayoutRevision} < {requiredRevision})");
                    try
                    {
                        var fresh = SerializeCurrentLayout();
                        string dir = Path.GetDirectoryName(initialPath)!;
                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(initialPath, JsonSerializer.Serialize(fresh, LayoutJsonOptions));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[WindowDockManager] Could not refresh initial layout: {ex.Message}");
                    }
                    FlagLayoutDirty();
                    return;
                }

                ApplySavedLayout(savedLayout, markDirty: false, sourceJson: json);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Successfully loaded layout from {path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WindowDockManager] Error loading layout: {ex.Message}");
            }
        }

        public void RestoreInitialLayout()
        {
            if (OwnerUI == null) return;
            string? stateName = GetActiveStateName();
            if (string.IsNullOrEmpty(stateName)) return;

            string initialPath = Path.Combine(LayoutsDirectory, $"initial_layout_{stateName}.json");
            if (!File.Exists(initialPath)) return;

            try
            {
                string json = File.ReadAllText(initialPath);
                var savedLayout = JsonSerializer.Deserialize<SavedLayoutDto>(json, LayoutJsonOptions);
                if (savedLayout == null) return;

                int requiredRevision = RequiredLayoutRevision(stateName);
                if (requiredRevision > 0 && savedLayout.LayoutRevision < requiredRevision)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Skipping stale initial {stateName} layout (rev {savedLayout.LayoutRevision} < {requiredRevision})");
                    return;
                }

                ApplySavedLayout(savedLayout, markDirty: true, sourceJson: null);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Successfully restored initial layout from {initialPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WindowDockManager] Error restoring initial layout: {ex.Message}");
            }
        }

        public LayoutFileResult SaveLayoutToFile(string path, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "No path selected.";
                return LayoutFileResult.Failed;
            }

            try
            {
                var dto = SerializeCurrentLayout();
                string json = JsonSerializer.Serialize(dto, LayoutJsonOptions);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(path, json);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Saved layout to {path}");
                return LayoutFileResult.Ok;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Console.WriteLine($"[WindowDockManager] Error saving layout to {path}: {ex.Message}");
                return LayoutFileResult.Failed;
            }
        }

        public LayoutFileResult LoadLayoutFromFile(string path, out string? error, out string? layoutParent)
        {
            error = null;
            layoutParent = null;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                error = "File not found.";
                return LayoutFileResult.Failed;
            }

            try
            {
                string json = File.ReadAllText(path);
                var savedLayout = JsonSerializer.Deserialize<SavedLayoutDto>(json, LayoutJsonOptions);
                if (savedLayout == null)
                {
                    error = "Invalid layout file.";
                    return LayoutFileResult.InvalidFile;
                }

                layoutParent = ResolveLayoutParent(savedLayout, path);
                string? current = GetActiveStateName();
                if (!string.IsNullOrEmpty(layoutParent) && !string.IsNullOrEmpty(current)
                    && !string.Equals(layoutParent, current, StringComparison.OrdinalIgnoreCase))
                {
                    return LayoutFileResult.WrongEditor;
                }

                ApplySavedLayout(savedLayout, markDirty: true, sourceJson: null);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Adopted layout from {path}");
                return LayoutFileResult.Ok;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Console.WriteLine($"[WindowDockManager] Error loading layout from {path}: {ex.Message}");
                return LayoutFileResult.Failed;
            }
        }

        private static string? ResolveLayoutParent(SavedLayoutDto dto, string? filePath)
        {
            if (!string.IsNullOrWhiteSpace(dto.Parent))
                return dto.Parent.Trim();

            if (string.IsNullOrEmpty(filePath))
                return null;

            string name = Path.GetFileNameWithoutExtension(filePath);
            const string initialPrefix = "initial_layout_";
            const string layoutPrefix = "layout_";
            if (name.StartsWith(initialPrefix, StringComparison.OrdinalIgnoreCase))
                return name.Substring(initialPrefix.Length);
            if (name.StartsWith(layoutPrefix, StringComparison.OrdinalIgnoreCase))
                return name.Substring(layoutPrefix.Length);
            return null;
        }

        private void ApplySavedLayout(SavedLayoutDto savedLayout, bool markDirty, string? sourceJson)
        {
            if (OwnerUI == null) return;

            var allWindows = new List<IWindow>();
            if (_restoreWindows != null)
            {
                foreach (var win in _restoreWindows)
                {
                    if (win != null && !allWindows.Contains(win))
                        allWindows.Add(win);
                }
            }
            else
            {
                CollectIWindowsFromUI(OwnerUI, allWindows);
            }

            foreach (var win in allWindows)
                GameUI.EnsureFullyUndocked(win);

            var restoredWindows = new HashSet<IWindow>();
            RootNode = RestoreNode(savedLayout.Root, allWindows, restoredWindows);

            if (savedLayout.Floating != null)
            {
                foreach (var floatDto in savedLayout.Floating)
                {
                    var mainWin = ResolveWindow(floatDto.Title, floatDto.Content, allWindows, restoredWindows);
                    if (mainWin == null)
                        continue;

                    restoredWindows.Add(mainWin);
                    mainWin.Position = new Vector2(floatDto.X, floatDto.Y);
                    mainWin.Size = new Vector2(floatDto.Width, floatDto.Height);

                    foreach (var tab in GetFloatingTabEntries(floatDto))
                    {
                        var guestWin = ResolveWindow(tab.Title, tab.Content, allWindows, restoredWindows, tab.FilePath);
                        if (guestWin != null && guestWin != mainWin)
                        {
                            restoredWindows.Add(guestWin);
                            mainWin.Dock(guestWin);
                        }
                    }

                    if (floatDto.ActiveTab >= 0 && floatDto.ActiveTab < mainWin.DockedEntries.Count)
                        mainWin.ActiveDockIndex = floatDto.ActiveTab;
                    else
                        mainWin.ActiveDockIndex = -1;

                    mainWin.IsDraggable = true;
                    mainWin.IsResizable = true;
                    mainWin.IsInternal = false;
                    mainWin.ShowTitleBar = true;
                    mainWin.IsVisible = true;
                    OwnerUI.AddControl(mainWin);
                }
            }

            // Windows absent from the saved layout stay hidden (user closed them;
            // they can be reopened from menus). Do not resurrect as floating panels.
            foreach (var win in allWindows)
            {
                if (!restoredWindows.Contains(win))
                {
                    win.IsVisible = false;
                    win.IsDraggable = true;
                    win.IsResizable = true;
                    win.IsInternal = false;
                    win.ShowTitleBar = true;
                }
            }

            if (markDirty)
                _isLayoutDirty = true;
            if (sourceJson != null)
                _lastSavedJson = sourceJson;

            NormalizeDockTree();
            UnrootDockedWindows();

            if (savedLayout.Editor != null)
                ApplyEditorLayoutState?.Invoke(savedLayout.Editor);
            AfterLayoutApplied?.Invoke();
        }

        /// <summary>
        /// Docked panels must not also sit on <see cref="GameUI.Roots"/> / EditorRoots.
        /// GameUI draws both lists, so a restored window was recorded twice and overflowed Draw2D.
        /// </summary>
        private void UnrootDockedWindows()
        {
            if (OwnerUI == null || RootNode == null) return;
            var docked = new List<IWindow>();
            CollectIWindows(RootNode, docked);
            foreach (var win in docked)
                OwnerUI.NotifyControlReparented(win);
        }

        private UIControl? RestoreNode(LayoutNodeDto? dto, List<IWindow> availableWindows, HashSet<IWindow> restoredWindows)
        {
            if (dto == null || dto.Type == "Empty") return null;

            if (dto.Type == "Splitter")
            {
                var splitter = new ISplitter();
                splitter.MinChildSize = MinChildSize;
                splitter.Orientation = (dto.Orientation == "Horizontal") ? SplitterOrientation.Horizontal : SplitterOrientation.Vertical;
                splitter.SplitPoint = dto.SplitPoint;
                splitter.Control1 = RestoreNode(dto.Control1, availableWindows, restoredWindows);
                splitter.Control2 = RestoreNode(dto.Control2, availableWindows, restoredWindows);
                return splitter;
            }
            else if (dto.Type == "TabGroup" || dto.Type == "Window")
            {
                var group = new EditorTabGroup();
                if (dto.AutoHideBottom)
                    group.AutoHideBottom = true;

                if (dto.Type == "Window")
                {
                    var mainWin = ResolveWindow(dto.Title, dto.Content, availableWindows, restoredWindows);
                    if (mainWin != null)
                    {
                        restoredWindows.Add(mainWin);
                        group.AddWindow(mainWin, activate: false);
                    }
                }

                foreach (var tab in GetTabEntries(dto))
                {
                    var win = ResolveWindow(tab.Title, tab.Content, availableWindows, restoredWindows, tab.FilePath);
                    if (win != null && !group.Windows.Contains(win))
                    {
                        restoredWindows.Add(win);
                        group.AddWindow(win, activate: false);
                        if (tab.Pinned)
                            group.SetPinned(win, true);
                    }
                }

                if (dto.ActiveTab >= 0 && dto.ActiveTab < group.Windows.Count)
                    group.ActiveTabIndex = dto.ActiveTab;
                else if (group.Windows.Count > 0)
                    group.ActiveTabIndex = 0;

                group.RecalculateLayout();
                if (group.Windows.Count == 0 && !group.AutoHideBottom)
                    return null;

                return group;
            }

            return null;
        }

        private static List<TabEntryDto> GetFloatingTabEntries(FloatingWindowDto dto)
        {
            if (dto.TabEntries != null && dto.TabEntries.Count > 0)
                return dto.TabEntries;

            if (dto.Tabs != null && dto.Tabs.Count > 0)
                return dto.Tabs.Select(title => new TabEntryDto { Title = title }).ToList();

            return new List<TabEntryDto>();
        }

        private static List<TabEntryDto> GetTabEntries(LayoutNodeDto dto)
        {
            if (dto.TabEntries != null && dto.TabEntries.Count > 0)
                return dto.TabEntries;

            if (dto.Tabs != null && dto.Tabs.Count > 0)
                return dto.Tabs.Select(title => new TabEntryDto { Title = title }).ToList();

            if (!string.IsNullOrEmpty(dto.Title))
                return new List<TabEntryDto> { new TabEntryDto { Title = dto.Title, Content = dto.Content } };

            return new List<TabEntryDto>();
        }

        private IWindow? ResolveWindow(
            string? title,
            string? contentType,
            List<IWindow> availableWindows,
            HashSet<IWindow> restoredWindows,
            string? filePath = null)
        {
            if (!string.IsNullOrEmpty(title))
            {
                var byTitle = availableWindows.FirstOrDefault(w =>
                    !restoredWindows.Contains(w) && w.Title == title);
                if (byTitle != null)
                    return byTitle;
            }

            if (!string.IsNullOrEmpty(filePath))
            {
                var byPath = availableWindows.FirstOrDefault(w =>
                    !restoredWindows.Contains(w) &&
                    string.Equals(w.LayoutRestorePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (byPath != null)
                    return byPath;
            }

            if (string.IsNullOrEmpty(contentType))
                return null;

            var byType = availableWindows.FirstOrDefault(w =>
                !restoredWindows.Contains(w) &&
                string.Equals(w.GetType().FullName, contentType, StringComparison.Ordinal));
            if (byType != null)
                return byType;

            // A second tab entry for the same panel (Content Browser, Console, …)
            // must reuse the live window. Spawning another draws a duplicate tab.
            if (string.IsNullOrEmpty(filePath))
            {
                var existing = availableWindows.FirstOrDefault(w =>
                    string.Equals(w.GetType().FullName, contentType, StringComparison.Ordinal));
                if (existing != null)
                    return existing;
            }

            // Solo restore already has every live panel. Constructing another Scene Graph
            // (or any other window) draws a second copy into the same command buffer.
            if (_restoreWindows != null)
                return null;

            Type? type = ResolveWindowType(contentType);
            if (type == null || !typeof(IWindow).IsAssignableFrom(type))
                return null;

            try
            {
                if (TryInstantiateWindow(type, filePath) is not IWindow created)
                    return null;

                // Ephemeral dialogs (export, etc.) must only open from their own UI entry points.
                if (!created.PersistInLayout)
                    return null;

                if (!availableWindows.Contains(created))
                    availableWindows.Add(created);
                if (created.Parent == null)
                    OwnerUI?.AddControl(created);
                return created;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WindowDockManager] Failed to create window '{contentType}': {ex.Message}");
                return null;
            }
        }

        private IWindow? TryInstantiateWindow(Type type, string? filePath)
        {
            if (string.Equals(type.FullName, "VirtualEditor.UI.ICodeEditorWindow", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(filePath))
            {
                var openMethod = type.GetMethod("OpenFile", BindingFlags.Public | BindingFlags.Static);
                if (openMethod != null && OwnerUI != null)
                {
                    var opened = openMethod.Invoke(null, new object?[] { filePath, OwnerUI }) as IWindow;
                    if (opened != null)
                        return opened;
                }
            }

            var getOrCreate = type.GetMethod("GetOrCreate", BindingFlags.Public | BindingFlags.Static);
            if (getOrCreate != null
                && getOrCreate.GetParameters().Length == 0
                && typeof(IWindow).IsAssignableFrom(getOrCreate.ReturnType))
            {
                if (getOrCreate.Invoke(null, null) is IWindow singleton)
                    return singleton;
            }

            return Activator.CreateInstance(type) as IWindow;
        }

        private static Type? ResolveWindowType(string typeName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? type = assembly.GetType(typeName, throwOnError: false, ignoreCase: false);
                if (type != null)
                    return type;
            }

            return null;
        }

        private void CheckAndSaveLayout()
        {
            if (OwnerUI == null) return;
            if (SuspendLayoutAutosave) return;
            if (GameUI.DragData != null) return; // Do not save while dragging

            string? stateName = GetActiveStateName();
            if (string.IsNullOrEmpty(stateName)) return;

            try
            {
                var dto = SerializeCurrentLayout();
                string json = JsonSerializer.Serialize(dto, LayoutJsonOptions);

                if (json != _lastSavedJson)
                {
                    string dir = LayoutsDirectory;
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    string path = Path.Combine(dir, $"layout_{stateName}.json");
                    File.WriteAllText(path, json);
                    _lastSavedJson = json;
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[WindowDockManager] Saved layout to {path}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WindowDockManager] Error saving layout: {ex.Message}");
            }
        }

        private SavedLayoutDto SerializeCurrentLayout()
        {
            string parent = GetActiveStateName() ?? "";
            var dto = new SavedLayoutDto
            {
                Parent = parent,
                LayoutRevision = RequiredLayoutRevision(parent) is int rev && rev > 0 ? rev : 1,
                Root = SerializeNode(RootNode),
                Editor = CaptureEditorLayoutState?.Invoke()
            };

            // Collect all floating windows
            if (OwnerUI != null)
            {
                var allWindows = new List<IWindow>();
                CollectIWindowsFromUI(OwnerUI, allWindows);

                foreach (var win in allWindows)
                {
                    // A window is floating if its parent is null (or itself not docked) and it's not the Dock itself
                    if (win.Parent == null && win.IsVisible && win.PersistInLayout)
                    {
                        var floatDto = new FloatingWindowDto
                        {
                            Title = win.Title,
                            Content = win.GetType().FullName,
                            X = win.Position.X,
                            Y = win.Position.Y,
                            Width = win.Size.X,
                            Height = win.Size.Y,
                            TabEntries = win.DockedEntries
                                .Select(e => allWindows.FirstOrDefault(w => w.Title == e.Title))
                                .Where(dockedWin => dockedWin != null && dockedWin.PersistInLayout)
                                .Select(dockedWin => new TabEntryDto
                                {
                                    Title = dockedWin!.Title,
                                    Content = dockedWin.GetType().FullName,
                                    FilePath = dockedWin.LayoutRestorePath
                                }).ToList(),
                            ActiveTab = win.ActiveDockIndex
                        };
                        dto.Floating.Add(floatDto);
                    }
                }
            }

            return dto;
        }

        private LayoutNodeDto? SerializeNode(UIControl? node)
        {
            if (node == null) return null;

            if (node is ISplitter splitter)
            {
                return new LayoutNodeDto
                {
                    Type = "Splitter",
                    Orientation = splitter.Orientation.ToString(),
                    SplitPoint = splitter.SplitPoint,
                    Control1 = SerializeNode(splitter.Control1),
                    Control2 = SerializeNode(splitter.Control2)
                };
            }
            else if (node is EditorTabGroup group)
            {
                var persistWindows = group.Windows.Where(w => w.PersistInLayout).ToList();
                if (persistWindows.Count == 0)
                {
                    if (!group.AutoHideBottom)
                        return null;
                    return new LayoutNodeDto
                    {
                        Type = "TabGroup",
                        AutoHideBottom = true,
                        TabEntries = new List<TabEntryDto>()
                    };
                }

                int activeTab = group.ActiveTabIndex;
                if (activeTab < 0 || activeTab >= group.Windows.Count)
                    activeTab = 0;

                // Remap active index onto the filtered persist list.
                int persistActive = 0;
                if (activeTab >= 0 && activeTab < group.Windows.Count)
                {
                    var activeWin = group.Windows[activeTab];
                    int mapped = persistWindows.IndexOf(activeWin);
                    persistActive = mapped >= 0 ? mapped : 0;
                }

                return new LayoutNodeDto
                {
                    Type = "TabGroup",
                    TabEntries = persistWindows.Select(w => new TabEntryDto
                    {
                        Title = w.Title,
                        Content = w.GetType().FullName,
                        FilePath = w.LayoutRestorePath,
                        Pinned = group.AutoHideBottom && group.IsPinned(w)
                    }).ToList(),
                    AutoHideBottom = group.AutoHideBottom,
                    ActiveTab = persistActive
                };
            }

            return null;
        }
    }

    public class TabEntryDto
    {
        public string Title { get; set; } = "";
        public string? Content { get; set; }
        public string? FilePath { get; set; }
        public bool Pinned { get; set; }
    }

    public class LayoutNodeDto
    {
        public string Type { get; set; } = "";
        public string Orientation { get; set; } = "";
        public float SplitPoint { get; set; }
        public LayoutNodeDto? Control1 { get; set; }
        public LayoutNodeDto? Control2 { get; set; }
        public string Title { get; set; } = "";
        public string? Content { get; set; }
        public List<string> Tabs { get; set; } = new List<string>();
        public List<TabEntryDto> TabEntries { get; set; } = new List<TabEntryDto>();
        public int ActiveTab { get; set; }
        public bool AutoHideBottom { get; set; }
    }

    public class FloatingWindowDto
    {
        public string Title { get; set; } = "";
        public string? Content { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public List<string> Tabs { get; set; } = new List<string>();
        public List<TabEntryDto> TabEntries { get; set; } = new List<TabEntryDto>();
        public int ActiveTab { get; set; }
    }

    public class LayoutEditorStateDto
    {
        public string? EditMode { get; set; }
        public string? GizmoSpace { get; set; }
        public string? SelectMode { get; set; }
        public string? EditorMode { get; set; }
        public string? TerrainBrushMode { get; set; }
        public float? TerrainBrushRadius { get; set; }
        public float? TerrainBrushStrength { get; set; }
        public int? TerrainActivePaintLayer { get; set; }
        public bool? TranslateStepMode { get; set; }
        public bool? RotateStepMode { get; set; }
        public float? TranslateStep { get; set; }
        public float? RotateStep { get; set; }
        public bool? AlignToNormal { get; set; }
        public bool? SmartAlign { get; set; }
    }

    public class SavedLayoutDto
    {
        /// <summary>Editor state that owns this layout (e.g. S3DEditor, SMaterialEditor).</summary>
        public string Parent { get; set; } = "";
        /// <summary>Default-tree generation. Missing/0 means pre-revision layouts.</summary>
        public int LayoutRevision { get; set; }
        public LayoutEditorStateDto? Editor { get; set; }
        public LayoutNodeDto? Root { get; set; }
        public List<FloatingWindowDto> Floating { get; set; } = new List<FloatingWindowDto>();
    }

    public enum LayoutFileResult
    {
        Ok,
        WrongEditor,
        InvalidFile,
        Failed
    }
}
