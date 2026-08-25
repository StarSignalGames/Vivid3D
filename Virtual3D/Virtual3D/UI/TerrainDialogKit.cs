using System;
using System.Globalization;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Shared styling, controls, and layout helpers for terrain creation dialogs.</summary>
    public static class TerrainDialogKit
    {
        public static readonly Vector4 AccentPrimary = new(0.16f, 0.48f, 0.38f, 1f);
        public static readonly Vector4 AccentPrimaryHover = new(0.20f, 0.58f, 0.46f, 1f);
        public static readonly Vector4 AccentSecondary = new(0.22f, 0.38f, 0.62f, 1f);
        public static readonly Vector4 AccentMuted = new(0.45f, 0.72f, 0.95f, 1f);
        public static readonly Vector4 ChipNormal = new(0.20f, 0.22f, 0.28f, 1f);
        public static readonly Vector4 ChipHover = new(0.26f, 0.28f, 0.36f, 1f);
        public static readonly Vector4 ChipSelected = new(0.18f, 0.36f, 0.52f, 1f);

        // Form grid — fixed columns keep every row pixel-aligned.
        public const float FormLabelW = 108f;
        public const float FormInputW = 122f;
        public const float FormSuffixW = 20f;
        public const float FormGap = 10f;
        public const float FormRowH = 28f;
        public const float PanelInset = 12f;

        public const int PreviewPixels = 256;

        public static void ApplyChrome(IWindow window, string title, Vector2 size, bool resizable = false, bool noDockingAllowed = false, bool noResizing = false)
        {
            window.Title = Loc.T(title);
            window.Size = size;
            window.ShowCloseButton = true;
            window.IsResizable = resizable;
            window.NoResizing = noResizing;
            window.IsDraggable = true;
            window.GlassTitleBar = true;
            window.GlassContent = true;
            window.ShowShadow = true;
            window.BackgroundColor = new Vector4(0.10f, 0.10f, 0.12f, 1f);
            window.NoDockingAllowed = noDockingAllowed;
        }

        public static UIControl VGap(float height) =>
            new() { Size = new Vector2(1, height), CanBeEdited = false };

        public static ILabel Subtitle(string text, float width) =>
            new(Loc.T(text))
            {
                Size = new Vector2(width, 30),
                TextScale = 0.64f,
                Muted = true,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 4)
            };

        public static ILabel SectionTitle(string text, float width) =>
            new(Loc.T(text))
            {
                Size = new Vector2(width, 16),
                TextScale = 0.68f,
                TextColor = AccentMuted,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 5)
            };

        public static ILabel Summary(string text, float width) =>
            new(Loc.T(text))
            {
                Size = new Vector2(width, 18),
                TextScale = 0.62f,
                Muted = true,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 2)
            };

        public static UIControl Divider(float width) =>
            new() { Size = new Vector2(width, 1), BackgroundColor = new Vector4(1, 1, 1, 0.08f), CanBeEdited = false };

        public static float FormRowWidth => FormLabelW + FormGap + FormInputW + FormGap + FormSuffixW;

        public static IInsetPanel WrapSection(float width, float height, UIControl content, float inset = PanelInset)
        {
            var panel = new IInsetPanel { Size = new Vector2(width, height) };
            content.Position = new Vector2(inset, inset);
            content.Size = new Vector2(width - inset * 2, height - inset * 2);
            panel.AddChild(content);
            return panel;
        }

        public static NumberInput AddNumberField(
            IVBox parent, string label, float defVal, float min, float max,
            bool integerMode = false, float rowWidth = 0f,
            string? suffix = null, float increment = 1f, int decimalPlaces = 3)
        {
            float width = rowWidth > 0 ? rowWidth : FormRowWidth;
            var row = new IHBox
            {
                Size = new Vector2(width, FormRowH),
                Interval = FormGap,
                AutoSizeChildren = false,
                VerticalAlignment = VAlignment.Center
            };

            row.AddChild(new TextLabel
            {
                Text = Loc.T(label),
                Size = new Vector2(FormLabelW, FormRowH),
                TextScale = 0.74f,
                HorizontalAlignment = UIAlignment.Right
            });

            var input = new NumberInput
            {
                Text = integerMode ? ((int)defVal).ToString(CultureInfo.InvariantCulture)
                    : defVal.ToString(CultureInfo.InvariantCulture),
                DefaultValue = defVal,
                Min = min,
                Max = max,
                IntegerMode = integerMode,
                Increment = increment,
                DecimalPlaces = decimalPlaces,
                Size = new Vector2(FormInputW, 26),
                TextScale = 0.76f
            };
            row.AddChild(input);

            if (suffix != null)
            {
                row.AddChild(new TextLabel
                {
                    Text = suffix,
                    Size = new Vector2(FormSuffixW, FormRowH),
                    TextScale = 0.68f,
                    TextColor = new Vector4(0.55f, 0.58f, 0.64f, 1f),
                    HorizontalAlignment = UIAlignment.Left
                });
            }
            else
            {
                row.AddChild(new UIControl { Size = new Vector2(FormSuffixW, 1), CanBeEdited = false });
            }

            parent.AddChild(row);
            return input;
        }

        public static ICheckbox AddCheckboxField(IVBox parent, string label, bool initial, float rowWidth = 0f)
        {
            float width = rowWidth > 0 ? rowWidth : FormRowWidth;
            var row = new IHBox
            {
                Size = new Vector2(width, 24),
                Interval = 8,
                AutoSizeChildren = false,
                VerticalAlignment = VAlignment.Center
            };
            row.AddChild(new UIControl { Size = new Vector2(FormLabelW, 1), CanBeEdited = false });
            var box = new ICheckbox { Size = new Vector2(24, 24), IsChecked = initial, Text = Loc.T(label), TextScale = 0.72f };
            row.AddChild(box);
            parent.AddChild(row);
            return box;
        }

        public static EnumSelector AddEnumField(IVBox parent, string label, Type enumType, Enum initial, float rowWidth = 0f)
        {
            float width = rowWidth > 0 ? rowWidth : FormRowWidth;
            var row = new IHBox
            {
                Size = new Vector2(width, FormRowH),
                Interval = FormGap,
                AutoSizeChildren = false,
                VerticalAlignment = VAlignment.Center
            };

            row.AddChild(new TextLabel
            {
                Text = Loc.T(label),
                Size = new Vector2(FormLabelW, FormRowH),
                TextScale = 0.74f,
                HorizontalAlignment = UIAlignment.Right
            });

            var selector = new EnumSelector(enumType)
            {
                ShowTypePrefix = false,
                SelectedValue = initial,
                Size = new Vector2(width - FormLabelW - FormGap - FormSuffixW, 24),
                TextScale = 0.72f
            };
            row.AddChild(selector);
            row.AddChild(new UIControl { Size = new Vector2(FormSuffixW, 1), CanBeEdited = false });
            parent.AddChild(row);
            return selector;
        }

        public static void AddPresetRow(IVBox parent, float width, (string label, Action apply)[] presets)
        {
            var row = new IHBox { Size = new Vector2(width, 30), Interval = 6, AutoSizeChildren = false };
            IButton? selected = null;
            foreach (var preset in presets)
            {
                var chip = new IButton
                {
                    Text = Loc.T(preset.label),
                    Size = new Vector2(Math.Max(72, Loc.T(preset.label).Length * 7.5f + 20), 28),
                    TextScale = 0.72f,
                    Color = ChipNormal,
                    HoverColor = ChipHover
                };
                chip.OnClick = () =>
                {
                    if (selected != null)
                    {
                        selected.IsSelected = false;
                        selected.Color = ChipNormal;
                    }
                    chip.IsSelected = true;
                    chip.Color = ChipSelected;
                    selected = chip;
                    preset.apply();
                };
                row.AddChild(chip);
            }
            parent.AddChild(row);
        }

        public static RangedSliderRow AddSliderField(
            IVBox parent, string label, float initial, float min, float max,
            Action<float>? onChanged = null, float labelWidth = FormLabelW, float rowWidth = 0f,
            bool integerDisplay = false)
        {
            float width = rowWidth > 0 ? rowWidth : FormRowWidth + 80f;
            var row = new RangedSliderRow(label, initial, min, max, width, labelWidth, integerDisplay);
            row.OnValueChanged = onChanged;
            parent.AddChild(row);
            return row;
        }

        public static IHBox CreateActionBar(float width, Action onCancel, Action onCreate, string createLabel = "Create Terrain")
        {
            var row = new IHBox
            {
                Size = new Vector2(width, 32),
                Interval = 10,
                AutoSizeChildren = false,
                VerticalAlignment = VAlignment.Center
            };
            row.AddChild(new UIControl { Size = new Vector2(1, 1) });

            var cancel = new IButton
            {
                Text = Loc.T("Cancel"),
                Size = new Vector2(96, 30),
                TextScale = 0.78f,
                Color = new Vector4(0.22f, 0.22f, 0.26f, 1f),
                HoverColor = new Vector4(0.30f, 0.30f, 0.36f, 1f)
            };
            cancel.OnClick = onCancel;

            var create = new IButton
            {
                Text = Loc.T(createLabel),
                Size = new Vector2(Math.Max(132, Loc.T(createLabel).Length * 7.5f + 40), 30),
                TextScale = 0.78f,
                Color = AccentPrimary,
                HoverColor = AccentPrimaryHover
            };
            create.OnClick = onCreate;

            row.AddChild(cancel);
            row.AddChild(create);
            return row;
        }

        public static bool TryParseInt(NumberInput input, out int value)
        {
            input.CommitPendingEdit();
            return int.TryParse(input.Text, out value);
        }

        public static bool TryParseFloat(NumberInput input, out float value)
        {
            input.CommitPendingEdit();
            return float.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public static void LinkSquare(NumberInput primary, NumberInput secondary, ICheckbox linkToggle, bool linkResolution = false, NumberInput? resPrimary = null, NumberInput? resSecondary = null)
        {
            void SyncSecondaryFromPrimary()
            {
                if (!linkToggle.IsChecked) return;
                if (TryParseFloat(primary, out float v))
                    secondary.SetValue(v, notify: true);
                if (linkResolution && resPrimary != null && resSecondary != null && TryParseInt(resPrimary, out int r))
                    resSecondary.SetValue(r, notify: true);
            }

            primary.OnTextChanged += _ => SyncSecondaryFromPrimary();
            if (linkResolution && resPrimary != null && resSecondary != null)
                resPrimary.OnTextChanged += _ => { if (linkToggle.IsChecked && TryParseInt(resPrimary, out int r)) resSecondary.SetValue(r, notify: true); };
        }
    }

    public class TerrainPreviewControl : UIControl
    {
        private Tex2D? _texture;
        private string _caption = "Preview";
        private string _detail = "";

        public TerrainPreviewControl()
        {
            BackgroundColor = new Vector4(0.06f, 0.06f, 0.08f, 1f);
            CanBeEdited = false;
        }

        public void SetPreviewData(byte[] rgba, int w, int h, string? caption = null, string? detail = null)
        {
            if (_texture == null || _texture.Width != w || _texture.Height != h)
            {
                _texture?.Dispose();
                _texture = Tex2D.CreateUiIcon(w, h, rgba);
            }
            else if (_texture.VulkanTexture != null)
            {
                _texture.Update(rgba);
            }
            else
            {
                _texture.Dispose();
                _texture = Tex2D.CreateUiIcon(w, h, rgba);
            }

            _texture.EnsureGpuUpload();

            if (caption != null) _caption = caption;
            if (detail != null) _detail = detail;
        }

        public void Clear(string message = "No preview")
        {
            _texture = null;
            _caption = message;
            _detail = "";
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            DrawCheckerboard(renderer);
            if (_texture != null)
                renderer.DrawRect(Vector2.Zero, Size, Vector4.One, _texture);

            var theme = GameUI.CurrentTheme;
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, theme.InputBorderColor * new Vector4(1, 1, 1, 0.9f), theme.ButtonCornerRadius, 1.2f, BlendMode.Alpha);

            float stripH = 34f;
            renderer.DrawRect(new Vector2(0, Size.Y - stripH), new Vector2(Size.X, stripH), new Vector4(0, 0, 0, 0.55f), null, BlendMode.Alpha);

            Font? drawFont = theme.Font ?? font;
            if (drawFont == null) return;

            drawFont.DrawString(renderer, _caption, new Vector2(10, Size.Y - stripH + 12), 0.68f, new Vector4(0.92f, 0.94f, 0.96f, 1f));
            if (!string.IsNullOrEmpty(_detail))
            {
                Vector2 detailSize = drawFont.MeasureString(_detail, 0.58f);
                drawFont.DrawString(renderer, _detail, new Vector2(Size.X - detailSize.X - 10, Size.Y - stripH + 20), 0.58f, new Vector4(0.65f, 0.70f, 0.78f, 1f));
            }
        }

        private void DrawCheckerboard(Draw2D renderer)
        {
            const int cell = 8;
            var dark = new Vector4(0.11f, 0.11f, 0.13f, 1f);
            var light = new Vector4(0.14f, 0.14f, 0.17f, 1f);
            int cols = Math.Max(1, (int)(Size.X / cell));
            int rows = Math.Max(1, (int)(Size.Y / cell));
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var c = ((x + y) & 1) == 0 ? dark : light;
                    renderer.DrawRect(new Vector2(x * cell, y * cell), new Vector2(cell, cell), c, null, BlendMode.Solid);
                }
            }
        }
    }

    public class HeightmapImportZone : UIControl
    {
        public Action? OnBrowse;

        public HeightmapImportZone()
        {
            Size = new Vector2(240, 80);
            CanBeEdited = true;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
                OnBrowse?.Invoke();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            bool hovered = IsVisible && IsEnabled && UpdateLocalMouseHit();
            Vector4 bgTop = hovered ? new Vector4(0.16f, 0.20f, 0.26f, 1f) : new Vector4(0.12f, 0.14f, 0.18f, 1f);
            Vector4 bgBottom = hovered ? new Vector4(0.13f, 0.16f, 0.21f, 1f) : new Vector4(0.09f, 0.10f, 0.13f, 1f);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, theme.ButtonCornerRadius, BlendMode.Alpha);
            Vector4 border = hovered ? TerrainDialogKit.AccentSecondary : theme.InputBorderColor * new Vector4(1, 1, 1, 0.75f);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, theme.ButtonCornerRadius, 1.2f, BlendMode.Alpha);

            Font? drawFont = theme.Font ?? font;
            if (drawFont == null) return;

            string title = hovered ? Loc.T("Click to browse…") : Loc.T("Import Height Map");
            string sub = Loc.T("PNG · JPG · BMP · TGA");
            Vector2 titleSize = drawFont.MeasureString(title, 0.76f);
            drawFont.DrawString(renderer, title, new Vector2((Size.X - titleSize.X) * 0.5f, Size.Y * 0.36f), 0.76f, new Vector4(0.88f, 0.91f, 0.95f, 1f));
            Vector2 subSize = drawFont.MeasureString(sub, 0.60f);
            drawFont.DrawString(renderer, sub, new Vector2((Size.X - subSize.X) * 0.5f, Size.Y * 0.60f), 0.60f, new Vector4(0.55f, 0.60f, 0.68f, 1f));
        }
    }

    public class RangedSliderRow : UIControl
    {
        private readonly ISlider _slider;
        private readonly NumberInput _input;
        private readonly float _min;
        private readonly float _max;
        private readonly bool _integerDisplay;
        private bool _syncing;

        public Action<float>? OnValueChanged;

        public NumberInput Input => _input;

        public RangedSliderRow(string label, float initial, float min, float max, float rowWidth, float labelWidth, bool integerDisplay)
        {
            _min = min;
            _max = max;
            _integerDisplay = integerDisplay;
            Size = new Vector2(rowWidth, TerrainDialogKit.FormRowH);
            AcceptsChildren = true;
            CanBeEdited = false;

            var labelCtrl = new TextLabel
            {
                Text = Loc.T(label),
                Size = new Vector2(labelWidth, TerrainDialogKit.FormRowH),
                TextScale = 0.74f,
                HorizontalAlignment = UIAlignment.Right,
                Position = Vector2.Zero
            };
            _slider = new ISlider { Size = new Vector2(rowWidth - labelWidth - 92, 24), Position = new Vector2(labelWidth + 8, 2), Value = ToSlider(initial) };
            _input = new NumberInput
            {
                Size = new Vector2(72, 26),
                Position = new Vector2(rowWidth - 76, 1),
                Min = min,
                Max = max,
                IntegerMode = integerDisplay,
                DecimalPlaces = integerDisplay ? 0 : 2,
                Increment = integerDisplay ? 1f : 0.05f,
                TextScale = 0.72f
            };
            _input.SetValue(initial, notify: false);

            _slider.OnValueChanged = v => { if (!_syncing) SetFromSlider(v, notify: true); };
            _input.OnTextChanged += _ => { if (!_syncing) SetFromInput(notify: true); };

            AddChild(labelCtrl);
            AddChild(_slider);
            AddChild(_input);
        }

        public float Value
        {
            get { TerrainDialogKit.TryParseFloat(_input, out float v); return v; }
            set => SetValue(value, notify: false);
        }

        public void SetValue(float value, bool notify)
        {
            value = Math.Clamp(value, _min, _max);
            _syncing = true;
            _slider.Value = ToSlider(value);
            _input.SetValue(value, notify: false);
            _syncing = false;
            if (notify) OnValueChanged?.Invoke(value);
        }

        private void SetFromSlider(float t, bool notify)
        {
            float value = _min + t * (_max - _min);
            if (_integerDisplay) value = MathF.Round(value);
            SetValue(value, notify);
        }

        private void SetFromInput(bool notify)
        {
            if (!TerrainDialogKit.TryParseFloat(_input, out float value)) return;
            SetValue(value, notify);
        }

        private float ToSlider(float value) =>
            _max > _min ? Math.Clamp((value - _min) / (_max - _min), 0f, 1f) : 0f;
    }
}
