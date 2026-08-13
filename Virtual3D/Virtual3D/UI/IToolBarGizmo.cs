using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class IToolBarGizmo : GUIDesignerGizmo
    {
        private IVerticalMenu? _addToolMenu;
        private bool _isMenuOpen = false;

        public IToolBarGizmo()
        {
            // We don't need handles for the toolbar gizmo as it's auto-sized/positioned in windows
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var target = GUIDesignerGlobals.CurrentControl as IToolBar;
            if (target == null || target.OwnerUI != this.OwnerUI) return;

            renderer.PushTransform(target.GetWorldMatrix());

            Vector2 size = target.Size;

            // Draw orange outline in local space
            renderer.DrawRectOutline(Vector2.Zero, size, new Vector4(1, 0.5f, 0, 1), 2f);

            // Draw "Add Tool" button in local space
            Vector2 btnPos = new Vector2(size.X - 80, -20);
            Vector2 btnSize = new Vector2(80, 20);
            
            // Get local mouse position in target control's local space
            Vector2 mousePos = OwnerUI!.LocalMousePosition;
            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), mousePos);

            bool isHovered = localMouse.X >= btnPos.X && localMouse.X <= btnPos.X + btnSize.X &&
                             localMouse.Y >= btnPos.Y && localMouse.Y <= btnPos.Y + btnSize.Y;

            Vector4 btnColor = isHovered ? new Vector4(0.3f, 0.6f, 0.3f, 1f) : new Vector4(0.2f, 0.5f, 0.2f, 1f);
            renderer.DrawRect(btnPos, btnSize, btnColor, null);
            renderer.DrawRectOutline(btnPos, btnSize, Vector4.One, 1f);

            if (font != null)
            {
                font.DrawString(renderer, "+ Add Tool", btnPos + new Vector2(5, 15), 0.7f, Vector4.One);
            }

            renderer.PopTransform();

            if (_addToolMenu != null && _addToolMenu.IsVisible)
            {
                _addToolMenu.Render(renderer, font);
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            var target = GUIDesignerGlobals.CurrentControl as IToolBar;
            if (target == null) return false;

            if (_addToolMenu != null && _addToolMenu.IsVisible)
            {
                if (_addToolMenu.ProcessInput(inputConsumed)) return true;
                
                // Close menu if clicked outside
                if (GameInput.IsButtonPressed((int)MouseButton.Left))
                {
                    _addToolMenu.Close();
                    return true;
                }
            }

            if (target == null || OwnerUI == null) return false;

            Vector2 mousePos = OwnerUI.LocalMousePosition;
            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), mousePos);

            Vector2 size = target.Size;

            Vector2 btnPos = new Vector2(size.X - 80, -20);
            Vector2 btnSize = new Vector2(80, 20);

            bool isBtnHovered = localMouse.X >= btnPos.X && localMouse.X <= btnPos.X + btnSize.X &&
                                localMouse.Y >= btnPos.Y && localMouse.Y <= btnPos.Y + btnSize.Y;

            if (isBtnHovered && GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                // Open vertical menu at button's bottom-left in screen space.
                // Transform local button bottom-left to absolute screen space.
                Vector2 localBtnBottomLeft = btnPos + new Vector2(0, btnSize.Y);
                Vector4 worldBtnBottomLeft = new Vector4(localBtnBottomLeft.X, localBtnBottomLeft.Y, 0, 1) * target.GetWorldMatrix();
                Vector2 screenMenuPos = worldBtnBottomLeft.W != 0.0f ? worldBtnBottomLeft.Xy / worldBtnBottomLeft.W : worldBtnBottomLeft.Xy;
                
                OpenAddToolMenu(target, screenMenuPos);
                return true;
            }

            // Fallback to base movement/dragging logic
            return base.ProcessInput(inputConsumed);
        }

        private void OpenAddToolMenu(IToolBar target, Vector2 pos)
        {
            if (_addToolMenu == null)
            {
                _addToolMenu = new IVerticalMenu();
                _addToolMenu.OwnerUI = this.OwnerUI;
                
                _addToolMenu.AddItem(new IMenuItem("Button", () => AddTool(target, typeof(IButton))));
                _addToolMenu.AddItem(new IMenuItem("Enum Selector", () => AddTool(target, typeof(EnumSelector))));
                _addToolMenu.AddItem(new IMenuItem("List", () => AddTool(target, typeof(Dropdown)))); // Using Dropdown for List for now
                _addToolMenu.AddItem(new IMenuItem("Control Group", () => AddTool(target, typeof(ControlGroup))));
            }

            _addToolMenu.Open(pos);
        }

        private void AddTool(IToolBar target, Type type)
        {
            try
            {
                var tool = Activator.CreateInstance(type) as UIControl;
                if (tool != null)
                {
                    tool.Name = $"{type.Name}_{target.Children.Count}";
                    tool.Size = tool.DefaultSize;
                    target.AddTool(tool);
                    Console.WriteLine($"[ToolBarGizmo] Added {type.Name} to {target.Name}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolBarGizmo] Error adding tool: {ex.Message}");
            }
            _addToolMenu?.Close();
        }
    }
}
