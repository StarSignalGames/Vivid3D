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
    public class ITileSelector : IWindow
    {
        private IButton _setFolderBtn;
        private IButton _loadSmartBtn;
        private IImageGrid _grid;
        private string _tilesFolder = "";
        private Tex2D? _folderIcon;
        private List<GameTile> _tiles = new List<GameTile>();

        public ITileSelector()
        {
            Title = "Tile Selector";
            Size = new Vector2(400, 500);
            IsDraggable = true;
            IsResizable = true;
            ShowTitleBar = true;
            ShowCloseButton = true;

            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/folder_icon.png");
            if (File.Exists(iconPath))
            {
                _folderIcon = new Tex2D(iconPath);
            }
            
            var toolbar = new IToolBar { Size = new Vector2(400, 42) };

            _setFolderBtn = new IButton { 
                Icon = _folderIcon,
                Size = new Vector2(32, 32),
                Tooltip = "Browse for a folder containing individual tile images"
            };
            _setFolderBtn.OnClick = SelectFolder;
            toolbar.AddTool(_setFolderBtn);
            
            _loadSmartBtn = new IButton {
                Text = "Load Tiles Smart",
                Size = new Vector2(150, 32),
                Tooltip = "Automatically slice a single sprite sheet into grid tiles"
            };
            _loadSmartBtn.OnClick = LoadSmart;
            toolbar.AddTool(_loadSmartBtn);

            this.ToolBar = toolbar;
            
            _grid = new IImageGrid { 
                Position = new Vector2(5, 5),
                Size = new Vector2(390, 440)
            };
            _grid.OnSelected = (index) => {
                if (index >= 0 && index < _tiles.Count) {
                    EditorGlobals.ActiveEditTile = _tiles[index];
                    EditorGlobals.SelectedObject = _tiles[index];
                }
            };
            AddChild(_grid);
        }

        private void SelectFolder()
        {
            if (OwnerUI == null) return;

            FolderBrowser.Show(OwnerUI, new FolderBrowserOptions
            {
                MemoryKey = "ITileSelector.SelectFolder",
                Title = "Select Tile Folder",
                Description = "Select a folder containing tile images (.png)",
                SelectButtonText = "Select Folder"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                LoadTiles(path);
            });
        }

        private void LoadSmart()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ITileSelector.SelectSpriteSheet",
                Title = "Select a Sprite Sheet",
                Mode = FileBrowserMode.Open,
                Filter = "*.png",
                FilterDisplayName = "PNG Images",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    List<Tex2D> extracted = VirtualEditor.Utils.TileCutter.CutTiles(path);

                    foreach (var tex in _grid.Images)
                    {
                        tex.Dispose();
                    }
                    _grid.Images.Clear();
                    _grid.SelectedIndex = -1;

                    _tiles.Clear();
                    for (int i = 0; i < extracted.Count; i++)
                    {
                        var tex = extracted[i];
                        _tiles.Add(new GameTile
                        {
                            Texture = tex,
                            Name = $"SmartTile_{i}"
                        });
                    }

                    _grid.Images.AddRange(extracted);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Error cutting tiles: " + ex.Message);
                }
            });
        }

        private void LoadTiles(string path)
        {
            _tilesFolder = path;
            
            // Dispose old textures
            foreach (var tex in _grid.Images)
            {
                tex.Dispose();
            }
            _grid.Images.Clear();
            _grid.SelectedIndex = -1;
            
            string[] files = Directory.GetFiles(path, "*.png");
            _tiles.Clear();
            foreach (var file in files)
            {
                string fileName = Path.GetFileName(file);
                if (fileName.StartsWith("Norm_")) continue; // Skip normal maps from being base tiles

                try {
                    var tex = new Tex2D(file);
                    _grid.Images.Add(tex);
                    
                    var tile = new GameTile { 
                        Texture = tex,
                        Name = Path.GetFileNameWithoutExtension(file)
                    };

                    // Smart Normal mapping: look for Norm_<Name>.png
                    string normPath = Path.Combine(path, "Norm_" + fileName);
                    if (File.Exists(normPath))
                    {
                        tile.NormalMap = new Tex2D(normPath);
                    }
                    else
                    {
                        tile.NormalMap = GameManager.BlankNormal;
                    }

                    _tiles.Add(tile);
                } catch (Exception e) {
                    Console.WriteLine($"Error loading tile {file}: {e.Message}");
                }
            }
        }

        public Tex2D? GetSelectedTile()
        {
            if (_grid.SelectedIndex >= 0 && _grid.SelectedIndex < _grid.Images.Count)
            {
                return _grid.Images[_grid.SelectedIndex];
            }
            return null;
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            if (_grid != null)
            {
                _grid.Size = new Vector2(newSize.X - 10, newSize.Y);
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _folderIcon?.Dispose();
            foreach (var tex in _grid.Images)
            {
                tex.Dispose();
            }
            _tiles.Clear();
        }
    }
}
