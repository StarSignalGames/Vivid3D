using OpenTK.Mathematics;
using Virtual3D.Draw;
using System.Collections.Generic;
using System.Linq;
using System;
using Virtual3D.Core;
using Virtual3D.Input;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Virtual3D.UI
{
    public class IMainMenu : UIControl
    {
        private Vector4? _backgroundColor;
        public new Vector4 BackgroundColor
        {
            get => _backgroundColor ?? GameUI.CurrentTheme.ToolBarBgColorTop;
            set => _backgroundColor = value;
        }
        private IMenuItem? _activeItem;
        public bool IsMenuActive => _activeItem != null;

        public IMainMenu()
        {
            Size = new Vector2(100, 30); // Width typically set by parent
        }

        public void AddItem(IMenuItem item)
        {
            AddChild(item);
            RecalculateLayout();
        }

        private void RecalculateLayout()
        {
            float currentX = 5;
            foreach (var child in Children.OfType<IMenuItem>())
            {
                float width = child.MeasureWidth(GameUI.CurrentFont);
                child.Position = new Vector2(currentX, 0);
                child.Size = new Vector2(width, Size.Y);
                currentX += width + 5;
            }
        }

        public void CloseAll()
        {
            if (_activeItem?.SubMenu != null)
            {
                _activeItem.SubMenu.Close();
                RemoveChild(_activeItem.SubMenu);
            }
            _activeItem = null;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            // Shared shell gradient is drawn by GameUI — skip local fill to avoid a seam.
            bool shell = OwnerUI != null && OwnerUI.UsesShellChrome;
            if (!shell)
            {
                if (theme.FlatChrome)
                    renderer.DrawRect(Vector2.Zero, Size, theme.ToolBarBgColorTop, null);
                else
                {
                    renderer.DrawRectGradientVertical(Vector2.Zero, Size, theme.ToolBarBgColorTop, theme.ToolBarBgColorBottom, null);
                    renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.ToolBarBorderColor, null);
                }
            }
            base.OnRender(renderer, font);
        }

        public void OpenMenu(IMenuItem item, bool allowToggleOff = false)
        {
            if (_activeItem == item)
            {
                // Clicking the same top-level item again toggles closed. Hover must NOT
                // toggle — moving from the bar item onto the dropdown shares an edge where
                // both hit-tests succeed for a frame; that re-fires OnMouseEnter and would
                // otherwise dismiss the menu unless LMB is still held (mouse lock).
                if (allowToggleOff)
                    CloseAll();
                return;
            }
            
            CloseAll();
            _activeItem = item;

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
                
                // Position relative to the menu item (below the bar)
                item.SubMenu.Open(new Vector2(item.Position.X, Size.Y));
            }
        }
        
        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            // Close if clicking outside
            if (IsMenuActive && Virtual3D.Input.GameInput.IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
            {
                // Use the 3D local hit solver to check if we are inside the bar
                bool insideBar = UpdateLocalMouseHit();
                
                bool insideMenu = false;
                if (_activeItem?.SubMenu != null)
                {
                    // Use the 3D-aware recursive check
                    insideMenu = IsInsideMenuRecursive(_activeItem.SubMenu);
                }

                if (!insideBar && !insideMenu)
                {
                    CloseAll();
                }
            }
        }

        private bool IsInsideMenuRecursive(IVerticalMenu menu)
        {
            if (!menu.IsVisible) return false;
            
            // Check if the mouse is inside this menu using the 3D solver
            if (menu.UpdateLocalMouseHit()) return true;

            // Recursively check all sub-menus
            foreach (var item in menu.Children.OfType<IMenuItem>())
            {
                if (item.SubMenu != null && IsInsideMenuRecursive(item.SubMenu))
                    return true;
            }
            return false;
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

            // 1. Prioritize the active item (it might have an open submenu that should catch input first)
            if (_activeItem != null)
            {
                if (_activeItem.ProcessInput(inputConsumed))
                {
                    anyConsumed = true;
                    inputConsumed = true;
                }
            }

            // 2. Process all other items in reverse order (standard top-most first)
            for (int i = Children.Count - 1; i >= 0; i--)
            {
                var child = Children[i];
                if (child == _activeItem) continue; // Already handled

                if (child.ProcessInput(inputConsumed))
                {
                    anyConsumed = true;
                    inputConsumed = true;
                }
            }

            // 3. Process the bar itself (click away focus etc.) if not already consumed
            if (!inputConsumed && isInside)
            {
                if (GameInput.IsButtonPressed((int)MouseButton.Left))
                {
                    OnMouseDown(MouseButton.Left);
                }
                return true;
            }

            return anyConsumed;
        }
    }
}
