using Virtual3D.UI;
using Virtual3D.Draw;
using Font = Virtual3D.Draw.Font;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class IRaycastViewport : IViewport
    {
        public Tex2D? RaycastTexture { get; set; }

        public IRaycastViewport() : base()
        {
            Title = "Raycast Viewport";
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (OwnerUI != null) GameUI.FocusedControl = null;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // 1. Let base (IViewport -> IWindow) draw the background, title bar, and border.
            // We set Map to null temporarily to skip its 2D rendering.
            var oldMap = Map;
            Map = null;
            base.OnRender(renderer, font);
            Map = oldMap;

            Vector2 absPos = GetAbsolutePosition();
            Vector2 contentPos = absPos;
            Vector2 contentSize = Size;
            if (ShowTitleBar)
            {
                contentPos.Y += TitleBarHeight;
                contentSize.Y -= TitleBarHeight;
            }

            if (RaycastTexture != null)
            {
                renderer.Begin();
                renderer.DrawRect(contentPos, contentSize, Vector4.One, RaycastTexture, BlendMode.Solid);
                renderer.End();
            }
            else
            {
                // Draw a placeholder
                if (font != null || GameUI.CurrentFont != null)
                {
                    renderer.Begin();
                    var f = font ?? GameUI.CurrentFont;
                    string msg = "No Test Map Set";
                    Vector2 sz = f!.MeasureString(msg, 1.5f);
                    f.DrawString(renderer, msg, contentPos + contentSize * 0.5f - sz * 0.5f, 1.5f, Vector4.One);
                    renderer.End();
                }
            }

            // 4. Draw FPS Counter on top of the raycast texture
            DrawFPS(renderer, font);
        }
    }
}
