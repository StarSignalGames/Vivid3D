using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.Manager;
using System;
using System.IO;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    public sealed class ManagerProjectCard : UIControl, IManagerGridCard
    {
        private const float ThumbWidth = 88f;
        private const float Padding = 14f;
        private const float ActionsHeight = 32f;
        private const float BaseTitleScale = 0.82f;
        private const float BaseAuthorScale = 0.66f;
        private const float BaseDescriptionScale = 0.68f;
        private const float HoverGrowth = 0.12f;

        private readonly CardTextLabel _titleLabel;
        private readonly CardTextLabel _authorLabel;
        private readonly CardDescriptionText _description;
        private readonly TextButton _openButton;
        private readonly TextButton _editButton;
        private readonly TextButton _deleteButton;
        private readonly IImage _thumbnail;

        public Vector2 BaseSize { get; set; } = new Vector2(300, 168);
        public ProjectEntry Entry { get; }
        public Vector4 AccentColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1f);

        public float HoverAmount => _hoverT;
        public float HoverScale => 1f + HoverGrowth * _hoverT;

        private float _hoverT;

        public ManagerProjectCard(ProjectEntry entry, Action onEdit, Action onOpen, Action onDelete, bool readOnly = false)
        {
            Entry = entry;
            CanBeEdited = true;
            AcceptsChildren = true;

            _thumbnail = new IImage
            {
                ShowBorder = true,
                BorderColor = new Vector4(0.22f, 0.24f, 0.28f, 1f),
                KeepAspectRatio = true,
                IsInternal = true
            };
            SetThumbnail(entry.ImagePath);
            AddChild(_thumbnail);

            _titleLabel = new CardTextLabel
            {
                Text = entry.Name,
                TextScale = BaseTitleScale,
                TextColor = new Vector4(0.94f, 0.95f, 0.97f, 1f)
            };
            AddChild(_titleLabel);

            string author = string.IsNullOrWhiteSpace(entry.Author) ? "Unknown author" : entry.Author;
            _authorLabel = new CardTextLabel
            {
                Text = $"By {author}",
                TextScale = BaseAuthorScale,
                TextColor = new Vector4(0.62f, 0.66f, 0.72f, 0.95f)
            };
            AddChild(_authorLabel);

            _description = new CardDescriptionText
            {
                TextColor = new Vector4(0.70f, 0.73f, 0.78f, 0.95f)
            };
            _description.Text = string.IsNullOrWhiteSpace(entry.Description) ? "No description provided." : entry.Description;
            AddChild(_description);

            _editButton = new TextButton
            {
                Text = "Edit",
                TextScale = 0.72f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsInternal = true
            };
            _editButton.OnClick = onEdit;
            AddChild(_editButton);

            _deleteButton = new TextButton
            {
                Text = "Delete",
                TextScale = 0.68f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsInternal = true,
                HoverColor = new Vector4(0.85f, 0.35f, 0.35f, 1f),
                NormalColor = new Vector4(0.55f, 0.28f, 0.28f, 1f)
            };
            _deleteButton.OnClick = onDelete;
            AddChild(_deleteButton);

            if (readOnly)
            {
                _editButton.IsVisible = false;
                _deleteButton.IsVisible = false;
            }

            _openButton = new TextButton
            {
                Text = "Open",
                TextScale = 0.72f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsInternal = true
            };
            _openButton.OnClick = onOpen;
            AddChild(_openButton);

            Size = BaseSize;
        }

        public void SetThumbnail(string? imagePath)
        {
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
            {
                try
                {
                    var tex = new Tex2D(imagePath);
                    tex.IsGuiPreview = true;
                    _thumbnail.Image = tex;
                    return;
                }
                catch { }
            }

            _thumbnail.Image = ProceduralIcons.Folder32;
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

        private void LayoutContent()
        {
            float scale = HoverScale;
            float padding = Padding * scale;
            float thumbW = ThumbWidth * scale;
            float textX = padding + thumbW + 12f * scale;
            float textWidth = Math.Max(56f, Size.X - textX - padding);

            Font? font = GameUI.CurrentTheme?.Font ?? GameUI.CurrentFont;
            float titleH = font != null ? font.Height * BaseTitleScale * scale + 2f : 20f * scale;
            float authorH = font != null ? font.Height * BaseAuthorScale * scale + 2f : 16f * scale;

            float thumbH = Math.Max(80f, Size.Y - padding * 2f);
            _thumbnail.Position = new Vector2(padding, padding);
            _thumbnail.Size = new Vector2(thumbW, thumbH);

            _titleLabel.TextScale = BaseTitleScale * scale;
            _titleLabel.Position = new Vector2(textX, padding);
            _titleLabel.Size = new Vector2(textWidth, titleH);

            _authorLabel.TextScale = BaseAuthorScale * scale;
            _authorLabel.Position = new Vector2(textX, _titleLabel.Position.Y + titleH + 2f * scale);
            _authorLabel.Size = new Vector2(textWidth, authorH);

            float descY = _authorLabel.Position.Y + authorH + 6f * scale;
            float descHeight = Math.Max(24f, Size.Y - descY - ActionsHeight * scale - padding);
            _description.TextScale = BaseDescriptionScale * scale;
            _description.Position = new Vector2(textX, descY);
            _description.Size = new Vector2(textWidth, descHeight);

            float btnW = 64f * scale;
            float btnH = 26f * scale;
            float btnGap = 6f * scale;
            float btnY = Size.Y - padding - btnH;
            _openButton.Size = new Vector2(btnW, btnH);
            _openButton.Position = new Vector2(Size.X - padding - btnW, btnY);
            _editButton.Size = new Vector2(btnW, btnH);
            _editButton.Position = new Vector2(_openButton.Position.X - btnGap - btnW, btnY);
            _deleteButton.Size = new Vector2(btnW, btnH);
            _deleteButton.Position = new Vector2(_editButton.Position.X - btnGap - btnW, btnY);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float scale = HoverScale;
            float radius = (theme?.CornerRadius ?? 8f) * scale;
            Vector2 cardSize = BaseSize * scale;

            Vector4 shadow = new Vector4(0f, 0f, 0f, 0.22f + _hoverT * 0.12f);
            renderer.DrawRoundedRect(new Vector2(0, 3f * scale), cardSize, shadow, radius + 1f, BlendMode.Alpha);

            Vector4 top = Vector4.Lerp(new Vector4(0.14f, 0.15f, 0.18f, 0.98f), new Vector4(0.18f, 0.20f, 0.26f, 0.98f), _hoverT);
            Vector4 bottom = Vector4.Lerp(new Vector4(0.10f, 0.11f, 0.13f, 0.98f), new Vector4(0.13f, 0.15f, 0.19f, 0.98f), _hoverT);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, cardSize, top, bottom, radius, BlendMode.Solid);

            Vector4 accent = AccentColor * new Vector4(1f, 1f, 1f, 0.85f + _hoverT * 0.15f);
            renderer.DrawRoundedRect(Vector2.Zero, new Vector2(4f * scale, cardSize.Y), accent, 3f * scale, BlendMode.Solid);

            Vector4 border = Vector4.Lerp(new Vector4(0.28f, 0.30f, 0.34f, 0.9f), accent * new Vector4(1.1f, 1.1f, 1.1f, 1f), _hoverT * 0.75f);
            renderer.DrawRoundedRectOutline(Vector2.Zero, cardSize, border, radius, 1.2f * scale, BlendMode.Solid);

            base.OnRender(renderer, font);
        }

        private sealed class CardTextLabel : TextLabel
        {
            public CardTextLabel()
            {
                IsInternal = true;
                CanBeEdited = false;
            }

            public override bool ProcessInput(bool inputConsumed = false) => false;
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
