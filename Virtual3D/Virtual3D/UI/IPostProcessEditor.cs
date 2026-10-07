using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Core;
using Virtual3D.Draw;
using VirtualEditor.Localization;

namespace Virtual3D.UI
{
    /// <summary>
    /// Floating post-process settings: effect list (left) + public properties of the
    /// selected effect (right). Binds to <see cref="GameRenderer.InstancePostProcesses"/>
    /// in the 3D editor, or the map <see cref="PostProcessManager"/> in the map editor.
    /// </summary>
    public class IPostProcessEditor : IWindow
    {
        private ICategorySelector _categorySelector;
        private IPropertiesEditor _propEditor;
        private PostProcess? _selectedEffect;
        private IReadOnlyList<PostProcess>? _boundList;
        private PostProcessManager? _boundMapManager;

        private ISplitter _splitter;
        private bool _splitInitialized;

        private UIControl _rightPanel;
        private TextLabel _presetLabel;
        private IButton _presetButton;
        private int _activePresetIndex = -1;
        private const float PRESET_BAR_HEIGHT = 36f;
        private const float LEFT_PANE_WIDTH = 160f;

        public IPostProcessEditor()
        {
            Title = Loc.T("Post Processes");
            Size = new Vector2(520, 420);
            EnableScrollbar = false;
            ShowCloseButton = true;

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                KeepSplitPointFixed = true,
                SplitPoint = 0.32f
            };

            _categorySelector = new ICategorySelector();
            _splitter.Control1 = _categorySelector;

            _rightPanel = new UIControl
            {
                BackgroundColor = new Vector4(0, 0, 0, 0),
                ClipsContent = true
            };

            _presetLabel = new TextLabel
            {
                Text = Loc.T("Preset:"),
                Position = new Vector2(6, 8),
                Size = new Vector2(46, 20),
                TextColor = new Vector4(0.7f, 0.7f, 0.8f, 1f)
            };
            _rightPanel.AddChild(_presetLabel);

            _presetButton = new IButton
            {
                Text = Loc.T("— Select Preset —"),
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

            Matrix4 worldM = _presetButton.GetWorldMatrix();
            Vector4 localOffset = new Vector4(0, _presetButton.Size.Y + 2, 0, 1);
            Vector4 screenPos4 = localOffset * worldM;

            float invW = 1.0f / (screenPos4.W != 0 ? screenPos4.W : 1.0f);
            Vector2 finalPos = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);

            float itemH = 30f;
            float dropH = Math.Min(240f, _selectedEffect.Presets.Count * itemH + 2f);
            var dropdown = new Dropdown
            {
                Position = finalPos,
                Size = new Vector2(_presetButton.Size.X, dropH),
                ItemHeight = itemH,
                SuppressOutsideClickOnce = true
            };

            int currentIdx = _activePresetIndex;
            for (int i = 0; i < _selectedEffect.Presets.Count; i++)
            {
                string label = Loc.T(_selectedEffect.Presets[i].Name);
                dropdown.Items.Add(label);
                if (currentIdx < 0 && string.Equals(_presetButton.Text, label, StringComparison.Ordinal))
                    currentIdx = i;
            }

            dropdown.SelectedIndex = currentIdx;
            dropdown.ScrollToIndex(currentIdx);

            dropdown.OnItemSelected = (idx) =>
            {
                var preset = _selectedEffect?.Presets.ElementAtOrDefault(idx);
                if (preset == null) return;
                preset.Apply(_selectedEffect!);
                _activePresetIndex = idx;
                _presetButton.Text = Loc.T(preset.Name);
                _propEditor.TargetObject = null;
                _propEditor.TargetObject = _selectedEffect;
                GameRenderer.InvalidateAllCaches();
            };

            OwnerUI?.AddOverlay(dropdown);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = ShowTitleBar ? TitleBarHeight : 0;
            _splitter.Position = new Vector2(1, offset);
            _splitter.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);

            // SplitPoint=160 at construct time was ignored (splitter size was 0 → ratio 0.5).
            // Prop editor then sized to "full width - 0.5", overflowing the right pane.
            if (!_splitInitialized && _splitter.Size.X > LEFT_PANE_WIDTH + 80f)
            {
                _splitter.SplitPoint = LEFT_PANE_WIDTH;
                _splitInitialized = true;
            }

            float rightWidth = Math.Max(1f, _rightPanel.Size.X);
            float rightHeight = Math.Max(1f, _rightPanel.Size.Y);
            _presetButton.Size = new Vector2(Math.Max(80f, rightWidth - 62), 26);
            _propEditor.Size = new Vector2(rightWidth, Math.Max(1f, rightHeight - PRESET_BAR_HEIGHT));

            bool hasPresets = (_selectedEffect?.Presets?.Count ?? 0) > 0;
            _presetLabel.IsVisible = hasPresets;
            _presetButton.IsVisible = hasPresets;
            _propEditor.Position = new Vector2(0, hasPresets ? PRESET_BAR_HEIGHT : 0f);

            if (TryRefreshBinding())
                RefreshList();

            foreach (var item in _categorySelector.Items)
            {
                if (item.Tag is PostProcess effect && item.Checkbox != null)
                {
                    if (item.Checkbox.IsChecked != effect.Enabled)
                        item.Checkbox.IsChecked = effect.Enabled;
                }
            }
        }

        /// <summary>
        /// Prefer the active 3D <see cref="GameRenderer"/> post stack; otherwise the map manager.
        /// Returns true when the bound source changed and the list must rebuild.
        /// </summary>
        private bool TryRefreshBinding()
        {
            var rendererList = GameRenderer.PostProcesses;
            if (rendererList != null)
            {
                if (!ReferenceEquals(_boundList, rendererList) || _boundMapManager != null)
                {
                    _boundList = rendererList;
                    _boundMapManager = null;
                    return true;
                }
                return false;
            }

            var mapManager = GameManager.CurrentMap?.PostProcesses;
            if (!ReferenceEquals(_boundMapManager, mapManager) || _boundList != null)
            {
                _boundMapManager = mapManager;
                _boundList = null;
                return true;
            }
            return false;
        }

        private IEnumerable<PostProcess> EnumerateEffects()
        {
            if (_boundList != null)
                return _boundList;
            if (_boundMapManager != null)
                return _boundMapManager.GetAll();
            return Array.Empty<PostProcess>();
        }

        private void SelectEffect(PostProcess effect)
        {
            _selectedEffect = effect;
            _propEditor.TargetObject = effect;
            _activePresetIndex = -1;
            _presetButton.Text = Loc.T("— Select Preset —");
        }

        private void RefreshList()
        {
            _categorySelector.ClearItems();
            _propEditor.TargetObject = null;
            _selectedEffect = null;
            _presetButton.Text = Loc.T("— Select Preset —");

            foreach (var effect in EnumerateEffects())
            {
                var item = _categorySelector.AddItem(Loc.T(effect.Name), () => SelectEffect(effect));
                item.Tag = effect;

                var cb = new ICheckbox { IsChecked = effect.Enabled, Size = new Vector2(16, 16) };
                cb.OnValueChanged = (v) =>
                {
                    effect.Enabled = v;
                    // SceneView idle-skips 3D — must bump ContentEpoch or bloom/flare never re-record.
                    GameRenderer.InvalidateAllCaches();
                };
                item.Checkbox = cb;
            }
        }
    }
}
