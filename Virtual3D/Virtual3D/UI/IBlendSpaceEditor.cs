using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Core;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IBlendSpaceEditor : IWindow
    {
        public class BlendPoint
        {
            public string AnimName { get; set; } = "";
            public Vector2 Position { get; set; } = Vector2.Zero;
        }

        private string? _fbxPath;
        private string? _currentBlendSpacePath;
        private ImportedModel? _importedModel;
        private I3DPreview _preview;
        private BlendSpaceGrid _gridControl;
        private IBlendSpaceEditorMainMenu? _mainMenu;

        private Dictionary<string, GraphNode> _boneNodes = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BonePose> _bindPoses = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _animSourcePaths = new(StringComparer.OrdinalIgnoreCase);

        private List<BlendPoint> _blendPoints = new List<BlendPoint>();
        private BlendPoint? _selectedPoint;
        private Vector2 _currentBlendParams = Vector2.Zero;
        private float _animPhase = 0.0f;

        private TextInput _meshPathInput;
        private TextInput _blendXInput;
        private TextInput _blendYInput;
        private TextLabel _statusLabel;
        private IButton _addAnimBtn;
        private BlendSpaceAnimList _animList;

        // Custom 2D grid control for the blend space editor
        private class BlendSpaceGrid : UIControl
        {
            private IBlendSpaceEditor _editor;
            private bool _isDraggingCursor = false;
            private bool _isDraggingPoint = false;

            public BlendSpaceGrid(IBlendSpaceEditor editor)
            {
                _editor = editor;
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 1.0f);
            }

            public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
            {
                base.OnRender(renderer, font);

                Vector2 size = Size;

                // 1. Draw Grid Lines and Axes
                Vector2 center = size * 0.5f;
                // Vertical axis
                renderer.DrawLine(new Vector2(center.X, 0), new Vector2(center.X, size.Y), new Vector4(0.3f, 0.3f, 0.35f, 1.0f), 2f);
                // Horizontal axis
                renderer.DrawLine(new Vector2(0, center.Y), new Vector2(size.X, center.Y), new Vector4(0.3f, 0.3f, 0.35f, 1.0f), 2f);

                // Grid Subdivisions
                int gridLines = 4;
                for (int i = 1; i < gridLines; i++)
                {
                    float ratio = (float)i / gridLines;
                    // Vertical guides
                    float lx = size.X * ratio;
                    renderer.DrawLine(new Vector2(lx, 0), new Vector2(lx, size.Y), new Vector4(0.15f, 0.15f, 0.2f, 0.5f), 1f);
                    // Horizontal guides
                    float ly = size.Y * ratio;
                    renderer.DrawLine(new Vector2(0, ly), new Vector2(size.X, ly), new Vector4(0.15f, 0.15f, 0.2f, 0.5f), 1f);
                }

                // Grid labels / bounds
                if (font != null)
                {
                    font.DrawString(renderer, "-1.0", new Vector2(5, size.Y - 20), 0.6f, new Vector4(0.5f, 0.5f, 0.5f, 1.0f));
                    font.DrawString(renderer, "1.0", new Vector2(size.X - 25, size.Y - 20), 0.6f, new Vector4(0.5f, 0.5f, 0.5f, 1.0f));
                    font.DrawString(renderer, "-1.0", new Vector2(5, 5), 0.6f, new Vector4(0.5f, 0.5f, 0.5f, 1.0f));
                    font.DrawString(renderer, "1.0", new Vector2(5, size.Y - 35), 0.6f, new Vector4(0.5f, 0.5f, 0.5f, 1.0f));

                    font.DrawString(renderer, Loc.T("BlendX (Horizontal)"), new Vector2(size.X * 0.5f - 50, size.Y - 15), 0.65f, new Vector4(0.7f, 0.7f, 0.7f, 1.0f));
                    font.DrawString(renderer, Loc.T("BlendY (Vertical)"), new Vector2(5, size.Y * 0.5f - 10), 0.65f, new Vector4(0.7f, 0.7f, 0.7f, 1.0f));
                }

                // 2. Draw Blend Points (Animations)
                foreach (var bp in _editor._blendPoints)
                {
                    Vector2 pControl = LocalToControl(bp.Position);
                    bool isSelected = (bp == _editor._selectedPoint);
                    Vector4 color = isSelected ? new Vector4(1f, 0.8f, 0.1f, 1f) : new Vector4(0.2f, 0.7f, 0.9f, 1f);
                    
                    // Draw outer border/glow for selected
                    if (isSelected)
                    {
                        renderer.DrawCircle(pControl, 10f, new Vector4(1f, 0.8f, 0.1f, 0.4f));
                    }
                    renderer.DrawCircle(pControl, 6f, color);

                    if (font != null)
                    {
                        string label = bp.AnimName;
                        font.DrawString(renderer, label, pControl + new Vector2(8, -6), 0.6f, Vector4.One);
                    }
                }

                // 3. Draw Active Blend Cursor
                Vector2 cursorControl = LocalToControl(_editor._currentBlendParams);
                renderer.DrawLine(new Vector2(cursorControl.X - 12, cursorControl.Y), new Vector2(cursorControl.X + 12, cursorControl.Y), new Vector4(1f, 0.45f, 0.1f, 1.0f), 2f);
                renderer.DrawLine(new Vector2(cursorControl.X, cursorControl.Y - 12), new Vector2(cursorControl.X, cursorControl.Y + 12), new Vector4(1f, 0.45f, 0.1f, 1.0f), 2f);
                renderer.DrawCircle(cursorControl, 5f, new Vector4(1f, 0.55f, 0.1f, 1.0f));
            }

            public Vector2 LocalToControl(Vector2 localPos)
            {
                Vector2 size = Size;
                float px = size.X * ((localPos.X + 1.0f) * 0.5f);
                float py = size.Y * ((localPos.Y + 1.0f) * 0.5f);
                return new Vector2(px, py);
            }

            public Vector2 LocalToScreen(Vector2 localPos)
            {
                // Map range [-1, 1] to [0, size]
                Vector2 absPos = GetAbsolutePosition();
                Vector2 size = Size;
                float px = absPos.X + size.X * ((localPos.X + 1.0f) * 0.5f);
                // Top-Left is (-1, -1), so Y goes from -1 (top) to 1 (bottom)
                float py = absPos.Y + size.Y * ((localPos.Y + 1.0f) * 0.5f);
                return new Vector2(px, py);
            }

            public Vector2 ScreenToLocal(Vector2 screenPos)
            {
                Vector2 absPos = GetAbsolutePosition();
                Vector2 size = Size;
                float lx = ((screenPos.X - absPos.X) / size.X) * 2.0f - 1.0f;
                float ly = ((screenPos.Y - absPos.Y) / size.Y) * 2.0f - 1.0f;
                return new Vector2(Math.Clamp(lx, -1f, 1f), Math.Clamp(ly, -1f, 1f));
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left) return;

                Vector2 mPos = OwnerUI != null ? OwnerUI.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
                Vector2 localPos = ScreenToLocal(mPos);

                // 1. Check if clicking on an existing blend point
                BlendPoint? clickedPoint = null;
                foreach (var bp in _editor._blendPoints)
                {
                    Vector2 bpScreen = LocalToScreen(bp.Position);
                    if (Vector2.Distance(mPos, bpScreen) < 12f)
                    {
                        clickedPoint = bp;
                        break;
                    }
                }

                if (clickedPoint != null)
                {
                    _editor.SelectPoint(clickedPoint);
                    _isDraggingPoint = true;
                }
                else
                {
                    // Update current parameters cursor
                    _editor.UpdateBlendParams(localPos);
                    _isDraggingCursor = true;
                }
            }

            public override void OnMouseMove(Vector2 pos)
            {
                base.OnMouseMove(pos);
                Vector2 mPos = pos;
                Vector2 localPos = ScreenToLocal(mPos);

                if (_isDraggingCursor)
                {
                    _editor.UpdateBlendParams(localPos);
                }
                else if (_isDraggingPoint && _editor._selectedPoint != null)
                {
                    _editor._selectedPoint.Position = localPos;
                    _editor.UpdateSelectedPointInputs();
                }
            }

            public override void OnMouseUp(MouseButton button)
            {
                base.OnMouseUp(button);
                _isDraggingCursor = false;
                _isDraggingPoint = false;
            }

            public override void OnDrop(object data)
            {
                base.OnDrop(data);
                if (data is DragContent drag && !drag.IsFolder)
                {
                    string ext = drag.Extension.ToLowerInvariant();
                    if (ext == ".fbx" || ext == ".v3dmesh")
                        _editor.HandleDroppedMeshOrAnimation(drag.FilePath);
                }
            }
        }

        public IBlendSpaceEditor()
        {
            Title = Loc.T("Blend Space Editor");
            Size = new Vector2(960, 640);
            ShowCloseButton = true;
            IsResizable = true;
            StayOnTop = true;
            // Stay inside the main editor client (no satellite Vulkan swapchain).
            CanBeOSWindow = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            // Prevent scrollbar gutter thrash from fighting splitter sizing every frame.
            DisableScrollbar = true;

            var splitter = new ISplitter { Orientation = SplitterOrientation.Horizontal, PaneColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f) };
            splitter.Size = new Vector2(960, 640);
            splitter.SplitPoint = 520;
            splitter.KeepSplitPointFixed = true;
            AddChild(splitter);

            // Left Pane: Grid Layout
            var leftContainer = new UIControl { Name = "LeftContainer" };
            _gridControl = new BlendSpaceGrid(this);
            leftContainer.AddChild(_gridControl);
            splitter.Control1 = leftContainer;

            // Right Pane: plain UIControl host — preview is NOT inside the IVBox.
            // IVBox with StretchWidth=true forces every child's width = its own width on every Update(),
            // which made the preview RT oscillate between sizes and rebuild GPU resources every frame.

            var rightHost = new UIControl { Name = "RightHost" };
            splitter.Control2 = rightHost;

            // 3D Viewport: floor + skeletal mesh only (MinimalToolPreview — no sky/god rays).
            _preview = new I3DPreview
            {
                ShowTriangleCount = true,
                EnableGpuRendering = true
            };
            rightHost.AddChild(_preview);

            // Controls VBox sits below the preview
            var controlsPane = new IVBox
            {
                Padding          = new Vector4(8),
                Interval         = 8,
                AutoSizeChildren = false,
                StretchWidth     = true,
                Name             = "ControlsPane"
            };
            rightHost.AddChild(controlsPane);

            // FBX Input Row
            var meshRow = new IHBox { Size = new Vector2(400, 26), Interval = 6, AutoSizeChildren = false };
            meshRow.AddChild(new TextLabel { Text = Loc.T("Mesh (FBX):"), Size = new Vector2(80, 26), TextScale = 0.75f });
            _meshPathInput = new TextInput { Size = new Vector2(230, 26), Placeholder = Loc.T("Drag FBX here or browse...") };
            _meshPathInput.OnTextChanged = (path) => { if (File.Exists(path) && path.ToLower().EndsWith(".fbx")) LoadSkeletalMesh(path); };
            meshRow.AddChild(_meshPathInput);
            var browseBtn = new TextButton { Text = Loc.T("Browse"), Size = new Vector2(70, 26), ShowBody = true };
            browseBtn.OnClick = BrowseMesh;
            meshRow.AddChild(browseBtn);
            controlsPane.AddChild(meshRow);

            // Status label
            _statusLabel = new TextLabel { Text = Loc.T("Drop or select a skeletal mesh (.fbx) to start."), Size = new Vector2(400, 18), TextScale = 0.7f, TextColor = new Vector4(0.6f, 0.6f, 0.6f, 1f) };
            controlsPane.AddChild(_statusLabel);

            // Parameter controls
            var paramRow = new IHBox { Size = new Vector2(400, 26), Interval = 10, AutoSizeChildren = false };
            paramRow.AddChild(new TextLabel { Text = Loc.T("BlendX:"), Size = new Vector2(50, 26), TextScale = 0.75f });
            _blendXInput = new TextInput { Size = new Vector2(100, 26), Text = "0.00" };
            _blendXInput.OnTextChanged = (t) => { if (float.TryParse(t, out float v)) _currentBlendParams.X = Math.Clamp(v, -1f, 1f); };
            paramRow.AddChild(_blendXInput);
            paramRow.AddChild(new TextLabel { Text = Loc.T("BlendY:"), Size = new Vector2(50, 26), TextScale = 0.75f });
            _blendYInput = new TextInput { Size = new Vector2(100, 26), Text = "0.00" };
            _blendYInput.OnTextChanged = (t) => { if (float.TryParse(t, out float v)) _currentBlendParams.Y = Math.Clamp(v, -1f, 1f); };
            paramRow.AddChild(_blendYInput);
            controlsPane.AddChild(paramRow);

            // Add Animation button — IButton.OnClick (shadows UIControl.OnClick; must set the IButton property).
            _addAnimBtn = new IButton
            {
                Text = Loc.T("Add Animation Point"),
                Size = new Vector2(220, 32),
                Color = new Vector4(0.2f, 0.4f, 0.6f, 1f),
                HoverColor = new Vector4(0.3f, 0.55f, 0.8f, 1f)
            };
            _addAnimBtn.OnClick = OpenAddAnimationMenu;
            controlsPane.AddChild(_addAnimBtn);

            // Animation points list
            _animList = new BlendSpaceAnimList
            {
                Size = new Vector2(400, 168),
                HorizontalAnchor = UIAnchorX.Stretch
            };
            _animList.OnPointSelected = SelectPoint;
            _animList.OnPointDeleted = DeleteBlendPoint;
            _animList.OnPointReplaceRequested = ReplaceBlendPointAnimation;
            _animList.OnAnimationFileDropped = HandleDroppedMeshOrAnimation;
            controlsPane.AddChild(_animList);

            // Window / splitter resize: update grid to fill left pane.
            leftContainer.OnUpdateAction = (args) =>
            {
                _gridControl.Size     = leftContainer.Size - new Vector2(4, 4);
                _gridControl.Position = new Vector2(2, 2);
            };

            // Preview has a FIXED size set once at construction — never updated dynamically.
            // Any per-frame size changes (even 1px float drift from the splitter) would trigger
            // VulkanRTManager.Resize() every frame, destroying and recreating all GPU resources.
            const float FixedPreviewW = 420f;
            const float FixedPreviewH = 260f;
            _preview.Position = new Vector2(8, 8);
            _preview.Size     = new Vector2(FixedPreviewW, FixedPreviewH);

            // Controls pane fills the space below the preview inside the right host.
            controlsPane.Position = new Vector2(0, 8 + FixedPreviewH + 8);
            controlsPane.Size     = new Vector2(440, 300);
            // Let the controls pane resize horizontally when the splitter pane resizes.
            rightHost.OnUpdateAction = (args) =>
            {
                controlsPane.Size = new Vector2(rightHost.Size.X, controlsPane.Size.Y);
                _animList.Size = new Vector2(rightHost.Size.X - 16f, _animList.Size.Y);
            };

            SetupMainMenu();
        }

        private void SetupMainMenu()
        {
            _mainMenu = new IBlendSpaceEditorMainMenu
            {
                OnLoad = () => LoadBlendSpace(),
                OnSave = () => SaveBlendSpace()
            };
            MainMenu = _mainMenu;
        }

        private static string BlendSpacesDirectory()
        {
            string dir = Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/BlendSpaces");
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            return Path.GetFullPath(dir);
        }

        private void BrowseMesh()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IBlendSpaceEditor.BrowseMesh",
                Title = Loc.T("Select Skeletal Mesh FBX"),
                Mode = FileBrowserMode.Open,
                Filter = "*.fbx",
                FilterDisplayName = Loc.T("Skeletal Mesh Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                LoadSkeletalMesh(path);
            });
        }

        public void LoadSkeletalMesh(string path, bool resetBlendData = true)
        {
            try
            {
                var imported = LoadMeshAsset(path);
                if (imported == null || imported.RootNode == null)
                {
                    _statusLabel.Text = Loc.Tf("Failed to load mesh: {0}", path);
                    System.Windows.Forms.MessageBox.Show(
                        Loc.Tf("Failed to load mesh:\n{0}", path),
                        Loc.T("Blend Space — Mesh Import Failed"),
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Error);
                    return;
                }

                ApplyImportedModel(imported, path, resetBlendData);
            }
            catch (SkeletalImportException ex)
            {
                string detail = ex.FormatUserMessage();
                Console.WriteLine($"[BlendSpaceEditor] Failed to load mesh: {detail}");
                _statusLabel.Text = Loc.Tf("Error: {0}", ex.Message);
                System.Windows.Forms.MessageBox.Show(
                    detail,
                    Loc.T("Blend Space — Missing Albedo Texture"),
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BlendSpaceEditor] Failed to load mesh: {ex.Message}");
                _statusLabel.Text = Loc.Tf("Error: {0}", ex.Message);
                System.Windows.Forms.MessageBox.Show(
                    ex.Message,
                    Loc.T("Blend Space — Mesh Import Failed"),
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
            }
        }

        private ImportedModel? LoadMeshAsset(string path)
        {
            string normalized = ResourceManager.NormalizePath(path);

            // Prefer ResourceManager so we get a placement clone (never mutate the shared cache).
            var model = ResourceManager.LoadModel(normalized);
            if (model?.RootNode != null)
                return model;

            string physical = ResourceManager.GetPath(normalized);
            if (!string.IsNullOrEmpty(physical) && File.Exists(physical))
                return ModelImporter.Load(physical);

            if (File.Exists(path))
                return ModelImporter.Load(path);

            return null;
        }

        private void ApplyImportedModel(ImportedModel imported, string path, bool resetBlendData)
        {
            bool hasSkeletalMesh = false;
            if (imported.RootNode != null)
            {
                foreach (var node in ModelImporter.GetAllNodes(imported.RootNode))
                {
                    if (node.GetComponent<SkeletalMeshComponent>() != null)
                    {
                        hasSkeletalMesh = true;
                        break;
                    }
                }
            }

            if (!hasSkeletalMesh || imported.Skeleton == null || imported.Skeleton.Bones.Count == 0)
            {
                string file = Path.GetFileName(path);
                string hint = Loc.Tf(
                    "'{0}' has no skinned mesh / skeleton.\n\nIdle / Walk Mixamo FBXs are animation-only — use player.fbx (or another mesh FBX) as the preview skeletal, then add Idle.fbx / Walking.fbx as animation points.",
                    file);
                _statusLabel.Text = Loc.Tf("No skeletal mesh in {0}. Load the mesh FBX first.", file);
                System.Windows.Forms.MessageBox.Show(
                    hint,
                    Loc.T("Blend Space — Need Skeletal Mesh"),
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }

            _importedModel = imported;
            _fbxPath = ResourceManager.NormalizePath(path);
            _meshPathInput.Text = _fbxPath;

            // Ensure preview GPU exists before baking the new mesh into it.
            if (_preview.GameRenderer == null && _preview.Size.X > 1 && _preview.Size.Y > 1)
            {
                // Init happens lazily on OnRender; force a dirty so the next frame rebuilds.
                _preview.InvalidateRenderCache();
            }

            _preview.SetTargetNode(imported.RootNode);

            BuildSkeletonMaps(imported);
            NormalizeMeshAnimations();

            var animator = imported.RootNode.GetComponent<AnimatorComponent>();
            if (animator != null)
                DisableAutoAnimator();

            if (resetBlendData)
            {
                _blendPoints.Clear();
                _animSourcePaths.Clear();
                _selectedPoint = null;
                _currentBlendParams = Vector2.Zero;
                _blendXInput.Text = "0.00";
                _blendYInput.Text = "0.00";
                RefreshAnimList();
            }

            int boneCount = imported.Skeleton.Bones.Count;
            int mapped = _boneNodes.Count;
            _statusLabel.Text = mapped > 0
                ? Loc.Tf("Loaded {0} ({1}/{2} bones linked). Add animations next.", Path.GetFileName(_fbxPath), mapped, boneCount)
                : Loc.Tf("Loaded {0} ({1} bones) — warning: bone nodes not linked.", Path.GetFileName(_fbxPath), boneCount);
            _addAnimBtn.Color = new Vector4(0.2f, 0.55f, 0.35f, 1f);
            _preview.InvalidateRenderCache();
        }

        /// <summary>
        /// Content-browser drop: first FBX becomes the base mesh; later FBXs become blend points.
        /// </summary>
        public void HandleDroppedMeshOrAnimation(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            if (_importedModel == null)
            {
                LoadSkeletalMesh(path);
                return;
            }

            TryAddAnimationFromPath(path);
        }

        public bool TryAddAnimationFromPath(string path)
        {
            if (_importedModel == null)
            {
                _statusLabel.Text = Loc.T("Load a skeletal mesh (.fbx) before adding animations.");
                return false;
            }

            if (_importedModel.Skeleton == null)
            {
                _statusLabel.Text = Loc.T("Mesh has no skeleton; cannot add animation.");
                return false;
            }

            try
            {
                string clipName = Path.GetFileNameWithoutExtension(path);
                if (!ImportAnimationClip(path, clipName))
                {
                    _statusLabel.Text = Loc.Tf("Failed to import animation from {0}.", Path.GetFileName(path));
                    return false;
                }

                var clip = FindAnimationClip(_importedModel.Animations, clipName);
                if (clip == null)
                {
                    _statusLabel.Text = Loc.Tf("Animation '{0}' imported but not found in clip list.", clipName);
                    return false;
                }

                if (clip.Channels.Count < Math.Max(4, _importedModel.Skeleton.Bones.Count / 4))
                {
                    System.Windows.Forms.MessageBox.Show(
                        Loc.Tf("Animation '{0}' only matched {1}/{2} bones.\nCheck that the animation uses the same Mixamo/skeleton naming as the mesh.\n\nTip: load player.fbx as the mesh, then add Idle.fbx / Walking.fbx as animations.", clipName, clip.Channels.Count, _importedModel.Skeleton.Bones.Count),
                        Loc.T("Low Bone Match"),
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Warning);
                }

                SyncAnimatorClips();
                AddBlendPoint(clipName);
                RefreshAnimList();
                _statusLabel.Text = Loc.Tf("Added animation '{0}' ({1} bones) from {2}.", clipName, clip.Channels.Count, Path.GetFileName(path));
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BlendSpaceEditor] Failed to load animation FBX: {ex.Message}");
                _statusLabel.Text = Loc.Tf("Error loading animation: {0}", ex.Message);
                return false;
            }
        }

        private bool ImportAnimationClip(string sourcePath, string clipName)
        {
            if (_importedModel?.Skeleton == null)
                return false;

            try
            {
                string normalizedSource = ResourceManager.NormalizePath(sourcePath);
                if (!ResourceManager.VFileExists(normalizedSource))
                {
                    Console.WriteLine(
                        $"[BlendSpaceEditor] Animation source not found: '{sourcePath}' (normalized: '{normalizedSource}').");
                    return false;
                }

                var (rawClip, _) = ModelImporter.LoadAnimationSource(normalizedSource);
                rawClip.Name = clipName;

                var clip = AnimationBlender.RemapClipToSkeleton(rawClip, _importedModel.Skeleton);

                int existing = FindAnimationClipIndex(_importedModel.Animations, clipName);
                if (existing >= 0)
                    _importedModel.Animations[existing] = clip;
                else
                    _importedModel.Animations.Add(clip);

                _animSourcePaths[clipName] = ResourceManager.NormalizePath(sourcePath);
                Console.WriteLine(
                    $"[BlendSpaceEditor] Imported animation '{clipName}' from '{normalizedSource}' ({clip.Channels.Count} bones).");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[BlendSpaceEditor] Failed to import '{clipName}' from '{sourcePath}': {ex.Message}");
                return false;
            }
        }

        private static AnimationClip? FindAnimationClip(List<AnimationClip> clips, string animName)
        {
            int idx = FindAnimationClipIndex(clips, animName);
            return idx >= 0 ? clips[idx] : null;
        }

        private static int FindAnimationClipIndex(List<AnimationClip> clips, string animName)
        {
            for (int i = 0; i < clips.Count; i++)
            {
                if (string.Equals(clips[i].Name, animName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private void DisableAutoAnimator()
        {
            if (_importedModel?.RootNode == null)
                return;

            var animator = _importedModel.RootNode.GetComponent<AnimatorComponent>();
            if (animator == null)
                return;

            animator.IsPlaying = false;
            animator.CurrentAnimation = "";
        }

        private void SyncAnimatorClips()
        {
            if (_importedModel?.RootNode == null)
                return;

            var animator = _importedModel.RootNode.GetComponent<AnimatorComponent>();
            if (animator == null)
                return;

            animator.Animations.Clear();
            animator.Animations.AddRange(_importedModel.Animations);
            DisableAutoAnimator();
        }

        private void OpenAddAnimationMenu()
        {
            if (_importedModel == null)
            {
                _statusLabel.Text = Loc.T("Load a skeletal mesh (.fbx) before adding animations.");
                return;
            }

            var ui = OwnerUI ?? GameManager.CurrentUI;
            if (ui == null)
            {
                Console.WriteLine("[BlendSpaceEditor] Add Animation: no OwnerUI / CurrentUI.");
                _statusLabel.Text = Loc.T("No UI host for file browser.");
                return;
            }

            FileBrowser.Show(ui, new FileBrowserOptions
            {
                MemoryKey = "IBlendSpaceEditor.AddAnimation",
                Title = Loc.T("Select Animation FBX File"),
                Mode = FileBrowserMode.Open,
                Filter = "*.fbx",
                FilterDisplayName = Loc.T("Animation FBX Files"),
                SelectButtonText = Loc.T("Open"),
                InitialDirectory = !string.IsNullOrEmpty(_fbxPath)
                    ? Path.GetDirectoryName(_fbxPath)
                    : ProjectInfo.CurrentProjectPath
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                TryAddAnimationFromPath(path);
            });
        }

        private void AddBlendPoint(string animName)
        {
            // Add a new animation point at the current Blend Params position
            var bp = new BlendPoint { AnimName = animName, Position = _currentBlendParams };
            _blendPoints.Add(bp);
            SelectPoint(bp);
        }

        public void SelectPoint(BlendPoint bp)
        {
            _selectedPoint = bp;
            _animList.SetSelectedPoint(bp);
        }

        private void RefreshAnimList()
        {
            _animList.SetPoints(_blendPoints, _selectedPoint);
        }

        private void RefreshAnimListCoordinates()
        {
            _animList.RefreshCoordinates();
        }

        public void UpdateSelectedPointInputs()
        {
            RefreshAnimListCoordinates();
        }

        private void DeleteBlendPoint(BlendPoint point)
        {
            _blendPoints.Remove(point);
            if (_selectedPoint == point)
                _selectedPoint = _blendPoints.Count > 0 ? _blendPoints[0] : null;

            RefreshAnimList();
        }

        private void ReplaceBlendPointAnimation(BlendPoint point)
        {
            if (_importedModel == null)
                return;
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IBlendSpaceEditor.ReplaceAnimation",
                Title = Loc.T("Replace Animation Source"),
                Mode = FileBrowserMode.Open,
                Filter = "*.fbx",
                FilterDisplayName = Loc.T("Animation FBX Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    if (_importedModel.Skeleton == null)
                    {
                        _statusLabel.Text = Loc.T("Mesh has no skeleton; cannot replace animation.");
                        return;
                    }

                    string clipName = Path.GetFileNameWithoutExtension(path);
                    if (!ImportAnimationClip(path, clipName))
                        return;

                    point.AnimName = clipName;
                    _selectedPoint = point;
                    SyncAnimatorClips();
                    RefreshAnimList();
                    _statusLabel.Text = Loc.Tf("Replaced point with '{0}'.", clipName);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BlendSpaceEditor] Failed to replace animation: {ex.Message}");
                    _statusLabel.Text = Loc.Tf("Error replacing animation: {0}", ex.Message);
                }
            });
        }

        public void UpdateBlendParams(Vector2 localPos)
        {
            _currentBlendParams = localPos;
            _blendXInput.Text = _currentBlendParams.X.ToString("F2");
            _blendYInput.Text = _currentBlendParams.Y.ToString("F2");
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (data is DragContent drag && !drag.IsFolder)
            {
                string ext = drag.Extension.ToLowerInvariant();
                if (ext == ".fbx" || ext == ".v3dmesh")
                    HandleDroppedMeshOrAnimation(drag.FilePath);
            }
        }

        /// <summary>Release the embedded 3D preview GPU so the SceneView recovers FPS.</summary>
        public void ReleasePreviewGpu()
        {
            _preview?.ReleaseGpuResources();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            // Do not ReleasePreviewGpu on hide — teardown poisons SceneView (~8 FPS).
            // GPU is released via OnClose / explicit ReleasePreviewGpu from the host editor.
            if (!IsVisibleInHierarchy)
                return;

            // Drive CPU blend posing whenever the window is open (preview needs live bones).
            float dt = (float)args.Time;
            if (_importedModel != null && _blendPoints.Count > 0)
                ApplyBlendedAnimation(dt);

            base.OnUpdate(args);
        }

        private void BuildSkeletonMaps(ImportedModel imported)
        {
            _boneNodes.Clear();
            _bindPoses.Clear();

            if (imported.Skeleton == null || imported.RootNode == null)
                return;

            SkeletalMeshComponent? skelComp = null;
            foreach (var node in ModelImporter.GetAllNodes(imported.RootNode))
            {
                skelComp = node.GetComponent<SkeletalMeshComponent>();
                if (skelComp != null)
                    break;
            }

            if (skelComp == null)
                return;

            foreach (var bone in imported.Skeleton.Bones)
            {
                if (!skelComp.BoneNodes.TryGetValue(bone.Id, out var boneNode))
                    continue;

                _boneNodes[bone.Name] = boneNode;
                _bindPoses[bone.Name] = BonePose.FromNode(boneNode);
            }

            Console.WriteLine($"[BlendSpaceEditor] Skeleton mapped: {_boneNodes.Count} bones.");
        }

        private void NormalizeMeshAnimations()
        {
            if (_importedModel?.Skeleton == null || _bindPoses.Count == 0)
                return;

            for (int i = 0; i < _importedModel.Animations.Count; i++)
            {
                var clip = _importedModel.Animations[i];
                _importedModel.Animations[i] = AnimationBlender.RemapClipToSkeleton(
                    clip,
                    _importedModel.Skeleton);
            }
        }

        private void ApplyBlendedAnimation(float dt)
        {
            if (_importedModel == null || _boneNodes.Count == 0 || _blendPoints.Count == 0)
                return;

            DisableAutoAnimator();

            Span<Vector2> positions = stackalloc Vector2[_blendPoints.Count];
            for (int i = 0; i < _blendPoints.Count; i++)
                positions[i] = _blendPoints[i].Position;

            float[] weights = AnimationBlender.ComputeBlendWeights(_currentBlendParams, positions);

            float blendedTicksPerSec = 0f;
            float blendedDuration = 0f;
            for (int i = 0; i < _blendPoints.Count; i++)
            {
                var clip = FindAnimationClip(_importedModel.Animations, _blendPoints[i].AnimName);
                if (clip == null)
                    continue;

                blendedTicksPerSec += weights[i] * clip.TicksPerSecond;
                blendedDuration += weights[i] * clip.Duration;
            }

            if (blendedDuration > 0f)
            {
                _animPhase += dt * blendedTicksPerSec / blendedDuration;
                if (_animPhase > 1.0f)
                    _animPhase %= 1.0f;
            }

            // Single clip at full weight: apply exactly like AnimatorComponent (channel iteration).
            if (_blendPoints.Count == 1 || AnimationBlender.IsExactSingleWeight(weights))
            {
                int idx = AnimationBlender.IndexOfDominantWeight(weights);
                var clip = FindAnimationClip(_importedModel.Animations, _blendPoints[idx].AnimName);
                if (clip != null)
                {
                    float time = _animPhase * clip.Duration;
                    AnimationPoseSolver.ApplyClip(clip, time, _boneNodes, _bindPoses);
                    _preview.Graph.UpdateAnimationMatrices();
                    return;
                }
            }

            Span<BonePose> poseScratch = stackalloc BonePose[_blendPoints.Count];

            AnimationPoseSolver.ResetToBindPose(_boneNodes, _bindPoses);

            foreach (var kvp in _boneNodes)
            {
                string boneName = kvp.Key;
                GraphNode boneNode = kvp.Value;
                if (!_bindPoses.TryGetValue(boneName, out var bindPose))
                    continue;

                for (int i = 0; i < _blendPoints.Count; i++)
                {
                    var clip = FindAnimationClip(_importedModel.Animations, _blendPoints[i].AnimName);
                    if (clip == null)
                    {
                        poseScratch[i] = bindPose;
                        continue;
                    }

                    float time = _animPhase * clip.Duration;
                    poseScratch[i] = AnimationPoseSolver.SampleBone(clip, boneName, time, bindPose);
                }

                BonePose blended = AnimationBlender.BlendPosesAbsolute(poseScratch, weights);
                blended.Scale = bindPose.Scale;
                blended.ApplyTo(boneNode);
            }

            _preview.Graph.UpdateAnimationMatrices();
        }

        private BlendSpaceSerializer.BlendSpaceData BuildBlendSpaceData()
        {
            var data = new BlendSpaceSerializer.BlendSpaceData
            {
                MeshPath = ResourceManager.NormalizePath(_fbxPath ?? ""),
                PreviewBlendX = _currentBlendParams.X,
                PreviewBlendY = _currentBlendParams.Y
            };

            var seenAnims = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var point in _blendPoints)
            {
                data.Points.Add(new BlendSpaceSerializer.BlendPointData
                {
                    AnimName = point.AnimName,
                    X = point.Position.X,
                    Y = point.Position.Y
                });

                if (!seenAnims.Add(point.AnimName))
                    continue;

                string source = _animSourcePaths.TryGetValue(point.AnimName, out var src)
                    ? src
                    : data.MeshPath;

                data.Animations.Add(new BlendSpaceSerializer.AnimationEntryData
                {
                    Name = point.AnimName,
                    SourcePath = source
                });
            }

            return data;
        }

        private void ApplyBlendSpaceData(BlendSpaceSerializer.BlendSpaceData data)
        {
            LoadSkeletalMesh(data.MeshPath, resetBlendData: true);
            if (_importedModel == null)
                throw new Exception($"Could not load mesh '{data.MeshPath}'.");

            _animSourcePaths.Clear();
            _importedModel.Animations.Clear();
            _animPhase = 0f;

            // Always import every clip from its source file so names/paths match the saved blend space.
            foreach (var anim in data.Animations)
            {
                if (string.IsNullOrEmpty(anim.Name) || string.IsNullOrEmpty(anim.SourcePath))
                {
                    Console.WriteLine($"[BlendSpaceEditor] Skipping animation entry with empty name or path.");
                    continue;
                }

                ImportAnimationClip(anim.SourcePath, anim.Name);
            }

            SyncAnimatorClips();
            BuildSkeletonMaps(_importedModel);
            DisableAutoAnimator();

            _blendPoints.Clear();
            foreach (var point in data.Points)
            {
                _blendPoints.Add(new BlendPoint
                {
                    AnimName = point.AnimName,
                    Position = new Vector2(point.X, point.Y)
                });
            }

            _currentBlendParams = new Vector2(data.PreviewBlendX, data.PreviewBlendY);
            _blendXInput.Text = _currentBlendParams.X.ToString("F2");
            _blendYInput.Text = _currentBlendParams.Y.ToString("F2");
            _selectedPoint = _blendPoints.Count > 0 ? _blendPoints[0] : null;
            RefreshAnimList();

            int missingClips = 0;
            foreach (var point in _blendPoints)
            {
                if (FindAnimationClip(_importedModel.Animations, point.AnimName) == null)
                {
                    missingClips++;
                    Console.WriteLine($"[BlendSpaceEditor] Missing clip for blend point '{point.AnimName}'.");
                }
            }

            Console.WriteLine(
                $"[BlendSpaceEditor] Clips loaded ({_importedModel.Animations.Count}): " +
                string.Join(", ", _importedModel.Animations.Select(a => a.Name)));

            _preview.InvalidateRenderCache();
            _preview.Bake();

            _statusLabel.Text = missingClips > 0
                ? Loc.Tf("Loaded blend space with {0} missing animation(s).", missingClips)
                : Loc.Tf("Loaded blend space ({0} points, mesh: {1}).", _blendPoints.Count, Path.GetFileName(data.MeshPath));
        }

        private void SaveBlendSpace()
        {
            if (_importedModel == null || string.IsNullOrEmpty(_fbxPath))
            {
                _statusLabel.Text = Loc.T("Load a skeletal mesh before saving.");
                return;
            }

            if (_blendPoints.Count == 0)
            {
                _statusLabel.Text = Loc.T("Add at least one animation point before saving.");
                return;
            }

            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IBlendSpaceEditor.Save",
                Title = Loc.T("Save Blend Space"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = BlendSpacesDirectory(),
                InitialFileName = _currentBlendSpacePath != null
                    ? Path.GetFileName(_currentBlendSpacePath)
                    : "NewBlendSpace.blendspace.json",
                Filter = "*.blendspace.json;*.json",
                FilterDisplayName = Loc.T("Blend Space"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    var data = BuildBlendSpaceData();
                    BlendSpaceSerializer.SaveToFile(path, data);
                    _currentBlendSpacePath = ResourceManager.NormalizePath(path);
                    _statusLabel.Text = Loc.Tf("Saved blend space to {0}.", Path.GetFileName(path));
                    Console.WriteLine($"[BlendSpaceEditor] Saved blend space: {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BlendSpaceEditor] Save error: {ex.Message}");
                    _statusLabel.Text = Loc.Tf("Save error: {0}", ex.Message);
                }
            });
        }

        private void LoadBlendSpace()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IBlendSpaceEditor.Load",
                Title = Loc.T("Load Blend Space"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = BlendSpacesDirectory(),
                Filter = "*.blendspace.json;*.json",
                FilterDisplayName = Loc.T("Blend Space"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    var data = BlendSpaceSerializer.LoadFromPath(path);
                    if (data == null)
                    {
                        _statusLabel.Text = Loc.T("Failed to parse blend space file.");
                        return;
                    }

                    ApplyBlendSpaceData(data);
                    _currentBlendSpacePath = ResourceManager.NormalizePath(path);
                    Title = Loc.Tf("Blend Space Editor — {0}", Path.GetFileNameWithoutExtension(path));
                    Console.WriteLine($"[BlendSpaceEditor] Loaded blend space: {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BlendSpaceEditor] Load error: {ex.Message}");
                    _statusLabel.Text = Loc.Tf("Load error: {0}", ex.Message);
                }
            });
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            foreach (var child in this._contentRoot.Children)
            {
                if (child is ISplitter s)
                {
                    s.Position = Vector2.Zero;
                    s.Size = new Vector2(Size.X - 2, Size.Y - GetContentOffset() - 1);
                }
            }
        }
    }
}
