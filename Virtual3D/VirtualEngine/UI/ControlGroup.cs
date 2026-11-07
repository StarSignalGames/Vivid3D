using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Toolbar control group: a grip plus sub-controls in a horizontal row when expanded.
    /// Collapsed: grip-only; single-click opens a dropdown of the same tools, double-click expands.
    /// </summary>
    public class ControlGroup : UIControl
    {
        public const float DefaultGripWidth = 12f;

        private readonly List<UIControl> _controls = new();
        private ControlGroupMenu? _menu;
        private bool _gripHovered;
        private bool _gripPressed;

        public float GripWidth { get; set; } = DefaultGripWidth;
        public float Interval { get; set; } = 4f;
        public float ContentPadding { get; set; } = 5f;
        public float VerticalPadding { get; set; } = 5f;
        public string? GroupName { get; set; }

        public IReadOnlyList<UIControl> Controls => _controls;

        public ControlGroup()
        {
            CanBeEdited = true;
            AcceptsChildren = true;
            IsExpanded = true;
            Size = new Vector2(DefaultGripWidth, 28f);
            BackgroundColor = Vector4.Zero;
            ClipsContent = false;
        }

        public ControlGroup(string groupName) : this()
        {
            GroupName = groupName;
            Tooltip = groupName;
        }

        public void AddControl(UIControl control)
        {
            if (control == null || _controls.Contains(control))
                return;

            ShrinkToFit(control);
            HookCloseMenuOnSelect(control);

            _controls.Add(control);
            if (IsExpanded && _menu == null)
            {
                AddChild(control);
                control.IsVisible = true;
            }

            RelayoutContent();
            NotifyParentLayout();
        }

        public void SetExpanded(bool expanded)
        {
            if (IsExpanded == expanded)
                return;

            IsExpanded = expanded;
            if (expanded)
            {
                CloseMenu();
                AttachControlsToGroup(visible: true);
            }
            else
            {
                CloseMenu();
                AttachControlsToGroup(visible: false);
            }

            RelayoutContent();
            NotifyParentLayout();
        }

        public void ToggleExpanded() => SetExpanded(!IsExpanded);

        public override Vector2 GetPreferredSize()
        {
            float contentH = 22f;
            foreach (var control in _controls)
            {
                float h = control.Size.Y;
                if (h > contentH) contentH = h;
            }

            float height = contentH + VerticalPadding * 2f;

            if (!IsExpanded)
                return new Vector2(GripWidth, height);

            float width = GripWidth + ContentPadding;
            for (int i = 0; i < _controls.Count; i++)
            {
                var control = _controls[i];
                float w = control.GetPreferredSize().X;
                if (w <= 0f) w = control.Size.X;
                width += w;
                if (i < _controls.Count - 1)
                    width += Interval;
            }

            width += ContentPadding;

            // Icon buttons sit slightly tighter than selectors; pad the trailing edge so
            // right inset matches the grip-side content padding visually.
            if (_controls.Count > 0 && IsButtonsOnly())
                width += 3f;

            return new Vector2(width, height);
        }

        private bool IsButtonsOnly()
        {
            for (int i = 0; i < _controls.Count; i++)
            {
                if (_controls[i] is not IButton)
                    return false;
            }
            return true;
        }

        private string? _tipText;
        private bool _tipExpanded;
        private string? _tipGroup;

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            RelayoutContent();

            Vector2 mouse = LocalMouseHit;
            _gripHovered = mouse.X >= 0f && mouse.X <= GripWidth &&
                           mouse.Y >= 0f && mouse.Y <= Size.Y;

            if (_gripHovered)
            {
                // The tooltip text depends only on the expanded state and the group name: build it when those change.
                if (_tipText == null || _tipExpanded != IsExpanded || _tipGroup != GroupName)
                {
                    _tipExpanded = IsExpanded;
                    _tipGroup = GroupName;
                    _tipText = IsExpanded
                        ? (string.IsNullOrEmpty(GroupName) ? "Minimize group" : $"Minimize {GroupName}")
                        : (string.IsNullOrEmpty(GroupName)
                            ? "Click: menu · Double-click: expand"
                            : $"{GroupName}: click menu · double-click expand");
                }
                Tooltip = _tipText;
            }
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && IsOverGrip())
                _gripPressed = true;
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                if (_gripPressed && IsOverGrip())
                    OnGripSingleClick();
                _gripPressed = false;
            }
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button != MouseButton.Left || !IsOverGrip())
                return;

            _gripPressed = false;
            if (!IsExpanded)
                SetExpanded(true);
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _gripHovered = false;
            _gripPressed = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            DrawGroupBackground(renderer);
            DrawGrip(renderer);
            base.OnRender(renderer, font);
        }

        private void OnGripSingleClick()
        {
            if (IsExpanded)
            {
                SetExpanded(false);
                return;
            }

            // Collapsed: toggle dropdown immediately (double-click still expands via OnDoubleClick).
            if (_menu != null && _menu.IsVisible)
                CloseMenu();
            else
                OpenMenu();
        }

        private void OpenMenu()
        {
            if (OwnerUI == null)
                return;

            CloseMenu();

            _menu = new ControlGroupMenu(this);
            foreach (var control in _controls)
            {
                if (control.Parent != null)
                    control.Parent.RemoveChild(control);
                control.IsVisible = true;
                _menu.AddTool(control);
            }

            Matrix4 worldM = GetWorldMatrix();
            Vector4 localBottom = new Vector4(0f, Size.Y + 2f, 0f, 1f);
            Vector4 screenPos4 = localBottom * worldM;
            float invW = 1f / (screenPos4.W != 0f ? screenPos4.W : 1f);
            _menu.Position = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);
            _menu.SuppressOutsideClickOnce = true;

            OwnerUI.AddOverlay(_menu);
        }

        internal void CloseMenu()
        {
            if (_menu == null)
                return;

            var menu = _menu;
            _menu = null;

            foreach (var control in _controls)
            {
                if (control.Parent == menu || (menu.ContentHost != null && control.Parent == menu.ContentHost))
                    control.Parent?.RemoveChild(control);

                if (IsExpanded)
                {
                    control.IsVisible = true;
                    if (control.Parent != this)
                        AddChild(control);
                }
                else
                {
                    control.IsVisible = false;
                    if (control.Parent != this)
                        AddChild(control);
                }
            }

            menu.Close();
            RelayoutContent();
            NotifyParentLayout();
        }

        private void HookCloseMenuOnSelect(UIControl control)
        {
            if (control is IButton button)
            {
                var prevClick = button.OnClick;
                button.OnClick = () =>
                {
                    prevClick?.Invoke();
                    if (_menu != null)
                        CloseMenu();
                };
            }
            else if (control is EnumSelector enumSelector)
            {
                var prev = enumSelector.OnValueChanged;
                enumSelector.OnValueChanged = val =>
                {
                    prev?.Invoke(val);
                    if (_menu != null)
                        CloseMenu();
                };
            }
            else if (control is ISelector selector)
            {
                var prev = selector.OnSelectedIndexChanged;
                selector.OnSelectedIndexChanged = idx =>
                {
                    prev?.Invoke(idx);
                    if (_menu != null)
                        CloseMenu();
                };
            }
        }

        private static void ShrinkToFit(UIControl control)
        {
            // Keep tools inset so the themed group plate reads clearly around them.
            if (control is IButton button && button.IconOnly)
            {
                if (button.Size.X > 23f || button.Size.Y > 20f)
                    button.Size = new Vector2(23f, 20f);
            }
            else if (control is EnumSelector || control is ISelector)
            {
                if (control.Size.Y > 20f)
                    control.Size = new Vector2(control.Size.X, 20f);
            }
        }

        private void AttachControlsToGroup(bool visible)
        {
            foreach (var control in _controls)
            {
                if (control.Parent != null && control.Parent != this)
                    control.Parent.RemoveChild(control);

                if (control.Parent != this)
                    AddChild(control);

                control.IsVisible = visible;
            }
        }

        private void RelayoutContent()
        {
            Vector2 preferred = GetPreferredSize();
            if (Math.Abs(Size.X - preferred.X) > 0.1f || Math.Abs(Size.Y - preferred.Y) > 0.1f)
                Size = preferred;

            if (!IsExpanded || _menu != null)
                return;

            float x = GripWidth + ContentPadding;
            float groupH = Size.Y;
            foreach (var control in _controls)
            {
                float w = control.GetPreferredSize().X;
                if (w <= 0f) w = control.Size.X;
                float y = (groupH - control.Size.Y) * 0.5f;
                control.Position = new Vector2(x, y);
                if (Math.Abs(control.Size.X - w) > 0.1f)
                    control.Size = new Vector2(w, control.Size.Y);
                x += w + Interval;
            }
        }

        private void NotifyParentLayout()
        {
            if (Parent is IToolBar toolbar)
                toolbar.Relayout();
        }

        private bool IsOverGrip()
        {
            Vector2 mouse = LocalMouseHit;
            return mouse.X >= 0f && mouse.X <= GripWidth &&
                   mouse.Y >= 0f && mouse.Y <= Size.Y;
        }

        private void DrawGroupBackground(Draw2D renderer)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.ControlGroupBgColorTop;
            Vector4 bottom = theme.ControlGroupBgColorBottom;
            Vector4 border = theme.ControlGroupBorderColor;
            float radius = Math.Max(3f, theme.ButtonCornerRadius - 1f);

            // Soft plate for both classic and Modern FlatChrome
            renderer.DrawRoundedRect(new Vector2(0f, 1f), Size,
                new Vector4(0f, 0f, 0f, theme.IsLight ? 0.08f : 0.22f), radius, BlendMode.Alpha);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, top, bottom, radius, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1f, BlendMode.Alpha);

            float highlight = theme.ControlGroupTopHighlightOpacity;
            if (highlight > 0f)
            {
                renderer.DrawLine(new Vector2(radius, 1f), new Vector2(Size.X - radius, 1f),
                    new Vector4(1f, 1f, 1f, highlight), 1f);
            }
        }

        private void DrawGrip(Draw2D renderer)
        {
            var theme = GameUI.CurrentTheme;
            float inset = 1f;
            Vector2 gripPos = new Vector2(inset, inset);
            Vector2 gripSize = new Vector2(GripWidth - inset * 2f, Size.Y - inset * 2f);

            if (theme.FlatChrome)
            {
                if (_gripHovered)
                    renderer.DrawRoundedRect(gripPos, gripSize, _gripPressed ? theme.ButtonPressedTopColor : theme.ButtonHoverTopColor, 4f, BlendMode.Alpha);
                Vector4 flatDot = _gripHovered ? theme.TextColor : theme.HintTextColor;
                float fx = GripWidth * 0.5f;
                float fy = Size.Y * 0.5f;
                for (int c = -1; c <= 0; c++)
                    for (int r = -1; r <= 1; r++)
                        renderer.DrawRect(new Vector2(fx + c * 3f - 0.5f, fy + r * 4f - 0.75f), new Vector2(1.5f, 1.5f), flatDot, null);
                return;
            }

            Vector4 bg = _gripPressed && _gripHovered
                ? theme.ButtonPressedTopColor
                : _gripHovered
                    ? theme.ButtonHoverTopColor
                    : new Vector4(0.14f, 0.14f, 0.16f, 1f);

            Vector4 border = _gripHovered
                ? theme.IconButtonHoverBorderColor
                : new Vector4(0.28f, 0.28f, 0.32f, 1f);

            renderer.DrawRoundedRect(gripPos + new Vector2(0f, 1f), gripSize,
                new Vector4(0f, 0f, 0f, 0.3f), 2.5f, BlendMode.Alpha);
            renderer.DrawRoundedRect(gripPos, gripSize, bg, 2.5f, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(gripPos, gripSize, border, 2.5f, 0.75f, BlendMode.Alpha);

            Vector4 dot = _gripHovered ? Vector4.One : new Vector4(0.62f, 0.64f, 0.68f, 1f);
            float midX = GripWidth * 0.5f;
            float midY = Size.Y * 0.5f;
            float col = 2.2f;
            float row = 4.2f;
            for (int c = -1; c <= 0; c++)
            {
                for (int r = -1; r <= 1; r++)
                {
                    renderer.DrawRect(
                        new Vector2(midX + c * col - 0.75f, midY + r * row - 0.75f),
                        new Vector2(1.5f, 1.5f),
                        dot,
                        null);
                }
            }
        }
    }

    /// <summary>Dropdown panel hosting a collapsed <see cref="ControlGroup"/>'s tools.</summary>
    internal class ControlGroupMenu : UIControl
    {
        private readonly ControlGroup _owner;
        private readonly IVBox _content;
        public bool SuppressOutsideClickOnce { get; set; } = true;

        public IVBox ContentHost => _content;

        public ControlGroupMenu(ControlGroup owner)
        {
            _owner = owner;
            ClipsContent = false;
            BackgroundColor = Vector4.Zero;

            float pad = 6f;
            float interval = 5f;

            _content = new IVBox
            {
                Position = new Vector2(pad, pad),
                Interval = interval,
                AutoSizeChildren = false,
                StretchWidth = false,
                HorizontalAlignment = UIAlignment.Left
            };
            AddChild(_content);

            Size = new Vector2(pad * 2f, pad * 2f);
        }

        public void AddTool(UIControl tool)
        {
            _content.AddChild(tool);
            RecalculateSize();
        }

        public void Close()
        {
            if (!IsVisible && OwnerUI == null && Parent == null)
                return;

            IsVisible = false;
            IsEnabled = false;

            if (OwnerUI != null)
            {
                if (OwnerUI.Overlays.Contains(this)) OwnerUI.RemoveOverlay(this);
                else OwnerUI.RemoveControl(this);
            }

            if (Parent != null) Parent.RemoveChild(this);
            Parent = null;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            RecalculateSize();
            base.OnUpdate(args);

            if (OwnerUI != null && OwnerUI.Overlays.Contains(this))
            {
                Vector2 abs = GetAbsolutePosition();
                float screenW = OwnerUI.Size.X;
                float screenH = OwnerUI.Size.Y;
                Vector2 pos = Position;
                if (abs.X + Size.X > screenW)
                    pos.X -= (abs.X + Size.X - screenW) + 4f;
                if (abs.Y + Size.Y > screenH)
                    pos.Y -= (abs.Y + Size.Y - screenH) + 4f;
                if (pos.X < 4f) pos.X = 4f;
                if (pos.Y < 4f) pos.Y = 4f;
                Position = pos;
            }

            if (SuppressOutsideClickOnce)
            {
                SuppressOutsideClickOnce = false;
                return;
            }

            if (GameInput.IsButtonPressed((int)MouseButton.Left) && !IsMouseOverMenuOrOwnerGrip())
                _owner.CloseMenu();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRectVerticalGradient(Vector2.Zero, Size,
                theme.ControlGroupBgColorTop, theme.ControlGroupBgColorBottom, null);
            renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2f,
                theme.ControlGroupBorderColor, 1f);
            base.OnRender(renderer, font);
        }

        private void RecalculateSize()
        {
            float pad = 6f;
            float maxW = 0f;
            float totalH = 0f;
            var children = _content.Children;
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                float w = MeasureToolWidth(child);
                if (w > maxW) maxW = w;
                totalH += child.Size.Y;
                if (i < children.Count - 1)
                    totalH += _content.Interval;
            }

            // Keep each tool at its natural width; only size the container to the widest.
            _content.Size = new Vector2(Math.Max(maxW, 1f), Math.Max(totalH, 1f));
            _content.Position = new Vector2(pad, pad);
            Size = new Vector2(maxW + pad * 2f, totalH + pad * 2f);
            _content.RecalculateLayout();
        }

        private static float MeasureToolWidth(UIControl tool)
        {
            float w = tool.GetPreferredSize().X;
            if (w <= 0f) w = tool.Size.X;
            return Math.Max(w, tool.Size.X);
        }

        private bool IsMouseOverMenuOrOwnerGrip()
        {
            if (IsMouseWithinBounds())
                return true;

            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            Vector2 gripPos = _owner.GetAbsolutePosition();
            return mouse.X >= gripPos.X && mouse.X <= gripPos.X + _owner.GripWidth &&
                   mouse.Y >= gripPos.Y && mouse.Y <= gripPos.Y + _owner.Size.Y;
        }
    }
}
