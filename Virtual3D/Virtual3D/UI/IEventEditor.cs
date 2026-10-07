using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Scripting;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;

namespace VirtualEditor.UI
{
    public class IEventEditor : IWindow
    {
        private GameEvent _event;
        private GameAction? _selectedAction;
        private CustomEvent? _editingCustomEvent;
        
        private IVBox _actionList;
        private IScrollContainer _scrollContainer;
        private IPropertiesEditor _propsEditor;
        
        private TextInput _eventIdInput;
        private TextInput _descInput;
        private EnumSelector _typeSelector;
        private TextLabel _customClassLabel;
        private ISelector _customClassSelector;
        private TextButton _addActionBtn;

        public override Vector2 DefaultSize => new Vector2(1000, 700);

        public IEventEditor()
        {
            Title = "Event Editor";
            Size = DefaultSize;
            _event = new GameEvent();

            var mainSplitter = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = 300 };
            AddChild(mainSplitter);

            // Left: Event List / Basic Info
            var leftPane = new IVBox { Padding = new Vector4(12, 12, 12, 12), Interval = 10, AutoSizeChildren = false, Name = "LeftPane", ClipsContent = true };
            mainSplitter.Control1 = leftPane;

            leftPane.AddChild(new TextLabel { Text = "Event ID:", TextScale = 0.8f });
            _eventIdInput = new TextInput { Size = new Vector2(200, 24) };
            _eventIdInput.OnTextChanged = (t) => _event.EventID = t;
            leftPane.AddChild(_eventIdInput);

            leftPane.AddChild(new TextLabel { Text = "Description:", TextScale = 0.8f });
            _descInput = new TextInput { Size = new Vector2(200, 24) };
            _descInput.OnTextChanged = (t) => _event.Description = t;
            leftPane.AddChild(_descInput);

            leftPane.AddChild(new IMenuItem { IsSeparator = true });
            
            leftPane.AddChild(new TextLabel { Text = "Action Type:", TextScale = 0.8f });
            _typeSelector = new EnumSelector(typeof(GameActionType))
            {
                Size = new Vector2(200, 24),
                ShowTypePrefix = false,
                SortAlphabetically = true
            };
            _typeSelector.OnValueChanged = _ => UpdateCustomClassVisibility();
            leftPane.AddChild(_typeSelector);

            _customClassLabel = new TextLabel { Text = "Custom Event:", TextScale = 0.8f, IsVisible = false };
            leftPane.AddChild(_customClassLabel);

            _customClassSelector = new ISelector
            {
                Label = "Class",
                Size = new Vector2(200, 28),
                TextScale = 0.72f,
                IsVisible = false
            };
            _customClassSelector.OnSelectedIndexChanged = OnCustomClassSelected;
            leftPane.AddChild(_customClassSelector);

            _addActionBtn = new TextButton { Text = "Add Action", Size = new Vector2(200, 30) };
            _addActionBtn.OnClick = () => AddAction((GameActionType)_typeSelector.SelectedValue);
            leftPane.AddChild(_addActionBtn);

            // Center/Right: Sequence and Properties
            var rightSplitter = new ISplitter { Orientation = SplitterOrientation.Horizontal, SplitPoint = 400 };
            mainSplitter.Control2 = rightSplitter;

            // Center: Action Sequence
            _scrollContainer = new IScrollContainer { Name = "SequenceScroll", ClipsContent = true };
            _actionList = new IVBox { Padding = new Vector4(10, 10, 10, 10), Interval = 8, AutoSizeChildren = false };
            _scrollContainer.SetContent(_actionList);
            rightSplitter.Control1 = _scrollContainer;

            // Right: Properties
            _propsEditor = new IPropertiesEditor { Name = "ActionProps" };
            rightSplitter.Control2 = _propsEditor;

            // Header/Toolbar
            MainMenu = new IMainMenu();
            var fileMenu = new IMenuItem { Text = "File" };
            var fileSub = new IVerticalMenu();
            fileSub.AddItem(new IMenuItem("New Event", () => NewEvent()));
            fileSub.AddItem(new IMenuItem("Load Event...", () => LoadEvent()));
            fileSub.AddItem(new IMenuItem("Save Event...", () => SaveEvent()));
            fileMenu.SubMenu = fileSub;
            MainMenu.AddItem(fileMenu);

            RefreshCustomClassList();
            UpdateCustomClassVisibility();
            RefreshActionList();
            UpdateInputs();

            ScriptManager.Instance.OnScriptsReloaded += OnScriptsReloaded;
            var previousClose = OnClose;
            OnClose = () =>
            {
                ScriptManager.Instance.OnScriptsReloaded -= OnScriptsReloaded;
                previousClose?.Invoke();
            };
        }

        private void OnScriptsReloaded()
        {
            if (!_customClassSelector.IsVisible) return;
            RefreshCustomClassList();
            if (_selectedAction != null && _selectedAction.Type == GameActionType.CustomEvent)
                BindPropertiesForAction(_selectedAction);
        }

        private void NewEvent()
        {
            SyncEditingCustomEventToAction();
            _event = new GameEvent();
            _selectedAction = null;
            _editingCustomEvent = null;
            _propsEditor.TargetObject = null;
            RefreshActionList();
            UpdateInputs();
        }

        private void UpdateInputs()
        {
            _eventIdInput.Text = _event.EventID;
            _descInput.Text = _event.Description;
        }

        private void RefreshCustomClassList()
        {
            // Do not force a full recompile here — ScriptManager already compiles on boot
            // and hot-reloads every 2s. Just refresh the dropdown from the current assembly + sources.
            if (!string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError))
            {
                Console.WriteLine("[IEventEditor] Last script compilation had errors:");
                Console.WriteLine(ScriptManager.Instance.LastCompilationError);
            }

            string? previous = _customClassSelector.SelectedItem;
            var names = CustomEvent.GetProjectTypeNames()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _customClassSelector.Items = names;

            Console.WriteLine($"[IEventEditor] Custom event classes ({names.Count}): {string.Join(", ", names)}");

            if (_customClassSelector.Items.Count == 0)
            {
                _customClassSelector.SelectedIndex = -1;
                return;
            }

            int idx = !string.IsNullOrEmpty(previous)
                ? _customClassSelector.Items.FindIndex(n => string.Equals(n, previous, StringComparison.OrdinalIgnoreCase))
                : 0;
            _customClassSelector.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private void UpdateCustomClassVisibility()
        {
            bool isCustom = _typeSelector.SelectedValue is GameActionType t && t == GameActionType.CustomEvent;
            _customClassLabel.IsVisible = isCustom;
            _customClassSelector.IsVisible = isCustom;
            if (isCustom)
                RefreshCustomClassList();

            // Properties only track a real action — clear preview when nothing is selected.
            if (_selectedAction == null)
            {
                _editingCustomEvent = null;
                _propsEditor.TargetObject = null;
            }
        }

        private void OnCustomClassSelected(int index)
        {
            string? className = _customClassSelector.SelectedItem;
            if (string.IsNullOrEmpty(className)) return;

            // Class picker is only for the next Add Action until an existing custom action is selected.
            if (_selectedAction == null || _selectedAction.Type != GameActionType.CustomEvent)
                return;

            if (string.Equals(_selectedAction.ScriptName, className, StringComparison.OrdinalIgnoreCase))
                return;

            SyncEditingCustomEventToAction();
            _selectedAction.ScriptName = className;
            _selectedAction.Name = className;
            _selectedAction.CustomProperties = null;
            BindPropertiesForAction(_selectedAction);
            RefreshActionList();
        }

        private void RefreshActionList()
        {
            _actionList.ClearChildren();
            foreach (var action in _event.Actions)
            {
                var block = CreateActionBlock(action);
                _actionList.AddChild(block);
            }
            
            // Re-layout sequence and resize container to fit new blocks
            float listW = _scrollContainer.Size.X - 22;
            _actionList.Size = new Vector2(listW, 0); // Temporary for calculation
            _actionList.RecalculateLayout();
            float contentH = _actionList.GetContentHeight();
            _actionList.Size = new Vector2(listW, contentH);
            _scrollContainer.UpdateLayout();
        }

        private UIControl CreateActionBlock(GameAction action)
        {
            var container = new IHBox { Size = new Vector2(380, 48), Interval = 8, Padding = new Vector4(8, 4, 8, 4), AutoSizeChildren = false, VerticalAlignment = VAlignment.Center };
            container.BackgroundColor = _selectedAction == action ? new Vector4(0.25f, 0.35f, 0.6f, 1.0f) : new Vector4(0.15f, 0.15f, 0.18f, 1.0f);
            container.Name = "ActionBlock";

            string typeLabel = action.Type switch
            {
                GameActionType.CustomEvent when !string.IsNullOrEmpty(action.ScriptName) =>
                    $"CustomEvent · {action.ScriptName}",
                GameActionType.BranchIf =>
                    string.IsNullOrEmpty(action.BranchLabel)
                        ? $"BranchIf · {action.BranchCondition}"
                        : $"BranchIf · {action.BranchCondition} → {action.BranchLabel}",
                GameActionType.BranchLabel =>
                    string.IsNullOrEmpty(action.BranchLabel)
                        ? "BranchLabel"
                        : $"BranchLabel · {action.BranchLabel}",
                _ => action.Type.ToString()
            };
            string nameLabel = string.IsNullOrEmpty(action.Name) ? action.Type.ToString() : action.Name;
            
            var vinfo = new IVBox { Size = new Vector2(300, 40), Interval = 2 };
            vinfo.AddChild(new TextLabel { Text = typeLabel, TextScale = 0.65f, TextColor = new Vector4(0.7f, 0.7f, 0.8f, 1.0f) });
            vinfo.AddChild(new TextLabel { Text = nameLabel, TextScale = 0.85f });
            container.AddChild(vinfo);

            var btnDelete = new TextButton { Text = "✕", Size = new Vector2(24, 24), Tooltip = "Delete Action", TextScale = 0.8f };
            btnDelete.OnClick = () => {
                if (_selectedAction == action)
                {
                    SyncEditingCustomEventToAction();
                    _selectedAction = null;
                    _editingCustomEvent = null;
                    _propsEditor.TargetObject = null;
                }
                _event.Actions.Remove(action);
                RefreshActionList();
            };
            container.AddChild(btnDelete);

            container.OnClick = () => SelectAction(action);
            vinfo.OnClick = () => SelectAction(action);
            vinfo.BackgroundColor = new Vector4(0, 0, 0, 0.01f); // Make hit-testable
            foreach (var child in vinfo.Children)
            {
                if (child is TextLabel tl) tl.OnClick = () => SelectAction(action);
            }

            return container;
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            
            // Fix splitter to fill window content area
            foreach (var child in this._contentRoot.Children)
            {
                if (child is ISplitter s)
                {
                    s.Position = Vector2.Zero;
                    s.Size = new Vector2(Size.X - 2, Size.Y - GetContentOffset() - 1);
                }
            }
        }

        private void SelectAction(GameAction action)
        {
            if (_selectedAction == action) return;

            SyncEditingCustomEventToAction();
            _selectedAction = action;

            if (action.Type == GameActionType.CustomEvent)
            {
                _typeSelector.SelectedValue = GameActionType.CustomEvent;
                UpdateCustomClassVisibility();
                SyncCustomClassSelectorToAction(action);
            }

            BindPropertiesForAction(action);
            RefreshActionList();
        }

        private void SyncCustomClassSelectorToAction(GameAction action)
        {
            RefreshCustomClassList();
            if (string.IsNullOrEmpty(action.ScriptName) || _customClassSelector.Items.Count == 0)
                return;

            int idx = _customClassSelector.Items.FindIndex(n =>
                string.Equals(n, action.ScriptName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                _customClassSelector.SelectedIndex = idx;
        }

        private void BindPropertiesForAction(GameAction action)
        {
            _editingCustomEvent = null;

            if (action.Type == GameActionType.CustomEvent)
            {
                string? className = action.ScriptName ?? _customClassSelector.SelectedItem;
                if (string.IsNullOrEmpty(action.ScriptName) && !string.IsNullOrEmpty(className))
                {
                    action.ScriptName = className;
                    action.Name = className;
                }

                var instance = CustomEvent.CreateInstance(action.ScriptName);
                if (instance != null)
                {
                    CustomEvent.ApplyProperties(instance, action.CustomProperties);
                    _editingCustomEvent = instance;
                    _propsEditor.TargetObject = instance;
                    return;
                }

                Console.WriteLine($"[IEventEditor] Could not instantiate custom event '{action.ScriptName}'.");
            }

            _propsEditor.TargetObject = action;
        }

        private void SyncEditingCustomEventToAction()
        {
            if (_selectedAction == null || _editingCustomEvent == null) return;
            if (_selectedAction.Type != GameActionType.CustomEvent) return;

            _selectedAction.CustomProperties = CustomEvent.CaptureProperties(_editingCustomEvent);
            _selectedAction.ScriptName = _editingCustomEvent.GetType().Name;
        }

        private void AddAction(GameActionType type)
        {
            SyncEditingCustomEventToAction();

            var action = new GameAction(type);
            if (type == GameActionType.CustomEvent)
            {
                string? className = _customClassSelector.SelectedItem;
                if (string.IsNullOrEmpty(className))
                {
                    RefreshCustomClassList();
                    className = _customClassSelector.SelectedItem;
                }

                if (string.IsNullOrEmpty(className))
                {
                    Console.WriteLine("[IEventEditor] No CustomEvent subclasses found in the current project.");
                    return;
                }

                action.ScriptName = className;
                action.Name = className;
                action.CustomProperties = new Dictionary<string, object>();
            }

            _event.Actions.Add(action);
            RefreshActionList();
            SelectAction(action);
        }

        private void SaveEvent()
        {
            if (OwnerUI == null) return;

            SyncEditingCustomEventToAction();

            string eventsDir = System.IO.Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/Events");
            if (!System.IO.Directory.Exists(eventsDir)) System.IO.Directory.CreateDirectory(eventsDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IEventEditor.Save",
                Title = "Save Event",
                Mode = FileBrowserMode.Save,
                InitialDirectory = eventsDir,
                Filter = "*.event",
                FilterDisplayName = "Event Files",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                SyncEditingCustomEventToAction();
                _event.Save(path);
            });
        }

        private void LoadEvent()
        {
            if (OwnerUI == null) return;

            string eventsDir = System.IO.Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/Events");
            if (!System.IO.Directory.Exists(eventsDir)) System.IO.Directory.CreateDirectory(eventsDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IEventEditor.Load",
                Title = "Load Event",
                Mode = FileBrowserMode.Open,
                InitialDirectory = eventsDir,
                Filter = "*.event",
                FilterDisplayName = "Event Files",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                SyncEditingCustomEventToAction();
                var json = File.ReadAllText(path);
                var loaded = GameEvent.Load(json);
                if (loaded != null)
                {
                    _event = loaded;
                    _selectedAction = null;
                    _editingCustomEvent = null;
                    _propsEditor.TargetObject = null;
                    UpdateInputs();
                    RefreshCustomClassList();
                    RefreshActionList();
                }
            });
        }
    }
}
