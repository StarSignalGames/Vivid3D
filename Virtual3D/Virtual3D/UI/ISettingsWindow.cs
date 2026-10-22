using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public enum SettingsPage
    {
        Render,
        Global,
        Engine,
        Editor,
        Project,
        Scene,
        Gui,
        Meshlets
    }

    /// <summary>
    /// Tools → Settings. Setting types sit on the left; the properties editor fills the right.
    /// </summary>
    public class ISettingsWindow : IWindow
    {
        private const float LeftWidth = 200f;
        private const float PresetBar = 36f;

        private readonly ISplitter _splitter;
        private readonly ICategorySelector _categories;
        private readonly UIControl _right;
        private readonly IPropertiesEditor _editor;
        private readonly TextLabel _presetLabel;
        private readonly IButton _presetButton;
        private readonly RenderSettingsSheet _render = new();
        private readonly GlobalSettingsSheet _global = new();
        private readonly GuiSettingsSheet _gui = new();
        private readonly MeshletsSettingsSheet _meshlets = new();
        private bool _splitReady;
        private int _seenRenderRevision;
        private int _effectStamp = int.MinValue;
        private SettingsPage _page = SettingsPage.Render;
        private string? _subFilter;
        private PostProcess? _effect;
        private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
        private int _presetIndex = -1;

        public SettingsPage ActivePage => _page;

        public ISettingsWindow()
        {
            Title = Loc.T("Settings");
            Size = new Vector2(860, 560);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            FooterHeight = 0;

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                KeepSplitPointFixed = true,
                MinChildSize = 140f
            };
            _categories = new ICategorySelector();
            _splitter.Control1 = _categories;

            _right = new UIControl { ClipsContent = true };
            _presetLabel = new TextLabel
            {
                Text = Loc.T("Preset:"),
                Position = new Vector2(8, 8),
                Size = new Vector2(48, 20),
                TextColor = new Vector4(0.7f, 0.7f, 0.8f, 1f),
                IsVisible = false
            };
            _presetButton = new IButton
            {
                Text = Loc.T("— Select Preset —"),
                Position = new Vector2(60, 4),
                Size = new Vector2(220, 26),
                IsVisible = false
            };
            _presetButton.OnClick = OpenPresetDropdown;
            _editor = new IPropertiesEditor { Position = Vector2.Zero };
            _editor.EmptyTargetCaption = Loc.T("Open a scene to edit these settings");
            _right.AddChild(_presetLabel);
            _right.AddChild(_presetButton);
            _right.AddChild(_editor);
            _splitter.Control2 = _right;
            AddChild(_splitter);

            IsVisible = false;
            IsEnabled = false;
        }

        public void Show(SettingsPage page)
        {
            IsVisible = true;
            IsEnabled = true;
            _page = page;
            _effect = null;
            _subFilter = null;
            _effectStamp = int.MinValue;
            RebuildCategories();
            Bind();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float offset = ShowTitleBar ? TitleBarHeight : 0f;
            _splitter.Position = new Vector2(1, offset);
            _splitter.Size = new Vector2(Math.Max(2f, Size.X - 2f), Math.Max(2f, Size.Y - offset - 1f));
            if (!_splitReady && _splitter.Size.X > LeftWidth + 200f)
            {
                _splitter.SplitPoint = LeftWidth;
                _splitReady = true;
            }

            float rightW = Math.Max(1f, _right.Size.X);
            float rightH = Math.Max(1f, _right.Size.Y);
            bool presets = _effect != null && _effect.Presets.Count > 0;
            _presetLabel.IsVisible = presets;
            _presetButton.IsVisible = presets;
            _presetButton.Size = new Vector2(Math.Max(80f, rightW - 70f), 26f);
            float editorY = presets ? PresetBar : 0f;
            _editor.Position = new Vector2(0f, editorY);
            _editor.Size = new Vector2(rightW, Math.Max(1f, rightH - editorY));

            int stamp = EffectStamp();
            if (stamp != _effectStamp)
                RebuildCategories();

            foreach (var item in _categories.Items)
            {
                if (item.Tag is PostProcess effect && item.Checkbox != null && item.Checkbox.IsChecked != effect.Enabled)
                    item.Checkbox.IsChecked = effect.Enabled;
            }

            if (ReferenceEquals(_editor.TargetObject, _render) && _render.Revision != _seenRenderRevision)
            {
                _seenRenderRevision = _render.Revision;
                _editor.RebuildUI();
            }
        }

        private void RebuildCategories()
        {
            PostProcess? keepEffect = _effect;
            string? keepSub = _subFilter;
            SettingsPage keepPage = _page;
            _categories.ClearItems();

            AddGroup(Loc.T("Render"), SettingsPage.Render, _render, IPropertiesEditor.DiscoverCategories(_render));
            AddGroup(Loc.T("Meshlets"), SettingsPage.Meshlets, _meshlets, IPropertiesEditor.DiscoverCategories(_meshlets));
            AddGroup(Loc.T("Global"), SettingsPage.Global, _global, IPropertiesEditor.DiscoverCategories(_global));

            var effects = EnumerateEffects().ToList();
            _effectStamp = EffectStamp(effects);
            string postTitle = Loc.T("Post Processes");
            AddHeader(postTitle, () =>
            {
                if (effects.Count == 0)
                    return;
                SelectEffect(effects[0]);
            });
            if (effects.Count == 0)
            {
                var empty = _categories.AddItem(Loc.T("None"), () =>
                {
                    _page = SettingsPage.Render;
                    _effect = null;
                    _subFilter = null;
                    _editor.GroupTitle = Loc.T("Post Processes");
                    _editor.CategoryFilter = null;
                    _editor.EmptyTargetCaption = Loc.T("No post processes on this view");
                    _editor.TargetObject = null;
                });
                empty.Indent = 12f;
                empty.GroupKey = postTitle;
            }
            else
            {
                foreach (var effect in effects)
                {
                    var captured = effect;
                    var item = _categories.AddItem(Loc.T(effect.Name), () => SelectEffect(captured));
                    item.Tag = effect;
                    item.Indent = 12f;
                    item.GroupKey = postTitle;
                    item.IsSelected = ReferenceEquals(effect, keepEffect);
                    var cb = new ICheckbox { IsChecked = effect.Enabled, Size = new Vector2(16, 16) };
                    cb.OnValueChanged = v =>
                    {
                        captured.Enabled = v;
                        GameRenderer.InvalidateAllCaches();
                    };
                    item.Checkbox = cb;
                }
            }

            AddGroup(Loc.T("Engine"), SettingsPage.Engine, PrepareEngine(), null);
            AddGroup(Loc.T("Editor"), SettingsPage.Editor, PrepareEditor(), null);
            AddGroup(Loc.T("Project"), SettingsPage.Project, PrepareProject(), null);
            object? scene = EditorGlobals.CurrentGraph;
            AddGroup(Loc.T("Scene"), SettingsPage.Scene, scene, scene == null ? new List<string>() : null);
            _gui.Bind(EditorGlobals.CurrentGraph);
            AddGroup(Loc.T("GUI"), SettingsPage.Gui, EditorGlobals.CurrentGraph != null ? _gui : null, null);

            if (keepEffect != null && effects.All(e => !ReferenceEquals(e, keepEffect)))
            {
                _effect = null;
                _subFilter = FirstSub(SettingsPage.Render);
                _page = SettingsPage.Render;
            }
            else
            {
                _effect = keepEffect;
                _subFilter = keepSub;
                _page = keepPage;
            }

            if (_effect == null && string.IsNullOrEmpty(_subFilter))
                _subFilter = FirstSub(_page);

            MarkSelection();
            ApplyCollapse();
        }

        private void AddGroup(string title, SettingsPage page, object? target, List<string>? subs)
        {
            subs ??= target != null ? IPropertiesEditor.DiscoverCategories(target) : new List<string>();
            if (subs.Count == 0)
                subs.Add(title);
            string firstSub = subs[0];
            AddHeader(title, () => SelectSub(page, firstSub));
            foreach (var sub in subs)
            {
                string captured = sub;
                var item = _categories.AddItem(Loc.T(captured), () => SelectSub(page, captured));
                item.Indent = 12f;
                item.GroupKey = title;
                item.Tag = captured;
            }
        }

        /// <summary>
        /// Clicking a group opens that group's settings. A second click on the active
        /// group folds it; clicking another group's header switches without a child click.
        /// </summary>
        private void AddHeader(string title, Action? onOpen = null)
        {
            var header = _categories.AddHeader(title, () =>
            {
                bool wasCollapsed = _collapsed.Contains(title);
                bool isActiveGroup = _effect != null
                    ? string.Equals(title, Loc.T("Post Processes"), StringComparison.Ordinal)
                    : string.Equals(title, GroupTitle(_page), StringComparison.Ordinal);

                if (wasCollapsed)
                {
                    _collapsed.Remove(title);
                    SyncHeaderCollapsed(title);
                    ApplyCollapse();
                    onOpen?.Invoke();
                    return;
                }

                if (onOpen != null && !isActiveGroup)
                {
                    onOpen.Invoke();
                    return;
                }

                _collapsed.Add(title);
                SyncHeaderCollapsed(title);
                ApplyCollapse();
            });
            header.GroupKey = title;
            header.Collapsed = _collapsed.Contains(title);
        }

        private void SyncHeaderCollapsed(string title)
        {
            foreach (var item in _categories.Items)
            {
                if (item.IsHeader && item.Label == title)
                    item.Collapsed = _collapsed.Contains(title);
            }
        }

        private void ApplyCollapse()
        {
            foreach (var item in _categories.Items)
            {
                if (item.IsHeader)
                    continue;
                item.IsVisible = !_collapsed.Contains(item.GroupKey);
            }
        }

        private void SelectSub(SettingsPage page, string sub)
        {
            _page = page;
            _subFilter = sub;
            _effect = null;
            MarkSelection();
            Bind();
        }

        private void SelectEffect(PostProcess effect)
        {
            _effect = effect;
            _subFilter = null;
            MarkSelection();
            Bind();
        }

        private void MarkSelection()
        {
            foreach (var item in _categories.Items)
            {
                if (item.IsHeader)
                {
                    item.IsSelected = false;
                    continue;
                }
                item.IsSelected = _effect != null
                    ? ReferenceEquals(item.Tag, _effect)
                    : _pageMatches(item) && item.Tag is string sub && string.Equals(sub, _subFilter, StringComparison.Ordinal);
            }
        }

        private bool _pageMatches(ICategorySelector.CategoryItem item)
        {
            string title = GroupTitle(_page);
            return item.GroupKey == title;
        }

        private string GroupTitle(SettingsPage page) => page switch
        {
            SettingsPage.Render => Loc.T("Render"),
            SettingsPage.Meshlets => Loc.T("Meshlets"),
            SettingsPage.Global => Loc.T("Global"),
            SettingsPage.Engine => Loc.T("Engine"),
            SettingsPage.Editor => Loc.T("Editor"),
            SettingsPage.Project => Loc.T("Project"),
            SettingsPage.Scene => Loc.T("Scene"),
            _ => Loc.T("GUI")
        };

        private string? FirstSub(SettingsPage page)
        {
            string title = GroupTitle(page);
            foreach (var item in _categories.Items)
            {
                if (!item.IsHeader && item.GroupKey == title && item.Tag is string sub)
                    return sub;
            }
            return null;
        }

        private void Bind()
        {
            _presetIndex = -1;
            _presetButton.Text = Loc.T("— Select Preset —");
            if (_effect != null)
            {
                _editor.GroupTitle = _effect.Name;
                _editor.CategoryFilter = null;
                _editor.TargetObject = _effect;
                FinishBind();
                return;
            }

            _editor.GroupTitle = GroupTitle(_page);
            _editor.CategoryFilter = _subFilter;
            switch (_page)
            {
                case SettingsPage.Render:
                    _editor.TargetObject = _render;
                    _seenRenderRevision = _render.Revision;
                    break;
                case SettingsPage.Meshlets:
                    _editor.TargetObject = _meshlets;
                    break;
                case SettingsPage.Global:
                    _editor.TargetObject = _global;
                    break;
                case SettingsPage.Engine:
                    _editor.TargetObject = PrepareEngine();
                    break;
                case SettingsPage.Editor:
                    _editor.TargetObject = PrepareEditor();
                    break;
                case SettingsPage.Project:
                    _editor.TargetObject = PrepareProject();
                    break;
                case SettingsPage.Scene:
                    _editor.EmptyTargetCaption = Loc.T("Open a scene to edit these settings");
                    _editor.TargetObject = EditorGlobals.CurrentGraph;
                    break;
                case SettingsPage.Gui:
                    _gui.Bind(EditorGlobals.CurrentGraph);
                    _editor.EmptyTargetCaption = Loc.T("Open a scene to edit these settings");
                    _editor.TargetObject = EditorGlobals.CurrentGraph != null ? _gui : null;
                    break;
            }
            FinishBind();
        }

        private static object PrepareEngine()
        {
            // Read the sheet only. Load(apply: true) pushes Bloom / lens flare / fog
            // onto the live view, which fired the first time this window was built.
            if (EngineSettings.HasPersistedSettings())
                EngineSettings.Load(apply: false);
            else
            {
                EngineSettings.CaptureFromRuntime();
                EngineSettings.Save();
            }
            return EngineSettings.Current;
        }

        private static object PrepareEditor()
        {
            EditorSettings.Load();
            EditorSettings.Save();
            return EditorSettings.Current;
        }

        private static object PrepareProject()
        {
            ProjectSettings.Load();
            ProjectSettings.Save();
            return ProjectSettings.Current;
        }

        private void FinishBind()
        {
            _editor.RebuildUI();
        }

        private void OpenPresetDropdown()
        {
            if (_effect == null || _effect.Presets.Count == 0 || OwnerUI == null)
                return;

            Matrix4 world = _presetButton.GetWorldMatrix();
            Vector4 screen = new Vector4(0f, _presetButton.Size.Y + 2f, 0f, 1f) * world;
            float invW = screen.W != 0f ? 1f / screen.W : 1f;
            var dropdown = new Dropdown
            {
                Position = new Vector2(screen.X * invW, screen.Y * invW),
                Size = new Vector2(_presetButton.Size.X, Math.Min(240f, _effect.Presets.Count * 30f + 2f)),
                ItemHeight = 30f,
                SuppressOutsideClickOnce = true
            };
            for (int i = 0; i < _effect.Presets.Count; i++)
                dropdown.Items.Add(Loc.T(_effect.Presets[i].Name));
            dropdown.SelectedIndex = _presetIndex;
            dropdown.OnItemSelected = idx =>
            {
                var preset = _effect?.Presets.ElementAtOrDefault(idx);
                if (preset == null || _effect == null)
                    return;
                preset.Apply(_effect);
                _presetIndex = idx;
                _presetButton.Text = Loc.T(preset.Name);
                _editor.TargetObject = null;
                _editor.TargetObject = _effect;
                GameRenderer.InvalidateAllCaches();
            };
            OwnerUI.AddOverlay(dropdown);
        }

        private static IEnumerable<PostProcess> EnumerateEffects()
        {
            if (GameRenderer.PostProcesses != null)
                return GameRenderer.PostProcesses;
            if (GameManager.CurrentMap?.PostProcesses != null)
                return GameManager.CurrentMap.PostProcesses.GetAll();
            return Array.Empty<PostProcess>();
        }

        private static int EffectStamp() => EffectStamp(EnumerateEffects());

        private static int EffectStamp(IEnumerable<PostProcess> effects)
        {
            int h = 17;
            foreach (var effect in effects)
                h = unchecked(h * 31 + (effect?.Name?.GetHashCode() ?? 0));
            return h;
        }
    }
}
