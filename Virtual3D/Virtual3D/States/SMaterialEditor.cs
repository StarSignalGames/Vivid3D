using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using Virtual3D.Input;
using Virtual3D.World;
using VirtualEditor.UI;
using VirtualEditor.Docs;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Virtual3D.Scripting;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Graphs;
using VirtualEditor.Utils;

namespace VirtualEditor.States
{
    public class SMaterialEditor : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        private IMaterialPreview? _materialPreview;
        private IMaterialGraph? _materialGraph;
        private IProperties? _propertiesEditor;
        private IMaterialVars? _varsEditor;
        private IContent? _contentBrowser;
        private EditorTabGroup? _bottomTabGroup;
        private ContentDrawer? _contentDrawer;
        private float _bottomPinnedSplit;
        private bool _bottomHeightAnimating;
        private float _bottomAnimTargetH;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;
        private EditorGraph? _currentGraph;
        private IMaterialNodeSelector? _activeNodeSelector;
        private float _compileSuccessTimer = 0f;

        public override void InitState()
        {
            base.InitState();

            EnsureUiFonts();
            
            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            // ── File Menu ────────────────────────────────────────────────
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New Material"), Icon = ProceduralIcons.New, OnClick = () => ShowNewMaterialDialog() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Load Material..."), Icon = ProceduralIcons.Load, OnClick = () => LoadMaterial() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save Material"), Icon = ProceduralIcons.Save, OnClick = () => SaveMaterial() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Back To Main Editor"), Icon = ProceduralIcons.Exit, OnClick = () => { Window.PopState(); Window.PushState(new SEditorMain()); } });

            var fileItem = new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu };
            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24),
                Position = Vector2.Zero
            };
            _mainMenu.AddItem(fileItem);

            // Edit Menu
            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Cut"), Icon = ProceduralIcons.Cut, OnClick = () => GraphClipboard.Cut(_materialGraph?.Editor), ShortcutText = "Ctrl+X" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Copy"), Icon = ProceduralIcons.Copy, OnClick = () => GraphClipboard.Copy(_materialGraph?.Editor), ShortcutText = "Ctrl+C" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Paste"), Icon = ProceduralIcons.Paste, OnClick = () => GraphClipboard.Paste(_materialGraph?.Editor), ShortcutText = "Ctrl+V" });

            var editItem = new IMenuItem(Loc.T("Edit"), null) { SubMenu = editMenu };
            _mainMenu.AddItem(editItem);

            UI.MainMenu = _mainMenu;

            // ── Toolbar ──────────────────────────────────────────────────
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };

            var compileBtn = new IButton
            {
                Icon = ProceduralIcons.Compile32,
                IconOnly = true,
                Size = new Vector2(32, 28),
                Color      = new Vector4(0.15f, 0.35f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.22f, 0.52f, 0.22f, 1.0f),
                OnClick = () => CompileGraph()
            };
            _toolBar.AddTool(compileBtn);

            var cleanBtn = new IButton
            {
                Icon = ProceduralIcons.Clean32,
                IconOnly = true,
                Size = new Vector2(32, 28),
                Color      = new Vector4(0.25f, 0.25f, 0.32f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.44f, 1.0f),
                OnClick = () => AutoCleanGraph()
            };
            _toolBar.AddTool(cleanBtn);

            var exportBtn = new IButton
            {
                Icon = ProceduralIcons.Export32,
                IconOnly = true,
                Size = new Vector2(32, 28),
                Color      = new Vector4(0.32f, 0.22f, 0.12f, 1.0f),
                HoverColor = new Vector4(0.44f, 0.32f, 0.20f, 1.0f),
                OnClick = () => ExportMaterial()
            };
            _toolBar.AddTool(exportBtn);

            UI.ToolBar = _toolBar;



            // Initialize Components
            _materialPreview = new IMaterialPreview { GlassTitleBar = false, GlassContent = false, BackgroundColor = new Vector4(0.2f, 0.15f, 0.25f, 1.0f) };
            _propertiesEditor = new IProperties { GlassTitleBar = false, GlassContent = false };
            _varsEditor = new IMaterialVars { GlassTitleBar = false, GlassContent = false, Size = new Vector2(300, 600) };
            _materialGraph = new IMaterialGraph { GlassTitleBar = false, GlassContent = false, BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f) };
            _contentBrowser = new IContent { GlassTitleBar = false, GlassContent = false };

            // Dock Variables to Properties
            _propertiesEditor.Dock(_varsEditor);

            _materialGraph.Editor.OnSelectionChanged = (nodes) =>
            {
                var list = nodes.ToList();
                if (list.Count == 1)
                {
                    EditorGlobals.PropertyTarget = list[0];
                }
                else
                {
                    EditorGlobals.PropertyTarget = null;
                }
            };
            
            _materialGraph.Editor.OnRightClick = () => OpenNodeSelector();

            // Preview on the left, graph beside it, Properties + Vars on the far right.
            // Content peeks from a bottom strip, same as the scene editor.
            float width = Math.Max(1f, Window.ClientSize.X);
            float availableHeight = Math.Max(1f, Window.ClientSize.Y - 60f);
            const float propsWidth = 340f;

            _dockManager = new WindowDockManager
            {
                Size = new Vector2(width, availableHeight),
                Position = new Vector2(0, 60f),
                RightWidth = propsWidth,
                BottomHeight = EditorTabGroup.TabBarHeight
            };
            UI.Dock = _dockManager;

            var previewGroup = new EditorTabGroup();
            if (_materialPreview != null) previewGroup.AddWindow(_materialPreview);

            var graphGroup = new EditorTabGroup();
            if (_materialGraph != null) graphGroup.AddWindow(_materialGraph);

            var leftSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.46f,
                MinChildSize = 220f
            };
            leftSplit.Control1 = previewGroup;
            leftSplit.Control2 = graphGroup;

            var propertiesGroup = new EditorTabGroup();
            if (_propertiesEditor != null) propertiesGroup.AddWindow(_propertiesEditor);
            if (_varsEditor != null) propertiesGroup.AddWindow(_varsEditor, activate: false);

            var upperSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = Math.Clamp((width - propsWidth) / width, 0.52f, 0.82f),
                MinChildSize = 200f
            };
            upperSplit.Control1 = leftSplit;
            upperSplit.Control2 = propertiesGroup;

            var bottomGroup = new EditorTabGroup { AutoHideBottom = true };
            if (_contentBrowser != null) bottomGroup.AddWindow(_contentBrowser);
            _bottomTabGroup = bottomGroup;

            var rootSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.72f,
                MinChildSize = 24f,
                Control2FixedHeight = EditorTabGroup.TabBarHeight
            };
            rootSplitter.Control1 = upperSplit;
            rootSplitter.Control2 = bottomGroup;

            _dockManager.RootNode = rootSplitter;

            _contentDrawer = new ContentDrawer();
            _contentDrawer.OnClosed = OnBottomDrawerClosed;
            UI.AddOverlay(_contentDrawer);
            ConfigureBottomAutoHide();
            
            // Rebuild selection list for variables initially
            _varsEditor?.RebuildList();

            // Selection sync
            INodeControl.OnNodeFocused = (node) => {
                EditorGlobals.PropertyTarget = node;
            };

            // Docs capture prefers a fuller PBR graph; otherwise Simple.
            if (DocsCaptureSession.IsActive)
                NewMaterial(1);
            else
                NewMaterial();

            if (DocsCaptureSession.IsActive)
                PrepareDocsCaptureSampleGraph();

            RegisterDocsCaptureTargets();
        }

        private static void EnsureUiFonts()
        {
            EditorUiFonts.Initialize();

            if (GameUI.CurrentFont == null)
                Console.WriteLine("[SMaterialEditor] WARNING: Editor UI font not loaded (IBM Plex / Inter missing). Text will not render.");
        }

        private void PrepareDocsCaptureSampleGraph()
        {
            if (_currentGraph == null) return;

            // Prefer a real authored sample from the project when present.
            try
            {
                string materialsDir = GetMaterialsDirectory();
                string sample = Path.Combine(materialsDir, "testComplex.json");
                // YProject uses lowercase "assets"
                if (!File.Exists(sample) && !string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                    sample = Path.Combine(ProjectInfo.CurrentProjectPath, "assets", "Materials", "testComplex.json");

                if (File.Exists(sample))
                {
                    string json = File.ReadAllText(sample);
                    _currentGraph = DeserializeGraph(json);
                    _materialGraph?.SetGraphAnimated(_currentGraph);
                    _varsEditor?.SetGraph(_currentGraph);
                    Console.WriteLine($"[DocsCapture] Loaded sample material graph: {sample}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DocsCapture] Sample material load failed: {ex.Message}");
            }

            if (_currentGraph.Variables.Count == 0)
            {
                _currentGraph.Variables.Add(new GraphVariable
                {
                    Name = "uRoughness",
                    Type = GraphVarType.Float,
                    DefaultValue = 0.5f
                });
                _varsEditor?.RebuildList();
            }

            // Pick a node that exposes editable ports/props (prefer noise/math over bare output).
            var interesting = _currentGraph.Nodes
                .FirstOrDefault(n => n.GetType().Name.IndexOf("Noise", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? _currentGraph.Nodes.FirstOrDefault(n => !(n is MaterialNode))
                ?? _currentGraph.Nodes.OfType<MaterialNode>().FirstOrDefault()
                ?? _currentGraph.Nodes.FirstOrDefault();

            if (interesting != null)
            {
                EditorGlobals.PropertyTargetPinned = false;
                EditorGlobals.PropertyTarget = interesting;

                // Best-effort visual selection in the graph canvas.
                var editor = _materialGraph?.Editor;
                if (editor != null)
                {
                    var ctrl = editor.Children.OfType<INodeControl>()
                        .FirstOrDefault(c => ReferenceEquals(c.Node, interesting));
                    if (ctrl != null)
                        editor.SelectNode(ctrl, multi: false);
                }

                Console.WriteLine($"[DocsCapture] Selected material node '{interesting.Name}' for Properties.");
            }
        }

        private void RegisterDocsCaptureTargets()
        {
            if (!DocsCaptureSession.IsActive)
                return;

            var targets = new MaterialEditorCaptureTargets
            {
                UI = UI,
                MainMenu = _mainMenu,
                ToolBar = _toolBar,
                MaterialPreview = _materialPreview,
                Properties = _propertiesEditor,
                Variables = _varsEditor,
                MaterialGraph = _materialGraph,
                ContentBrowser = _contentBrowser
            };

            targets.Overlays.Add(new DocsOverlayCapture
            {
                Id = "dialog-new-material",
                EnsureVisible = DocsEnsureNewMaterialDialog,
                AfterCapture = DocsCloseNewMaterialDialog
            });
            targets.Overlays.Add(new DocsOverlayCapture
            {
                Id = "overlay-node-selector",
                EnsureVisible = DocsEnsureNodeSelector,
                AfterCapture = DocsCloseNodeSelector
            });

            DocsCaptureSession.RegisterMaterialTargets(targets);
        }

        private UIControl? _docsNewMaterialDialog;

        private UIControl? DocsEnsureNewMaterialDialog()
        {
            DocsCloseNewMaterialDialog();
            var dialog = new INewMaterialDialog();
            dialog.OnSimpleSelected = () => { };
            dialog.OnPBRSelected = () => { };
            dialog.OnPostProcessSelected = () => { };
            dialog.OnRaytracerSelected = () => { };
            dialog.OnRaytracerSimpleSelected = () => { };
            dialog.Position = new Vector2(
                (Window.ClientSize.X - dialog.Size.X) * 0.5f,
                (Window.ClientSize.Y - dialog.Size.Y) * 0.5f);
            UI.Overlays.Add(dialog);
            dialog.OwnerUI = UI;
            _docsNewMaterialDialog = dialog;
            return dialog;
        }

        private void DocsCloseNewMaterialDialog()
        {
            if (_docsNewMaterialDialog == null) return;
            if (_docsNewMaterialDialog is INewMaterialDialog d)
                d.Close();
            else
            {
                UI.Overlays.Remove(_docsNewMaterialDialog);
                GameUI.RemoveFromParent(_docsNewMaterialDialog);
            }
            _docsNewMaterialDialog = null;
        }

        private UIControl? DocsEnsureNodeSelector()
        {
            OpenNodeSelector();
            if (_activeNodeSelector != null)
            {
                _activeNodeSelector.Position = new Vector2(
                    Window.ClientSize.X * 0.5f - _activeNodeSelector.Size.X * 0.5f,
                    Window.ClientSize.Y * 0.5f - _activeNodeSelector.Size.Y * 0.5f);
            }
            return _activeNodeSelector;
        }

        private void DocsCloseNodeSelector()
        {
            if (_activeNodeSelector == null) return;
            UI.RemoveOverlay(_activeNodeSelector);
            GameUI.RemoveFromParent(_activeNodeSelector);
            _activeNodeSelector = null;
        }

        private void ShowNewMaterialDialog()
        {
            var dialog = new INewMaterialDialog();
            dialog.OnSimpleSelected = () => { NewMaterial(0); dialog.Close(); };
            dialog.OnPBRSelected = () => { NewMaterial(1); dialog.Close(); };
            dialog.OnPostProcessSelected = () => { NewMaterial(2); dialog.Close(); };
            dialog.OnRaytracerSelected = () => { NewMaterial(3); dialog.Close(); };
            dialog.OnRaytracerSimpleSelected = () => { NewMaterial(4); dialog.Close(); };
            
            // Center the dialog
            dialog.Position = new Vector2((Window.ClientSize.X - dialog.Size.X) * 0.5f, (Window.ClientSize.Y - dialog.Size.Y) * 0.5f);
            
            UI.Overlays.Add(dialog);
            dialog.OwnerUI = UI;
        }

        private void NewMaterial(int type = 0) // 0: Simple, 1: PBR, 2: PostProcess, 3: Raytracer PBR, 4: Raytracer Simple
        {
            _currentGraph = new EditorGraph();
            _varsEditor?.SetGraph(_currentGraph);
            MaterialNode output;
            if (type == 0)
            {
                output = new MaterialOutputSimple { Position = new Vector2(400, 300) };
            }
            else if (type == 1)
            {
                output = new MaterialOutputNode { Position = new Vector2(400, 300) };
            }
            else if (type == 2)
            {
                output = new MaterialOutputPostProcess { Position = new Vector2(400, 300) };
            }
            else if (type == 4)
            {
                output = new MaterialOutputRaytracerSimple { Position = new Vector2(400, 300) };
            }
            else
            {
                output = new MaterialOutputRaytracer { Position = new Vector2(400, 300) };
            }
            _currentGraph.AddNode(output);
            _materialGraph?.SetGraphAnimated(_currentGraph);
            string typeName = type switch { 0 => "Simple", 1 => "Full PBR", 2 => "Post-Process", 3 => "PBR (Raytracer)", 4 => "Simple (Raytracer)", _ => "Unknown" };
            Console.WriteLine($"[SMaterialEditor] Created a new {typeName} material graph.");
        }

        // --- Inner Dialog Class ---
        private class INewMaterialDialog : UIControl
        {
            public Action? OnSimpleSelected { get; set; }
            public Action? OnPBRSelected { get; set; }
            public Action? OnPostProcessSelected { get; set; }
            public Action? OnRaytracerSelected { get; set; }
            public Action? OnRaytracerSimpleSelected { get; set; }

            public INewMaterialDialog()
            {
                Size = new Vector2(300, 310);
                BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 0.98f);
                
                var label = new TextLabel { Text = Loc.T("Select Material Type"), Position = new Vector2(10, 10), Size = new Vector2(280, 24), TextScale = 0.8f, HorizontalAlignment = UIAlignment.Center };
                AddChild(label);

                var simpleBtn = new IButton { 
                    Text = Loc.T("Simple (Unlit)"), 
                    Size = new Vector2(280, 40), 
                    Position = new Vector2(10, 50),
                    BackgroundColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f),
                    OnClick = () => OnSimpleSelected?.Invoke()
                };
                AddChild(simpleBtn);

                var pbrBtn = new IButton { 
                    Text = Loc.T("Complex (PBR)"), 
                    Size = new Vector2(280, 40), 
                    Position = new Vector2(10, 100),
                    BackgroundColor = new Vector4(0.25f, 0.2f, 0.35f, 1.0f),
                    OnClick = () => OnPBRSelected?.Invoke()
                };
                AddChild(pbrBtn);

                var ppBtn = new IButton { 
                    Text = Loc.T("Post-Process Pass"), 
                    Size = new Vector2(280, 40), 
                    Position = new Vector2(10, 150),
                    BackgroundColor = new Vector4(0.15f, 0.3f, 0.25f, 1.0f),
                    OnClick = () => OnPostProcessSelected?.Invoke()
                };
                AddChild(ppBtn);

                var rtBtn = new IButton { 
                    Text = Loc.T("PBR (Raytracer)"), 
                    Size = new Vector2(280, 40), 
                    Position = new Vector2(10, 200),
                    BackgroundColor = new Vector4(0.35f, 0.15f, 0.15f, 1.0f),
                    OnClick = () => OnRaytracerSelected?.Invoke()
                };
                AddChild(rtBtn);

                var rtSimpleBtn = new IButton {
                    Text = Loc.T("Simple (Raytracer)"),
                    Size = new Vector2(280, 40),
                    Position = new Vector2(10, 250),
                    BackgroundColor = new Vector4(0.35f, 0.22f, 0.12f, 1.0f),
                    OnClick = () => OnRaytracerSimpleSelected?.Invoke()
                };
                AddChild(rtSimpleBtn);
            }

            public void Close()
            {
                if (OwnerUI != null) OwnerUI.Overlays.Remove(this);
                GameUI.RemoveFromParent(this);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                float radius = 12.0f;
                renderer.DrawRoundedRect(Vector2.Zero, Size, BackgroundColor, radius);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, new Vector4(0.4f, 0.6f, 1.0f, 1.0f), radius, 2.0f);
                base.OnRender(renderer, font);
            }
            
            public override bool ProcessInput(bool inputConsumed = false)
            {
                if (GameInput.IsKeyPressed(Keys.Escape)) { Close(); return true; }
                bool mouseInside = UpdateLocalMouseHit();
                bool consumed = base.ProcessInput(inputConsumed);
                if (!consumed && GameInput.IsButtonPressed((int)MouseButton.Left) && !mouseInside) { Close(); return true; }
                return true; // Modal behavior
            }
        }

        private void LoadMaterial()
        {
            string materialsDir = GetMaterialsDirectory();
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SMaterialEditor.Load",
                Title = Loc.T("Load Material Graph"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(materialsDir) ? materialsDir : null,
                Filter = "*.json",
                FilterDisplayName = Loc.T("Material Graph"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                try
                {
                    string json = File.ReadAllText(path);
                    _currentGraph = DeserializeGraph(json);
                    _materialGraph?.SetGraphAnimated(_currentGraph);
                    _varsEditor?.SetGraph(_currentGraph);
                    Console.WriteLine($"[SMaterialEditor] Loaded material graph from {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SMaterialEditor] Failed to load material graph: {ex.Message}");
                }
            });
        }

        private void SaveMaterial()
        {
            if (_currentGraph == null)
            {
                Console.WriteLine("[SMaterialEditor] Nothing to save.");
                return;
            }

            string materialsDir = GetMaterialsDirectory();
            if (!Directory.Exists(materialsDir))
                Directory.CreateDirectory(materialsDir);

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SMaterialEditor.Save",
                Title = Loc.T("Save Material Graph"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = materialsDir,
                Filter = "*.json",
                FilterDisplayName = Loc.T("Material Graph"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _currentGraph == null)
                    return;
                try
                {
                    string json = SerializeGraph(_currentGraph);
                    File.WriteAllText(path, json);
                    Console.WriteLine($"[SMaterialEditor] Saved material graph to {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SMaterialEditor] Failed to save material graph: {ex.Message}");
                }
            });
        }

        private const string PreviewMaterialClassName = "MaterialEditorPreview";

        private void CompileGraph()
        {
            if (_currentGraph == null)
            {
                Console.WriteLine("[SMaterialEditor] No graph loaded to compile.");
                return;
            }

            Console.WriteLine("[SMaterialEditor] Compiling material graph...");

            string projectPath = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrEmpty(projectPath)) projectPath = AppDomain.CurrentDomain.BaseDirectory;

            string previewDir = Path.Combine(projectPath, "temp", "material_preview");
            Directory.CreateDirectory(previewDir);
            RemoveLegacyPreviewCompileArtifacts(projectPath);

            if (MaterialCompiler.Compile(_currentGraph, out string vertPath, out string fragPath, out var samplers, out string csharpSource, PreviewMaterialClassName, previewDir, true))
            {
                try
                {
                    string csPath = Path.Combine(previewDir, PreviewMaterialClassName + ".cs");
                    File.WriteAllText(csPath, csharpSource);
                    Console.WriteLine($"[SMaterialEditor] Preview material saved to {csPath}");
                    Console.WriteLine($"[SMaterialEditor] Generated shader source: {fragPath}");

                    bool isRaytracer = _currentGraph.Nodes.OfType<MaterialOutputRaytracer>().Any()
                        || _currentGraph.Nodes.OfType<MaterialOutputRaytracerSimple>().Any();

                    string spvPath = fragPath + ".spv";
                    if (!VulkanShaderCompiler.CompileShader(fragPath, spvPath, out string vkCompileErrors))
                    {
                        IMessageBox.Show(UI, Loc.T("Shader Compile Error"), vkCompileErrors);
                        return;
                    }

                    if (isRaytracer)
                    {
                        string previewFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_preview.frag");
                        if (File.Exists(previewFragPath))
                        {
                            if (!VulkanShaderCompiler.CompileShader(previewFragPath, previewFragPath + ".spv", out string previewErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), previewErrors);
                                return;
                            }
                        }
                    }

                    bool wantsTransparentPath =
                        !isRaytracer
                        && ((_currentGraph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.TransparentPath ?? false)
                        || (_currentGraph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.TransparentPath ?? false));
                    bool wantsRefractionPath =
                        !isRaytracer
                        && ((_currentGraph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.RefractionPath ?? false)
                        || (_currentGraph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.RefractionPath ?? false));
                    bool wantsCullBackface =
                        (_currentGraph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.CullBackface ?? true)
                        && (_currentGraph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.CullBackface ?? true);
                    string? alphaSpvPath = null;
                    string? shadowColorSpvPath = null;
                    string? refractionSpvPath = null;
                    if (wantsTransparentPath)
                    {
                        string alphaFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_alpha.frag");
                        string alphaVertPath = Path.Combine(previewDir, PreviewMaterialClassName + "_alpha.vert");
                        alphaSpvPath = alphaFragPath + ".spv";
                        string alphaVertSpvPath = alphaVertPath + ".spv";
                        if (!File.Exists(alphaFragPath) || !File.Exists(alphaVertPath))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"),
                                $"Transparent Path shaders missing.\nFrag: {alphaFragPath}\nVert: {alphaVertPath}");
                            return;
                        }
                        if (!VulkanShaderCompiler.CompileShader(alphaVertPath, alphaVertSpvPath, out string alphaVertErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), alphaVertErrors);
                            return;
                        }
                        if (!VulkanShaderCompiler.CompileShader(alphaFragPath, alphaSpvPath, out string alphaCompileErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), alphaCompileErrors);
                            return;
                        }

                        string shadowFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_shadow.frag");
                        shadowColorSpvPath = shadowFragPath + ".spv";
                        if (!File.Exists(shadowFragPath))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"),
                                $"Colored shadow shader missing.\nFrag: {shadowFragPath}");
                            return;
                        }
                        if (!VulkanShaderCompiler.CompileShader(shadowFragPath, shadowColorSpvPath, out string shadowCompileErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), shadowCompileErrors);
                            return;
                        }
                    }

                    if (wantsRefractionPath)
                    {
                        string refractFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_refract.frag");
                        string refractVertPath = Path.Combine(previewDir, PreviewMaterialClassName + "_refract.vert");
                        refractionSpvPath = refractFragPath + ".spv";
                        string refractVertSpvPath = refractVertPath + ".spv";
                        if (!File.Exists(refractFragPath) || !File.Exists(refractVertPath))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"),
                                Loc.Tf("Refraction Path shaders missing.\nFrag: {0}\nVert: {1}", refractFragPath, refractVertPath));
                            return;
                        }
                        if (!VulkanShaderCompiler.CompileShader(refractVertPath, refractVertSpvPath, out string refractVertErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), refractVertErrors);
                            return;
                        }
                        if (!VulkanShaderCompiler.CompileShader(refractFragPath, refractionSpvPath, out string refractCompileErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), refractCompileErrors);
                            return;
                        }
                    }

                    Type? materialType = ScriptManager.Instance.CompilePreviewSource(csharpSource, PreviewMaterialClassName);

                    if (!string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError))
                    {
                        IMessageBox.Show(UI, Loc.T("C# Compilation Failed"), ScriptManager.Instance.LastCompilationError);
                        return;
                    }

                    UserMaterial? userMat = null;

                    if (materialType != null)
                    {
                        Console.WriteLine($"[SMaterialEditor] Found compiled type: {materialType.FullName}");
                        try { userMat = Activator.CreateInstance(materialType) as UserMaterial; }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[SMaterialEditor] Activator.CreateInstance failed for '{materialType.FullName}': {ex.Message}");
                            Console.WriteLine(ex.ToString());
                            userMat = null;
                        }
                    }

                    if (userMat == null)
                    {
                        Console.WriteLine("[SMaterialEditor] Warning: Could not instantiate generated class, falling back to base UserMaterial.");
                        userMat = isRaytracer ? new UserMaterial(null, spvPath) : new UserMaterial(spvPath);
                        userMat.Name = "CompiledGraphMaterial";
                        userMat.CullBackface = wantsCullBackface;
                        if (wantsTransparentPath && alphaSpvPath != null)
                        {
                            userMat.UsesAlphaBlend = true;
                            userMat.VulkanForwardAlphaSpvPath = alphaSpvPath;
                            if (shadowColorSpvPath != null)
                                userMat.VulkanShadowColorSpvPath = shadowColorSpvPath;
                        }
                        if (wantsRefractionPath && refractionSpvPath != null)
                        {
                            userMat.UsesRefraction = true;
                            userMat.VulkanRefractionSpvPath = refractionSpvPath;
                        }

                        foreach (var sampler in samplers)
                        {
                            var tex = ResourceManager.LoadTexture(sampler.Value);
                            if (tex != null)
                            {
                                userMat.Textures[sampler.Key] = tex;
                            }
                        }
                    }

                    ResourceManager.PrepareUserMaterialForVulkan(userMat);
                    ResourceManager.EnsureUserMaterialTexturesReady(userMat);

                    if (!isRaytracer)
                    {
                        VulkanRasterManager.Instance.SetCustomResolveShader(userMat.VulkanResolveSpvPath, userMat);
                    }
                    else
                    {
                        // SceneView uses RT chit — preview uses the raster resolve sibling instead.
                        VulkanRasterManager.Instance.SetCustomResolveShader(null, null);
                    }

                    // 8. Update preview with new material
                    if (_materialPreview != null && _materialPreview.Preview != null)
                    {
                        _materialPreview.Preview.ApplyMaterial(userMat);
                        Console.WriteLine($"[SMaterialEditor] Compiled material '{userMat.Name}' applied to preview.");
                    }
                    else if (!isRaytracer)
                    {
                        VulkanRasterManager.Instance.EnsureCustomResolvePipelineReady(userMat);
                    }

                    _compileSuccessTimer = 3.0f;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SMaterialEditor] Error creating shader or material: {ex.Message}");
                    Console.WriteLine(ex.StackTrace);
                }
            }
            else
            {
                Console.WriteLine("[SMaterialEditor] Graph compilation failed.");
            }
            Console.WriteLine($"[SMaterialEditor] Compile complete: {_currentGraph.Nodes.Count} nodes, {_currentGraph.Links.Count} links.");
        }

        private void ExportMaterial()
        {
            if (_currentGraph == null)
            {
                Console.WriteLine("[SMaterialEditor] Nothing to export.");
                return;
            }

            string materialsDir = GetMaterialsDirectory();
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SMaterialEditor.Export",
                Title = Loc.T("Export Material"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = Directory.Exists(materialsDir) ? materialsDir : null,
                Filter = "*.cs",
                FilterDisplayName = Loc.T("C# Material Class"),
                SelectButtonText = Loc.T("Export")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _currentGraph == null)
                    return;

                try
                {
                    string exportName = Path.GetFileNameWithoutExtension(path);
                    string exportDir = Path.GetDirectoryName(path) ?? "";

                    Console.WriteLine($"[SMaterialEditor] Exporting material '{exportName}' to {exportDir}...");

                    if (MaterialCompiler.Compile(_currentGraph, out string vertPath, out string fragPath, out var samplers, out string csharpSource, exportName, exportDir, true))
                    {
                        string spvPath = fragPath + ".spv";
                        if (!VulkanShaderCompiler.CompileShader(fragPath, spvPath, out string vkCompileErrors))
                        {
                            IMessageBox.Show(UI, Loc.T("Shader Compile Error"), vkCompileErrors);
                            return;
                        }

                        string alphaFragPath = Path.Combine(exportDir, exportName + "_alpha.frag");
                        string alphaVertPath = Path.Combine(exportDir, exportName + "_alpha.vert");
                        if (File.Exists(alphaFragPath) && File.Exists(alphaVertPath))
                        {
                            if (!VulkanShaderCompiler.CompileShader(alphaVertPath, alphaVertPath + ".spv", out string alphaVertErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), alphaVertErrors);
                                return;
                            }
                            if (!VulkanShaderCompiler.CompileShader(alphaFragPath, alphaFragPath + ".spv", out string alphaFragErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), alphaFragErrors);
                                return;
                            }
                        }

                        string shadowFragPath = Path.Combine(exportDir, exportName + "_shadow.frag");
                        if (File.Exists(shadowFragPath))
                        {
                            if (!VulkanShaderCompiler.CompileShader(shadowFragPath, shadowFragPath + ".spv", out string shadowFragErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), shadowFragErrors);
                                return;
                            }
                        }

                        string refractFragPath = Path.Combine(exportDir, exportName + "_refract.frag");
                        string refractVertPath = Path.Combine(exportDir, exportName + "_refract.vert");
                        if (File.Exists(refractFragPath) && File.Exists(refractVertPath))
                        {
                            if (!VulkanShaderCompiler.CompileShader(refractVertPath, refractVertPath + ".spv", out string refractVertErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), refractVertErrors);
                                return;
                            }
                            if (!VulkanShaderCompiler.CompileShader(refractFragPath, refractFragPath + ".spv", out string refractFragErrors))
                            {
                                IMessageBox.Show(UI, Loc.T("Shader Compile Error"), refractFragErrors);
                                return;
                            }
                        }

                        string csPath = Path.Combine(exportDir, exportName + ".cs");
                        File.WriteAllText(csPath, csharpSource);

                        if (_materialPreview != null && _materialPreview.Preview != null)
                        {
                            string previewPath = Path.Combine(exportDir, exportName + ".preview.dat");
                            _materialPreview.Preview.SavePreviewImage(previewPath);
                        }

                        var exportedMat = ResourceManager.LoadMaterial(ResourceManager.NormalizePath(csPath));
                        if (exportedMat != null)
                        {
                            ResourceManager.PrepareUserMaterialForVulkan(exportedMat);
                            ResourceManager.EnsureUserMaterialTexturesReady(exportedMat);
                        }

                        Console.WriteLine($"[SMaterialEditor] Export Successful.");
                        Console.WriteLine($"  - Shader: {fragPath}");
                        Console.WriteLine($"  - SPIR-V: {spvPath}");
                        Console.WriteLine($"  - Class: {csPath} (inherits UserMaterial, uses MaterialFlags.CustomGraph)");
                    }
                    else
                    {
                        Console.WriteLine("[SMaterialEditor] Export failed: Compilation error.");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SMaterialEditor] Export failed: {ex.Message}");
                }
            });
        }

        private string GetMaterialsDirectory()
        {
            if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
            {
                return Path.Combine(ProjectInfo.CurrentProjectPath, "Assets", "Materials");
            }

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Materials");
        }

        /// <summary>
        /// Removes duplicate preview outputs from older editor versions that caused ScriptManager conflicts.
        /// </summary>
        private static void RemoveLegacyPreviewCompileArtifacts(string projectPath)
        {
            string legacyCs = Path.Combine(projectPath, "materials", "testCompile.cs");
            if (File.Exists(legacyCs))
            {
                File.Delete(legacyCs);
                Console.WriteLine($"[SMaterialEditor] Removed legacy preview script: {legacyCs}");
            }

            string legacyFrag = Path.Combine(projectPath, "materials", "testCompile.frag");
            if (File.Exists(legacyFrag))
            {
                File.Delete(legacyFrag);
            }

            string legacySpv = legacyFrag + ".spv";
            if (File.Exists(legacySpv))
            {
                File.Delete(legacySpv);
            }
        }

        private static string SerializeGraph(EditorGraph graph)
        {
            return GraphSerializer.Serialize(graph);
        }

        private static EditorGraph DeserializeGraph(string json)
        {
            return GraphSerializer.Deserialize(json);
        }

        private void PeekBottomTab(IWindow? window)
        {
            var bottom = _bottomTabGroup;
            if (_contentDrawer == null || UI == null)
                return;

            if (window == null)
            {
                if (_contentDrawer.IsOpen)
                    _contentDrawer.Close();
                return;
            }

            if (bottom != null && bottom.IsPinned(window))
            {
                int idx = bottom.Windows.IndexOf(window);
                if (idx >= 0)
                    bottom.ActiveTabIndex = idx;
                if (_contentDrawer.IsOpen)
                    _contentDrawer.Close();
                return;
            }

            if (_contentDrawer.IsOpen && _contentDrawer.Hosted == window)
            {
                _contentDrawer.Close();
                return;
            }

            if (_contentDrawer.Hosted != null && _contentDrawer.Hosted != window)
            {
                var prev = _contentDrawer.Hosted;
                _contentDrawer.Detach();
                bottom?.ReclaimFromPeek(prev);
            }

            bottom?.ReleaseChildForPeek(window);
            if (bottom != null)
            {
                int idx = bottom.Windows.IndexOf(window);
                if (idx >= 0)
                    bottom.ActiveTabIndex = idx;
            }

            _contentDrawer.Attach(window);
            _contentDrawer.Open();
        }

        private void OnBottomDrawerClosed()
        {
            var hosted = _contentDrawer?.Hosted;
            _contentDrawer?.Detach();
            if (hosted != null)
                _bottomTabGroup?.ReclaimFromPeek(hosted);
        }

        private void OnBottomPinChanged()
        {
            var hosted = _contentDrawer?.Hosted;
            if (hosted != null)
            {
                _contentDrawer?.Detach();
                _contentDrawer?.CloseImmediate();
                _bottomTabGroup?.ReclaimFromPeek(hosted);
            }
            BeginBottomPinnedHeightAnim();
        }

        private void CancelBottomPinnedHeightAnim()
        {
            _bottomHeightAnimating = false;
            ISplitter.LayoutAnimating = false;
        }

        private static float MeasureControl2Height(ISplitter split)
        {
            if (split.Control2 != null && split.Control2.Size.Y > 0.5f)
                return split.Control2.Size.Y;
            if (split.Control2FixedHeight is float fh)
                return fh;
            return EditorTabGroup.TabBarHeight;
        }

        private float TargetPinnedControl2Height(ISplitter split)
        {
            float total = Math.Max(1f, split.Size.Y);
            float sp = _bottomPinnedSplit > 0.05f && _bottomPinnedSplit < 0.98f ? _bottomPinnedSplit : 0.70f;
            const float pane = 6f;
            return Math.Max(EditorTabGroup.TabBarHeight + 48f, total * (1f - sp) - pane);
        }

        private void BeginBottomPinnedHeightAnim()
        {
            var bottom = _bottomTabGroup;
            if (bottom == null || _dockManager == null)
                return;

            if (bottom.Parent is not ISplitter split || split.Control2 != bottom)
            {
                ApplyBottomPinnedLayout();
                return;
            }

            bool wantPinned = bottom.HasPinned;
            if (!wantPinned && split.Control2FixedHeight == null)
                _bottomPinnedSplit = split.SplitPoint;

            float from = MeasureControl2Height(split);
            float to = wantPinned ? TargetPinnedControl2Height(split) : EditorTabGroup.TabBarHeight;

            if (!UIAnim.Enabled || Math.Abs(from - to) < 0.5f)
            {
                ApplyBottomPinnedLayout();
                return;
            }

            _bottomHeightAnimating = true;
            _bottomAnimTargetH = to;
            ISplitter.LayoutAnimating = true;
            split.MinChildSize = 24f;
            split.Control2FixedHeight = from;
            _dockManager.FlagLayoutDirty();
        }

        private void TickBottomPinnedHeightAnim(float dt)
        {
            if (!_bottomHeightAnimating)
                return;

            var bottom = _bottomTabGroup;
            if (bottom?.Parent is not ISplitter split || split.Control2 != bottom)
            {
                CancelBottomPinnedHeightAnim();
                ApplyBottomPinnedLayout();
                return;
            }

            float cur = split.Control2FixedHeight ?? MeasureControl2Height(split);
            float next = UIAnim.Approach(cur, _bottomAnimTargetH, dt, UIAnim.Medium);
            if (Math.Abs(next - _bottomAnimTargetH) < 0.5f)
            {
                split.Control2FixedHeight = _bottomAnimTargetH;
                FinishBottomPinnedHeightAnim();
                return;
            }

            split.Control2FixedHeight = next;
        }

        private void FinishBottomPinnedHeightAnim()
        {
            _bottomHeightAnimating = false;
            ApplyBottomPinnedLayoutCore();
            ISplitter.LayoutAnimating = false;
        }

        private void ApplyBottomPinnedLayout()
        {
            CancelBottomPinnedHeightAnim();
            ApplyBottomPinnedLayoutCore();
        }

        private void ApplyBottomPinnedLayoutCore()
        {
            var bottom = _bottomTabGroup;
            if (bottom == null || _dockManager == null)
                return;

            if (bottom.Parent is not ISplitter split || split.Control2 != bottom)
                return;

            split.MinChildSize = 24f;
            if (bottom.HasPinned)
            {
                if (split.Control2FixedHeight != null)
                    split.Control2FixedHeight = null;
                float sp = _bottomPinnedSplit > 0.05f && _bottomPinnedSplit < 0.98f ? _bottomPinnedSplit : 0.70f;
                split.SplitPoint = sp;
            }
            else
            {
                if (split.Control2FixedHeight == null)
                    _bottomPinnedSplit = split.SplitPoint;
                split.Control2FixedHeight = EditorTabGroup.TabBarHeight;
            }
            _dockManager.FlagLayoutDirty();
        }

        private void ConfigureBottomAutoHide()
        {
            var bottom = _bottomTabGroup;
            if (bottom == null)
                return;

            bottom.AutoHideBottom = true;
            bottom.PeekRequested = PeekBottomTab;
            bottom.PinChanged = OnBottomPinChanged;
            ApplyBottomPinnedLayout();
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            TickBottomPinnedHeightAnim((float)args.Time);

            if (DocsCaptureSession.IsActive)
            {
                DocsCaptureSession.Tick(() => Window?.Close());
                return;
            }

            if (EditorHotkeys.ControlDown && !EditorHotkeys.IsTyping())
            {
                if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C))
                    GraphClipboard.Copy(_materialGraph?.Editor);
                else if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.X))
                    GraphClipboard.Cut(_materialGraph?.Editor);
                else if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.V))
                    GraphClipboard.Paste(_materialGraph?.Editor);
            }

            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space)
                && !GameUI.ShortcutHandled)
            {
                bool canOpen = GameUI.FocusedControl == null 
                            || GameUI.FocusedControl is IGraphEditor 
                            || GameUI.FocusedControl is INodeControl;

                if (canOpen)
                {
                    OpenNodeSelector();
                }
            }
        }

        private void OpenNodeSelector()
        {
            Console.WriteLine("[SMaterialEditor] Opening Node Selector.");
            if (_materialGraph == null) return;

            // Close existing selector if any
            if (_activeNodeSelector != null)
            {
                GameUI.RemoveFromParent(_activeNodeSelector);
                _activeNodeSelector = null;
            }

            _activeNodeSelector = new IMaterialNodeSelector(typeof(MaterialNode));
            _activeNodeSelector.Graph = _currentGraph;
            Vector2 mousePos = UI.LocalMousePosition;
            _activeNodeSelector.Position = mousePos;
            
            // Avoid opening off-screen
            Vector2 pos = _activeNodeSelector.Position;
            if (pos.X + _activeNodeSelector.Size.X > Window.ClientSize.X)
                pos.X -= _activeNodeSelector.Size.X;
            if (pos.Y + _activeNodeSelector.Size.Y > Window.ClientSize.Y)
                pos.Y -= _activeNodeSelector.Size.Y;
            _activeNodeSelector.Position = pos;

            var currentSelector = _activeNodeSelector;
            currentSelector.OnNodeSelected = (type, varName) =>
            {
                if (currentSelector == null || _materialGraph == null) return;

                Console.WriteLine($"[SMaterialEditor] Node Selected: {type.Name}{(varName != null ? $" (Var: {varName})" : "")}");
                
                if (Activator.CreateInstance(type) is EditorNode node)
                {
                    if (node is MaterialGetVariableNode varNode && varName != null)
                    {
                        varNode.VariableName = varName;
                        if (_currentGraph != null) varNode.SyncType(_currentGraph);
                    }
                    // Calculate graph-space position
                    // currentSelector.Position is where the menu opened (mouse position) in Screen space
                    Vector2 activationScreenPos = currentSelector.Position;
                    Vector2 graphEditorScreenPos = _materialGraph.Editor.GetAbsolutePosition();
                    Vector2 localToEditor = activationScreenPos - graphEditorScreenPos;
                    
                    node.Position = _materialGraph.Editor.ScreenToGraph(localToEditor);
                    Console.WriteLine($"[SMaterialEditor] Spawning node at Screen {activationScreenPos} -> Editor {localToEditor} -> Graph {node.Position}");
                    
                    _materialGraph.Editor.AddNodeToView(node);
                    
                    UI.RemoveOverlay(currentSelector);
                    if (_activeNodeSelector == currentSelector) _activeNodeSelector = null;
                }
                else
                {
                    Console.WriteLine($"[SMaterialEditor] ERROR: Failed to create instance of {type.Name}");
                }
            };

            UI.AddOverlay(_activeNodeSelector);
            GameUI.FocusedControl = _activeNodeSelector;
        }
        
        private void AutoCleanGraph()
        {
            if (_currentGraph == null || _materialGraph == null) return;

            Console.WriteLine("[SMaterialEditor] Tier 2 Auto-cleaning graph layout...");

            var editor = _materialGraph.Editor;
            var selectedControls = editor.SelectedNodes.ToList();
            var nodesToClean = selectedControls.Count > 0 
                ? selectedControls.Select(c => c.Node).ToList() 
                : _currentGraph.Nodes.ToList();

            // Filter out isolated nodes
            int totalBefore = nodesToClean.Count;
            nodesToClean = nodesToClean.Where(n => n.Inputs.Any(i => i.Links.Count > 0) || n.Outputs.Any(o => o.Links.Count > 0)).ToList();
            int isolatedCount = totalBefore - nodesToClean.Count;
            if (isolatedCount > 0)
                Console.WriteLine($"[SMaterialEditor] Auto-Clean: Ignoring {isolatedCount} isolated nodes.");

            if (nodesToClean.Count == 0) return;

            // Snapshot old score for verification
            double oldScore = HelperActions.CalculateLayoutScore(_currentGraph);

            // Capture old positions for animation
            var oldPositions = new Dictionary<EditorNode, Vector2>();
            foreach (var node in _currentGraph.Nodes)
                oldPositions[node] = node.Position;

            // 1. Identify "Anchors" (Fixed nodes that influence the cleaned set)
            var anchors = new List<EditorNode>();
            bool fullClean = selectedControls.Count == 0;
            MaterialNode? primaryOutput = null;

            if (fullClean)
            {
                primaryOutput = nodesToClean.OfType<MaterialOutputNode>().FirstOrDefault() as MaterialNode 
                             ?? nodesToClean.OfType<MaterialOutputSimple>().FirstOrDefault() as MaterialNode
                             ?? nodesToClean.OfType<MaterialOutputPostProcess>().FirstOrDefault() as MaterialNode;
                
                if (primaryOutput == null) { Console.WriteLine("[SMaterialEditor] Error: No output node found."); return; }
                anchors.Add(primaryOutput);
            }
            else
            {
                // For selection only: any fixed node that is a consumer of our selection is an anchor
                foreach (var node in nodesToClean)
                {
                    foreach (var output in node.Outputs)
                    {
                        foreach (var link in output.Links)
                        {
                            var consumer = link.End.Owner;
                            if (!nodesToClean.Contains(consumer) && !anchors.Contains(consumer))
                                anchors.Add(consumer);
                        }
                    }
                }
                // If a selected node doesn't have any consumer, treat it as its own mini-root if it's the right-most in selection
                if (anchors.Count == 0)
                {
                    var rightmost = nodesToClean.OrderByDescending(n => n.Position.X).First();
                    anchors.Add(rightmost);
                }
            }

            // 2. Prepare placement data
            var nodesToKeepActive = _currentGraph.Nodes.Except(nodesToClean).ToList();
            // Since we no longer clear children, they stay in view. 
            // Correcting node positions will trigger animations later.

            // 3. Move cleaned nodes to "purgatory"
            foreach (var node in nodesToClean)
            {
                if (!anchors.Contains(node))
                    node.Position = new Vector2(-20000, -20000);
            }

            // 4. Position primary output if full clean
            if (fullClean && primaryOutput != null)
            {
                float outX = editor.Size.X - 100 - primaryOutput.Size.X;
                float outY = editor.Size.Y / 2 - primaryOutput.Size.Y / 2;
                primaryOutput.Position = editor.ScreenToGraph(new Vector2(outX, outY));
            }

            // 5. Calculate Depths and Group into Layers
            var nodeDepths = HelperActions.CalculateNodeDepths(nodesToClean, anchors);
            var layers = new Dictionary<int, List<EditorNode>>();
            foreach (var kv in nodeDepths)
            {
                if (kv.Value < 0) continue; // Unreachable from anchors in this direction
                if (!layers.ContainsKey(kv.Value)) layers[kv.Value] = new List<EditorNode>();
                layers[kv.Value].Add(kv.Key);
            }

            // 6. Placement Pass (Layer by Layer)
            HashSet<EditorNode> placed = new HashSet<EditorNode>(nodesToKeepActive);
            if (fullClean && primaryOutput != null) placed.Add(primaryOutput);

            var hotMap = new HotMap();
            foreach (var p in placed) hotMap.Mark(p.Position, p.Size);

            var layerIndices = layers.Keys.OrderBy(k => k).ToList();
            float lastX = anchors.Min(a => a.Position.X);

            foreach (int layerIdx in layerIndices)
            {
                var layerNodes = layers[layerIdx];
                if (layerNodes.Count == 0) continue;

                // Determine X for this layer based on dynamic column width
                float padding = 80f;
                float maxWidth = layerNodes.Max(n => n.Size.X > 0 ? n.Size.X : 240);
                
                float currentX = lastX - maxWidth - padding;
                lastX = currentX;

                // Sort nodes in layer by Barycenter (Average Y of placed consumers)
                var barycenters = new Dictionary<EditorNode, float>();
                foreach (var node in layerNodes)
                {
                    float sumY = 0; int count = 0;
                    foreach (var outPin in node.Outputs)
                    {
                        foreach (var link in outPin.Links)
                        {
                            var consumer = link.End.Owner;
                            if (placed.Contains(consumer))
                            {
                                sumY += consumer.Position.Y + HelperActions.GetPinOffset(consumer, link.End).Y;
                                count++;
                            }
                        }
                    }
                    float fallbackY = oldPositions.ContainsKey(node) ? oldPositions[node].Y : (primaryOutput?.Position.Y ?? 0f);
                    barycenters[node] = count > 0 ? (sumY / count) : fallbackY;
                }
                layerNodes.Sort((a, b) => barycenters[a].CompareTo(barycenters[b]));

                // Place nodes in this layer
                foreach (var node in layerNodes)
                {
                    if (anchors.Contains(node)) continue; // NEVER move an anchor (we position them manually in Step 4)

                    // Tier 3: Pin-Perfect Alignment
                    float idealY;
                    var outgoingLinks = node.Outputs.SelectMany(o => o.Links).Where(l => placed.Contains(l.End.Owner)).ToList();
                    
                    if (outgoingLinks.Count == 1)
                    {
                        var link = outgoingLinks[0];
                        var consumer = link.End.Owner;
                        float pinY_Target = consumer.Position.Y + HelperActions.GetPinOffset(consumer, link.End).Y;
                        float pinY_OffsetSelf = HelperActions.GetPinOffset(node, link.Start).Y;
                        idealY = pinY_Target - pinY_OffsetSelf;
                    }
                    else
                    {
                        idealY = barycenters[node] - (node.Size.Y * 0.5f);
                    }

                    Vector2 idealPos = new Vector2(currentX, idealY);

                    node.Position = HelperActions.FindOptimalSpace(_currentGraph, idealPos, node.Size, idealPos, hotMap, placed, node, primaryOutput?.Position.X);
                    hotMap.Mark(node.Position, node.Size);
                    placed.Add(node);
                    RegisterCleanWires(node, placed, hotMap);
                }
            }

            // 7. Handle any remaining orphans (nodes in nodesToClean not unreachable from anchors)
            int orphanCount = 0;
            float orphanBaseX = fullClean ? primaryOutput!.Position.X - 800 : nodesToClean[0].Position.X;
            float orphanBaseY = fullClean ? primaryOutput!.Position.Y + 600 : nodesToClean[0].Position.Y + 400;

            foreach (var node in nodesToClean)
            {
                if (!placed.Contains(node))
                {
                    Vector2 idealTarget = (fullClean || !oldPositions.ContainsKey(node)) 
                        ? new Vector2(orphanBaseX + (orphanCount % 3) * 300, orphanBaseY + (orphanCount / 3) * 200)
                        : oldPositions[node];

                    node.Position = HelperActions.FindOptimalSpace(_currentGraph, idealTarget, node.Size, null, hotMap, placed, node, primaryOutput?.Position.X);
                    hotMap.Mark(node.Position, node.Size);
                    placed.Add(node);
                    RegisterCleanWires(node, placed, hotMap);
                    orphanCount++;
                }
            }

            // 7.5 Tier 3: Crossing Reduction Sweep
            if (!fullClean && nodesToClean.Count > 1)
            {
                var cleanNodes = nodesToClean.Where(n => !anchors.Contains(n)).ToList();
                for (int it = 0; it < 2; it++) // 2 iterations
                {
                    bool layerChanged = false;
                    for (int i = 0; i < cleanNodes.Count - 1; i++)
                    {
                        var n1 = cleanNodes[i];
                        var n2 = cleanNodes[i + 1];
                        if (Math.Abs(n1.Position.X - n2.Position.X) > 50) continue; // Not in same column

                        double s1 = HelperActions.CalculateLayoutScore(_currentGraph);
                        Vector2 p1 = n1.Position;
                        Vector2 p2 = n2.Position;

                        n1.Position = p2;
                        n2.Position = p1;

                        double s2 = HelperActions.CalculateLayoutScore(_currentGraph);
                        if (s2 >= s1) // Worse or no change
                        {
                            n1.Position = p1;
                            n2.Position = p2;
                        }
                        else layerChanged = true;
                    }
                    if (!layerChanged) break;
                }
            }

            // 8. Vertical Compaction
            CompactVertically(nodesToClean, fullClean);

            // 8.5 Score Verification (Safety Check)
            // Only apply the new layout if it is strictly better (lower score)
            double newScore = HelperActions.CalculateLayoutScore(_currentGraph);
            if (newScore >= oldScore)
            {
                Console.WriteLine($"[SMaterialEditor] Auto-Clean discarded: New score {newScore:F0} is not better than old score {oldScore:F0}.");
                foreach (var node in nodesToClean)
                    if (oldPositions.ContainsKey(node)) node.Position = oldPositions[node];
                return;
            }

            // 9. Animate 
            editor.BeginLayoutAnimation(oldPositions, fullClean);
        }

        private void CompactVertically(List<EditorNode> nodes, bool isFullClean)
        {
            if (!isFullClean) return;

            var sorted = nodes.OrderBy(n => n.Position.Y).ToList();
            bool changed = true;
            int maxPasses = 1;

            while (changed && maxPasses > 0)
            {
                changed = false;
                maxPasses--;

                foreach (var node in sorted)
                {
                    // Fixed nodes (anchors in selection mode) shouldn't be compacted
                    if (!nodes.Contains(node)) continue;

                    float step = 20f;
                    Vector2 currentPos = node.Position;
                    Vector2 bestYPos = currentPos;

                    // Try nudging up - but only a short distance to close gaps
                    for (float offset = step; offset < 100; offset += step)
                    {
                        Vector2 testPos = new Vector2(currentPos.X, currentPos.Y - offset);
                        
                        // Check for physical overlaps with any other nodes in the graph
                        if (!IsCollidingWithAny(testPos, node.Size, node))
                        {
                            bestYPos = testPos;
                        }
                        else
                        {
                            break; // Hit something
                        }
                    }

                    if (bestYPos.Y < currentPos.Y)
                    {
                        node.Position = bestYPos;
                        changed = true;
                    }
                }
            }
        }

        private bool IsCollidingWithAny(Vector2 pos, Vector2 size, EditorNode ignore)
        {
            float margin = 20.0f;
            float L1 = pos.X - margin;
            float R1 = pos.X + size.X + margin;
            float T1 = pos.Y - margin;
            float B1 = pos.Y + size.Y + margin;

            foreach (var other in _currentGraph.Nodes)
            {
                if (other == ignore) continue;
                Vector2 oSize = other.Size;
                if (oSize.X <= 0) oSize = new Vector2(200, 150);

                float L2 = other.Position.X;
                float R2 = other.Position.X + oSize.X;
                float T2 = other.Position.Y;
                float B2 = other.Position.Y + oSize.Y;

                if (L1 < R2 && R1 > L2 && T1 < B2 && B1 > T2) return true;
            }
            return false;
        }

        private void RegisterCleanWires(EditorNode node, HashSet<EditorNode> placed, HotMap hotMap)
        {
            foreach (var pin in node.Inputs)
            {
                foreach (var link in pin.Links)
                {
                    if (placed.Contains(link.Start.Owner))
                    {
                        Vector2 p1 = link.Start.Owner.Position + HelperActions.GetPinOffset(link.Start.Owner, link.Start);
                        Vector2 p2 = node.Position + HelperActions.GetPinOffset(node, pin);
                        hotMap.AddLink(link, p1, p2);
                    }
                }
            }
            foreach (var pin in node.Outputs)
            {
                foreach (var link in pin.Links)
                {
                    if (placed.Contains(link.End.Owner))
                    {
                        Vector2 p1 = node.Position + HelperActions.GetPinOffset(node, pin);
                        Vector2 p2 = link.End.Owner.Position + HelperActions.GetPinOffset(link.End.Owner, link.End);
                        hotMap.AddLink(link, p1, p2);
                    }
                }
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            if (_compileSuccessTimer > 0f)
            {
                _compileSuccessTimer -= (float)args.Time;
                if (_compileSuccessTimer < 0f) _compileSuccessTimer = 0f;
            }

            if (_renderer != null)
            {
                _renderer.Begin();
                
                // Draw header panel area
                _renderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, 60), new Vector4(0.08f, 0.08f, 0.1f, 1.0f), null);
                _renderer.DrawLine(new Vector2(0, 59), new Vector2(Window.ClientSize.X, 59), new Vector4(0.2f, 0.2f, 0.25f, 0.6f));

                UI.Render(_renderer);

                if (_compileSuccessTimer > 0f && _materialGraph != null)
                {
                    var font = GameUI.CurrentFont;
                    if (font != null)
                    {
                        float alpha = Math.Min(1.0f, _compileSuccessTimer);
                        Vector2 textPos = _materialGraph.GetAbsolutePosition() + new Vector2(20, _materialGraph.GetContentOffset() + 10);
                        font.DrawString(_renderer, "compiled ok...", textPos, 1.2f, new Vector4(0.2f, 1.0f, 0.4f, alpha));
                    }
                }

                _renderer.End();
            }
        }

        public override void DestroyState()
        {
            VulkanRasterManager.Instance.SetCustomResolveShader(null, null);

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
            {
                UI.Dock = null;
            }

            if (_dockManager != null)
            {
                _dockManager.Dispose();
                _dockManager = null;
            }

            if (_contentDrawer != null)
            {
                UI.RemoveOverlay(_contentDrawer);
                _contentDrawer = null;
            }

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            base.DestroyState();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);
            
            if (_mainMenu != null)
            {
                _mainMenu.Size = new Vector2(e.Width, 24);
                _mainMenu.Position = new Vector2(0, 0);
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
    }
}
