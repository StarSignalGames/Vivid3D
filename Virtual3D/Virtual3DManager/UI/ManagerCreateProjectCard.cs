using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    /// <summary>Empty placeholder card that starts the new-project flow.</summary>
    public sealed class ManagerCreateProjectCard : UIControl, IManagerGridCard
    {
        private const float HoverGrowth = 0.08f;
        private const float LabelScale = 0.78f;

        public Vector2 BaseSize { get; set; } = new Vector2(300, 168);
        public float HoverAmount => _hoverT;
        public float HoverScale => 1f + HoverGrowth * _hoverT;

        private float _hoverT;

        public ManagerCreateProjectCard(Action onCreate)
        {
            CanBeEdited = true;
            OnClick = onCreate;
            Tooltip = "Create a new project in an empty folder";
            Size = BaseSize;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = MathHelper.Clamp((float)args.Time, 0f, 0.05f);
            float target = _isHovered ? 1f : 0f;
            _hoverT += (target - _hoverT) * MathHelper.Clamp(12f * dt, 0f, 1f);
        }

        public override bool UpdateLocalMouseHit()
        {
            if (!IsVisible || !IsEnabled)
                return false;

            Vector2 mousePos = OwnerUI != null ? OwnerUI.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
            Vector2 absPos = GetAbsolutePosition();

            bool inside = mousePos.X >= absPos.X && mousePos.X <= absPos.X + BaseSize.X &&
                          mousePos.Y >= absPos.Y && mousePos.Y <= absPos.Y + BaseSize.Y;

            if (inside)
            {
                LocalMouseHit = mousePos - absPos;
                return true;
            }

            LocalMouseHit = new Vector2(-1000f, -1000f);
            return false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float scale = HoverScale;
            float radius = (theme?.CornerRadius ?? 8f) * scale;
            Vector2 cardSize = BaseSize * scale;

            Vector4 fill = Vector4.Lerp(
                new Vector4(0.09f, 0.10f, 0.12f, 0.55f),
                new Vector4(0.12f, 0.14f, 0.17f, 0.72f),
                _hoverT);
            renderer.DrawRoundedRect(Vector2.Zero, cardSize, fill, radius, BlendMode.Solid);

            Vector4 border = Vector4.Lerp(
                new Vector4(0.32f, 0.35f, 0.40f, 0.65f),
                new Vector4(0.45f, 0.58f, 0.82f, 0.95f),
                _hoverT);
            renderer.DrawRoundedRectOutline(Vector2.Zero, cardSize, border, radius, 1.4f * scale, BlendMode.Solid);

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                string label = "+ Create Project";
                float textScale = LabelScale * scale;
                Vector2 textSize = drawFont.MeasureString(label, textScale);
                float x = (cardSize.X - textSize.X) * 0.5f;
                float y = (cardSize.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                Vector4 textColor = Vector4.Lerp(
                    new Vector4(0.62f, 0.66f, 0.72f, 0.95f),
                    new Vector4(0.88f, 0.91f, 0.96f, 1f),
                    _hoverT);
                drawFont.DrawString(renderer, label, new Vector2(x, y), textScale, textColor);
            }
        }
    }
}
