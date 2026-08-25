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
        private const float IconBox = 44f;
        private const float Padding = 16f;
        private const float HintReserve = 22f;
        private const float BaseTitleScale = 0.82f;
        private const float BaseDescriptionScale = 0.713f;
        private const float HoverGrowth = 0.2f;

        private readonly CardDescriptionText _description;

        public Vector2 BaseSize { get; set; } = new Vector2(240, 136);
        public string Title { get; set; } = "";
        public string Description
        {
            get => _description.Text;
            set => _description.Text = value ?? "";
        }

        public Tex2D? Icon { get; set; }
        public Vector4 AccentColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1f);

        public float HoverAmount => _hoverT;
        public float HoverScale => 1f + HoverGrowth * _hoverT;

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
            float scale = HoverScale;
            float iconBox = IconBox * scale;
            float padding = Padding * scale;
            float textX = padding + iconBox + 12f * scale;
            float textWidth = Math.Max(40f, Size.X - textX - 14f * scale);
            float titleBlock = (4f + 20f + 6f) * scale;
            float descY = padding + titleBlock;
            // Keep description clear of the hover "Open workspace" hint.
            float descHeight = Math.Max(24f, Size.Y - descY - HintReserve * scale - 4f * scale);

            _description.TextScale = BaseDescriptionScale * scale;
            _description.Position = new Vector2(textX, descY);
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
            float scale = HoverScale;
            float radius = (theme?.CornerRadius ?? 8f) * scale;
            Vector2 cardSize = BaseSize * scale;

            Vector4 shadow = new Vector4(0f, 0f, 0f, 0.22f + _hoverT * 0.12f);
            renderer.DrawRoundedRect(new Vector2(0, 3f * scale), cardSize, shadow, radius + 1f, BlendMode.Alpha);

            Vector4 cardTop = theme?.HubCardTopColor ?? new Vector4(0.14f, 0.15f, 0.18f, 0.98f);
            Vector4 cardBottom = theme?.HubCardBottomColor ?? new Vector4(0.10f, 0.11f, 0.13f, 0.98f);
            Vector4 cardHoverTop = theme?.HubCardHoverTopColor ?? new Vector4(0.18f, 0.20f, 0.26f, 0.98f);
            Vector4 cardHoverBottom = theme?.HubCardHoverBottomColor ?? new Vector4(0.13f, 0.15f, 0.19f, 0.98f);
            Vector4 top = Vector4.Lerp(cardTop, cardHoverTop, _hoverT);
            Vector4 bottom = Vector4.Lerp(cardBottom, cardHoverBottom, _hoverT);
            if (_pressed)
            {
                top *= 0.92f;
                bottom *= 0.92f;
            }

            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, cardSize, top, bottom, radius, BlendMode.Solid);

            Vector4 accent = AccentColor * new Vector4(1f, 1f, 1f, 0.85f + _hoverT * 0.15f);
            renderer.DrawRoundedRect(Vector2.Zero, new Vector2(4f * scale, cardSize.Y), accent, 3f * scale, BlendMode.Solid);
            renderer.DrawRect(new Vector2(4f * scale, 0), new Vector2(cardSize.X - 4f * scale, 2f * scale), accent * new Vector4(1f, 1f, 1f, 0.35f), null, BlendMode.Alpha);

            Vector4 cardBorder = theme?.HubCardBorderColor ?? new Vector4(0.28f, 0.30f, 0.34f, 0.9f);
            Vector4 border = Vector4.Lerp(cardBorder, accent * new Vector4(1.1f, 1.1f, 1.1f, 1f), _hoverT * 0.75f);
            renderer.DrawRoundedRectOutline(Vector2.Zero, cardSize, border, radius, 1.2f * scale, BlendMode.Solid);

            float padding = Padding * scale;
            float iconBox = IconBox * scale;
            Vector2 iconPos = new Vector2(padding, padding);
            Vector4 iconBg = accent * new Vector4(0.22f, 0.22f, 0.24f, 0.45f + _hoverT * 0.15f);
            renderer.DrawRoundedRect(iconPos, new Vector2(iconBox, iconBox), iconBg, 10f * scale, BlendMode.Solid);
            if (Icon != null)
            {
                float pad = 8f * scale;
                renderer.DrawRect(iconPos + new Vector2(pad, pad), new Vector2(iconBox - pad * 2f), Vector4.One, Icon, Vector2.Zero, Vector2.One);
            }

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                float titleScale = BaseTitleScale * scale;
                float textX = iconPos.X + iconBox + 12f * scale;
                float titleY = iconPos.Y + 4f * scale;
                float titleMaxW = Math.Max(40f, cardSize.X - textX - 14f * scale);
                string title = TruncateTitle(drawFont, Title, titleMaxW, titleScale);
                drawFont.DrawString(renderer, title, new Vector2(textX, titleY), titleScale, theme?.HubCardTitleTextColor ?? Vector4.One);

                if (_hoverT > 0.05f)
                {
                    string hint = Loc.T("Open workspace");
                    float hintScale = 0.58f * scale;
                    Vector2 hintSize = drawFont.MeasureString(hint, hintScale);
                    float hintX = cardSize.X - hintSize.X - 14f * scale;
                    float hintY = cardSize.Y - hintSize.Y - 10f * scale;
                    drawFont.DrawString(renderer, hint, new Vector2(hintX, hintY), hintScale, accent * new Vector4(1f, 1f, 1f, 0.55f + _hoverT * 0.45f));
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
