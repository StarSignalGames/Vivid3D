using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class IVBoxGizmo : GUIDesignerGizmo
    {
        public UIControl? BoundTarget { get; set; }

        private static readonly Vector4 OutlineColor = new Vector4(1f, 0.72f, 0.15f, 1f);
        private static readonly Vector4 DeleteBtn = new Vector4(0.75f, 0.18f, 0.18f, 1f);
        private static readonly Vector4 DeleteBtnHover = new Vector4(0.95f, 0.28f, 0.28f, 1f);
        private static readonly Vector4 RemoveBtn = new Vector4(0.7f, 0.22f, 0.22f, 1f);
        private static readonly Vector4 RemoveBtnHover = new Vector4(0.9f, 0.35f, 0.35f, 1f);

        private IVBox? ResolveBox()
        {
            if (BoundTarget is IVBox bound) return bound;
            return GUIDesignerGlobals.CurrentControl as IVBox;
        }

        private bool IsPrimarySelection(IVBox box) =>
            BoundTarget == null || ReferenceEquals(GUIDesignerGlobals.CurrentControl, box);

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var box = ResolveBox();
            if (box == null || box.OwnerUI != OwnerUI) return;

            if (IsPrimarySelection(box))
                base.OnRender(renderer, font);

            renderer.PushTransform(box.GetWorldMatrix());
            if (!IsPrimarySelection(box))
                renderer.DrawRectOutline(Vector2.Zero, box.Size, OutlineColor, 2f);

            Vector2 delPos = GetDeleteButtonPos(box);
            DrawLabelButton(renderer, font, delPos, GetDeleteButtonSize(), "Delete",
                HitTest(box.GetWorldMatrix(), delPos, GetDeleteButtonSize()) ? DeleteBtnHover : DeleteBtn);
            renderer.PopTransform();

            var children = box.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is not UIControl child || child.IsInternal || !child.IsVisible)
                    continue;

                renderer.PushTransform(child.GetWorldMatrix());
                Vector2 rmPos = GetRemoveButtonPos(child);
                Vector2 rmSize = GetRemoveButtonSize();
                bool hover = HitTest(child.GetWorldMatrix(), rmPos, rmSize);
                DrawLabelButton(renderer, font, rmPos, rmSize, "x", hover ? RemoveBtnHover : RemoveBtn);
                renderer.PopTransform();
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (inputConsumed) return false;

            var box = ResolveBox();
            if (box == null || OwnerUI == null || box.OwnerUI != OwnerUI) return false;

            if (GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                if (HitTest(box.GetWorldMatrix(), GetDeleteButtonPos(box), GetDeleteButtonSize()))
                {
                    TryDelete(box);
                    return true;
                }

                var children = box.Children;
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    if (children[i] is not UIControl child || child.IsInternal || !child.IsVisible)
                        continue;
                    if (HitTest(child.GetWorldMatrix(), GetRemoveButtonPos(child), GetRemoveButtonSize()))
                    {
                        TryDelete(child);
                        return true;
                    }
                }
            }

            if (IsPrimarySelection(box))
                return base.ProcessInput(inputConsumed);
            return false;
        }

        private static Vector2 GetDeleteButtonPos(IVBox box) => new(box.Size.X - 64f, -22f);
        private static Vector2 GetDeleteButtonSize() => new(64f, 18f);
        private static Vector2 GetRemoveButtonPos(UIControl child) => new(child.Size.X - 16f, -16f);
        private static Vector2 GetRemoveButtonSize() => new(16f, 16f);

        private bool HitTest(Matrix4 world, Vector2 pos, Vector2 size)
        {
            Vector2 local = GetLocalMouseHitOnPlane(world, OwnerUI!.LocalMousePosition);
            return local.X >= pos.X && local.X <= pos.X + size.X
                && local.Y >= pos.Y && local.Y <= pos.Y + size.Y;
        }

        private static void DrawLabelButton(Draw2D renderer, Font? font, Vector2 pos, Vector2 size, string text, Vector4 color)
        {
            renderer.DrawRect(pos, size, color, null);
            renderer.DrawRectOutline(pos, size, Vector4.One, 1f);
            if (font == null) return;
            float scale = size.Y > 17f ? 0.65f : 0.55f;
            font.DrawString(renderer, text, pos + new Vector2(4f, size.Y - 4f), scale, Vector4.One);
        }

        private static void TryDelete(UIControl control)
        {
            if (GUIDesignerGlobals.ActiveViewport is IGUIViewport vp)
                vp.TryDeleteControl(control);
        }
    }
}
