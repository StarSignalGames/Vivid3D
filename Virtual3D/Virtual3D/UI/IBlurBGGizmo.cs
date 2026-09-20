using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class IBlurBGGizmo : GUIDesignerGizmo
    {
        public override void OnRender(Draw2D renderer, Font? font)
        {
            var target = GUIDesignerGlobals.CurrentControl as IBlurBG;
            if (target == null || target.OwnerUI != this.OwnerUI) return;

            base.OnRender(renderer, font);

            renderer.PushTransform(target.GetWorldMatrix());

            Vector2 size = target.Size;

            float btnW = 80;
            float btnH = 20;
            Vector2 fpPos = new Vector2(size.X - btnW, -btnH - 5);
            Vector2 fsPos = new Vector2(size.X - (btnW * 2) - 5, -btnH - 5);

            DrawGizmoBtn(renderer, font, fsPos, "Fill Screen");
            DrawGizmoBtn(renderer, font, fpPos, "Fill Parent");

            renderer.PopTransform();
        }

        private void DrawGizmoBtn(Draw2D renderer, Font? font, Vector2 pos, string text)
        {
            Vector2 size = new Vector2(80, 20);

            var target = GUIDesignerGlobals.CurrentControl as IBlurBG;
            Vector2 mousePos = OwnerUI!.LocalMousePosition;
            Vector2 localMouse = GetLocalMouseHitOnPlane(target!.GetWorldMatrix(), mousePos);

            bool isHovered = localMouse.X >= pos.X && localMouse.X <= pos.X + size.X &&
                             localMouse.Y >= pos.Y && localMouse.Y <= pos.Y + size.Y;

            Vector4 color = isHovered ? new Vector4(0.3f, 0.45f, 0.8f, 1f) : new Vector4(0.2f, 0.35f, 0.7f, 1f);
            renderer.DrawRect(pos, size, color, null);
            renderer.DrawRectOutline(pos, size, Vector4.One, 1f);

            if (font != null)
            {
                font.DrawString(renderer, text, pos + new Vector2(5, 14), 0.6f, Vector4.One);
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            var target = GUIDesignerGlobals.CurrentControl as IBlurBG;
            if (target == null || OwnerUI == null || target.OwnerUI != this.OwnerUI) return false;

            Vector2 mouse = OwnerUI.LocalMousePosition;
            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), mouse);

            Vector2 size = target.Size;

            float btnW = 80;
            float btnH = 20;
            Vector2 fpPos = new Vector2(size.X - btnW, -btnH - 5);
            Vector2 fsPos = new Vector2(size.X - (btnW * 2) - 5, -btnH - 5);

            if (GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                if (IsMouseOverBtn(localMouse, fsPos))
                {
                    OnFillScreen(target);
                    return true;
                }
                if (IsMouseOverBtn(localMouse, fpPos))
                {
                    OnFillParent(target);
                    return true;
                }
            }

            return base.ProcessInput(inputConsumed);
        }

        private bool IsMouseOverBtn(Vector2 mouse, Vector2 pos)
        {
            return mouse.X >= pos.X && mouse.X <= pos.X + 80 &&
                   mouse.Y >= pos.Y && mouse.Y <= pos.Y + 20;
        }

        private void OnFillParent(IBlurBG target)
        {
            UIControl? fill = target.Parent;
            while (fill != null && fill.IsInternal)
                fill = fill.Parent;

            if (fill == null)
                return;

            if (!ReferenceEquals(target.Parent, fill))
            {
                target.Parent?.RemoveChild(target);
                fill.AddChild(target);
            }

            target.Position = Vector2.Zero;
            target.Size = fill.Size;
            Console.WriteLine($"[BlurBGGizmo] Fill Parent: {fill.Name} ({fill.Size})");
        }

        private void OnFillScreen(IBlurBG target)
        {
            UIControl? board = null;
            var curr = target.Parent;
            while (curr != null)
            {
                if (curr.Name == "DesignerBoard" || curr is IDesignerBoard)
                {
                    board = curr;
                    break;
                }
                curr = curr.Parent;
            }

            if (board == null && OwnerUI != null && OwnerUI.Roots.Count > 0)
            {
                board = OwnerUI.Roots[0];
            }

            if (board != null)
            {
                if (target.Parent != board)
                {
                    if (target.Parent != null) target.Parent.RemoveChild(target);
                    else OwnerUI?.DetachControl(target);
                    board.AddChild(target);
                }
                target.Position = Vector2.Zero;
                target.Size = board.Size;
                Console.WriteLine($"[BlurBGGizmo] Fill Screen/Board: {board.Name} ({board.Size})");
            }
        }
    }
}
