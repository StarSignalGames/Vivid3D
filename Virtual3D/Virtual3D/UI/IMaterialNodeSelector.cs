using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.Input;
using Virtual3D.Scripting;
using Virtual3D.UI;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IMaterialNodeSelector : UIControl
    {
        private TextInput _searchBar;
        private IScrollContainer _scroller;
        private IVBox _listContainer;
        private List<NodeInfo> _filteredNodes = new List<NodeInfo>();
        private string? _activeCategory = null;
        private int _selectedIndex = 0;

        public Action<Type, string?>? OnNodeSelected { get; set; }

        private EditorGraph? _graph;
        public EditorGraph? Graph
        {
            get => _graph;
            set
            {
                if (_graph != value)
                {
                    _graph = value;
                    UpdateSearch(_searchBar?.Text ?? "");
                }
            }
        }

        public Type BaseNodeType { get; set; } = typeof(EditorNode);

        /// <summary>Fully removes this selector from the UI overlay system.</summary>
        private void Close()
        {
            // Belt-and-suspenders: try both removal paths
            if (OwnerUI != null)
            {
                OwnerUI.Overlays.Remove(this);
                OwnerUI = null;
            }
            GameUI.RemoveFromParent(this);
        }

        public IMaterialNodeSelector(Type? baseNodeType = null)
        {
            if (baseNodeType != null) BaseNodeType = baseNodeType;
            Size = new Vector2(250, 350);
            BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.95f);
            ClipsContent = true;

            _searchBar = new TextInput
            {
                Placeholder = Loc.T("Search nodes..."),
                Size = new Vector2(Size.X - 10, 24),
                Position = new Vector2(5, 5),
                HorizontalAnchor = UIAnchorX.Stretch
            };
            _searchBar.OnTextChanged = (text) => UpdateSearch(text);
            _searchBar.OnEnter = (text) => TrySelectCurrent();
            
            AddChild(_searchBar);

            _scroller = new IScrollContainer
            {
                Position = new Vector2(0, 35),
                Size = new Vector2(Size.X, Size.Y - 35),
                HorizontalAnchor = UIAnchorX.Stretch,
                VerticalAnchor = UIAnchorY.Stretch,
                ClipsContent = true
            };
            
            _listContainer = new IVBox { Interval = 2, Padding = new Vector4(2), AutoSizeChildren = false };
            _scroller.SetContent(_listContainer);
            AddChild(_scroller);

            UpdateSearch("");
        }

        public override void OnFocused()
        {
            base.OnFocused();
            GameUI.FocusedControl = _searchBar;
        }

        private void UpdateSearch(string text)
        {
            _listContainer.ClearChildren();
            _selectedIndex = 0;

            if (string.IsNullOrWhiteSpace(text))
            {
                if (_activeCategory != null)
                {
                    ShowNodesInCategory(_activeCategory);
                }
                else
                {
                    ShowCategories();
                }
            }
            else
            {
                _activeCategory = null;
                ShowFilteredNodes(text);
            }

            // Sync list container height to its content
            float contentH = _listContainer.GetContentHeight();
            _listContainer.Size = new Vector2(Size.X, contentH);

            // Dynamically adjust selector window height based on its contents
            float desiredH = 35 + contentH + 10; // 35 for search bar offset + content height + 10 padding
            float maxH = 450;
            float finalH = Math.Min(maxH, desiredH);
            Size = new Vector2(Size.X, finalH);
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            if (_searchBar != null)
            {
                _searchBar.Size = new Vector2(newSize.X - 10, _searchBar.Size.Y);
            }
            if (_scroller != null)
            {
                _scroller.Size = new Vector2(newSize.X, newSize.Y - 35);
            }
        }

        private void ShowCategories()
        {
            var categories = NodeRegistry.GetCategories(BaseNodeType).ToList();
            
            // Inject dynamic "Variables" category if we have any
            if (Graph != null && Graph.Variables.Count > 0)
            {
                if (!categories.Contains("Variables")) categories.Add("Variables");
            }
            
            categories.Add("Advanced");
            
            if (BaseNodeType.Name.Contains("PostProcess"))
            {
                categories.Add("Passes");
            }

            foreach (var category in categories.OrderBy(c => c))
            {
                var btn = CreateItemButton($"> {category}", () => {
                    _activeCategory = category;
                    UpdateSearch("");
                });
                _listContainer.AddChild(btn);
            }
        }

        private void ShowNodesInCategory(string category)
        {
            // Back button
            var backBtn = CreateItemButton(Loc.T("[ Back ]"), () => {
                _activeCategory = null;
                UpdateSearch("");
            });
            backBtn.Color = new Vector4(0.3f, 0.2f, 0.2f, 1.0f);
            _listContainer.AddChild(backBtn);

            if (category == "Variables")
            {
                if (Graph == null) return;
                foreach (var variable in Graph.Variables)
                {
                    var btn = CreateItemButton(variable.Name, () => {
                        Type nodeType = typeof(MaterialGetVariableNode);
                        if (typeof(LogicNode).IsAssignableFrom(BaseNodeType))
                        {
                            nodeType = typeof(LogicGetVariableNode);
                        }
                        OnNodeSelected?.Invoke(nodeType, variable.Name);
                        Close();
                    });
                    btn.Tooltip = Loc.Tf("Get the current value of variable '{0}'", variable.Name);
                    _listContainer.AddChild(btn);
                }
            }
            else if (category == "Passes")
            {
                // Discover all compiled passes from the ScriptManager
                var scriptAssembly = ScriptManager.Instance.CurrentAssembly;
                
                if (scriptAssembly != null)
                {
                    var userMatTypes = scriptAssembly.GetTypes()
                        .Where(t => typeof(UserMaterial).IsAssignableFrom(t) && !t.IsAbstract);

                    // We need to temporarily change the current directory so that the shaders 
                    // referenced in the constructors (e.g. "BlurPass.vert") can be found by File.ReadAllText.
                    string oldDir = Directory.GetCurrentDirectory();
                    string? scriptDir = ScriptManager.Instance.ScriptsDirectory;
                    bool changedDir = false;

                    if (!string.IsNullOrEmpty(scriptDir) && Directory.Exists(scriptDir))
                    {
                        Directory.SetCurrentDirectory(scriptDir);
                        changedDir = true;
                    }

                    try
                    {
                        foreach (var type in userMatTypes)
                        {
                            try
                            {
                                // We need to check if IsPostProcess is true.
                                var instance = Activator.CreateInstance(type) as UserMaterial;
                                if (instance != null && instance.IsPostProcess)
                                {
                                    var btn = CreateItemButton(type.Name, () => {
                                        OnNodeSelected?.Invoke(typeof(PPPassNode), type.Name);
                                        Close();
                                    });
                                    btn.Tooltip = Loc.Tf("Post-Process Pass: {0}", type.Name);
                                    _listContainer.AddChild(btn);
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[NodeSelector] Failed to scan type {type.Name} for PP: {ex.Message}");
                            }
                        }
                    }
                    finally
                    {
                        if (changedDir) Directory.SetCurrentDirectory(oldDir);
                    }
                }
                else
                {
                    Console.WriteLine("[NodeSelector] Passes: No script assembly loaded.");
                }

                if (_listContainer.Children.Count == 0)
                {
                    // Debug feedback for empty category
                    string error = ScriptManager.Instance.LastCompilationError;
                    string dir = ScriptManager.Instance.ScriptsDirectory ?? "None";
                    
                    var helpLabel = new TextLabel { 
                        Text = string.IsNullOrEmpty(error) ? Loc.Tf("No passes found in:\n{0}", dir) : Loc.Tf("Compilation Error:\n{0}", error),
                        Size = new Vector2(_listContainer.Size.X - 20, 100),
                        TextColor = new Vector4(1, 0.4f, 0.4f, 1),
                        TextScale = 0.6f,
                        Position = new Vector2(10, 0)
                    };
                    _listContainer.AddChild(helpLabel);
                }
            }
            else
            {
                var nodes = NodeRegistry.GetNodesByCategory(category, BaseNodeType);
                _filteredNodes = nodes.ToList();
                foreach (var node in nodes)
                {
                    var btn = CreateItemButton(node.DisplayName, () => {
                        // For dynamic nodes, pass the DisplayName as the key so NodeRegistry.CreateNode can find it
                        string? key = node.DynamicData != null ? node.DisplayName : null;
                        OnNodeSelected?.Invoke(node.Type, key);
                        Close();
                    });
                    btn.Tooltip = node.Description;
                    _listContainer.AddChild(btn);
                }
            }
        }

        private void ShowFilteredNodes(string query)
        {
            var nodes = NodeRegistry.FindNodes(query, BaseNodeType);
            _filteredNodes = nodes.ToList();
            foreach (var node in nodes)
            {
                var btn = CreateItemButton(node.DisplayName, () => {
                    // For dynamic nodes, pass the DisplayName as the key so NodeRegistry.CreateNode can find it
                    string? key = node.DynamicData != null ? node.DisplayName : null;
                    OnNodeSelected?.Invoke(node.Type, key);
                    Close();
                });
                btn.Tooltip = node.Description;
                _listContainer.AddChild(btn);
            }
        }

        private IButton CreateItemButton(string label, Action onClick)
        {
            return new IButton
            {
                Text = label,
                Size = new Vector2(Size.X - 10, 24),
                TextScale = 0.8f,
                OnClick = onClick,
                BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f),
                HoverColor = new Vector4(0.25f, 0.35f, 0.5f, 1.0f)
            };
        }

        private void TrySelectCurrent()
        {
            if (_filteredNodes.Count > 0)
            {
                OnNodeSelected?.Invoke(_filteredNodes[0].Type, null);
                Close();
            }
            else if (_activeCategory != null)
            {
                // If we are in a category and press enter without specific filter, 
                // maybe we just want to select the first node?
                var nodes = NodeRegistry.GetNodesByCategory(_activeCategory, BaseNodeType).ToList();
                if (nodes.Count > 0) 
                {
                    OnNodeSelected?.Invoke(nodes[0].Type, null);
                    Close();
                }
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            // ESC always closes, regardless of focus
            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape))
            {
                Close();
                return true;
            }

            // Check if the mouse press is outside our bounds
            bool mouseIsInside = UpdateLocalMouseHit();
            bool isMousePress = GameInput.IsButtonPressed((int)MouseButton.Left) || 
                               GameInput.IsButtonPressed((int)MouseButton.Right) ||
                               GameInput.IsButtonPressed((int)MouseButton.Middle);

            if (isMousePress && !mouseIsInside)
            {
                Close();
                return false; // Don't consume - let whatever is underneath receive the click
            }

            bool consumed = base.ProcessInput(inputConsumed);
            return consumed;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            // Draw background shadow/border
            float radius = 8.0f;
            renderer.DrawRoundedRect(Vector2.Zero, Size, BackgroundColor, radius);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, new Vector4(0.4f, 0.6f, 1.0f, 1.0f), radius, 2.0f);
            
            base.OnRender(renderer, font);
        }
    }
}
