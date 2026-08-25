using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Editor-global settings (not per-scene). Currently hosts Display HDR controls.
    /// </summary>
    public class IGlobalSettingsDialog : IWindow
    {
        private const float FormPadding = 12f;
        private const float ContentLeftExtra = 5f; // keep text clear of the splitter grip

        private enum GlobalSettingsCategory
        {
            Hdr
        }

        private readonly Dictionary<GlobalSettingsCategory, IVBox> _categoryPanels = new();
        private ISplitter _splitter = null!;
        private ICategorySelector _categorySelector = null!;
        private UIControl _rightPanel = null!;
        private IScrollContainer _settingsScroll = null!;
        private GlobalSettingsCategory _activeCategory = GlobalSettingsCategory.Hdr;
        private float _formWidth = 420f;

        private ICheckbox _chkDisplayHdr = null!;
        private EnumSelector _selectHdrOutputMode = null!;
        private NumberInput _txtHdrPaperWhite = null!;
        private NumberInput _txtHdrMaxNits = null!;
        private NumberInput _txtHdrUiBrightness = null!;
        private TextLabel _lblHdrStatus = null!;
        private UIControl[] _hdrControls = Array.Empty<UIControl>();

        public IGlobalSettingsDialog()
        {
            Title = Loc.T("Global Settings");
            Size = new Vector2(640, 420);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            FooterHeight = 0;

            BuildCategoryPanels();

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                KeepSplitPointFixed = true,
                MinChildSize = 110f
            };

            _categorySelector = new ICategorySelector();
            foreach (GlobalSettingsCategory category in Enum.GetValues<GlobalSettingsCategory>())
            {
                var captured = category;
                var item = _categorySelector.AddItem(CategoryLabel(captured), () => SelectCategory(captured));
                if (captured == GlobalSettingsCategory.Hdr)
                    item.IsSelected = true;
            }
            _splitter.Control1 = _categorySelector;

            _rightPanel = new UIControl
            {
                ClipsContent = true
            };

            _settingsScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Position = Vector2.Zero
            };
            _rightPanel.AddChild(_settingsScroll);
            _splitter.Control2 = _rightPanel;
            AddChild(_splitter);

            SelectCategory(GlobalSettingsCategory.Hdr);
            UpdateHdrSectionEnabled();
            SyncFromEngine();
        }

        private void BuildCategoryPanels()
        {
            var hdr = CreateCategoryPanel(GlobalSettingsCategory.Hdr);
            hdr.AddChild(SectionLabel("Display HDR (Vulkan editor)"));
            hdr.AddChild(new TextLabel
            {
                Text = Loc.T("Applies to the whole editor window (SceneView + UI). Saved in editor config, not the scene.\n"
                     + "Defaults follow Windows HDR guidance: paper white ~200 nits (SDR ref), peak 1000, UI scale 1."),
                LabelTextStyle = LabelTextStyle.Hint,
                TextScale = 0.65f,
                Size = new Vector2(400, 48)
            });

            _chkDisplayHdr = AddCheckbox(hdr, "Enable Display HDR", HdrDisplay.Enable);
            _chkDisplayHdr.OnValueChanged = v =>
            {
                HdrDisplay.Enable = v;
                UpdateHdrSectionEnabled();
                ApplyAndPersist(recreateSwapchain: true);
            };

            var modeRow = AddEnumSelectorRow(hdr, "Output Mode", typeof(HdrOutputMode), HdrDisplay.PreferredMode, out _selectHdrOutputMode, out _);
            _selectHdrOutputMode.OnValueChanged = v =>
            {
                if (v is HdrOutputMode mode)
                {
                    HdrDisplay.PreferredMode = mode;
                    ApplyAndPersist(recreateSwapchain: true);
                }
            };

            _txtHdrPaperWhite = AddFloatField(hdr, "Paper White (nits)", HdrDisplay.PaperWhiteNits, 80f, 1000f);
            _txtHdrPaperWhite.OnTextChanged = _ => ApplyHdrFields();
            _txtHdrMaxNits = AddFloatField(hdr, "Max Display Nits", HdrDisplay.MaxNits, 200f, 10000f);
            _txtHdrMaxNits.OnTextChanged = _ => ApplyHdrFields();
            _txtHdrUiBrightness = AddFloatField(hdr, "UI Brightness", HdrDisplay.UiBrightness, 0.25f, 1.5f);
            _txtHdrUiBrightness.OnTextChanged = _ => ApplyHdrFields();

            _lblHdrStatus = new TextLabel
            {
                Text = HdrDisplay.StatusText,
                TextColor = new Vector4(0.65f, 0.7f, 0.75f, 1f),
                Size = new Vector2(400, 40)
            };
            hdr.AddChild(_lblHdrStatus);

            var btnReset = new IButton { Text = Loc.T("Reset to Default"), Size = new Vector2(140, 28), TextScale = 0.65f };
            btnReset.OnClick = () =>
            {
                HdrDisplay.ResetToDefaults();
                ApplyAndPersist(recreateSwapchain: true);
            };
            hdr.AddChild(btnReset);

            _hdrControls = new UIControl[] { modeRow, _txtHdrPaperWhite, _txtHdrMaxNits, _txtHdrUiBrightness };
        }

        private void ApplyHdrFields()
        {
            HdrDisplay.PaperWhiteNits = (float)_txtHdrPaperWhite.Value;
            HdrDisplay.MaxNits = (float)_txtHdrMaxNits.Value;
            HdrDisplay.UiBrightness = (float)_txtHdrUiBrightness.Value;
            HdrDisplay.ClampSettings();
            ApplyAndPersist(recreateSwapchain: false);
        }

        private void ApplyAndPersist(bool recreateSwapchain)
        {
            HdrDisplay.Apply(recreateSwapchain);
            EditorGlobals.SaveEditorConfig();
            SyncFromEngine();
        }

        private void UpdateHdrSectionEnabled()
        {
            bool enabled = _chkDisplayHdr != null && _chkDisplayHdr.IsChecked;
            foreach (var control in _hdrControls)
                control.IsEnabled = enabled;
        }

        private void SyncFromEngine()
        {
            HdrDisplay.RefreshStatusOnly();
            if (_chkDisplayHdr != null)
                _chkDisplayHdr.IsChecked = HdrDisplay.Enable;
            if (_selectHdrOutputMode != null && !Equals(_selectHdrOutputMode.SelectedValue, HdrDisplay.PreferredMode))
                _selectHdrOutputMode.SelectedValue = HdrDisplay.PreferredMode;
            if (_txtHdrPaperWhite != null && !_txtHdrPaperWhite.IsEditing)
                _txtHdrPaperWhite.SetValue(HdrDisplay.PaperWhiteNits, notify: false);
            if (_txtHdrMaxNits != null && !_txtHdrMaxNits.IsEditing)
                _txtHdrMaxNits.SetValue(HdrDisplay.MaxNits, notify: false);
            if (_txtHdrUiBrightness != null && !_txtHdrUiBrightness.IsEditing)
                _txtHdrUiBrightness.SetValue(HdrDisplay.UiBrightness, notify: false);
            if (_lblHdrStatus != null)
                _lblHdrStatus.Text = HdrDisplay.StatusText;
            UpdateHdrSectionEnabled();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            SyncThemeColors();
            float offset = ShowTitleBar ? TitleBarHeight : 0;
            _splitter.Position = new Vector2(1, offset);
            _splitter.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);
            if (_splitter.SplitPoint < 110f || _splitter.SplitPoint > _splitter.Size.X - 200f)
                _splitter.SplitPoint = 140f;

            float rightW = Math.Max(80f, _splitter.Size.X - _splitter.SplitPoint - 4);
            _rightPanel.Size = new Vector2(rightW, _splitter.Size.Y);
            _settingsScroll.Position = Vector2.Zero;
            _settingsScroll.Size = new Vector2(rightW, Math.Max(80f, _rightPanel.Size.Y));
            _formWidth = Math.Max(280f, rightW - FormPadding * 2f - ContentLeftExtra - 8f);

            if (_categoryPanels.TryGetValue(_activeCategory, out var panel))
            {
                ResizePanelRows(panel);
                float contentH = Math.Max(panel.GetContentHeight(), _settingsScroll.Size.Y);
                panel.Size = new Vector2(_formWidth + FormPadding * 2f + ContentLeftExtra, contentH);
                _settingsScroll.UpdateLayout();
            }

            if (_lblHdrStatus != null)
            {
                HdrDisplay.RefreshStatusOnly();
                _lblHdrStatus.Text = HdrDisplay.StatusText;
            }
        }

        private void SyncThemeColors()
        {
            _rightPanel.BackgroundColor = GameUI.CurrentTheme.PanelContentBgColor;
        }

        private void SelectCategory(GlobalSettingsCategory category)
        {
            _activeCategory = category;
            var panel = _categoryPanels[category];
            panel.Position = Vector2.Zero;
            _settingsScroll.SetContent(panel);
            ResizePanelRows(panel);
            float contentH = Math.Max(panel.GetContentHeight(), _settingsScroll.Size.Y);
            panel.Size = new Vector2(_formWidth + FormPadding * 2f + ContentLeftExtra, contentH);
            _settingsScroll.UpdateLayout();
        }

        private IVBox CreateCategoryPanel(GlobalSettingsCategory category)
        {
            var panel = new IVBox
            {
                Size = new Vector2(_formWidth + FormPadding * 2f + ContentLeftExtra, 600),
                Padding = new Vector4(FormPadding + ContentLeftExtra, FormPadding, FormPadding, FormPadding),
                Interval = 6,
                AutoSizeChildren = false,
                BackgroundColor = new Vector4(0, 0, 0, 0)
            };
            _categoryPanels[category] = panel;
            return panel;
        }

        private static string CategoryLabel(GlobalSettingsCategory category) => Loc.T(category switch
        {
            GlobalSettingsCategory.Hdr => "HDR",
            _ => category.ToString()
        });

        private static TextLabel SectionLabel(string text) => new TextLabel
        {
            Text = Loc.T(text),
            LabelTextStyle = LabelTextStyle.SectionHeader,
            TextScale = 0.78f,
            Size = new Vector2(360, 22)
        };

        private ICheckbox AddCheckbox(IVBox root, string label, bool isChecked)
        {
            var cb = new ICheckbox { Text = Loc.T(label), IsChecked = isChecked, Size = new Vector2(360, 24) };
            root.AddChild(cb);
            return cb;
        }

        private NumberInput AddFloatField(IVBox root, string label, float value, float min, float max)
        {
            var row = new IHBox { Interval = 8, AutoSizeChildren = false, Size = new Vector2(400, 28) };
            row.AddChild(new TextLabel { Text = Loc.T(label), Size = new Vector2(180, 28), TextScale = 0.7f });
            var input = new NumberInput { Value = value, Min = min, Max = max, Size = new Vector2(120, 26) };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private IHBox AddEnumSelectorRow(IVBox root, string label, Type enumType, object initialValue, out EnumSelector selector, out TextLabel valueLabel)
        {
            var row = new IHBox { Interval = 8, AutoSizeChildren = false, Size = new Vector2(400, 28) };
            row.AddChild(new TextLabel { Text = Loc.T(label), Size = new Vector2(180, 28), TextScale = 0.7f });
            selector = new EnumSelector(enumType)
            {
                Size = new Vector2(160, 26),
                TextScale = 0.72f,
                ShowTypePrefix = false,
                SelectedValue = initialValue
            };
            row.AddChild(selector);
            valueLabel = new TextLabel { Text = $"({initialValue})", Size = new Vector2(80, 26), TextScale = 0.65f };
            row.AddChild(valueLabel);
            root.AddChild(row);
            return row;
        }

        private static void ResizePanelRows(IVBox panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is IHBox row)
                    row.Size = new Vector2(Math.Max(row.Size.X, panel.Size.X - 8), row.Size.Y);
            }
        }
    }
}
