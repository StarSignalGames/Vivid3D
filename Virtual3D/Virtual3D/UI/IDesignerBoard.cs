using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace VirtualEditor.UI
{
    public class IDesignerBoard : UIControl
    {
        public Action<Type, Vector2>? OnControlDropped;

        public IDesignerBoard()
        {
            AcceptsChildren = true;
            CanBeEdited = true; // Ensure it can be selected to clear other selections
            Name = "DesignerBoard";
        }

        [ShowInEditor]
        [Category("GUI Settings")]
        [DisplayName("Use Opacity")]
        [Description("When enabled, this GUI is drawn with the Opacity strength (0 = invisible, 1 = fully visible).")]
        public bool UseOpacity
        {
            get => OwnerUI?.UseOpacity ?? false;
            set
            {
                if (OwnerUI != null)
                    OwnerUI.UseOpacity = value;
            }
        }

        [ShowInEditor]
        [Category("GUI Settings")]
        [DisplayName("Opacity")]
        [Description("GUI-wide alpha. 0 is invisible, 1 is fully visible.")]
        [Range(0f, 1f)]
        public float Opacity
        {
            get => OwnerUI?.Opacity ?? 1f;
            set
            {
                if (OwnerUI != null)
                    OwnerUI.Opacity = value;
            }
        }

        public override bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(UseOpacity))
                return true;
            if (propertyName == nameof(Opacity))
                return UseOpacity;
            return false;
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            Console.WriteLine($"[IDesignerBoard] OnMouseDown: {button}");
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left
                && GameUI.DragData == null)
            {
                Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
                UIControl? cosmetic = FindDeepestCosmeticBackdropAt(this, mouse);
                OwnerUI?.OnControlSelected?.Invoke(cosmetic);
            }
            base.OnMouseDown(button);
        }

        public override void OnDrop(object data)
        {
            Console.WriteLine($"[IDesignerBoard] OnDrop triggered with data: {data}");
            if (data is Type controlType)
            {
                // Pass GLOBAL mouse position for consistent coordinate mapping in Viewport
                Vector2 globalPos = Virtual3D.Input.GameInput.MousePosition;
                OnControlDropped?.Invoke(controlType, globalPos);
            }
            base.OnDrop(data);
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            // Draw a very subtle grid or indicator that this is the board
            // Use local coordinates as renderer's transform stack is already active.
            Vector2 localPos = Vector2.Zero;
            // renderer.DrawRectOutline(localPos, Size, new Vector4(1, 1, 1, 0.1f), 1f);
            
            base.OnRender(renderer, font);
        }
    }
}
