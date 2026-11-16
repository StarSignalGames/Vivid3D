using OpenTK.Mathematics;
using Vivid3D.Draw;
using System;

namespace Vivid3D.UI
{
    /// <summary>One entry in a menu. It can be a command, a checkable option, a submenu, or a separator.</summary>
    public class IMenuItem : UIControl
    {
        public Action? OnClick { get; set; }
        private IVerticalMenu? _subMenu;
        public IVerticalMenu? SubMenu 
        { 
            get => _subMenu; 
            set 
            { 
                _subMenu = value; 
            } 
        }

        public override GameUI? OwnerUI 
        { 
            get => base.OwnerUI; 
            set 
            { 
                base.OwnerUI = value;
                if (SubMenu != null) SubMenu.OwnerUI = value;
            } 
        }

        public bool IsSeparator { get; set; } = false;
        public string ShortcutText { get; set; } = "";
        
        private Vector4? _hoverBackgroundColor;
        public Vector4 HoverBackgroundColor
        {
            get
            {
                if (_hoverBackgroundColor.HasValue) return _hoverBackgroundColor.Value;
                var theme = GameUI.CurrentTheme;
                return UsesShellMenu ? theme.ShellMenuHoverBgColor : theme.MenuHoverBgColor;
            }
            set => _hoverBackgroundColor = value;
        }

        private Vector4? _normalBackgroundColor;
        public Vector4 NormalBackgroundColor
        {
            get
            {
                if (_normalBackgroundColor.HasValue) return _normalBackgroundColor.Value;
                var theme = GameUI.CurrentTheme;
                return UsesShellMenu ? theme.ShellMenuBgColor : theme.MenuBgColor;
            }
            set => _normalBackgroundColor = value;
        }

        /// <summary>Dropdown / menubar item living on the editor shell chrome strip.</summary>
        private bool UsesShellMenu =>
            OwnerUI != null && OwnerUI.UsesShellChrome
            && (Parent is IVerticalMenu || Parent is IMainMenu);

        public bool IsCheckable { get; set; } = false;
        public bool IsChecked { get; set; } = false;
        public Action<bool>? OnToggle { get; set; }

        public Tex2D? Icon { get; set; }
        public bool IsEnabled { get; set; } = true;
        public bool ForceGutter { get; set; } = false;
        private float _hoverT;

        public IMenuItem()
        {
            Size = new Vector2(150, 25);
        }

        public IMenuItem(string text, Action onClick) : this()
        {
            Text = text;
            OnClick = onClick;
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;

            bool isInside = UpdateLocalMouseHit();
            bool consumed = base.ProcessInput(inputConsumed);

            // Hover must remain visible even when a parent pass already consumed input
            // (dropdown overlays are processed twice: overlay list + ActiveContextMenu).
            if (isInside)
            {
                if (!_isHovered)
                {
                    _isHovered = true;
                    OnMouseEnter();
                }
                GameUI.HoveredControl = this;
            }

            return consumed || isInside;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            _hoverT = UIAnim.Approach(_hoverT, (_isHovered && IsEnabled && !IsSeparator) ? 1f : 0f,
                Math.Max(0.0001f, (float)args.Time), UIAnim.Fast);
        }

        public override void OnMouseEnter()
        {
            base.OnMouseEnter();
            if (!IsEnabled) return;

            if (Parent is IVerticalMenu verticalMenu)
            {
                verticalMenu.OpenSubMenu(this);
            }
            else if (Parent is IMainMenu mainMenu && mainMenu.IsMenuActive)
            {
                mainMenu.OpenMenu(this);
            }
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (!IsEnabled) return;

            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (IsSeparator) return;

                if (SubMenu != null)
                {
                    if (Parent is IMainMenu mainMenu)
                    {
                        // Explicit click may toggle the same item closed.
                        mainMenu.OpenMenu(this, allowToggleOff: true);
                    }
                    else if (Parent is IVerticalMenu verticalMenu)
                    {
                        verticalMenu.OpenSubMenu(this);
                    }
                }
            }
        }

        public override void OnMouseUp(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            if (!IsEnabled) return;

            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (_isPressed && _isHovered && !IsSeparator && SubMenu == null)
                {
                    if (IsCheckable)
                    {
                        IsChecked = !IsChecked;
                        OnToggle?.Invoke(IsChecked);
                    }
                    OnClick?.Invoke();
                    CloseMenuChain();
                }
                _isPressed = false;
                _isPreparedToDrag = false;
            }
            else
            {
                base.OnMouseUp(button);
            }
        }

        private void CloseMenuChain()
        {
            UIControl? p = Parent;
            while (p != null)
            {
                if (p is IVerticalMenu vm)
                {
                    vm.Close();
                }
                else if (p is IMainMenu mm)
                {
                    mm.CloseAll();
                    break;
                }
                p = p.Parent;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (IsSeparator)
            {
                var themeObj = GameUI.CurrentTheme;
                Vector4 sep = UsesShellMenu ? themeObj.ShellMenuSeparatorColor : themeObj.MenuSeparatorColor;
                renderer.DrawRect(new Vector2(5, Size.Y * 0.5f), new Vector2(Size.X - 10, 1), sep, null);
                return;
            }

            base.OnRender(renderer, font);

            var theme = GameUI.CurrentTheme;
            bool shellBar = Parent is IMainMenu && UsesShellMenu;
            bool shellPopup = Parent is IVerticalMenu && UsesShellMenu;
            float hoverAmt = theme.FlatChrome ? _hoverT : (_isHovered && IsEnabled ? 1f : 0f);
            if (hoverAmt > 0.01f)
            {
                float radius = 4.0f;
                Vector4 hover = shellBar
                    ? theme.ShellChromeHover
                    : (shellPopup ? theme.ShellMenuHoverBgColor : HoverBackgroundColor);
                float a = hover.W * hoverAmt;
                if (a < 0.01f) a = hoverAmt;
                renderer.DrawRoundedRect(new Vector2(3, 2), new Vector2(Size.X - 6, Size.Y - 4),
                    new Vector4(hover.X, hover.Y, hover.Z, a), radius);
            }

            // Prefer host-passed editor font (IBM Plex) over theme.Font.
            Font? drawFont = font ?? theme?.Font;
            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                float menuScale = TextScale * (Parent is IMainMenu && theme != null && theme.FlatChrome ? 0.78f : 0.85f);
                Vector4 color = theme != null ? theme.TextColor : new Vector4(0.88f, 0.88f, 0.88f, 1.0f);
                if (shellBar || shellPopup)
                    color = theme!.ShellMenuTextColor;
                else if (theme != null && theme.FlatChrome && Parent is IMainMenu && hoverAmt < 0.45f)
                    color = theme.PropListHeaderTextColor;
                if (!IsEnabled)
                {
                    color *= 0.4f; // Muted/grayed out for disabled state
                }
                
                float y = (Size.Y - drawFont.Height * menuScale) * 0.5f + drawFont.Ascent * menuScale;
                
                float textX = 10;
                if (ForceGutter)
                {
                    textX += 24; // Gutter padding for checkbox/icon
                }

                if (IsCheckable)
                {
                    float checkX = 8;
                    Vector2 boxPos = new Vector2(checkX, (Size.Y - 14) * 0.5f);
                    Vector2 boxSize = new Vector2(14, 14);
                    if (theme.FlatChrome)
                    {
                        float r = 3.5f;
                        renderer.DrawRoundedRectOutline(boxPos, boxSize, color * 0.5f, r, 1f);
                        if (IsChecked)
                        {
                            float cx = boxPos.X + 7f;
                            float cy = boxPos.Y + 7f;
                            renderer.DrawLine(new Vector2(cx - 3.2f, cy + 0.2f), new Vector2(cx - 0.6f, cy + 3.4f), color, 1.6f);
                            renderer.DrawLine(new Vector2(cx - 0.6f, cy + 3.4f), new Vector2(cx + 3.8f, cy - 2.6f), color, 1.6f);
                        }
                    }
                    else
                    {
                        renderer.DrawRectOutline(boxPos, boxSize, color * 0.5f, 1f);
                        if (IsChecked)
                            renderer.DrawRect(new Vector2(checkX + 3, (Size.Y - 8) * 0.5f), new Vector2(8, 8), color, null);
                    }
                }
                else if (Icon != null)
                {
                    float iconX = 8;
                    float iconSize = 16;
                    renderer.DrawRect(new Vector2(iconX, (Size.Y - iconSize) * 0.5f), new Vector2(iconSize, iconSize), color, Icon);
                }
                
                drawFont.DrawString(renderer, Text, new Vector2(textX, y), menuScale, color);

                if (SubMenu == null && !string.IsNullOrEmpty(ShortcutText))
                {
                    // Draw shortcut text right-aligned with muted color
                    float sw = drawFont.MeasureString(ShortcutText, menuScale).X;
                    Vector4 muted = shellPopup || shellBar
                        ? theme!.ShellMenuMutedTextColor
                        : new Vector4(0.58f, 0.58f, 0.58f, 1.0f);
                    drawFont.DrawString(renderer, ShortcutText, new Vector2(Size.X - sw - 10, y), menuScale, muted * (IsEnabled ? 1.0f : 0.4f));
                }
            }
        }

        public float MeasureWidth(Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Font? drawFont = font ?? theme?.Font;
            if (drawFont == null || string.IsNullOrEmpty(Text)) return 20;

            float menuScale = TextScale * 0.85f;
            float width = drawFont.MeasureString(Text, menuScale).X + 20; // Padding
            if (ForceGutter) width += 24;
            else
            {
                if (Icon != null) width += 24;
                if (IsCheckable) width += 24;
            }
            if (!string.IsNullOrEmpty(ShortcutText)) width += drawFont.MeasureString(ShortcutText, menuScale).X + 20;
            return width;
        }
    }
}
