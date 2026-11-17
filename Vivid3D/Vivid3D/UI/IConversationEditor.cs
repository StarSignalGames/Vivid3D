using Vivid3D.UI;
using Vivid3D.World;
using Vivid3D.Draw;
using Vivid3D.Core;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;

namespace VirtualEditor.UI
{
    public class IConversationEditor : IWindow
    {
        private Conversation _conversation;
        private IGenericTreeView<ConversationNode> _treeView;
        private ConversationNode? _selectedNode;

        private TextInput _shortTextInput;
        private ITextEditor _longTextEditor;
        private TextInput _audioPathInput;
        private TextInput _speakerImageInput;
        private TextInput _actorInput;
        private TextInput _preEventInput;
        private TextInput _postEventInput;
        private NumberInput _durationInput;
        private TextButton _addChoiceBtn;
        private ISplitter _splitter = null!;
        private IScrollContainer _leftScroll = null!;
        private IScrollContainer _rightScroll = null!;
        private IVBox _rightPane = null!;
        private bool _splitInitialized;

        public override Vector2 DefaultSize => new Vector2(1000, 640);

        private class ConversationTreeProvider : ITreeProvider<ConversationNode>
        {
            public string GetLabel(ConversationNode item) => string.IsNullOrEmpty(item.ShortText) ? "New Node" : item.ShortText;
            public IEnumerable<ConversationNode> GetChildren(ConversationNode item) => item.Choices;
            public bool IsExpanded(ConversationNode item) => item.IsExpanded;
            public void SetExpanded(ConversationNode item, bool expanded) => item.IsExpanded = expanded;
            public bool HasChildren(ConversationNode item) => item.Choices.Count > 0;
            public Tex2D? GetIcon(ConversationNode item) => null;
        }

        public IConversationEditor()
        {
            Title = "Conversation Editor";
            Size = DefaultSize;
            DisableScrollbar = true; // Panes scroll independently; do not scroll the whole window.
            _conversation = new Conversation();

            // Do NOT use KeepSplitPointFixed — with initial Size=0 it forces SplitPoint to 0
            // on the first real resize and collapses the tree pane.
            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.25f,
                MinChildSize = 140f,
                PaneColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f)
            };
            AddChild(_splitter);

            _leftScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Name = "TreeScroll"
            };
            _treeView = new IGenericTreeView<ConversationNode> { SolidBackground = true };
            _treeView.Provider = new ConversationTreeProvider();
            _treeView.OnItemSelected = (node) => SelectNode(node);
            _treeView.SetRoots(new[] { _conversation.RootNode });
            _leftScroll.SetContent(_treeView);
            _treeView.ClipsContent = false;
            _splitter.Control1 = _leftScroll;

            _rightScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Name = "RightScroll"
            };
            _splitter.Control2 = _rightScroll;

            _rightPane = new IVBox
            {
                Padding = new Vector4(12, 12, 12, 20),
                Interval = 8,
                AutoSizeChildren = false,
                Name = "RightPane"
            };
            _rightScroll.SetContent(_rightPane);
            // ScrollContainer forces ClipsContent=true on content; that scissor moves with the
            // content and permanently clips children below the initial view height. Disable it —
            // the scroll container already scissors to the viewport.
            _rightPane.ClipsContent = false;

            _rightPane.AddChild(new TextLabel { Text = "Short Text (reply label / tree):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _shortTextInput = new TextInput { Size = new Vector2(500, 26) };
            _shortTextInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null)
                {
                    _selectedNode.ShortText = text;
                    _treeView.RequestRebuild();
                }
            };
            _rightPane.AddChild(_shortTextInput);

            var replyRow = new IHBox
            {
                Size = new Vector2(500, 30),
                Interval = 8,
                AutoSizeChildren = false,
                Name = "ReplyActions"
            };
            _addChoiceBtn = new TextButton { Text = "Add Reply", Size = new Vector2(120, 28), TextScale = 0.8f };
            _addChoiceBtn.OnClick = () => CreateChoice();
            replyRow.AddChild(_addChoiceBtn);

            var deleteBtn = new TextButton { Text = "Delete Node", Size = new Vector2(120, 28), TextScale = 0.8f };
            deleteBtn.OnClick = () => DeleteSelectedNode();
            replyRow.AddChild(deleteBtn);
            _rightPane.AddChild(replyRow);

            _rightPane.AddChild(new TextLabel { Text = "Long Text (spoken content):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _longTextEditor = new ITextEditor { Size = new Vector2(500, 160) };
            _longTextEditor.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.LongText = text;
            };
            _rightPane.AddChild(_longTextEditor);

            _rightPane.AddChild(new TextLabel { Text = "Audio Path (Voice/Sound):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _audioPathInput = new TextInput { Size = new Vector2(500, 26), Placeholder = "Assets/Audio/..." };
            _audioPathInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.AudioPath = text;
            };
            _rightPane.AddChild(_audioPathInput);

            _rightPane.AddChild(new TextLabel { Text = "Speaker Image:", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _speakerImageInput = new TextInput { Size = new Vector2(500, 26), Placeholder = "Assets/Textures/portrait.png" };
            _speakerImageInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.SpeakerImagePath = text;
            };
            _rightPane.AddChild(_speakerImageInput);

            _rightPane.AddChild(new TextLabel { Text = "Actor (scene node speaking this line, optional):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _actorInput = new TextInput { Size = new Vector2(500, 26), Placeholder = "Scene node name, e.g. ScoutMK2" };
            _actorInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.ActorNode = text;
            };
            _rightPane.AddChild(_actorInput);

            _rightPane.AddChild(new TextLabel { Text = "Pre Event (.event, runs when node becomes active):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _preEventInput = new TextInput { Size = new Vector2(500, 26), Placeholder = "Assets/Events/intro.event" };
            _preEventInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.PreEvent = text;
            };
            _rightPane.AddChild(_preEventInput);

            _rightPane.AddChild(new TextLabel { Text = "Post Event (.event, runs on reply click or continue/end):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _postEventInput = new TextInput { Size = new Vector2(500, 26), Placeholder = "Assets/Events/outro.event" };
            _postEventInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null) _selectedNode.PostEvent = text;
            };
            _rightPane.AddChild(_postEventInput);

            _rightPane.AddChild(new TextLabel { Text = "Duration (Seconds):", TextScale = 0.85f, Size = new Vector2(200, 18) });
            _durationInput = new NumberInput { Size = new Vector2(100, 26), Min = 0.1f, Max = 300.0f, DefaultValue = 3.0f };
            _durationInput.OnTextChanged = (text) =>
            {
                if (_selectedNode != null && float.TryParse(text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out float val))
                    _selectedNode.Duration = val;
            };
            _rightPane.AddChild(_durationInput);

            MainMenu = new IMainMenu();
            var fileMenu = new IMenuItem { Text = "File" };
            var fileSub = new IVerticalMenu();
            fileSub.AddItem(new IMenuItem("New Conversation", () => NewConversation()));
            fileSub.AddItem(new IMenuItem("Load Conversation...", () => LoadConversation()));
            fileSub.AddItem(new IMenuItem("Save Conversation...", () => SaveConversation()));
            fileMenu.SubMenu = fileSub;
            MainMenu.AddItem(fileMenu);

            ToolBar = new IToolBar { AutoSizeTools = false, PaddingLeft = 12f, Interval = 10f };

            var newBtn = new IButton { Text = "New Conversation", Size = new Vector2(168, 26), TextScale = 0.72f };
            newBtn.OnClick = () => NewConversation();
            ToolBar.AddTool(newBtn);
            ToolBar.SetToolVerticalOffset(newBtn, 1f);

            var addReplyTool = new IButton { Text = "Add Reply", Size = new Vector2(104, 26), TextScale = 0.72f };
            addReplyTool.OnClick = () => CreateChoice();
            ToolBar.AddTool(addReplyTool);
            ToolBar.SetToolVerticalOffset(addReplyTool, 1f);

            var deleteTool = new IButton { Text = "Delete Node", Size = new Vector2(118, 26), TextScale = 0.72f };
            deleteTool.OnClick = () => DeleteSelectedNode();
            ToolBar.AddTool(deleteTool);
            ToolBar.SetToolVerticalOffset(deleteTool, 1f);

            SelectNode(_conversation.RootNode);
        }

        private void LayoutLeftPane()
        {
            if (_leftScroll.Size.X <= 1f || _leftScroll.Size.Y <= 1f)
                return;

            float w = _leftScroll.ContentViewportWidth;
            float treeH = Math.Max(_treeView.GetContentHeight(), _treeView.MinHeight);
            // At least fill the viewport so alternating row background looks complete when short.
            treeH = Math.Max(treeH, _leftScroll.Size.Y);
            if (Math.Abs(_treeView.Size.X - w) > 0.5f || Math.Abs(_treeView.Size.Y - treeH) > 0.5f)
                _treeView.Size = new Vector2(w, treeH);

            _treeView.ClipsContent = false;
            _leftScroll.UpdateLayout();
        }

        private void LayoutRightPane()
        {
            if (_rightScroll.Size.X <= 1f || _rightScroll.Size.Y <= 1f)
                return;

            float w = _rightScroll.ContentViewportWidth;
            const float longTextH = 160f;
            float innerW = Math.Max(40f, w - _rightPane.Padding.X - _rightPane.Padding.Z);

            foreach (var child in _rightPane.Children)
            {
                if (!child.IsVisible) continue;

                if (child is TextLabel)
                    child.Size = new Vector2(innerW, 18);
                else if (child is TextInput || child is NumberInput)
                    child.Size = new Vector2(innerW, 26);
                else if (child is ITextEditor)
                    child.Size = new Vector2(innerW, longTextH);
                else if (child is IHBox)
                    child.Size = new Vector2(innerW, 30);
                else if (child is TextButton)
                    child.Size = new Vector2(Math.Min(160, innerW), 28);
            }

            _rightPane.RecalculateLayout();
            float contentH = _rightPane.GetContentHeight();
            if (Math.Abs(_rightPane.Size.X - w) > 0.5f || Math.Abs(_rightPane.Size.Y - contentH) > 0.5f)
                _rightPane.Size = new Vector2(w, contentH);

            _rightPane.ClipsContent = false;
            _rightScroll.UpdateLayout();
        }

        public void LoadFile(string path)
        {
            try
            {
                string fullPath = ResourceManager.GetPath(path);
                if (File.Exists(fullPath))
                {
                    var json = File.ReadAllText(fullPath);
                    var loaded = Conversation.Load(json);
                    if (loaded != null)
                    {
                        _conversation = loaded;
                        _treeView.SetRoots(new[] { _conversation.RootNode });
                        SelectNode(_conversation.RootNode);
                        _treeView.RequestRebuild();
                        Console.WriteLine($"Loaded conversation: {fullPath}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading conversation: {ex.Message}");
            }
        }

        public void NewConversation()
        {
            _conversation = new Conversation();
            _treeView.SetRoots(new[] { _conversation.RootNode });
            SelectNode(_conversation.RootNode);
            _treeView.RequestRebuild();
        }

        private void LoadConversation()
        {
            if (OwnerUI == null) return;

            string convDir = System.IO.Path.Combine(Vivid3D.Core.ProjectInfo.CurrentProjectPath, "Assets/Convs");
            if (!System.IO.Directory.Exists(convDir)) System.IO.Directory.CreateDirectory(convDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IConversationEditor.Load",
                Title = "Load Conversation",
                Mode = FileBrowserMode.Open,
                InitialDirectory = convDir,
                Filter = "*.conv",
                FilterDisplayName = "Conversation Files",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    var json = File.ReadAllText(path);
                    var loaded = Conversation.Load(json);
                    if (loaded != null)
                    {
                        _conversation = loaded;
                        _treeView.SetRoots(new[] { _conversation.RootNode });
                        SelectNode(_conversation.RootNode);
                        _treeView.RequestRebuild();
                        Console.WriteLine($"Loaded conversation: {path}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error loading conversation: {ex.Message}");
                }
            });
        }

        private void SaveConversation()
        {
            if (OwnerUI == null) return;

            string convDir = System.IO.Path.Combine(Vivid3D.Core.ProjectInfo.CurrentProjectPath, "Assets/Convs");
            if (!System.IO.Directory.Exists(convDir)) System.IO.Directory.CreateDirectory(convDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IConversationEditor.Save",
                Title = "Save Conversation",
                Mode = FileBrowserMode.Save,
                InitialDirectory = convDir,
                InitialFileName = _conversation.ConversationID + ".conv",
                Filter = "*.conv",
                FilterDisplayName = "Conversation Files",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    _conversation.Save(path);
                    Console.WriteLine($"Saved conversation: {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error saving conversation: {ex.Message}");
                }
            });
        }

        private void SelectNode(ConversationNode node)
        {
            _selectedNode = node;
            _treeView.SelectedItem = node;
            _shortTextInput.Text = node.ShortText;
            _longTextEditor.FullText = node.LongText;
            _audioPathInput.Text = node.AudioPath ?? "";
            _speakerImageInput.Text = node.SpeakerImagePath ?? "";
            _actorInput.Text = node.ActorNode ?? "";
            _preEventInput.Text = node.PreEvent ?? "";
            _postEventInput.Text = node.PostEvent ?? "";
            _durationInput.Text = node.Duration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            _treeView.RequestRebuild();
        }

        private void CreateChoice()
        {
            if (_selectedNode == null) return;

            var newNode = new ConversationNode("New Reply", "");
            _selectedNode.Choices.Add(newNode);
            _selectedNode.IsExpanded = true;

            _treeView.RequestRebuild();
            SelectNode(newNode);
        }

        private void DeleteSelectedNode()
        {
            if (_selectedNode == null) return;
            if (ReferenceEquals(_selectedNode, _conversation.RootNode))
            {
                Console.WriteLine("[ConversationEditor] Cannot delete the root node.");
                return;
            }

            if (!TryRemoveNode(_conversation.RootNode, _selectedNode))
                return;

            _treeView.RequestRebuild();
            SelectNode(_conversation.RootNode);
        }

        private static bool TryRemoveNode(ConversationNode parent, ConversationNode target)
        {
            if (parent.Choices.Remove(target))
                return true;

            foreach (var child in parent.Choices)
            {
                if (TryRemoveNode(child, target))
                    return true;
            }

            return false;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            // Pin splitter to the window content viewport so tall pane content cannot
            // expand the window scroller and drag both sides together.
            float viewH = Math.Max(0f, Size.Y - GetContentOffset() - 1f);
            float viewW = Math.Max(0f, Size.X - 2f);
            _splitter.Position = Vector2.Zero;
            if (Math.Abs(_splitter.Size.X - viewW) > 0.5f || Math.Abs(_splitter.Size.Y - viewH) > 0.5f)
                _splitter.Size = new Vector2(viewW, viewH);

            LayoutLeftPane();
            LayoutRightPane();
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();

            float viewH = Math.Max(0f, Size.Y - GetContentOffset() - 1f);
            float viewW = Math.Max(0f, Size.X - 2f);
            _splitter.Position = Vector2.Zero;
            _splitter.Size = new Vector2(viewW, viewH);

            if (!_splitInitialized && _splitter.Size.X > 200f)
            {
                _splitter.SplitPoint = 220f;
                _splitInitialized = true;
            }
        }

        public override void OnRender(Draw2D renderer, Vivid3D.Draw.Font? font)
        {
            base.OnRender(renderer, font);
        }
    }
}
