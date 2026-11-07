using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Virtual3D.UI
{
    public class EnumSelector : UIControl
    {
        public Type EnumType { get; set; }
        public object SelectedValue { get; set; }
        /// <summary>When set, drawn instead of the selected enum label (multi-select mixed values).</summary>
        public string? ValueDisplayOverride { get; set; }
        public Action<object> OnValueChanged { get; set; }
        public bool ShowTypePrefix { get; set; } = true;
        /// <summary>Icon shown when <see cref="Compact"/> replaces the text field with a single button.</summary>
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
        /// <summary>When true, dropdown entries are ordered A–Z by their display label.</summary>
        public bool SortAlphabetically { get; set; }
        private Dropdown? _activeDropdown;
        private float _hoverT;
        private float _openT;

        public EnumSelector(Type enumType)
        {
            BackgroundColor = Vector4.Zero;
            if (!enumType.IsEnum) throw new ArgumentException("Type must be an enum");
            EnumType = enumType;
            // Set default
            var values = Enum.GetValues(enumType);
            if (values.Length > 0)
            {
                SelectedValue = values.GetValue(0)!;
            }

            TextScale = 0.72f;
            Size = GetPreferredSize();
        }

        /// <summary>Optional hook to localize enum member labels (set by the editor).</summary>
        public static Func<Type, object, string>? LabelFormatter { get; set; }

        /// <summary>Optional hook to localize the enum type prefix (set by the editor).</summary>
        public static Func<Type, string>? TypeLabelFormatter { get; set; }

        private static string FormatEnumLabel(object value) =>
            Regex.Replace(value.ToString() ?? "", "([a-z])([A-Z])", "$1 $2");

        private static string FormatTypeLabel(Type enumType) =>
            Regex.Replace(enumType.Name, "([a-z])([A-Z])", "$1 $2");

        private string GetEnumLabel(object value) =>
            LabelFormatter != null ? LabelFormatter(EnumType, value) : FormatEnumLabel(value);

        // Label of the selected value, reused while the value and the formatter are unchanged (it is needed every frame).
        private object? _cachedLabelValue;
        private object? _cachedLabelFormatter;
        private string _cachedLabel = "";

        private string CachedEnumLabel(object value)
        {
            var formatter = (object?)LabelFormatter;
            if (ReferenceEquals(value, _cachedLabelValue) && ReferenceEquals(formatter, _cachedLabelFormatter) && _cachedLabel.Length > 0)
                return _cachedLabel;
            _cachedLabelValue = value;
            _cachedLabelFormatter = formatter;
            _cachedLabel = GetEnumLabel(value);
            return _cachedLabel;
        }

        private string GetTypeLabel() =>
            TypeLabelFormatter != null ? TypeLabelFormatter(EnumType) : FormatTypeLabel(EnumType);

        private List<(object Value, string Label)> GetEntries()
        {
            var entries = Enum.GetValues(EnumType)
                .Cast<object>()
                .Select(v => (Value: v, Label: GetEnumLabel(v)))
                .ToList();

            if (SortAlphabetically)
                entries = entries.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();

            return entries;
        }

        public override Vector2 GetPreferredSize()
        {
            if (Compact)
                return new Vector2(28f, 26f);
            var font = GameUI.CurrentFont;
            if (font == null) return new Vector2(100, 30);

            float prefixW = ShowTypePrefix ? font.MeasureString(GetTypeLabel() + ": ", TextScale).X : 0;
            float maxValW = 0;
            foreach (var entry in GetEntries())
            {
                float w = font.MeasureString(entry.Label, TextScale).X;
                if (w > maxValW) maxValW = w;
            }

            return new Vector2(prefixW + maxValW + 40, 30); // 40 for padding + arrow
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                // Toggle off if already open
                if (_activeDropdown != null && _activeDropdown.Parent == this)
                {
                    _activeDropdown.Close();
                    _activeDropdown = null;
                    return;
                }

                var entries = GetEntries();
                var dropdownItems = entries.Select(e => e.Label).ToList();

                var font = GameUI.CurrentFont;
                float itemHeight = 30f;
                float maxLabelWidth = 0f;
                if (font != null)
                {
                    itemHeight = Math.Max(30f, font.Height * TextScale + 8f);
                    foreach (var entry in entries)
                    {
                        float w = font.MeasureString(entry.Label, TextScale).X;
                        if (w > maxLabelWidth) maxLabelWidth = w;
                    }
                }

                float dropdownHeight = Math.Min(240, dropdownItems.Count * itemHeight + 2);
                float dropdownWidth = Math.Max(Compact ? 160f : Size.X, maxLabelWidth + 36f);

                Vector2 dropdownPos;
                if (Compact)
                    dropdownPos = FlyoutOrigin(dropdownWidth, dropdownHeight);
                else
                {
                    dropdownPos = new Vector2(0, Size.Y);
                    if (OwnerUI != null)
                    {
                        Vector2 anchorAbs = GetAbsolutePosition();
                        float screenH = OwnerUI.Size.Y;
                        if (anchorAbs.Y + Size.Y + dropdownHeight > screenH - 8f)
                            dropdownPos = new Vector2(0, -dropdownHeight);
                    }
                }

                _activeDropdown = new Dropdown
                {
                    Position = dropdownPos,
                    Size = new Vector2(dropdownWidth, dropdownHeight),
                    Items = dropdownItems,
                    TextScale = this.TextScale,
                    ItemHeight = itemHeight,
                    SuppressOutsideClickOnce = true
                };

                int selectedIdx = -1;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (Equals(entries[i].Value, SelectedValue))
                    {
                        selectedIdx = i;
                        break;
                    }
                }
                _activeDropdown.SelectedIndex = selectedIdx;
                _activeDropdown.ScrollToIndex(selectedIdx);

                _activeDropdown.OnClosed = () => { _activeDropdown = null; };
                _activeDropdown.OnItemSelected = (index) =>
                {
                    if (index >= 0 && index < entries.Count)
                    {
                        ValueDisplayOverride = null;
                        SelectedValue = entries[index].Value;
                        OnValueChanged?.Invoke(SelectedValue);
                    }
                    _activeDropdown = null;
                };

                // Add to Overlays for rendering/clipping purposes, 
                // but set Parent manually to inherit 3D transformation context.
                if (OwnerUI != null)
                {
                    OwnerUI.AddOverlay(_activeDropdown);
                    _activeDropdown.Parent = this;
                }
                else
                {
                    // Fallback to hierarchy if OwnerUI is not yet set
                    AddChild(_activeDropdown);
                }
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
            if (Compact && SelectedValue != null)
                Tooltip = ShowTypePrefix ? GetTypeLabel() + ": " + CachedEnumLabel(SelectedValue) : CachedEnumLabel(SelectedValue);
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
                DrawCompact(renderer, theme);
                return;
            }
            if (theme.FlatChrome)
            {
                float radius = Math.Min(6f, Size.Y * 0.5f);
                Vector4 bg = Vector4.Lerp(theme.EnumBgColorTop, theme.InputFocusedBgColor, Math.Max(_hoverT, _openT) * 0.7f);
                Vector4 border = Vector4.Lerp(theme.EnumBorderColor, theme.EnumBorderHoverColor, Math.Max(_hoverT, _openT));
                if (_openT > 0.01f)
                    border = Vector4.Lerp(border, theme.ButtonSelectedBorderColor, _openT);
                renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1f);

                if (font != null && (SelectedValue != null || !string.IsNullOrEmpty(ValueDisplayOverride)))
                {
                    float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
                    float currentX = 8;
                    if (ShowTypePrefix && string.IsNullOrEmpty(ValueDisplayOverride))
                    {
                        string prefix = GetTypeLabel() + ": ";
                        font.DrawString(renderer, prefix, new Vector2(currentX, textY), TextScale, theme.TextColor * new Vector4(1, 1, 1, 0.55f));
                        currentX += font.MeasureString(prefix, TextScale).X;
                    }
                    string valueName = !string.IsNullOrEmpty(ValueDisplayOverride)
                        ? ValueDisplayOverride
                        : CachedEnumLabel(SelectedValue);
                    font.DrawString(renderer, valueName, new Vector2(currentX, textY), TextScale, theme.TextColor);
                    ChromeGlyphs.DrawChevron(renderer, new Vector2(Size.X - 14f, Size.Y * 0.5f), _openT, theme.TextColor * 0.65f);
                }
                return;
            }

            // Draw Background Gradient
            Vector4 topColor = GameUI.CurrentTheme.EnumBgColorTop;
            Vector4 bottomColor = GameUI.CurrentTheme.EnumBgColorBottom;
            if (IsHovered)
            {
                topColor = Vector4.Clamp(topColor * 1.15f, Vector4.Zero, Vector4.One);
                bottomColor = Vector4.Clamp(bottomColor * 1.15f, Vector4.Zero, Vector4.One);
            }
            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, topColor, bottomColor, null);
            
            // Draw Subtle Glass Edge (Top)
            renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, 1), new Vector4(1, 1, 1, 0.05f), null);

            // Draw Border
            Vector4 borderColor = IsHovered ? GameUI.CurrentTheme.EnumBorderHoverColor : GameUI.CurrentTheme.EnumBorderColor;
            renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2, borderColor, 1.0f);

            if (font != null && (SelectedValue != null || !string.IsNullOrEmpty(ValueDisplayOverride)))
            {
                float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
                float currentX = 8;

                if (ShowTypePrefix && string.IsNullOrEmpty(ValueDisplayOverride))
                {
                    string prefix = GetTypeLabel() + ": ";
                    font.DrawString(renderer, prefix, new Vector2(currentX, textY), TextScale, GameUI.CurrentTheme.TextColor * new Vector4(1, 1, 1, 0.55f));
                    currentX += font.MeasureString(prefix, TextScale).X;
                }
                
                // Draw Value
                string valueName = !string.IsNullOrEmpty(ValueDisplayOverride)
                    ? ValueDisplayOverride
                    : CachedEnumLabel(SelectedValue);
                font.DrawString(renderer, valueName, new Vector2(currentX, textY), TextScale, GameUI.CurrentTheme.TextColor);

                // Draw Dropdown Arrow
                float arrowSize = 10 * TextScale;
                float arrowX = Size.X - 16;
                float arrowY = Size.Y * 0.5f;
                
                // Simple triangle arrow
                renderer.DrawLine(new Vector2(arrowX - 4, arrowY - 2), new Vector2(arrowX, arrowY + 2), GameUI.CurrentTheme.TextColor * 0.7f, 1.5f);
                renderer.DrawLine(new Vector2(arrowX, arrowY + 2), new Vector2(arrowX + 4, arrowY - 2), GameUI.CurrentTheme.TextColor * 0.7f, 1.5f);
            }
        }

        private void DrawCompact(Draw2D renderer, UITheme theme)
        {
            float radius = 6f;
            float hot = Math.Max(_hoverT, _openT);
            Vector4 bg = Vector4.Lerp(theme.EnumBgColorTop, theme.InputFocusedBgColor, hot * 0.85f);
            Vector4 border = Vector4.Lerp(theme.EnumBorderColor, theme.ButtonSelectedBorderColor, hot);
            renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1f);
            if (Icon != null)
            {
                float side = Math.Min(Size.X, Size.Y) * 0.62f;
                renderer.DrawRect(new Vector2((Size.X - side) * 0.5f, (Size.Y - side) * 0.5f), new Vector2(side, side), theme.TextColor, Icon);
            }
            else if (GameUI.CurrentFont != null && SelectedValue != null)
            {
                string letter = CachedEnumLabel(SelectedValue);
                if (letter.Length > 1)
                    letter = letter.Substring(0, 1);
                var font = GameUI.CurrentFont;
                float scale = 0.7f;
                Vector2 sz = font.MeasureString(letter, scale);
                font.DrawString(renderer, letter, new Vector2((Size.X - sz.X) * 0.5f, (Size.Y - font.Height * scale) * 0.5f + font.Ascent * scale), scale, theme.TextColor);
            }
        }
    }
}
