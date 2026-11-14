using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.States;
using Vivid3D.UI;
using Vivid3D.World;
using VirtualEditor.Gizmos;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using Vivid3D.Draw.Particles;
using Font = Vivid3D.Draw.Font;

namespace VirtualEditor.States
{
    public class S3DParticleFX : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        private I3DParticleFXPreview? _preview;
        private IProperties? _properties;
        private IContent? _contentBrowser;
        private I3DParticleTemplateBrowser? _templates;
        private IFxSceneGraph? _fxSceneGraph;
        private IS3DParticleFXMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        private IButton? _btnOmni;
        private IButton? _btnTranslate;
        private IButton? _btnRotate;
        private IButton? _btnScale;
        private IButton? _btnAlign;
        private IButton? _btnTranslateStep;
        private IButton? _btnRotateStep;
        private IGizmoStepPopup? _activeStepPopup;
        private IButton? _btnPlay;
        private IButton? _btnPreviewOnce;
        private IButton? _btnPreviewLoop;
        private IButton? _btnStopTest;
        private IButton? _btnToggleParticles;
        private IButton? _btnLightningDepthDbg;

        private ParticleFxGraph _fxGraph = new("Untitled FX");
        private string? _currentFxPath;

        private ParticleEffectInstance? _gizmoBoundFx;
        private GameGraph? _prevEditorGraph;
        private GraphNode? _prevSelectedNode;
        private Func<List<GraphNode>>? _prevGetGizmoRoots;
        private bool _pendingPropertyReplay;
        private bool _gizmosHiddenForProperties;
        private bool _playbackHooked;
        private ParticleSystemManager? _playbackHookedParticles;
        private ParticleSystemManager? _registeredParticles;
        private double _previewRedrawUntil;

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();

            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            _fxGraph = new ParticleFxGraph("Untitled FX");

            _prevEditorGraph = EditorGlobals.CurrentGraph;
            _prevSelectedNode = EditorGlobals.SelectedNode;
            _prevGetGizmoRoots = Vivid3D.Draw.VulkanRasterManager.GetGizmoRoots;
            EditorGlobals.EditMode = ObjectEditMode.Translate;

            SetupMainMenu();
            SetupToolBar();
            SetupPanels();
            SetupDockLayout();
        }

        private ParticleSystemManager? TryGetParticleSystem()
        {
            try
            {
                _preview?.Preview.EnsureRenderingInitialized();
                var renderer = _preview?.Preview.GameRenderer;
                var legacy = Vivid3D.Draw.GameRendererRust.ResolveLegacy(renderer);
                return legacy?.RasterManager?.ParticleSystem;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DParticleFX] Failed to resolve particle system: {ex.Message}");
                return null;
            }
        }

        private void RefreshFxEmitterRegistration(ParticleSystemManager particles)
        {
            if (particles == null)
                return;

            // Register dedupes, so this also re-attaches emitters after the preview's
            // ParticleSystemManager is recreated (RasterManager rebind).
            _registeredParticles = particles;
            foreach (var fx in _fxGraph.EnumerateEffects())
                fx.Register(particles);
        }

        private void PreparePreviewFxForRender()
        {
            var particles = TryGetParticleSystem();
            if (particles == null)
                return;

            RefreshFxEmitterRegistration(particles);

            // Gizmo drags write Local* only; ComposeWorldTranslation moves the handle, but
            // GPU spawn reads WorldMatrix / emitter Pose — refresh before freeze/capture.
            RefreshFxWorld();
            foreach (var fx in _fxGraph.EnumerateEffects())
            {
                foreach (var e in fx.Emitters)
                    e.UnfreezeRenderPose();
                fx.SyncGpuEmitters();
            }
        }

        private void SetupMainMenu()
        {
            _mainMenu = new IS3DParticleFXMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24),
                Position = Vector2.Zero,
                OnBackToEditor = () => { Window.PopState(); Window.PushState(new SEditorMain()); },
                OnNewFX = () => NewFxGraph(),
                OnLoadFX = () => LoadFxGraph(),
                OnSaveFX = () => SaveFxGraph(saveAs: false),
                OnSaveFXAs = () => SaveFxGraph(saveAs: true),
                OnShowPreview = () => ShowWindow(_preview),
                OnShowProperties = () => ShowWindow(_properties),
                OnShowContentBrowser = () => ShowWindow(_contentBrowser),
                OnShowFxSceneGraph = () => ShowWindow(_fxSceneGraph),
                OnShowTemplates = () => ShowWindow(_templates),
                OnResetCamera = ResetPreviewCamera,
                OnCreateBillboard = () => CreateBlankEffect(ParticleTemplateVisualType.Quad),
                OnCreateRibbon = () => CreateBlankEffect(ParticleTemplateVisualType.Ribbon),
                OnCreateTipTrail = () => CreateBlankTipTrail(),
                OnCreateLightning = () => CreateBlankEffect(ParticleTemplateVisualType.Lightning),
                OnCreateForceField = () => CreateBlankEffect(ParticleTemplateVisualType.ForceField),
                OnCreateAfterburner = () => CreateBlankEffect(ParticleTemplateVisualType.Afterburner),
                OnCreateComposite = () => CreateBlankEffect(ParticleTemplateVisualType.Composite)
            };
            UI.MainMenu = _mainMenu;
        }

        private void CreateBlankEffect(ParticleTemplateVisualType type)
        {
            var particles = TryGetParticleSystem();
            if (particles == null) return;
            SpawnTemplate(particles, ParticleTemplate.CreateBlank(type), Vector3.Zero);
        }

        private void CreateBlankTipTrail()
        {
            var particles = TryGetParticleSystem();
            if (particles == null) return;
            SpawnTemplate(particles, ParticleTemplate.CreateBlankTipTrail(), Vector3.Zero);
        }

        private void SetupToolBar()
        {
            // ControlGroups: Transform | Edit | Playback (center) | Debug
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36),
                Position = new Vector2(0, 24)
            };

            var transformGroup = new ControlGroup(Loc.T("Transform"));
            _btnOmni = new IButton
            {
                Icon = ProceduralIcons.Omni32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Omni Gizmo (Move, Rotate, Scale)"),
                OnClick = () => SetFxEditMode(ObjectEditMode.Omni)
            };
            transformGroup.AddControl(_btnOmni);

            _btnTranslate = new IButton
            {
                Icon = ProceduralIcons.Translate32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Translate Gizmo"),
                OnClick = () => SetFxEditMode(ObjectEditMode.Translate)
            };
            transformGroup.AddControl(_btnTranslate);

            _btnRotate = new IButton
            {
                Icon = ProceduralIcons.Rotate32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Rotate Gizmo"),
                OnClick = () => SetFxEditMode(ObjectEditMode.Rotate)
            };
            transformGroup.AddControl(_btnRotate);

            _btnScale = new IButton
            {
                Icon = ProceduralIcons.Scale32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Scale Gizmo"),
                OnClick = () => SetFxEditMode(ObjectEditMode.Scale)
            };
            transformGroup.AddControl(_btnScale);

            _btnAlign = new IButton
            {
                Icon = ProceduralIcons.Align32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Align Gizmo (snap bounds to surface). Right-click for options."),
                OnClick = () => SetFxEditMode(ObjectEditMode.Align),
                OnRightClick = () => IAlignGizmoPopup.ShowBelow(UI, _btnAlign!)
            };
            transformGroup.AddControl(_btnAlign);
            _toolBar.AddTool(transformGroup);

            _toolBar.AddSeparator(10);

            var snapGroup = new ControlGroup(Loc.T("Snap"));
            _btnTranslateStep = new IButton
            {
                Icon = ProceduralIcons.TranslateStep32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Translate step snap"),
                OnClick = () =>
                {
                    GizmoGlobals.TranslateStepMode = !GizmoGlobals.TranslateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowGizmoStepPopup(_btnTranslateStep!, isRotation: false)
            };
            snapGroup.AddControl(_btnTranslateStep);

            _btnRotateStep = new IButton
            {
                Icon = ProceduralIcons.RotateStep32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Rotate step snap"),
                OnClick = () =>
                {
                    GizmoGlobals.RotateStepMode = !GizmoGlobals.RotateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowGizmoStepPopup(_btnRotateStep!, isRotation: true)
            };
            snapGroup.AddControl(_btnRotateStep);
            _toolBar.AddTool(snapGroup);

            _toolBar.AddSeparator(10);

            var editGroup = new ControlGroup(Loc.T("Edit"));
            var btnUndo = new IButton
            {
                Icon = ProceduralIcons.Undo,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Undo"),
                OnClick = () => HistoryManager.Undo()
            };
            editGroup.AddControl(btnUndo);

            var btnRedo = new IButton
            {
                Icon = ProceduralIcons.Redo,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Redo"),
                OnClick = () => HistoryManager.Redo()
            };
            editGroup.AddControl(btnRedo);
            _toolBar.AddTool(editGroup);

            _toolBar.AddSeparator(10);

            var playbackGroup = new ControlGroup(Loc.T("Playback"))
            {
                HorizontalAnchor = UIAnchorX.Center
            };
            _btnPlay = new IButton
            {
                Icon = ProceduralIcons.Play32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Play all — respects each FX Playback mode (Once / Loop)"),
                OnClick = () => PlayAll()
            };
            playbackGroup.AddControl(_btnPlay);

            _btnPreviewOnce = new IButton
            {
                Text = Loc.T("Preview Once"),
                Size = new Vector2(88, 20),
                Tooltip = Loc.T("Preview selected FX once (or all if none selected)"),
                OnClick = () => PreviewSelectedFx(ParticleFxPlaybackMode.Once)
            };
            playbackGroup.AddControl(_btnPreviewOnce);

            _btnPreviewLoop = new IButton
            {
                Text = Loc.T("Preview Loop"),
                Size = new Vector2(88, 20),
                Tooltip = Loc.T("Preview selected FX looped (or all if none selected)"),
                OnClick = () => PreviewSelectedFx(ParticleFxPlaybackMode.Loop)
            };
            playbackGroup.AddControl(_btnPreviewLoop);

            _btnStopTest = new IButton
            {
                Icon = ProceduralIcons.Stop32,
                IconOnly = true,
                Size = new Vector2(23, 20),
                TintIcon = false,
                Tooltip = Loc.T("Stop playback"),
                OnClick = () => StopAll()
            };
            playbackGroup.AddControl(_btnStopTest);
            _toolBar.AddTool(playbackGroup);

            var debugGroup = new ControlGroup(Loc.T("Debug"))
            {
                HorizontalAnchor = UIAnchorX.Right
            };
            _btnToggleParticles = new IButton
            {
                Text = Loc.T("Particles: On"),
                Size = new Vector2(100, 20),
                Tooltip = Loc.T("Toggle GPU particle pass"),
                OnClick = () => ToggleGpuParticles()
            };
            debugGroup.AddControl(_btnToggleParticles);

            _btnLightningDepthDbg = new IButton
            {
                Text = Loc.T("LightningDepth: Off"),
                Size = new Vector2(140, 20),
                Tooltip = Loc.T("Debug: lightning opaque + depth write"),
                OnClick = () => ToggleLightningDepthDebug()
            };
            debugGroup.AddControl(_btnLightningDepthDbg);
            _toolBar.AddTool(debugGroup);

            UpdateToolbarHighlights();
            UI.ToolBar = _toolBar;
        }

        private void SetupPanels()
        {
            _preview = new I3DParticleFXPreview
            {
                GlassTitleBar = false,
                GlassContent = false,
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f)
            };
            _preview.Preview.EnableEditorGizmos = true;
            _preview.Preview.OnGizmoTransformed = SyncSelectedFxFromGizmo;
            _preview.Preview.OnBackgroundClicked = ClearFxSelection;
            _preview.Preview.TryConsumeViewportClick = TrySelectFxFromPreviewClick;
            _preview.Preview.BeforePreviewRender = PreparePreviewFxForRender;
            ParticleFxPropertyBuilder.AfterPropertyChanged = ReplaySelectedFxAfterPropertyEdit;
            _preview.OnDropTemplateAt = (template, worldPos) =>
            {
                var particles = TryGetParticleSystem();
                if (particles == null) return false;
                // Per editor UX: drops always spawn slightly above the floor at a fixed point.
                SpawnTemplate(particles, template, Vector3.Zero);
                return true;
            };
            _preview.GetEffectWorldPositions = () =>
            {
                // One icon per placed FX (single-emitter or multi-layer composite).
                return _fxGraph.EnumerateEffects().Select(fx => fx.Position);
            };

            _properties = new IProperties
            {
                GlassTitleBar = false,
                GlassContent = false
            };

            _contentBrowser = new IContent
            {
                GlassTitleBar = false,
                GlassContent = false
            };

            _fxSceneGraph = new IFxSceneGraph
            {
                GlassTitleBar = false,
                GlassContent = false,
                Graph = _fxGraph
            };
            _fxSceneGraph.OnSelectionChanged = OnFxSelectionChanged;

            _templates = new I3DParticleTemplateBrowser
            {
                GlassTitleBar = false,
                GlassContent = false
            };
            _templates.OnTemplateDoubleClick = (template) =>
            {
                var particles = TryGetParticleSystem();
                if (particles == null) return;
                SpawnTemplate(particles, template, Vector3.Zero);
            };
        }

        private void SetupDockLayout()
        {
            // Shell title + menu + toolbar: lay them out below the custom title bar (same call the resize path uses),
            // instead of hard-coding menu y=0 / toolbar y=24 / dock y=60, which put the menu inside the title bar.
            float chromeBottom = UI.LayoutDefaultTopChrome(Window.ClientSize.X, 24f, 36f);
            float availableHeight = Window.ClientSize.Y - chromeBottom;

            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, availableHeight),
                Position = new Vector2(0, chromeBottom),
                LeftWidth = 260f,
                RightWidth = 320f,
                BottomHeight = 220f
            };
            UI.Dock = _dockManager;

            var previewGroup = new EditorTabGroup();
            if (_preview != null) previewGroup.AddWindow(_preview);

            var fxGraphGroup = new EditorTabGroup();
            if (_fxSceneGraph != null) fxGraphGroup.AddWindow(_fxSceneGraph);

            var templatesGroup = new EditorTabGroup();
            if (_templates != null) templatesGroup.AddWindow(_templates);

            // Left column: FX scene graph (top) + template browser (bottom)
            var leftColumnSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.45f,
                MinChildSize = 80f
            };
            leftColumnSplitter.Control1 = fxGraphGroup;
            leftColumnSplitter.Control2 = templatesGroup;

            var propertiesGroup = new EditorTabGroup();
            if (_properties != null) propertiesGroup.AddWindow(_properties);

            var centerRightSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = (Window.ClientSize.X - 320f) / Math.Max(1f, Window.ClientSize.X),
                MinChildSize = 120f
            };
            centerRightSplitter.Control1 = previewGroup;
            centerRightSplitter.Control2 = propertiesGroup;

            var leftCenterSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 260f / Math.Max(1f, Window.ClientSize.X),
                MinChildSize = 120f
            };
            leftCenterSplitter.Control1 = leftColumnSplitter;
            leftCenterSplitter.Control2 = centerRightSplitter;

            var contentGroup = new EditorTabGroup();
            if (_contentBrowser != null) contentGroup.AddWindow(_contentBrowser);

            var rootSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = (availableHeight - 220f) / Math.Max(1f, availableHeight),
                MinChildSize = 80f
            };
            rootSplitter.Control1 = leftCenterSplitter;
            rootSplitter.Control2 = contentGroup;

            _dockManager.RootNode = rootSplitter;
        }

        private void ResetPreviewCamera()
        {
            if (_preview?.Preview == null) return;

            _preview.Preview.CameraTarget = Vector3.Zero;
            _preview.Preview.FOV = 50f;
            _preview.Preview.Near = 0.1f;
            _preview.Preview.Far = 200f;
        }

        private void ShowWindow(IWindow? window)
        {
            if (window == null) return;

            window.IsVisible = true;

            if (window.Parent == null && !UI.Roots.Contains(window) && !UI.EditorRoots.Contains(window))
            {
                GameUI.EnsureFullyUndocked(window);
                window.IsVisible = true;
                window.Size = window.DefaultSize;
                window.Position = new Vector2(
                    (Window.ClientSize.X - window.Size.X) / 2f,
                    (Window.ClientSize.Y - window.Size.Y) / 2f);
                UI.AddControl(window);
            }
        }

        private void UpdateToolbarHighlights()
        {
            if (_btnOmni != null) _btnOmni.IsSelected = EditorGlobals.EditMode == ObjectEditMode.Omni;
            if (_btnTranslate != null) _btnTranslate.IsSelected = EditorGlobals.EditMode == ObjectEditMode.Translate;
            if (_btnRotate != null) _btnRotate.IsSelected = EditorGlobals.EditMode == ObjectEditMode.Rotate;
            if (_btnScale != null) _btnScale.IsSelected = EditorGlobals.EditMode == ObjectEditMode.Scale;
            if (_btnAlign != null) _btnAlign.IsSelected = EditorGlobals.EditMode == ObjectEditMode.Align;
            if (_btnTranslateStep != null) _btnTranslateStep.IsSelected = GizmoGlobals.TranslateStepMode;
            if (_btnRotateStep != null) _btnRotateStep.IsSelected = GizmoGlobals.RotateStepMode;
            if (_btnTranslateStep != null)
                _btnTranslateStep.Tooltip = Loc.Tf("Translate step snap ({0})", GizmoGlobals.TranslateStepDegrees);
            if (_btnRotateStep != null)
                _btnRotateStep.Tooltip = Loc.Tf("Rotate step snap ({0}°)", GizmoGlobals.RotateStepDegrees);
        }

        private void ShowGizmoStepPopup(UIControl anchor, bool isRotation)
        {
            _activeStepPopup?.Close();
            _activeStepPopup = null;

            float current = isRotation ? GizmoGlobals.RotateStepDegrees : GizmoGlobals.TranslateStepDegrees;
            var popup = new IGizmoStepPopup(
                isRotation ? "Rotation snap (°)" : "Translation snap",
                current,
                isRotation);

            popup.OnClosed = () =>
            {
                if (_activeStepPopup == popup)
                    _activeStepPopup = null;
            };
            popup.OnApply = step =>
            {
                if (isRotation)
                    GizmoGlobals.RotateStepDegrees = step;
                else
                    GizmoGlobals.TranslateStepDegrees = step;
                UpdateToolbarHighlights();
            };

            Vector2 anchorPos = anchor.GetAbsolutePosition();
            popup.Position = anchorPos + new Vector2(-80f, anchor.Size.Y + 4f);

            float maxX = UI.Size.X - popup.Size.X - 8f;
            float maxY = UI.Size.Y - popup.Size.Y - 8f;
            popup.Position = new Vector2(
                Math.Clamp(popup.Position.X, 8f, Math.Max(8f, maxX)),
                Math.Clamp(popup.Position.Y, 8f, Math.Max(8f, maxY)));

            _activeStepPopup = popup;
            UI.AddOverlay(popup);
        }

        private void SetFxEditMode(ObjectEditMode mode)
        {
            EditorGlobals.EditMode = mode;
            UpdateToolbarHighlights();
            // Toolbar clicks do not orbit the preview — force gizmo rebuild + redraw now.
            if (_gizmosHiddenForProperties)
                SetGizmosHiddenForProperties(false);
            _preview?.Preview.SyncEditorGizmos();
        }

        private void OnFxSelectionChanged(ParticleEffectInstance? node)
        {
            BindGizmoToFx(node);
        }

        private void ClearFxSelection()
        {
            _fxGraph.Selected = null;
            _fxSceneGraph?.Select(null);
            BindGizmoToFx(null);
        }

        /// <summary>
        /// Click the FX icon in the preview, including the document root when it is the
        /// only node under the cursor. Floor clicks still clear the selection.
        /// </summary>
        private bool TrySelectFxFromPreviewClick(Vector2 viewportMouse)
        {
            var preview = _preview?.Preview;
            var camera = preview?.Camera;
            if (preview == null || camera == null)
                return false;

            Vector2 viewportSize = preview.Size;
            const float half = 24f;
            ParticleEffectInstance? best = null;
            float bestDist = float.MaxValue;

            void Consider(ParticleEffectInstance fx)
            {
                Vector2 screen = GizmoPicker.ProjectToScreen(fx.Position, camera, viewportSize);
                if (screen == Vector2.Zero)
                    return;
                float dx = viewportMouse.X - screen.X;
                float dy = viewportMouse.Y - screen.Y;
                if (MathF.Abs(dx) > half || MathF.Abs(dy) > half)
                    return;
                float dist = dx * dx + dy * dy;
                bool closer = dist < bestDist - 1f;
                bool preferChild = best != null && best.IsGraphRoot && !fx.IsGraphRoot
                    && MathF.Abs(dist - bestDist) <= 16f;
                if (best == null || closer || preferChild)
                {
                    bestDist = dist;
                    best = fx;
                }
            }

            Consider(_fxGraph.Root);
            foreach (var fx in _fxGraph.EnumerateEffects())
                Consider(fx);

            if (best == null)
                return false;

            _fxGraph.Selected = best;
            _fxSceneGraph?.Select(best);
            BindGizmoToFx(best);
            return true;
        }

        private void SetGizmosHiddenForProperties(bool hide)
        {
            // Legacy no-op: hiding gizmos while Properties had focus cleared GizmoRoots every
            // frame and prevented Translate/Rotate overlays from ever sticking.
            if (!hide && _gizmosHiddenForProperties)
            {
                _gizmosHiddenForProperties = false;
                if (_preview?.Preview != null)
                {
                    _preview.Preview.EnableEditorGizmos = true;
                    if (_gizmoBoundFx != null)
                        _preview.Preview.SyncEditorGizmos();
                }
            }
            else if (!hide)
            {
                _gizmosHiddenForProperties = false;
            }
        }

        private void BindGizmoToFx(ParticleEffectInstance? fx)
        {
            _gizmoBoundFx = fx;
            if (fx == null)
            {
                EditorGlobals.ClearSelection();
                EditorGlobals.PropertyTargetPinned = false;
                EditorGlobals.PropertyTarget = null;
                IProperties.GlobalProperties = null;
                if (_preview?.Preview != null)
                {
                    _preview.Preview.Graph.GizmoRoots.Clear();
                    _preview.Preview.RequestContinuousRender();
                }
                return;
            }

            // FX is a GameNode — gizmos operate on it directly (no proxy).
            // Pin properties so selecting the FX does not bind IProperties to GraphNode reflection
            // (we drive the panel with per-emitter Manual/GlobalProperties instead).
            RefreshFxWorld();
            fx.UpdateWorldTransform(fx.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            fx.SyncGpuEmitters();
            EditorGlobals.SetSelection(fx, propertyTarget: null, pinPropertyTarget: true);
            EditorGlobals.SelectedObject = fx;
            IProperties.GlobalProperties = ParticleFxPropertyBuilder.Build(fx);

            if (_gizmosHiddenForProperties)
                SetGizmosHiddenForProperties(false);
            _preview?.Preview.SyncEditorGizmos();
        }

        private void SyncSelectedFxFromGizmo()
        {
            if (_gizmoBoundFx == null)
                return;

            // Rebuild WorldMatrix from Local* (gizmo writes LocalPosition / LocalRotation only).
            GizmoDragMath.SyncWorldTransform(_gizmoBoundFx);
            RefreshFxWorld();

            void SyncOne(ParticleEffectInstance fx)
            {
                foreach (var e in fx.Emitters)
                    e.UnfreezeRenderPose();
                fx.SyncGpuEmitters();
            }

            SyncOne(_gizmoBoundFx);
            foreach (var child in _gizmoBoundFx.EnumerateEffects())
                SyncOne(child);

            TryGetParticleSystem()?.ForceNextSimStep();
            _preview?.Preview.RequestContinuousRender();
        }

        /// <summary>
        /// FX instances live outside the preview scene graph, so a gizmo write to
        /// local position/rotation never reaches WorldMatrix unless we refresh here.
        /// </summary>
        private void RefreshFxWorld()
        {
            _fxGraph.Root.UpdateWorldTransform(Matrix4.Identity);
        }

        private void ReplaySelectedFxAfterPropertyEdit()
        {
            // Burst/Timed emitters fire once then go idle — mark for re-arm next frame
            // so slider drag doesn't spam a spawn every mouse move.
            _pendingPropertyReplay = true;
        }

        private void FlushPendingPropertyReplay()
        {
            if (!_pendingPropertyReplay)
                return;
            _pendingPropertyReplay = false;

            var fx = _gizmoBoundFx ?? _fxGraph.Selected;
            if (fx == null || fx.IsGraphRoot)
                return;

            var particles = TryGetParticleSystem();
            if (particles == null)
                return;

            EnsurePreviewParticleTexturesImported(fx);
            fx.SyncGpuEmitters();
            fx.PlayOnce(particles);
            ArmPreviewPlaybackRedraw(new[] { fx });
            RequestPreviewRedraw();
        }

        /// <summary>
        /// Property edits (e.g. Particle Image) queue bindless imports — resolve them into
        /// the preview RT before replay so billboards sample the soft sprite, not dummy white.
        /// </summary>
        private void EnsurePreviewParticleTexturesImported(ParticleEffectInstance fx)
        {
            var preview = _preview?.Preview;
            var rt = preview?.RenderTarget;
            if (preview?.GameRenderer is not Vivid3D.Draw.GameRenderer gr || rt == null || !gr.EnableParticles)
                return;

            gr.WithRenderContext(rt, () =>
            {
                gr.PrepareToolPreviewParticleTextures(rt);
                uint fallback = ParticleTextureGpu.DefaultGpuIndex;
                ImportEmitterTextures(fx, fallback);
                rt.ProcessPendingTextureImports();
                if (rt.DescriptorDirty)
                    rt.UpdateDescriptors();
            });
        }

        private static void ImportEmitterTextures(ParticleEffectInstance fx, uint fallback)
        {
            foreach (var e in fx.Emitters)
            {
                if (e is QuadParticleEmitter quad)
                    quad.EnsureGpuTexture(fallback);
                else if (e is StreakParticleEmitter ribbon)
                    ribbon.EnsureGpuTexture(fallback);
            }

            // FxChildren only — EnumerateEffects() includes self and would recurse forever.
            foreach (var child in fx.FxChildren)
                ImportEmitterTextures(child, fallback);
        }

        private void ToggleGpuParticles()
        {
            try
            {
                var renderer = _preview?.Preview.GameRenderer;
                var legacy = Vivid3D.Draw.GameRendererRust.ResolveLegacy(renderer);
                var particles = legacy?.RasterManager?.ParticleSystem;
                if (particles == null) return;

                particles.Enabled = !particles.Enabled;
                if (_btnToggleParticles != null)
                    _btnToggleParticles.Text = particles.Enabled ? Loc.T("Particles: On") : Loc.T("Particles: Off");
            }
            catch { }
        }

        private void ToggleLightningDepthDebug()
        {
            try
            {
                var particles = TryGetParticleSystem();
                if (particles == null) return;
                particles.DebugLightningDepthWriteOpaque = !particles.DebugLightningDepthWriteOpaque;
                if (_btnLightningDepthDbg != null)
                    _btnLightningDepthDbg.Text = particles.DebugLightningDepthWriteOpaque ? Loc.T("LightningDepth: On") : Loc.T("LightningDepth: Off");
            }
            catch { }
        }

        private void SpawnTemplate(ParticleSystemManager particles, ParticleTemplate template, Vector3 worldPos)
        {
            if (particles == null || template == null) return;

            var fx = template.InstantiateEffect(worldPos);
            RefreshFxEmitterRegistration(particles);

            // New effects attach under the graph root (nest further via drag/drop in the FX scene graph).
            _fxGraph.AddEffect(fx, _fxGraph.Root);
            _fxGraph.Selected = fx;
            _fxSceneGraph?.NotifyStructureChanged();
            _fxSceneGraph?.Select(fx);
            BindGizmoToFx(fx);

            EnsurePreviewParticleTexturesImported(fx);
            // Drop / double-click should preview only the newly added effect.
            fx.PlayOnce(particles);
            ArmPreviewPlaybackRedraw(new[] { fx });
        }

        private void NewFxGraph()
        {
            var particles = TryGetParticleSystem();
            if (particles != null)
            {
                foreach (var fx in _fxGraph.EnumerateEffects().ToArray())
                    fx.Unregister(particles);
            }

            _fxGraph = new ParticleFxGraph("Untitled FX");
            _currentFxPath = null;
            if (_fxSceneGraph != null)
            {
                _fxSceneGraph.Graph = _fxGraph;
                _fxSceneGraph.NotifyStructureChanged();
            }
            BindGizmoToFx(null);
        }

        private void LoadFxGraph()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DParticleFX.Load",
                Title = Loc.T("Load Particle FX"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = ResolveFxDialogDirectory(),
                Filter = "*.particlefx.json;*.json",
                FilterDisplayName = Loc.T("Particle FX"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                try
                {
                    var loaded = ParticleFxDocumentSerializer.LoadFromFile(path);
                    if (loaded == null)
                    {
                        Console.WriteLine($"[S3DParticleFX] Failed to load FX: {path}");
                        return;
                    }

                    var particles = TryGetParticleSystem();
                    if (particles != null)
                    {
                        foreach (var fx in _fxGraph.EnumerateEffects().ToArray())
                            fx.Unregister(particles);
                    }

                    _fxGraph = loaded;
                    _currentFxPath = ResourceManager.NormalizePath(path);

                    if (particles != null)
                    {
                        foreach (var fx in _fxGraph.EnumerateEffects())
                            fx.Register(particles);
                    }

                    if (_fxSceneGraph != null)
                    {
                        _fxSceneGraph.Graph = _fxGraph;
                        _fxSceneGraph.NotifyStructureChanged();
                    }

                    var first = _fxGraph.EnumerateEffects().FirstOrDefault();
                    _fxGraph.Selected = first;
                    _fxSceneGraph?.Select(first);
                    BindGizmoToFx(first);
                    Console.WriteLine($"[S3DParticleFX] Loaded FX: {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[S3DParticleFX] Load error: {ex.Message}");
                }
            });
        }

        private void SaveFxGraph(bool saveAs)
        {
            void WriteFx(string path)
            {
                try
                {
                    // Keep document name in sync with file stem when still untitled.
                    string stem = Path.GetFileNameWithoutExtension(path);
                    if (stem.EndsWith(".particlefx", StringComparison.OrdinalIgnoreCase))
                        stem = Path.GetFileNameWithoutExtension(stem);
                    if (string.IsNullOrWhiteSpace(_fxGraph.Name)
                        || string.Equals(_fxGraph.Name, "Untitled FX", StringComparison.OrdinalIgnoreCase))
                    {
                        _fxGraph.Name = stem;
                        _fxGraph.Root.Name = stem;
                    }

                    ParticleFxDocumentSerializer.SaveToFile(path, _fxGraph);
                    _currentFxPath = ResourceManager.NormalizePath(path);
                    Console.WriteLine($"[S3DParticleFX] Saved FX: {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[S3DParticleFX] Save error: {ex.Message}");
                }
            }

            string? path = _currentFxPath;
            if (!saveAs && !string.IsNullOrWhiteSpace(path))
            {
                WriteFx(path);
                return;
            }

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DParticleFX.Save",
                Title = saveAs ? Loc.T("Save Particle FX As") : Loc.T("Save Particle FX"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = ResolveFxDialogDirectory(),
                InitialFileName = SuggestFxFileName(),
                Filter = "*.particlefx.json",
                FilterDisplayName = Loc.T("Particle FX"),
                SelectButtonText = Loc.T("Save")
            }, selected =>
            {
                if (!string.IsNullOrWhiteSpace(selected))
                    WriteFx(selected);
            });
        }

        private string ResolveFxDialogDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_currentFxPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(_currentFxPath));
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return dir;
            }
            return ParticleFxDocumentSerializer.ResolveDefaultDirectory();
        }

        private string SuggestFxFileName()
        {
            if (!string.IsNullOrWhiteSpace(_currentFxPath))
                return Path.GetFileName(_currentFxPath);

            string name = string.IsNullOrWhiteSpace(_fxGraph.Name) ? "UntitledFX" : _fxGraph.Name;
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            if (!name.EndsWith(".particlefx", StringComparison.OrdinalIgnoreCase))
                name += ".particlefx";
            return name + ".json";
        }

        private void PlayAll(ParticleSystemManager particles)
        {
            EnsurePlaybackHook();
            var targets = _fxGraph.EnumerateEffects().ToList();
            foreach (var fx in targets)
                EnsurePreviewParticleTexturesImported(fx);
            _fxGraph.Root.StartPlaybackRecursive(particles);
            ArmPreviewPlaybackRedraw(targets);
        }

        private void PlayAll()
        {
            var particles = TryGetParticleSystem();
            if (particles == null) return;
            PlayAll(particles);
        }

        private void PreviewSelectedFx(ParticleFxPlaybackMode playbackMode)
        {
            var particles = TryGetParticleSystem();
            if (particles == null) return;

            EnsurePlaybackHook();

            var selected = _gizmoBoundFx ?? _fxGraph.Selected;
            IEnumerable<ParticleEffectInstance> targets =
                selected != null && !selected.IsGraphRoot
                    ? new[] { selected }
                    : _fxGraph.EnumerateEffects();

            foreach (var fx in targets)
            {
                EnsurePreviewParticleTexturesImported(fx);
                fx.PlaybackMode = playbackMode;
                fx.PlayOnce(particles);
            }

            ArmPreviewPlaybackRedraw(targets);
        }

        private void RequestPreviewRedraw()
        {
            // Do not InvalidateRenderCache during playback — that clears the blit and marks
            // StructureDirty, which thrashes the preview RT and drops GPU emitter registration.
            _preview?.Preview.RequestContinuousRender();
        }

        private void ArmPreviewPlaybackRedraw(IEnumerable<ParticleEffectInstance> targets)
        {
            float maxDur = 0.75f;
            foreach (var fx in targets)
            {
                float est = fx.EstimatePlaybackCycleDuration();
                if (float.IsFinite(est))
                    maxDur = Math.Max(maxDur, est);
            }

            _previewRedrawUntil = Environment.TickCount64 / 1000.0 + maxDur + 0.35;
            _preview?.Preview.BeginContinuousPreview(_previewRedrawUntil);
        }

        private void StopAll()
        {
            _fxGraph.Root.StopRecursive();
            RequestPreviewRedraw();
        }

        private void EnsurePlaybackHook()
        {
            var particles = TryGetParticleSystem();
            if (particles == null)
                return;

            RefreshFxEmitterRegistration(particles);

            if (_playbackHooked && ReferenceEquals(_playbackHookedParticles, particles))
                return;

            _playbackHookedParticles = particles;
            _playbackHooked = true;
        }

        private void ReleasePlaybackHook()
        {
            _playbackHookedParticles = null;
            _playbackHooked = false;
            _registeredParticles = null;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            UpdateToolbarHighlights();
            EnsurePlaybackHook();

            // Keep preview graph as the active gizmo host while this state is open.
            // Do not hide gizmos when the mouse is over Properties — that cleared GizmoRoots
            // every frame and made Translate/Rotate look broken while authoring.
            if (_preview?.Preview != null)
            {
                if (_gizmosHiddenForProperties)
                    SetGizmosHiddenForProperties(false);
                EditorGlobals.CurrentGraph = _preview.Preview.Graph;
                var previewGraph = _preview.Preview.Graph;
                Vivid3D.Draw.VulkanRasterManager.GetGizmoRoots = () => previewGraph.GizmoRoots;
            }

            RefreshFxWorld();
            if (!ReferenceEquals(_gizmoBoundFx, _fxGraph.Selected))
                BindGizmoToFx(_fxGraph.Selected);
            else if (_gizmoBoundFx != null && EditorGlobals.CurrentGizmo?.IsDragging == true)
                SyncSelectedFxFromGizmo();
            else if (_gizmoBoundFx != null
                     && !_gizmosHiddenForProperties
                     && _preview?.Preview.EnableEditorGizmos == true
                     && (EditorGlobals.CurrentGizmo == null
                         || !ReferenceEquals(EditorGlobals.SelectedNode, _gizmoBoundFx)))
            {
                // Selection present but gizmo missing (mode change while hidden, etc.).
                _preview.Preview.SyncEditorGizmos();
            }

            FlushPendingPropertyReplay();

            if (_playbackHookedParticles != null)
            {
                float dt = Math.Min((float)args.Time, 0.1f);
                if (dt > 0f)
                    _fxGraph.Root.TickPlaybackRecursive(dt, _playbackHookedParticles);
            }

            // Keep a short continuous window while anything is playing so sim never
            // falls back to the idle throttle if LockDisplayRate is cleared.
            double nowSec = Environment.TickCount64 / 1000.0;
            if (_fxGraph.EnumerateEffects().Any(fx => fx.IsPlaying))
                _preview?.Preview.BeginContinuousPreview(nowSec + 0.5);
            else if (nowSec < _previewRedrawUntil)
                _preview?.Preview.BeginContinuousPreview(_previewRedrawUntil);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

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

            float chromeBottom = UI.LayoutDefaultTopChrome(e.Width, 24f, 36f);
            if (_dockManager != null)
            {
                _dockManager.Position = new Vector2(0, chromeBottom);
                _dockManager.Size = new Vector2(e.Width, Math.Max(0f, e.Height - chromeBottom));
                _dockManager.RecalculateLayout();
            }
        }

        public override void DestroyState()
        {
            try
            {
                _gizmosHiddenForProperties = false;
                if (_preview?.Preview != null)
                    _preview.Preview.EnableEditorGizmos = true;

                EditorGlobals.CurrentGizmo?.CancelDrag();
                if (_preview?.Preview != null)
                {
                    if (EditorGlobals.CurrentGizmo?.RootNode != null)
                        _preview.Preview.Graph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                    _preview.Preview.Graph.GizmoRoots.Clear();
                }
                EditorGlobals.CurrentGizmo = null;
                EditorGlobals.CurrentGraph = _prevEditorGraph;
                EditorGlobals.SelectedNode = _prevSelectedNode;
                EditorGlobals.PropertyTargetPinned = false;
                EditorGlobals.PropertyTarget = null;
                IProperties.GlobalProperties = null;
                ParticleFxPropertyBuilder.AfterPropertyChanged = null;
                _preview?.Preview.BeforePreviewRender = null;
                Vivid3D.Draw.VulkanRasterManager.GetGizmoRoots = _prevGetGizmoRoots;

                var renderer = _preview?.Preview.GameRenderer;
                var legacy = Vivid3D.Draw.GameRendererRust.ResolveLegacy(renderer);
                var particles = legacy?.RasterManager?.ParticleSystem;
                if (particles != null)
                {
                    foreach (var fx in _fxGraph.EnumerateEffects().ToArray())
                        fx.Unregister(particles);
                }
                ReleasePlaybackHook();
            }
            catch { }

            _preview?.Preview.Dispose();

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
                UI.Dock = null;

            _dockManager?.Dispose();
            _dockManager = null;

            UI.MainMenu = null;
            UI.ToolBar = null;

            base.DestroyState();
        }
    }
}
