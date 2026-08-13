using System;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Core;

namespace Virtual3D.UI
{
    public class IPostProcessEditor : IWindow
    {
        private ICategorySelector _categorySelector;
        private IPropertiesEditor _propEditor;
        private PostProcessManager? _manager;
        private PostProcess? _selectedEffect;

        private ISplitter _splitter;

        // Right-side container: preset bar on top, properties below
        private UIControl _rightPanel;
        private TextLabel _presetLabel;
        private IButton _presetButton;  // Click to open a Dropdown overlay
        private const float PRESET_BAR_HEIGHT = 36f;

        public IPostProcessEditor()
        {
            Title = "Post Processing";
            Size = new Vector2(450, 400);
            EnableScrollbar = false;
            ShowCloseButton = true;

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 130
            };

            // Left side: effect list
            _categorySelector = new ICategorySelector();
            _splitter.Control1 = _categorySelector;

            // Right side: transparent container
            _rightPanel = new UIControl
            {
                BackgroundColor = new Vector4(0, 0, 0, 0),
                ClipsContent = false
            };

            _presetLabel = new TextLabel
            {
                Text = "Preset:",
                Position = new Vector2(6, 8),
                Size = new Vector2(46, 20),
                TextColor = new Vector4(0.7f, 0.7f, 0.8f, 1f)
            };
            _rightPanel.AddChild(_presetLabel);

            _presetButton = new IButton
            {
                Text = "— Select Preset —",
                Position = new Vector2(56, 4),
                Size = new Vector2(200, 26)
            };
            _presetButton.OnClick = () => OpenPresetDropdown();
            _rightPanel.AddChild(_presetButton);

            _propEditor = new IPropertiesEditor { Position = new Vector2(0, PRESET_BAR_HEIGHT) };
            _rightPanel.AddChild(_propEditor);

            _splitter.Control2 = _rightPanel;
            _splitter.Position = new Vector2(1, 1);
            AddChild(_splitter);
        }

        private void OpenPresetDropdown()
        {
            if (_selectedEffect == null || _selectedEffect.Presets.Count == 0) return;

            // Calculate screen-space position using world matrix to support 3D transformation
            Matrix4 worldM = _presetButton.GetWorldMatrix();
            Vector4 localOffset = new Vector4(0, _presetButton.Size.Y + 2, 0, 1);
            Vector4 screenPos4 = localOffset * worldM;
            
            float invW = 1.0f / (screenPos4.W != 0 ? screenPos4.W : 1.0f);
            Vector2 finalPos = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);

            var dropdown = new Dropdown
            {
                Position = finalPos,
                Size = new Vector2(_presetButton.Size.X, 0)
            };

            foreach (var preset in _selectedEffect.Presets)
                dropdown.Items.Add(preset.Name);

            dropdown.OnItemSelected = (idx) =>
            {
                var preset = _selectedEffect?.Presets.ElementAtOrDefault(idx);
                if (preset == null) return;
                preset.Apply(_selectedEffect!);
                _presetButton.Text = preset.Name;
                _propEditor.TargetObject = null;
                _propEditor.TargetObject = _selectedEffect;
            };

            OwnerUI?.AddOverlay(dropdown);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = ShowTitleBar ? TitleBarHeight : 0;
            _splitter.Position = new Vector2(1, offset);
            _splitter.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);

            float rightWidth = _splitter.Size.X - _splitter.SplitPoint - 4;
            float rightHeight = _splitter.Size.Y;
            _rightPanel.Size = new Vector2(rightWidth, rightHeight);
            _presetButton.Size = new Vector2(rightWidth - 62, 26);
            _propEditor.Size = new Vector2(rightWidth, rightHeight - PRESET_BAR_HEIGHT);

            bool hasPresets = (_selectedEffect?.Presets?.Count ?? 0) > 0;
            _presetLabel.IsVisible = hasPresets;
            _presetButton.IsVisible = hasPresets;
            _propEditor.Position = new Vector2(0, hasPresets ? PRESET_BAR_HEIGHT : 0f);

            if (_manager != GameManager.CurrentMap?.PostProcesses)
            {
                _manager = GameManager.CurrentMap?.PostProcesses;
                RefreshList();
            }

            if (_manager != null)
            {
                foreach (var item in _categorySelector.Items)
                {
                    if (item.Tag is PostProcess effect && item.Checkbox != null)
                    {
                        if (item.Checkbox.IsChecked != effect.Enabled)
                            item.Checkbox.IsChecked = effect.Enabled;
                    }
                }
            }
        }

        private void SelectEffect(PostProcess effect)
        {
            _selectedEffect = effect;
            _propEditor.TargetObject = effect;
            _presetButton.Text = "— Select Preset —";
        }

        private void RefreshList()
        {
            _categorySelector.ClearItems();
            _propEditor.TargetObject = null;
            _selectedEffect = null;
            _presetButton.Text = "— Select Preset —";

            if (_manager == null) return;

            foreach (var effect in _manager.GetAll())
            {
                var item = _categorySelector.AddItem(effect.Name, () => SelectEffect(effect));
                item.Tag = effect;

                var cb = new ICheckbox { IsChecked = effect.Enabled, Size = new Vector2(16, 16) };
                cb.OnValueChanged = (v) => effect.Enabled = v;
                item.Checkbox = cb;
            }
        }
    }
}
