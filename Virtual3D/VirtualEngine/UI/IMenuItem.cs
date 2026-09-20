using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;

namespace Virtual3D.UI
{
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
            get => _hoverBackgroundColor ?? GameUI.CurrentTheme.MenuHoverBgColor;
            set => _hoverBackgroundColor = value;
        }

        private Vector4? _normalBackgroundColor;
        public Vector4 NormalBackgroundColor
        {
            get => _normalBackgroundColor ?? GameUI.CurrentTheme.MenuBgColor;
            set => _normalBackgroundColor = value;
        }

        public bool IsCheckable { get; set; } = false;
        public bool IsChecked { get; set; } = false;
        public Action<bool>? OnToggle { get; set; }

        public Tex2D? Icon { get; set; }
        public bool IsEnabled { get; set; } = true;
        public bool ForceGutter { get; set; } = false;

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
                renderer.DrawRect(new Vector2(5, Size.Y * 0.5f), new Vector2(Size.X - 10, 1), themeObj.MenuSeparatorColor, null);
                return;
            }

            base.OnRender(renderer, font);

            if (_isHovered && IsEnabled)
            {
                float radius = 4.0f;
                renderer.DrawRoundedRect(new Vector2(3, 2), new Vector2(Size.X - 6, Size.Y - 4), HoverBackgroundColor, radius);
            }

            var theme = GameUI.CurrentTheme;
            // Prefer host-passed editor font (IBM Plex) over theme.Font.
            Font? drawFont = font ?? theme?.Font;
            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                float menuScale = TextScale * 0.85f;
                Vector4 color = theme != null ? theme.TextColor : new Vector4(0.88f, 0.88f, 0.88f, 1.0f);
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
                    renderer.DrawRectOutline(new Vector2(checkX, (Size.Y - 14) * 0.5f), new Vector2(14, 14), color * 0.5f, 1f);
                    if (IsChecked)
                    {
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

                if (SubMenu != null)
                {
                    // Draw a modern, clean vector chevron instead of character '>'
                    float chevronScale = 3.5f;
                    Vector2 tip = new Vector2(Size.X - 12, Size.Y * 0.5f);
                    Vector2 p0 = new Vector2(tip.X - chevronScale, tip.Y - chevronScale);
                    Vector2 p1 = new Vector2(tip.X, tip.Y);
                    Vector2 p2 = new Vector2(tip.X - chevronScale, tip.Y + chevronScale);
                    renderer.DrawLine(p0, p1, color, 1.2f);
                    renderer.DrawLine(p1, p2, color, 1.2f);
                }
                else if (!string.IsNullOrEmpty(ShortcutText))
                {
                    // Draw shortcut text right-aligned with muted color
                    float sw = drawFont.MeasureString(ShortcutText, menuScale).X;
                    drawFont.DrawString(renderer, ShortcutText, new Vector2(Size.X - sw - 10, y), menuScale, new Vector4(0.58f, 0.58f, 0.58f, 1.0f) * (IsEnabled ? 1.0f : 0.4f));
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
            if (SubMenu != null) width += 20;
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
