using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.UI;
using Virtual3D.Input;
using VirtualEditor.Utils;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    /// <summary>
    /// A standalone, floating &amp; dockable code editor window for a single .cs file.
    /// Created on demand (e.g. double-clicking a script in the content browser).
    /// Being an <see cref="IWindow"/>, it can be dragged freely and docked into the
    /// editor's dock manager just like any other panel.
    /// </summary>
    public class ICodeEditorWindow : IWindow
    {
        public override bool PersistInLayout => false;

        public override string? LayoutRestorePath => _filePath;

        // One live window per file path so double-clicking again focuses the existing one.
        private static readonly Dictionary<string, ICodeEditorWindow> _open =
            new Dictionary<string, ICodeEditorWindow>(StringComparer.OrdinalIgnoreCase);

        private readonly ICodeView _editor;
        private readonly string _filePath;

        public string FilePath => _filePath;

        public ICodeEditorWindow(string filePath)
        {
            _filePath = filePath;

            Title = Path.GetFileName(filePath);
            ShowTitleBar = true;
            ShowCloseButton = true;
            IsDraggable = true;
            IsResizable = true;
            CanBeOSWindow = false;
            BackgroundColor = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
            DisableScrollbar = true;
            Size = new Vector2(720, 540);

            var toolBar = new IToolBar();
            toolBar.Size = new Vector2(Size.X, 30);

            var saveBtn = new IButton
            {
                Icon = ProceduralIcons.Save,
                IconOnly = true,
                Text = "Save",
                Size = new Vector2(76, 24),
                Tooltip = "Save (Ctrl+S)",
                Color = new Vector4(0.15f, 0.4f, 0.25f, 1.0f),
                HoverColor = new Vector4(0.2f, 0.55f, 0.35f, 1.0f),
                OnClick = Save
            };
            toolBar.AddTool(saveBtn);

            var reloadBtn = new IButton
            {
                Icon = ProceduralIcons.Load,
                IconOnly = true,
                Text = "Reload",
                Size = new Vector2(86, 24),
                Tooltip = "Reload from disk",
                Color = new Vector4(0.25f, 0.25f, 0.35f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.45f, 1.0f),
                OnClick = Reload
            };
            toolBar.AddTool(reloadBtn);
            ToolBar = toolBar;

            _editor = new ICodeView
            {
                Position = new Vector2(0, 0),
                Size = new Vector2(Size.X - 2, Size.Y - 8),
                IsEnabled = true,
                FilePath = filePath,
                ManagesOwnSize = true
            };

            try { _editor.FullText = File.ReadAllText(filePath); }
            catch (Exception ex) { _editor.FullText = "// Failed to open file:\n// " + ex.Message; }

            AddChild(_editor);

            OnClose = () =>
            {
                _open.Remove(_filePath);
                GameUI.EnsureFullyUndocked(this);
            };
        }

        /// <summary>Opens (or focuses) a floating code editor window for the given file.</summary>
        public static ICodeEditorWindow? OpenFile(string filePath, GameUI? ui)
        {
            if (ui == null || string.IsNullOrEmpty(filePath)) return null;

            if (_open.TryGetValue(filePath, out var existing) && existing != null)
            {
                existing.IsVisible = true;
                GameUI.FocusedControl = existing._editor;
                if (existing.Parent is EditorTabGroup tg)
                {
                    int idx = tg.Windows.IndexOf(existing);
                    if (idx >= 0) tg.ActiveTabIndex = idx;
                }
                else
                {
                    GameUI.EnsureFullyUndocked(existing);
                    if (existing.Parent == null)
                        ui.AddControl(existing);
                }
                return existing;
            }

            var win = new ICodeEditorWindow(filePath);
            int n = _open.Count;
            win.Position = new Vector2(200 + (n % 5) * 28, 130 + (n % 5) * 28);
            _open[filePath] = win;
            ui.AddControl(win);
            GameUI.FocusedControl = win._editor;
            return win;
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(_filePath, _editor.FullText);
                Notifications.Send("File Saved:", Path.GetFileName(_filePath));
                Console.WriteLine($"[CodeEditor] Saved file: {_filePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CodeEditor] Error saving file: {ex.Message}");
            }
        }

        public void Reload()
        {
            try { if (File.Exists(_filePath)) _editor.FullText = File.ReadAllText(_filePath); }
            catch (Exception ex) { Console.WriteLine($"[CodeEditor] Error reloading file: {ex.Message}"); }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            // Keep the editor filling the window's content area (matches scroll-container viewport).
            float offset = GetContentOffset();
            float viewportW = Math.Max(0, Size.X - 2);
            float viewportH = Math.Max(0, Size.Y - offset - FooterHeight);
            _editor.Position = Vector2.Zero;
            _editor.Size = new Vector2(viewportW, viewportH);

            // Ctrl+S saves when this editor is focused.
            if (GameUI.FocusedControl == _editor &&
                (GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl)) &&
                GameInput.IsKeyPressed(Keys.S))
            {
                Save();
            }
        }
    }
}
