using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor.Localization;
using System;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Large workspace tile used on the editor hub home screen.</summary>
    public sealed class EditorHubWorkspaceCard : UIControl
    {
        private const float Padding = 18f;
        private const float IconSize = 28f;
        private const float HintReserve = 26f;
        private const float TitleScale = 0.86f;
        private const float DescriptionScale = 0.68f;
        private const float Radius = 16f;

        private readonly CardDescriptionText _description;

        public Vector2 BaseSize { get; set; } = new Vector2(220, 176);
        public string Title { get; set; } = "";
        public string Description
        {
            get => _description.Text;
            set => _description.Text = value ?? "";
        }

        public Tex2D? Icon { get; set; }
        public Vector4 AccentColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1f);

        public float HoverAmount => _hoverT;
        /// <summary>Hover is drawn inside the tile so neighbors stay put.</summary>
        public float HoverScale => 1f;

        private float _hoverT;
        private bool _pressed;

        public EditorHubWorkspaceCard()
        {
            CanBeEdited = true;
            AcceptsChildren = true;
            ClipsContent = true;

            _description = new CardDescriptionText
            {
                TextColor = new Vector4(0.72f, 0.75f, 0.80f, 0.95f),
                EllipsisOverflow = true,
                ClipsContent = true
            };
            AddChild(_description);

            Size = BaseSize;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = MathHelper.Clamp((float)args.Time, 0f, 0.05f);
            float target = _isHovered ? 1f : 0f;
            _hoverT += (target - _hoverT) * MathHelper.Clamp(12f * dt, 0f, 1f);
            LayoutContent();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutContent();
        }

        private void LayoutContent()
        {
            float textWidth = Math.Max(40f, BaseSize.X - Padding * 2f);
            float descY = Padding + IconSize + 36f;
            float descHeight = Math.Max(28f, BaseSize.Y - descY - HintReserve);

            _description.TextScale = DescriptionScale;
            _description.Position = new Vector2(Padding, descY);
            _description.Size = new Vector2(textWidth, descHeight);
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

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
                _pressed = true;
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
                _pressed = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector2 cardSize = BaseSize;

            Vector4 cardTop = theme?.HubCardTopColor ?? new Vector4(0.11f, 0.12f, 0.145f, 0.98f);
            Vector4 cardBottom = theme?.HubCardBottomColor ?? new Vector4(0.075f, 0.08f, 0.10f, 0.98f);
            Vector4 cardHoverTop = theme?.HubCardHoverTopColor ?? new Vector4(0.15f, 0.16f, 0.20f, 1f);
            Vector4 cardHoverBottom = theme?.HubCardHoverBottomColor ?? new Vector4(0.10f, 0.11f, 0.14f, 1f);
            Vector4 top = Vector4.Lerp(cardTop, cardHoverTop, _hoverT);
            Vector4 bottom = Vector4.Lerp(cardBottom, cardHoverBottom, _hoverT);
            if (_pressed)
            {
                top *= 0.94f;
                bottom *= 0.94f;
            }

            Vector2 origin = Vector2.Zero;
            renderer.DrawRoundedRectGradientVertical(origin, cardSize, top, bottom, Radius, BlendMode.Solid);

            Vector4 accent = AccentColor;
            float wash = 0.07f + 0.10f * _hoverT;
            renderer.DrawRoundedRect(
                origin + new Vector2(cardSize.X - 78f, 10f),
                new Vector2(92f, 92f),
                new Vector4(accent.X, accent.Y, accent.Z, wash),
                46f,
                BlendMode.Alpha);

            renderer.DrawRect(
                origin + new Vector2(18f, 1.5f),
                new Vector2(cardSize.X - 36f, 1f),
                new Vector4(1f, 1f, 1f, 0.06f + 0.08f * _hoverT),
                null,
                BlendMode.Alpha);

            Vector4 idleBorder = theme?.HubCardBorderColor ?? new Vector4(1f, 1f, 1f, 0.08f);
            idleBorder.W = MathF.Min(idleBorder.W, 0.22f);
            Vector4 hotBorder = new Vector4(accent.X, accent.Y, accent.Z, 0.35f + 0.55f * _hoverT);
            Vector4 border = Vector4.Lerp(idleBorder, hotBorder, _hoverT);
            renderer.DrawRoundedRectOutline(origin, cardSize, border, Radius, 1f + _hoverT, BlendMode.Alpha);

            Vector2 iconPos = origin + new Vector2(Padding, Padding);
            if (Icon != null)
                renderer.DrawRect(iconPos, new Vector2(IconSize, IconSize), Vector4.One, Icon, Vector2.Zero, Vector2.One);

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                float titleY = iconPos.Y + IconSize + 14f;
                float titleMaxW = Math.Max(40f, cardSize.X - Padding * 2f);
                string title = TruncateTitle(drawFont, Title, titleMaxW, TitleScale);
                drawFont.DrawString(renderer, title, new Vector2(Padding, titleY), TitleScale, theme?.HubCardTitleTextColor ?? Vector4.One);

                if (_hoverT > 0.04f)
                {
                    string hint = Loc.T("Open");
                    float hintScale = 0.62f;
                    Vector2 hintSize = drawFont.MeasureString(hint, hintScale);
                    float hintX = cardSize.X - hintSize.X - Padding;
                    float hintY = origin.Y + cardSize.Y - hintSize.Y - 12f;
                    float a = 0.25f + 0.75f * _hoverT;
                    drawFont.DrawString(renderer, hint, new Vector2(hintX, hintY), hintScale, new Vector4(accent.X, accent.Y, accent.Z, a));
                }
            }

            _description.TextColor = theme?.HubCardDescTextColor ?? new Vector4(0.72f, 0.75f, 0.80f, 0.95f);

            base.OnRender(renderer, font);
        }

        private static string TruncateTitle(Font font, string title, float maxWidth, float scale)
        {
            if (string.IsNullOrEmpty(title) || font.MeasureString(title, scale).X <= maxWidth)
                return title ?? "";

            const string ellipsis = "…";
            string trimmed = title;
            while (trimmed.Length > 0 && font.MeasureString(trimmed + ellipsis, scale).X > maxWidth)
                trimmed = trimmed[..^1];
            return trimmed.Length == 0 ? ellipsis : trimmed + ellipsis;
        }

        private sealed class CardDescriptionText : ISmartText
        {
            public CardDescriptionText()
            {
                IsInternal = true;
                CanBeEdited = false;
            }

            public override bool ProcessInput(bool inputConsumed = false) => false;
        }
    }
}
