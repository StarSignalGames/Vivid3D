using Virtual3D.UI;
using Virtual3D.Draw;
using Font = Virtual3D.Draw.Font;
using OpenTK.Mathematics;
using System.IO;
using System.Collections.Generic;
using System;
using Virtual3D.World;
using Virtual3D.Core;

namespace VirtualEditor.UI
{
    public class TileCategory : GameObject
    {
        public List<GameTile> Tiles { get; } = new List<GameTile>();
        public string? SourcePath { get; set; }
        public TileCategory(string name) { Name = name; }
    }

    public class TileCategoryProvider : ITreeProvider<TileCategory>
    {
        public string GetLabel(TileCategory item) => item.Name;
        public IEnumerable<TileCategory> GetChildren(TileCategory item) => Enumerable.Empty<TileCategory>();
        public bool IsExpanded(TileCategory item) => false;
        public void SetExpanded(TileCategory item, bool expanded) { }
        public bool HasChildren(TileCategory item) => false;
        public Tex2D? GetIcon(TileCategory item) => null;
    }

    public class TileManagerData
    {
        public List<string> Categories { get; set; } = new List<string>();
        public string LastPath { get; set; } = "";
    }

    public class ITileManager : IWindow
    {
        private IButton _addFolderBtn;
        private IImageGrid _grid;
        private IGenericTreeView<TileCategory> _tree;
        private ISplitter _splitter;
        private Tex2D? _folderIcon;
        private List<TileCategory> _categories = new List<TileCategory>();
        private IVerticalMenu? _treeContextMenu;
        private string _lastPath = "";

        public ITileManager()
        {
            Title = "Tile Manager";
            Size = new Vector2(600, 500);
            IsDraggable = true;
            IsResizable = true;
            ShowTitleBar = true;
            ShowCloseButton = true;

            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/folder_icon.png");
            if (File.Exists(iconPath))
            {
                _folderIcon = new Tex2D(iconPath);
            }
            
            var toolbar = new IToolBar { Size = new Vector2(600, 42) };

            _addFolderBtn = new IButton { 
                Icon = _folderIcon,
                Text = "Add Folder",
                Size = new Vector2(120, 32),
                Tooltip = "Add a folder category"
            };
            _addFolderBtn.OnClick = SelectFolder;
            toolbar.AddTool(_addFolderBtn);
            
            this.ToolBar = toolbar;

            _splitter = new ISplitter { 
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 180,
                Position = Vector2.Zero,
                Size = new Vector2(Size.X, Size.Y)
            };

            _tree = new IGenericTreeView<TileCategory> {
                Provider = new TileCategoryProvider(),
                MinHeight = 400
            };
            _tree.OnItemSelected = (cat) => {
                _tree.SelectedItem = cat;
                UpdateGrid(cat);
                EditorGlobals.SelectedObject = cat; 
            };
            _tree.OnRightClick = (cat, pos) => {
                if (_treeContextMenu == null) _treeContextMenu = new IVerticalMenu();
                _treeContextMenu.ClearChildren();
                _treeContextMenu.AddItem(new IMenuItem("Remove Category", () => RemoveCategory(cat)));
                if (OwnerUI != null && !OwnerUI.Roots.Contains(_treeContextMenu)) OwnerUI.AddControl(_treeContextMenu);
                _treeContextMenu.Open(pos);
                _treeContextMenu.Focus();
            };

            _grid = new IImageGrid { 
                TileSize = 64,
                Padding = 8,
                Position = new Vector2(5, 5) // Slight offset
            };
            _grid.OnSelected = (index) => {
                var selectedCat = _tree.SelectedItem;
                if (selectedCat != null && index >= 0 && index < selectedCat.Tiles.Count) {
                    EditorGlobals.ActiveEditTile = selectedCat.Tiles[index];
                    EditorGlobals.SelectedObject = selectedCat.Tiles[index];
                }
            };

            _splitter.Control1 = _tree;
            _splitter.Control2 = _grid; 
            
            AddChild(_splitter);

            LoadCategories(); // Added call to LoadCategories
        }

        // Added LoadCategories function
        private void LoadCategories()
        {
            string infoPath = Path.Combine(ProjectInfo.CurrentProjectPath, "tilemanager.info");
            if (File.Exists(infoPath))
            {
                try
                {
                    string json = File.ReadAllText(infoPath);
                    var data = System.Text.Json.JsonSerializer.Deserialize<TileManagerData>(json);
                    if (data != null)
                    {
                        _lastPath = data.LastPath;
                        if (data.Categories != null)
                        {
                            foreach (var path in data.Categories)
                            {
                                if (Directory.Exists(path))
                                {
                                    AddCategory(path, false);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to load tile manager info: {ex.Message}");
                }
            }
        }

        // Added SaveCategories function
        private void SaveCategories()
        {
            try
            {
                string infoPath = Path.Combine(ProjectInfo.CurrentProjectPath, "tilemanager.info");
                var data = new TileManagerData {
                    Categories = _categories.Select(c => c.SourcePath!).Where(p => !string.IsNullOrEmpty(p)).ToList(),
                    LastPath = _lastPath
                };
                string json = System.Text.Json.JsonSerializer.Serialize(data, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(infoPath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save tile manager info: {ex.Message}");
            }
        }

        private void RemoveCategory(TileCategory cat)
        {
            if (_categories.Contains(cat))
            {
                _categories.Remove(cat);
                _tree.SetRoots(_categories);
                if (_tree.SelectedItem == cat)
                {
                    _tree.SelectedItem = null;
                    _grid.Images.Clear();
                }
                SaveCategories();
                Console.WriteLine($"Removed category: {cat.Name}");
            }
        }

        private void SelectFolder()
        {
            if (OwnerUI == null) return;

            FolderBrowser.Show(OwnerUI, new FolderBrowserOptions
            {
                MemoryKey = "ITileManager.SelectFolder",
                Title = "Select Tile Folder",
                Description = "Select a folder containing tile images (.png)",
                InitialPath = !string.IsNullOrEmpty(_lastPath) && Directory.Exists(_lastPath) ? _lastPath : null,
                SelectButtonText = "Select Folder"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                _lastPath = path;
                AddCategory(path);
            });
        }

        // Modified AddCategory function signature and body
        private void AddCategory(string path, bool save = true)
        {
            string catName = Path.GetFileName(path);
            var cat = new TileCategory(catName) { SourcePath = path }; // Set SourcePath for category
            
            string[] files = Directory.GetFiles(path, "*.png");
            foreach (var file in files)
            {
                string fileName = Path.GetFileName(file);
                // Only process base albedo files
                if (!fileName.EndsWith("_albedo.png")) continue;

                try {
                    var tex = new Tex2D(file);
                    var tileName = fileName.Replace("_albedo.png", "");
                    var tile = new GameTile { 
                        Texture = tex,
                        Name = tileName,
                        SourcePath = file 
                    };

                    // Try to load custom tile properties
                    tile.LoadConfig();

                    // Resolve Normal and Height maps using the new convention
                    string normPath = file.Replace("_albedo.png", "_normal.png");
                    tile.NormalMap = (normPath != file && File.Exists(normPath)) ? new Tex2D(normPath) : GameManager.BlankNormal;

                    string specPath = file.Replace("_albedo.png", "_specular.png");
                    tile.SpecularMap = (specPath != file && File.Exists(specPath)) ? new Tex2D(specPath) : GameManager.BlankBlack;

                    // Use uniform flat depth (16/255) for all tiles
                    tile.DepthMap = GameManager.BlankFlatTileDepth;

                    cat.Tiles.Add(tile);
                } catch (Exception e) {
                    Console.WriteLine($"Error loading tile {file}: {e.Message}");
                }
            }

            _categories.Add(cat);
            _tree.SetRoots(_categories);
            _tree.SelectedItem = cat;
            UpdateGrid(cat);

            if (save) SaveCategories(); // Conditionally save categories
        }

        private void UpdateGrid(TileCategory cat)
        {
            // Clear existing
            _grid.Images.Clear();
            _grid.SelectedIndex = -1;

            foreach (var tile in cat.Tiles) {
                _grid.Images.Add(tile.Texture ?? GameManager.BlankWhite); // Use blank if null to keep indices 1:1
            }
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            if (_splitter != null)
            {
                _splitter.Size = newSize;
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _folderIcon?.Dispose();
            foreach (var cat in _categories) {
                foreach (var tile in cat.Tiles) {
                    tile.Texture?.Dispose();
                    if (tile.NormalMap != null && tile.NormalMap != GameManager.BlankNormal)
                        tile.NormalMap.Dispose();
                }
            }
            _categories.Clear();
        }
    }
}
