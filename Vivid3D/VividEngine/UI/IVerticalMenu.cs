using OpenTK.Mathematics;
using Vivid3D.Draw;
using System.Collections.Generic;
using System.Linq;
using Vivid3D.Core;
using Vivid3D.Input;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Vivid3D.UI
{
    /// <summary>A vertical menu list that holds menu items and can open at a screen position.</summary>
    public class IVerticalMenu : UIControl
    {
        private IMenuItem? _activeSubMenuItem;
        private Vector4? _backgroundColor;
        public new Vector4 BackgroundColor
        {
            get
            {
                if (_backgroundColor.HasValue) return _backgroundColor.Value;
                var theme = GameUI.CurrentTheme;
                return UsesShellMenu ? theme.ShellMenuBgColor : theme.MenuBgColor;
            }
            set => _backgroundColor = value;
        }

        private Vector4? _borderColor;
        public Vector4 BorderColor
        {
            get
            {
                if (_borderColor.HasValue) return _borderColor.Value;
                var theme = GameUI.CurrentTheme;
                return UsesShellMenu ? theme.ShellMenuBorderColor : theme.MenuBorderColor;
            }
            set => _borderColor = value;
        }

        /// <summary>Popup uses shell menu tokens when the host draws custom shell chrome.</summary>
        private bool UsesShellMenu =>
            OwnerUI != null && OwnerUI.UsesShellChrome;

        /// <summary>Invoked at the start of <see cref="Open"/> so callers can rebuild dynamic items.</summary>
        public System.Action? OnOpening { get; set; }

        public IVerticalMenu()
        {
            IsVisible = false;
            IsEnabled = false;
        }

        public void AddItem(IMenuItem item)
        {
            AddChild(item);
            RecalculateSize();
        }

        public void ClearItems()
        {
            ClearChildren();
            RecalculateSize();
        }

        public void AddItem(string text, System.Action onClick)
        {
            var item = new IMenuItem(text, onClick);
            AddItem(item);
        }

        public void AddSeparator()
        {
            var item = new IMenuItem { IsSeparator = true, Size = new Vector2(100, 10) };
            AddItem(item);
        }

        public void RemoveItem(IMenuItem item)
        {
            RemoveChild(item);
            RecalculateSize();
        }

        private void RecalculateSize()
        {
            float maxWidth = 100;
            float totalHeight = 8; // 4px top + 4px bottom padding
            
            var items = Children.OfType<IMenuItem>().ToList();
            bool anyHasGutter = items.Any(i => i.Icon != null || i.IsCheckable);
            foreach (var child in items)
            {
                child.ForceGutter = anyHasGutter;
            }
            
            foreach (var child in items)
            {
                maxWidth = MathHelper.Max(maxWidth, child.MeasureWidth(GameUI.CurrentFont));
            }
            
            Size = new Vector2(maxWidth, totalHeight + items.Sum(i => i.Size.Y));

            float currentY = 4; // Start 4px down
            foreach (var child in items)
            {
                child.Position = new Vector2(0, currentY);
                child.Size = new Vector2(maxWidth, child.Size.Y);
                currentY += child.Size.Y;
            }
        }

        public void Open(Vector2 pos)
        {
            OnOpening?.Invoke();
            RecalculateSize();
            Position = pos; 
            
            // Stay on screen - check using absolute coordinates
            Vector2 screenSize = OwnerUI != null && OwnerUI.Size.Y > 0 ? OwnerUI.Size : GameManager.ScreenSize;
            Vector2 absPos = GetAbsolutePosition();

            if (absPos.X + Size.X > screenSize.X) Position = new Vector2(Position.X - (absPos.X + Size.X - screenSize.X + 5), Position.Y);
            absPos = GetAbsolutePosition();

            if (absPos.Y + Size.Y > screenSize.Y) Position = new Vector2(Position.X, Position.Y - (absPos.Y + Size.Y - screenSize.Y + 5));
            absPos = GetAbsolutePosition();

            if (absPos.X < 0) Position = new Vector2(Position.X + (5 - absPos.X), Position.Y);
            absPos = GetAbsolutePosition();

            if (absPos.Y < 0) Position = new Vector2(Position.X, Position.Y + (5 - absPos.Y));

            IsVisible = true;
            IsEnabled = true;
            _openT = UIAnim.Enabled ? 0f : 1f;
            // Submenus must not steal ActiveContextMenu from the root: outside-click dismiss
            // would close only the submenu and orphan the root (root hit-test covers submenus).
            if (Parent is not IVerticalMenu)
                GameUI.ActiveContextMenu = this;
        }

        public void Close()
        {
            IsVisible = false;
            IsEnabled = false;
            if (_activeSubMenuItem?.SubMenu != null)
            {
                _activeSubMenuItem.SubMenu.Close();
            }
            _activeSubMenuItem = null;
            if (GameUI.ActiveContextMenu == this) GameUI.ActiveContextMenu = null;
            
            // Standard removal from parent (could be overlay or another menu)
            if (OwnerUI != null)
            {
                if (OwnerUI.Overlays.Contains(this)) OwnerUI.RemoveOverlay(this);
                else OwnerUI.RemoveControl(this);
            }
            if (Parent != null) Parent.RemoveChild(this);
            Parent = null; // Ensure parent link is broken for GC
        }

        /// <summary>True if <paramref name="screenPos"/> hits this menu or an open submenu.</summary>
        public bool ContainsScreenPoint(Vector2 screenPos)
        {
            if (!IsVisible) return false;
            if (HitTestAt(screenPos, out _)) return true;
            if (_activeSubMenuItem?.SubMenu != null && _activeSubMenuItem.SubMenu.ContainsScreenPoint(screenPos))
                return true;
            return false;
        }

        public void OpenSubMenu(IMenuItem item)
        {
            if (_activeSubMenuItem == item) return;

            if (_activeSubMenuItem?.SubMenu != null)
            {
                _activeSubMenuItem.SubMenu.Close();
            }

            _activeSubMenuItem = item;

            if (item.SubMenu != null)
            {
                // Add to Overlays for rendering/clipping purposes, 
                // but set Parent manually to inherit 3D transformation context.
                if (OwnerUI != null)
                {
                    OwnerUI.AddOverlay(item.SubMenu);
                    item.SubMenu.Parent = this;
                }
                else if (!Children.Contains(item.SubMenu))
                {
                    // Fallback to hierarchy if OwnerUI is not yet set
                    AddChild(item.SubMenu);
                }
                
                // Determine horizontal placement (Right or Left flip)
                Vector2 localPos = new Vector2(Size.X, item.Position.Y - 4); // Align top with item
                
                // Screen-space flip check
                Matrix4 worldM = item.GetWorldMatrix();
                Vector4 topRightScreen = new Vector4(item.Size.X, 0, 0, 1) * worldM;
                float invW = 1.0f / (topRightScreen.W != 0 ? topRightScreen.W : 1.0f);
                float screenX = topRightScreen.X * invW;
                
                Vector2 screenSize = OwnerUI != null && OwnerUI.Size.X > 0 ? OwnerUI.Size : GameManager.ScreenSize;
                if (screenSize.X > 0 && screenX + item.SubMenu.Size.X > screenSize.X)
                {
                    localPos.X = -item.SubMenu.Size.X; // Flip left locally
                }

                item.SubMenu.Open(localPos);
            }
        }

        public override float VisualCornerRadius => 6.0f;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (!IsVisible) return;

            float radius = VisualCornerRadius;
            bool flat = GameUI.CurrentTheme.FlatChrome;
            bool revealing = flat && _openT < 0.999f;
            if (revealing)
            {
                float e = 1f - MathF.Pow(1f - _openT, 3f);
                renderer.PushScissor(new Vector2(-12f, -2f), new Vector2(Size.X + 24f, Math.Max(1f, Size.Y * e) + 14f));
            }

            if (flat)
            {
                float shadowA = GameUI.CurrentTheme.IsLight ? 0.12f : 0.35f;
                renderer.DrawRoundedRect(new Vector2(0f, 4f), Size + new Vector2(0f, 2f),
                    new Vector4(0f, 0f, 0f, shadowA), radius + 2f);
            }

            // Draw modern flat rounded background
            renderer.DrawRoundedRect(Vector2.Zero, Size, BackgroundColor, radius);
            
            // Draw Border
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, BorderColor, radius, 1.0f);

            base.OnRender(renderer, font);

            if (revealing)
                renderer.PopScissor();
        }

        private float _openT = 1f;

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            if (!IsVisible) return;
            _openT = UIAnim.Approach(_openT, 1f, (float)args.Time, UIAnim.Medium);
            base.OnUpdate(args);
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;
            bool isInside = UpdateLocalMouseHit();

            // Maintain hover state since we don't call base.ProcessInput
            if (isInside && !inputConsumed)
            {
                if (!_isHovered) { _isHovered = true; OnMouseEnter(); }
                GameUI.HoveredControl = this;
            }
            else if (_isHovered)
            {
                _isHovered = false;
                if (GameUI.HoveredControl == this) GameUI.HoveredControl = null;
                OnMouseLeave();
            }

            bool anyConsumed = false;

            // 1. Prioritize the active submenu item (it might have an open submenu that should catch input first)
            if (_activeSubMenuItem != null)
            {
                if (_activeSubMenuItem.ProcessInput(inputConsumed))
                    anyConsumed = true;
            }

            // 2. Process all other items in reverse order (standard top-most first)
            for (int i = Children.Count - 1; i >= 0; i--)
            {
                var child = Children[i];
                if (child == _activeSubMenuItem) continue; // Already handled

                if (child.ProcessInput(inputConsumed))
                    anyConsumed = true;
            }

            // 3. Process the menu itself (consume hover events) if not already consumed.
            // Press and release both have to arrive — row menus act on mouse-up.
            if (!inputConsumed && isInside)
            {
                if (GameInput.IsButtonPressed((int)MouseButton.Left))
                    OnMouseDown(MouseButton.Left);
                if (GameInput.IsButtonReleased((int)MouseButton.Left))
                    OnMouseUp(MouseButton.Left);
                return true;
            }

            return anyConsumed;
        }
    }
}
