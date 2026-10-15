using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// A generic UI control for selecting a string from a list.
    /// Displays the current selection and opens a dropdown overlay on click.
    /// </summary>
    public class ISelector : UIControl
    {
        public string Label { get; set; } = "Value";
        public List<string> Items { get; set; } = new List<string>();
        public int SelectedIndex { get; set; } = -1;
        public Action<int>? OnSelectedIndexChanged { get; set; }
        /// <summary>Icon shown when <see cref="Compact"/> replaces the text field.</summary>
        public Tex2D? Icon { get; set; }
        private bool _compact;
        private Vector2 _fullSize;
        /// <summary>Draw as one icon. Click still opens the value list.</summary>
        public bool Compact
        {
            get => _compact;
            set
            {
                if (_compact == value)
                    return;
                _compact = value;
                if (value)
                {
                    if (_fullSize.X < 1f)
                        _fullSize = Size;
                    Size = new Vector2(28f, 26f);
                }
                else if (_fullSize.X > 1f)
                    Size = _fullSize;
            }
        }

        private Dropdown? _activeDropdown;
        private float _hoverT;
        private float _openT;

        public ISelector()
        {
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(160, 30);
        }

        public string? SelectedItem => (SelectedIndex >= 0 && SelectedIndex < Items.Count) ? Items[SelectedIndex] : null;

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left)
                return;

            // Toggle closed if already open
            if (_activeDropdown != null)
            {
                _activeDropdown.Close();
                _activeDropdown = null;
                return;
            }

            if (Items.Count == 0)
                return;

            // Same pattern as EnumSelector: local position under this control, parented for
            // transform, SuppressOutsideClickOnce so the opening click does not instantly close it.
            var dropdownItems = new List<string>(Items);
            float initialHeight = Math.Min(240, dropdownItems.Count * 30 + 2);
            float dropW = Compact ? Math.Max(180f, Size.X) : Size.X;
            Vector2 dropPos = Compact ? FlyoutOrigin(dropW, initialHeight) : new Vector2(0, Size.Y);

            _activeDropdown = new Dropdown
            {
                Position = dropPos,
                Size = new Vector2(dropW, initialHeight),
                Items = dropdownItems,
                TextScale = TextScale > 0.01f ? TextScale : 0.7f,
                SuppressOutsideClickOnce = true,
                SelectedIndex = SelectedIndex
            };
            _activeDropdown.ScrollToIndex(SelectedIndex);

            _activeDropdown.OnClosed = () => { _activeDropdown = null; };
            _activeDropdown.OnItemSelected = (index) =>
            {
                if (index >= 0 && index < Items.Count)
                {
                    SelectedIndex = index;
                    OnSelectedIndexChanged?.Invoke(index);
                }
                _activeDropdown = null;
            };

            if (OwnerUI != null)
            {
                OwnerUI.AddOverlay(_activeDropdown);
                _activeDropdown.Parent = this;
            }
            else
            {
                AddChild(_activeDropdown);
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_activeDropdown != null && !_activeDropdown.IsVisible)
                _activeDropdown = null;
            float dt = Math.Max(0.0001f, (float)args.Time);
            _hoverT = UIAnim.Approach(_hoverT, IsHovered ? 1f : 0f, dt, UIAnim.Fast);
            _openT = UIAnim.Approach(_openT, _activeDropdown != null ? 1f : 0f, dt, UIAnim.Fast);
            if (Compact)
                Tooltip = Label + ": " + (SelectedItem ?? "None");
        }

        private Vector2 FlyoutOrigin(float dropW, float dropH)
        {
            if (OwnerUI == null)
                return new Vector2(Size.X + 4f, 0f);
            Vector2 abs = GetAbsolutePosition();
            bool openLeft = abs.X + Size.X + dropW + 8f > OwnerUI.Size.X;
            float x = openLeft ? -dropW - 4f : Size.X + 4f;
            float y = 0f;
            if (abs.Y + dropH > OwnerUI.Size.Y - 8f)
                y = Math.Min(0f, OwnerUI.Size.Y - 8f - dropH - abs.Y);
            return new Vector2(x, y);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            if (Compact)
            {
                float hot = Math.Max(_hoverT, _openT);
                Vector4 bg = Vector4.Lerp(theme.InputBgColor, theme.InputFocusedBgColor, hot * 0.85f);
                Vector4 border = Vector4.Lerp(theme.InputBorderColor, theme.ButtonSelectedBorderColor, hot);
                renderer.DrawRoundedRect(Vector2.Zero, Size, bg, 6f);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, 6f, 1f);
                if (Icon != null)
                {
                    float side = Math.Min(Size.X, Size.Y) * 0.62f;
                    renderer.DrawRect(new Vector2((Size.X - side) * 0.5f, (Size.Y - side) * 0.5f), new Vector2(side, side), theme.TextColor, Icon);
                }
                return;
            }

            // Using local coordinates (relative to Vector2.Zero)
            // because the renderer already has our world transform pushed.

            if (theme.FlatChrome)
            {
                float radius = Math.Min(6f, Size.Y * 0.5f);
                Vector4 bg = Vector4.Lerp(theme.InputBgColor, theme.InputFocusedBgColor, Math.Max(_hoverT, _openT) * 0.7f);
                Vector4 border = Vector4.Lerp(theme.InputBorderColor, theme.ButtonSelectedBorderColor, Math.Max(_hoverT * 0.55f, _openT));
                renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1f);

                if (font != null)
                {
                    string text = SelectedItem ?? "None";
                    float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
                    string prefix = Label + ": ";
                    Vector4 muted = theme.TextColor * new Vector4(1f, 1f, 1f, 0.55f);
                    font.DrawString(renderer, prefix, new Vector2(10, textY), TextScale, muted);
                    float prefixW = font.MeasureString(prefix, TextScale).X;
                    font.DrawString(renderer, text, new Vector2(10 + prefixW, textY), TextScale, theme.TextColor);
                    ChromeGlyphs.DrawChevron(renderer, new Vector2(Size.X - 14f, Size.Y * 0.5f), _openT, theme.TextColor * 0.65f);
                }
                return;
            }

            Vector4 topColor = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
            Vector4 bottomColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            if (IsHovered)
            {
                topColor *= 1.2f;
                bottomColor *= 1.2f;
            }
            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, topColor, bottomColor, null);

            Vector4 borderColor = IsHovered ? new Vector4(0.35f, 0.55f, 0.95f, 1.0f) : new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
            renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2, borderColor, 1.0f);

            if (font != null)
            {
                string text = SelectedItem ?? "None";
                float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;

                string prefix = Label + ": ";
                font.DrawString(renderer, prefix, new Vector2(10, textY), TextScale, new Vector4(1, 1, 1, 0.5f));

                float prefixW = font.MeasureString(prefix, TextScale).X;
                font.DrawString(renderer, text, new Vector2(10 + prefixW, textY), TextScale, Vector4.One);

                float arrowX = Size.X - 16;
                float arrowY = Size.Y * 0.5f;
                renderer.DrawLine(new Vector2(arrowX - 4, arrowY - 2), new Vector2(arrowX, arrowY + 2), Vector4.One * 0.6f, 1.5f);
                renderer.DrawLine(new Vector2(arrowX, arrowY + 2), new Vector2(arrowX + 4, arrowY - 2), Vector4.One * 0.6f, 1.5f);
            }
        }
    }
}
