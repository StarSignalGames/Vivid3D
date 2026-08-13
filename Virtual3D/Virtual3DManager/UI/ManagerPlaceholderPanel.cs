using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    internal sealed class ManagerPlaceholderPanel : UIControl
    {
        private readonly IImage _icon;
        private readonly TextLabel _title;
        private readonly TextLabel _subtitle;
        private readonly TextLabel _hint;

        public ManagerPlaceholderPanel(string title, string subtitle, string hint, Tex2D? icon, Vector4 accent)
        {
            AcceptsChildren = true;
            CanBeEdited = false;

            _icon = new IImage
            {
                Image = icon,
                Size = new Vector2(72, 72),
                KeepAspectRatio = true
            };
            AddChild(_icon);

            _title = new TextLabel
            {
                Text = title,
                TextScale = 1.05f,
                TextColor = new Vector4(0.92f, 0.94f, 0.96f, 1f)
            };
            AddChild(_title);

            _subtitle = new TextLabel
            {
                Text = subtitle,
                TextScale = 0.78f,
                TextColor = accent * new Vector4(1.1f, 1.1f, 1.1f, 1f)
            };
            AddChild(_subtitle);

            _hint = new TextLabel
            {
                Text = hint,
                TextScale = 0.72f,
                TextColor = new Vector4(0.58f, 0.62f, 0.68f, 0.95f),
                WordWrap = true
            };
            AddChild(_hint);
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutContent();
        }

        private void LayoutContent()
        {
            float pad = 28f;
            float centerX = Size.X * 0.5f;
            float y = Math.Max(pad, Size.Y * 0.22f);

            _icon.Position = new Vector2(centerX - 36f, y);
            y += 88f;

            _title.Position = new Vector2(pad, y);
            _title.Size = new Vector2(Size.X - pad * 2f, 28f);
            y += 32f;

            _subtitle.Position = new Vector2(pad, y);
            _subtitle.Size = new Vector2(Size.X - pad * 2f, 22f);
            y += 28f;

            _hint.Position = new Vector2(pad, y);
            _hint.Size = new Vector2(Math.Min(520f, Size.X - pad * 2f), Math.Max(60f, Size.Y - y - pad));
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float radius = GameUI.CurrentTheme?.CornerRadius ?? 10f;
            Vector4 bgTop = new Vector4(0.11f, 0.12f, 0.15f, 0.65f);
            Vector4 bgBottom = new Vector4(0.08f, 0.09f, 0.11f, 0.55f);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, radius, BlendMode.Solid);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, new Vector4(0.24f, 0.26f, 0.30f, 0.6f), radius, 1f, BlendMode.Solid);

            base.OnRender(renderer, font);
        }
    }
}
