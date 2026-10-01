using Virtual3D.UI;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Input;
using MouseButton = OpenTK.Windowing.GraphicsLibraryFramework.MouseButton;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IUITreeView : UIControl
    {
        private List<UIControl> _roots = new List<UIControl>();
        private Dictionary<UIControl, bool> _expandedStates = new Dictionary<UIControl, bool>();
        public Action<UIControl>? OnItemSelected { get; set; }
        public Action<UIControl, Vector2>? OnItemContextMenu { get; set; }
        public UIControl? SelectedControl { get; set; }
        public float MinHeight { get; set; } = 100f;
        public string SearchQuery { get; set; } = "";

        private float _rowHeight = 24f;
        private float _lastTotalHeight = 0;
        private UIControl? _dragControl;
        private Vector2 _dragStart;
        private bool _dragArmed;

        public IUITreeView()
        {
            CanBeEdited = false;
        }

        public void SetRoots(IEnumerable<UIControl> roots)
        {
            _roots.Clear();
            _roots.AddRange(roots);
        }

        private bool GetExpandedState(UIControl control)
        {
            if (_expandedStates.TryGetValue(control, out bool expanded)) return expanded;
            // Default expansion logic: Internal/Board usually expanded
            if (control.Name == "DesignerBoard" || control.IsInternal) return true;
            return false;
        }

        private void SetExpanded(UIControl control, bool expanded)
        {
            _expandedStates[control] = expanded;
        }

        public override float GetContentHeight()
        {
            return Math.Max(_lastTotalHeight, MinHeight);
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            float currentY = 0;
            
            // We walk the live data directly
            foreach (var root in _roots)
            {
                RenderNodeRecursive(renderer, font, root, 0, ref currentY, Vector2.Zero);
            }

            // Track total height and UPDATE Size.Y so we consume input correctly.
            // We must NOT update Size.X here as it's set by the window/parent.
            // Use MinHeight to ensure the clickable area fills the window even with few nodes.
            _lastTotalHeight = Math.Max(currentY, MinHeight);
            if (Size.Y != _lastTotalHeight)
            {
                Size = new Vector2(Size.X, _lastTotalHeight);
            }
        }

        private void RenderNodeRecursive(Draw2D renderer, Virtual3D.Draw.Font? font, UIControl control, int depth, ref float currentY, Vector2 baseAbsPos)
        {
            bool isDesignerBoard = control.Name == "DesignerBoard";
            bool isInternal = control.IsInternal;
            bool isSearching = !string.IsNullOrEmpty(SearchQuery);

            if (!isDesignerBoard && !isInternal)
            {
                bool match = control.Name.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase);
                bool hasMatchInDescendants = false;
                if (isSearching)
                {
                    hasMatchInDescendants = HasMatchRecursive(control, SearchQuery);
                    if (!match && !hasMatchInDescendants) return;
                }

                Vector2 nodeAbsPos = baseAbsPos + new Vector2(0, currentY);
                Vector2 nodeSize = new Vector2(Size.X, _rowHeight);
                var theme = GameUI.CurrentTheme;
                bool isSelected = SelectedControl == control || GUIDesignerGlobals.IsSelected(control);
                bool isDropHover = GameUI.DragData is UIControl dragged
                    && dragged != control
                    && IsMouseOverRow(currentY);

                if (isDropHover)
                    renderer.DrawRect(nodeAbsPos, nodeSize, theme?.DropZoneHoverBgColor ?? new Vector4(0.25f, 0.65f, 1.0f, 0.28f), null);
                else if (isSelected)
                    renderer.DrawRect(nodeAbsPos, nodeSize, theme?.TabActiveHeaderLineColor ?? new Vector4(0.3f, 0.4f, 0.6f, 1.0f), null);
                else if ((int)(currentY / _rowHeight) % 2 == 1)
                    renderer.DrawRect(nodeAbsPos, nodeSize, theme?.TreeDark ?? new Vector4(0, 0, 0, 0.04f), null);

                float indent = depth * 12.0f;
                float indicatorOffset = 5.0f;
                float nameOffset = 25.0f;
                float cy = nodeAbsPos.Y + (_rowHeight / 2.0f);
                float textScale = 0.8f;
                float textY = cy - (font?.Height ?? 14) * textScale / 2.0f + (font?.Ascent ?? 14) * textScale;
                Vector4 textCol = isSelected
                    ? (theme?.SelectedTextColor ?? Vector4.One)
                    : (theme?.TreeViewTextColor ?? theme?.TextColor ?? Vector4.One);

                if (control.Children.Count > 0)
                {
                    string indicator = GetExpandedState(control) ? "v" : ">";
                    font?.DrawString(renderer, indicator, new Vector2(nodeAbsPos.X + indent + indicatorOffset, textY), textScale, textCol);
                }

                string typeName = control.GetType().Name;
                if (typeName.StartsWith("I") && typeName.Length > 1 && char.IsUpper(typeName[1])) typeName = typeName.Substring(1);
                
                string drawName = string.IsNullOrEmpty(control.Name) ? "Object" : control.Name;
                string label = $"[{typeName}] {drawName}";
                
                font?.DrawString(renderer, label, new Vector2(nodeAbsPos.X + indent + nameOffset, textY), textScale, textCol);

                currentY += _rowHeight;
            }

            // Recurse
            bool shouldExpand = isDesignerBoard || isInternal || GetExpandedState(control) || (isSearching && HasMatchRecursive(control, SearchQuery));
            if (shouldExpand)
            {
                int nextDepth = (isDesignerBoard || isInternal) ? depth : depth + 1;
                foreach (var child in control.Children)
                {
                    if (child is UIControl uiChild)
                    {
                        RenderNodeRecursive(renderer, font, uiChild, nextDepth, ref currentY, baseAbsPos);
                    }
                }
            }
        }

        private bool HasMatchRecursive(UIControl control, string query)
        {
            foreach (var child in control.Children)
            {
                if (child is UIControl uiChild)
                {
                    if (uiChild.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
                    if (HasMatchRecursive(uiChild, query)) return true;
                }
            }
            return false;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left && button != MouseButton.Right)
                return;

            Vector2 localMouse = (OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition) - GetAbsolutePosition();
            
            float currentY = 0;
            UIControl? clickedControl = null;
            bool clickedToggle = false;

            foreach (var root in _roots)
            {
                if (FindClickedNode(root, 0, ref currentY, localMouse, out clickedControl, out clickedToggle)) break;
            }

            if (clickedControl == null)
                return;

            if (button == MouseButton.Left)
            {
                if (clickedToggle)
                {
                    SetExpanded(clickedControl, !GetExpandedState(clickedControl));
                    _dragArmed = false;
                    _dragControl = null;
                }
                else
                {
                    OnItemSelected?.Invoke(clickedControl);
                    _dragArmed = true;
                    _dragControl = clickedControl;
                    _dragStart = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                }
                return;
            }

            OnItemSelected?.Invoke(clickedControl);
            Vector2 screenPos = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            OnItemContextMenu?.Invoke(clickedControl, screenPos);
        }

        private bool FindClickedNode(UIControl control, int depth, ref float currentY, Vector2 localMouse, out UIControl? clicked, out bool toggle)
        {
            clicked = null;
            toggle = false;

            bool isDesignerBoard = control.Name == "DesignerBoard";
            bool isInternal = control.IsInternal;

            if (!isDesignerBoard && !isInternal)
            {
                if (localMouse.Y >= currentY && localMouse.Y < currentY + _rowHeight)
                {
                    clicked = control;
                    float indent = depth * 12.0f;
                    if (localMouse.X >= indent && localMouse.X < indent + 20) toggle = true;
                    return true;
                }
                currentY += _rowHeight;
            }

            if (isDesignerBoard || isInternal || GetExpandedState(control))
            {
                int nextDepth = (isDesignerBoard || isInternal) ? depth : depth + 1;
                foreach (var child in control.Children)
                {
                    if (child is UIControl uiChild)
                    {
                        if (FindClickedNode(uiChild, nextDepth, ref currentY, localMouse, out clicked, out toggle)) return true;
                    }
                }
            }
            return false;
        }

        public void SetSelected(UIControl? control)
        {
            SelectedControl = control;
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (!_dragArmed || _dragControl == null || GameUI.DragData != null)
                return;
            if (!GameInput.IsButtonDown((int)MouseButton.Left))
            {
                _dragArmed = false;
                _dragControl = null;
                return;
            }

            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            if (Vector2.Distance(mouse, _dragStart) < 8f)
                return;

            var moving = _dragControl;
            _dragArmed = false;
            var theme = GameUI.CurrentTheme;
            Virtual3D.Draw.Font? font = GameUI.CurrentFont ?? theme?.Font;
            string label = string.IsNullOrEmpty(moving.Name) ? moving.GetType().Name : moving.Name;
            Vector2 preview = font != null ? font.MeasureString(label, 0.8f) + new Vector2(28, 18) : new Vector2(140, 28);
            GameUI.StartDrag(moving, this, (r, origin) =>
            {
                Vector4 fill = theme?.DragPreviewBgTopColor ?? new Vector4(0.12f, 0.14f, 0.18f, 0.9f);
                Vector4 border = theme?.DragPreviewBorderColor ?? new Vector4(0.35f, 0.55f, 0.9f, 0.95f);
                Vector4 text = theme?.DragPreviewTextColor ?? theme?.TreeViewTextColor ?? Vector4.One;
                r.DrawRect(origin, preview, fill, null);
                r.DrawRectOutline(origin, preview, border, 1f);
                font?.DrawString(r, label, origin + new Vector2(10, 4 + (font.Ascent * 0.8f)), 0.8f, text);
            }, preview, new Vector2(16, 16));
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                _dragArmed = false;
                _dragControl = null;
            }
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is UIControl)
                GameUI.DragDropTarget = this;
        }

        public override void OnDrop(object data)
        {
            if (data is UIControl moving)
            {
                TryReparentFromTree(moving);
                return;
            }
            base.OnDrop(data);
        }

        private bool IsMouseOverRow(float rowY)
        {
            Vector2 local = (OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition) - GetAbsolutePosition();
            return local.Y >= rowY && local.Y < rowY + _rowHeight;
        }

        private void TryReparentFromTree(UIControl moving)
        {
            if (moving.IsInternal || moving is IDesignerBoard)
                return;

            Vector2 localMouse = (OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition) - GetAbsolutePosition();
            float currentY = 0;
            UIControl? dest = null;
            foreach (var root in _roots)
            {
                if (FindClickedNode(root, 0, ref currentY, localMouse, out dest, out _))
                    break;
            }

            dest = IGUIViewport.ResolveDropParent(dest);
            if (dest == null || dest == moving)
                return;
            if (IsDescendantOf(dest, moving))
                return;
            if (dest.Parent == moving)
                return;
            if (moving.Parent == dest)
                return;

            Vector2 abs = moving.GetAbsolutePosition();
            var oldParent = moving.Parent;
            GameUI? owner = moving.OwnerUI ?? dest.OwnerUI;
            if (oldParent != null) oldParent.RemoveChild(moving);
            else owner?.DetachControl(moving);

            dest.AddChild(moving);
            moving.Position = abs - dest.GetChildBasePosition(moving);
            if (owner != null)
                Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.ReparentCommand(owner, moving, oldParent, dest));
            Console.WriteLine($"[UITree] Reparented {moving.Name} -> {dest.Name}");
        }

        private static bool IsDescendantOf(UIControl node, UIControl ancestor)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (p == ancestor) return true;
            }
            return false;
        }
    }

    public class IGameUITree : IWindow
    {
        public IUITreeView TreeView { get; private set; }
        private GameUI? _targetUI;
        private IVerticalMenu? _contextMenu;

        public IGameUITree()
        {
            Title = Loc.T("UI Tree");
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            TreeView = new IUITreeView();
            TreeView.OnItemSelected = (control) => {
                if (OwnerUI != null && OwnerUI.IsEditorMode)
                {
                    OwnerUI.OnControlSelected?.Invoke(control);
                }
            };
            TreeView.OnItemContextMenu = ShowContextMenu;
            
            // TreeView should start at top of content area (IWindow handles offset)
            TreeView.Position = new Vector2(0, 0);
            AddChild(TreeView);

            var toolBar = new IToolBar();
            var searchBar = new TextInput 
            { 
                Placeholder = Loc.T("Search UI Tree..."), 
                Size = new Vector2(200, 24), 
                TextScale = 0.75f 
            };
            searchBar.OnTextChanged = (t) => TreeView.SearchQuery = t;
            toolBar.AddTool(searchBar);
            ToolBar = toolBar;
        }

        private void ShowContextMenu(UIControl control, Vector2 screenPos)
        {
            if (control is IDesignerBoard || control.IsInternal)
                return;

            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();
            _contextMenu.AddItem(new IMenuItem("Delete", () =>
            {
                if (GUIDesignerGlobals.ActiveViewport is IGUIViewport vp)
                    vp.TryDeleteControl(control);
                GameUI.ActiveContextMenu = null;
            }));

            if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu))
                OwnerUI.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        public void SetTargetUI(GameUI ui)
        {
            _targetUI = ui;
            Refresh();
        }

        public void Refresh()
        {
            if (_targetUI != null)
            {
                var list = new List<UIControl>();
                foreach(var c in _targetUI.Roots)
                {
                    if (c is UIControl uiC) list.Add(uiC);
                }
                TreeView.SetRoots(list);
            }
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            
            // Ensure TreeView fills content area
            float availH = Size.Y - (ShowTitleBar ? TitleBarHeight : 0) - (ToolBar?.Size.Y ?? 0) - 2;
            TreeView.MinHeight = availH;
            if (TreeView.Size.X != Size.X)
            {
                TreeView.Size = new Vector2(Size.X, TreeView.Size.Y);
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            // Sync selection from global state
            if (TreeView.SelectedControl != GUIDesignerGlobals.CurrentControl)
            {
                TreeView.SetSelected(GUIDesignerGlobals.CurrentControl);
            }
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            base.OnRender(renderer, font);
        }
    }
}
