using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;
using VirtualEditor.UI;

namespace VirtualEditor.States
{
    /// <summary>
    /// Being — procedural human/android editor (MetaHuman-style).
    /// Dock layout: Tree (left) | View (center) | Generation (right).
    /// </summary>
    public class SBeingEditor : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        private IBeingView? _view;
        private IBeingTree? _tree;
        private IBeingGeneration? _generation;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();

            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            SetupChrome();
            SetupPanels();
            SetupDockLayout();

            Console.WriteLine("[SBeingEditor] Being workspace initialized.");
        }

        private void SetupChrome()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Back To Main Editor"),
                Icon = ProceduralIcons.Exit,
                OnClick = () => { Window.PopState(); Window.PushState(new SEditorMain()); }
            });

            var viewMenu = new IVerticalMenu();
            viewMenu.AddItem(new IMenuItem { Text = Loc.T("View"), OnClick = () => ShowWindow(_view) });
            viewMenu.AddItem(new IMenuItem { Text = Loc.T("Tree"), OnClick = () => ShowWindow(_tree) });
            viewMenu.AddItem(new IMenuItem { Text = Loc.T("Generation"), OnClick = () => ShowWindow(_generation) });

            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24),
                Position = Vector2.Zero
            };
            _mainMenu.AddItem(new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu });
            _mainMenu.AddItem(new IMenuItem(Loc.T("Window"), null) { SubMenu = viewMenu });
            UI.MainMenu = _mainMenu;

            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };
            _toolBar.AddTool(new IButton
            {
                Text = Loc.T("Preview"),
                Size = new Vector2(96, 26),
                Tooltip = Loc.T("Build a mesh from the selected chunks and show it in the view"),
                OnClick = PreviewBeing
            });
            UI.ToolBar = _toolBar;
        }

        private void SetupPanels()
        {
            _view = new IBeingView();
            _tree = new IBeingTree();
            _generation = new IBeingGeneration
            {
                OnCreateBeing = OnCreateBeing
            };
        }

        private BeingTypeInfo? _bodyType;
        private readonly List<BeingChunkInfo> _selectedChunks = new();

        private void OnCreateBeing(BeingTypeInfo body, BeingChunkInfo torso)
        {
            _bodyType = body;
            _selectedChunks.Clear();
            _selectedChunks.Add(torso);
            Console.WriteLine($"[SBeingEditor] New Being — {body.Name} / {torso.Part} {torso.Name}");
            PreviewBeing();
        }

        private void PreviewBeing()
        {
            if (_view == null || _bodyType == null || _selectedChunks.Count == 0)
            {
                VirtualEditor.Utils.Notifications.Send(
                    Loc.T("Being"),
                    Loc.T("Pick a being type and a torso first."));
                return;
            }

            try
            {
                // Only chunks the user picked. Never scan the body folder for arms, legs, head, or hands.
                var paths = new List<string>(_selectedChunks.Count);
                foreach (var chunk in _selectedChunks)
                {
                    if (string.IsNullOrWhiteSpace(chunk.FilePath))
                        continue;
                    paths.Add(chunk.FilePath);
                }
                if (paths.Count == 0)
                    throw new InvalidOperationException("No chunks selected.");
                GraphNode node = BeingAnimatedMesh.Build(_bodyType.Value.Name, paths);
                _view.ShowCharacter(node);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SBeingEditor] Preview failed: {ex}");
                VirtualEditor.Utils.Notifications.Send(Loc.T("Being"), ex.Message);
            }
        }

        private void SetupDockLayout()
        {
            float availableHeight = Window.ClientSize.Y - 60f;
            float clientW = Math.Max(1f, Window.ClientSize.X);
            const float leftWidth = 260f;
            const float rightWidth = 320f;

            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, availableHeight),
                Position = new Vector2(0, 60f),
                LeftWidth = leftWidth,
                RightWidth = rightWidth
            };
            UI.Dock = _dockManager;

            var treeGroup = new EditorTabGroup();
            if (_tree != null) treeGroup.AddWindow(_tree);

            var viewGroup = new EditorTabGroup();
            if (_view != null) viewGroup.AddWindow(_view);

            var generationGroup = new EditorTabGroup();
            if (_generation != null) generationGroup.AddWindow(_generation);

            var centerRightSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = (clientW - rightWidth) / clientW,
                MinChildSize = 120f
            };
            centerRightSplitter.Control1 = viewGroup;
            centerRightSplitter.Control2 = generationGroup;

            var rootSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = leftWidth / clientW,
                MinChildSize = 120f
            };
            rootSplitter.Control1 = treeGroup;
            rootSplitter.Control2 = centerRightSplitter;

            _dockManager.RootNode = rootSplitter;
        }

        private void ShowWindow(IWindow? window)
        {
            if (window == null) return;
            window.IsVisible = true;
            if (window.OwnerUI == null)
                UI.AddControl(window);
        }

        public override void RenderState(FrameEventArgs args)
        {
            if (_renderer == null) return;

            _renderer.Begin();
            _renderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, 60), new Vector4(0.08f, 0.08f, 0.1f, 1.0f), null);
            _renderer.DrawLine(new Vector2(0, 59), new Vector2(Window.ClientSize.X, 59), new Vector4(0.2f, 0.2f, 0.25f, 0.6f));
            UI.Render(_renderer);
            _renderer.End();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);

            if (_mainMenu != null)
            {
                _mainMenu.Size = new Vector2(e.Width, 24);
                _mainMenu.Position = Vector2.Zero;
            }

            if (_toolBar != null)
            {
                _toolBar.Size = new Vector2(e.Width, 36);
                _toolBar.Position = new Vector2(0, 24);
            }

            if (_dockManager != null)
            {
                _dockManager.Position = new Vector2(0, 60f);
                _dockManager.Size = new Vector2(e.Width, e.Height - 60f);
                _dockManager.RecalculateLayout();
            }
        }

        public override void DestroyState()
        {
            _view?.Preview.Dispose();

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
                UI.Dock = null;

            _dockManager?.Dispose();
            _dockManager = null;

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            base.DestroyState();
        }
    }
}
