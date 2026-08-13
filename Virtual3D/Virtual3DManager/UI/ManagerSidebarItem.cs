using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    internal sealed class ManagerSidebarItem : UIControl
    {
        public string Label { get; set; } = "";
        public bool IsSelected { get; set; }

        public ManagerSidebarItem()
        {
            CanBeEdited = true;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float radius = 6f;
            Vector4 bg = IsSelected
                ? new Vector4(0.16f, 0.20f, 0.28f, 0.95f)
                : (_isHovered ? new Vector4(0.12f, 0.14f, 0.18f, 0.85f) : new Vector4(0.08f, 0.09f, 0.11f, 0.4f));
            renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius, BlendMode.Solid);

            if (IsSelected)
            {
                Vector4 accent = new Vector4(0.35f, 0.55f, 0.95f, 1f);
                renderer.DrawRoundedRect(Vector2.Zero, new Vector2(3f, Size.Y), accent, 2f, BlendMode.Solid);
            }

            Font? drawFont = GameUI.CurrentTheme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;

            Vector4 textColor = IsSelected
                ? new Vector4(0.95f, 0.96f, 0.98f, 1f)
                : new Vector4(0.72f, 0.75f, 0.80f, 0.95f);
            float scale = IsSelected ? 0.76f : 0.72f;
            float y = (Size.Y - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
            drawFont.DrawString(renderer, Label, new Vector2(14f, y), scale, textColor);
        }
    }
}
