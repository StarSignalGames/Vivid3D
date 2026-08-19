using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Non-interactive orange-style outline for an ancestor (e.g. host IWindow).</summary>
    public class AncestorOutlineGizmo : GUIDesignerGizmo
    {
        public UIControl? BoundTarget { get; set; }
        public Vector4 OutlineColor { get; set; } = new Vector4(0.55f, 0.85f, 1f, 1f);

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var target = BoundTarget;
            if (target == null || target.OwnerUI != OwnerUI) return;

            renderer.PushTransform(target.GetWorldMatrix());
            renderer.DrawRectOutline(Vector2.Zero, target.Size, OutlineColor, 2f);
            renderer.PopTransform();
        }

        public override bool ProcessInput(bool inputConsumed = false) => false;
    }
}
