using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.IO;
using VirtualEditor;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Base window for the Cinematic Editor tool.
    /// Supports both 2D (images/music) and In-Game (maps/sprites) cinematic creation.
    /// </summary>
    public class ICinematicEditor : IWindow
    {
        private ICinematicEditorMainMenu _menu;
        private IToolBar _toolbar;
        private ISplitter _splitter;
        private IScrollContainer _view;
        private CineTrackList _trackList;
        private ICinematicTimeline _timeline;
        private bool _appliedInitialTrackSplit;
        private const float DefaultTrackPaneWidth = 300f;
        private TextButton _playButton;
        private TextButton _editModeButton;
        private TextButton _previewCameraButton;
        private TextButton _skippableButton;
        private NumberInput _lengthInput;
        /// <summary>
        /// Editor-only: when true, timeline scrubbing moves the playhead without applying tracks.
        /// Not saved to .cine files.
        /// </summary>
        private bool _editMode = true;
        /// <summary>
        /// Editor-only: when true, scrubbing (and play) snaps the SceneView editor camera to the
        /// first cinematic 3D camera track so you can preview framing without Play mode.
        /// </summary>
        private bool _previewCamera;
        private Vector3 _savedEditorCamPos;
        private Matrix4 _savedEditorCamRot;
        private float _savedEditorCamPitch;
        private float _savedEditorCamYaw;
        private bool _hasSavedEditorCam;
        
        public GameCine? CurrentCine { get; private set; }
        public GameCamera? TargetCamera { get; set; }

        /// <summary>True while scrubbing should not drive scene/audio/time tracks.</summary>
        public bool EditMode
        {
            get => _editMode;
            set
            {
                if (_editMode == value) return;
                _editMode = value;
                SyncEditModeButton();
                if (!_editMode && CurrentCine != null)
                {
                    CurrentCine.Seek(CurrentCine.CurrentTime, BuildPlaybackContext(), applyTracks: true);
                    if (_previewCamera)
                        PreviewCinematicCamera(CurrentCine.CurrentTime);
                }
            }
        }

        /// <summary>
        /// When on, scrubbing moves the editor camera to the first enabled 3D node track that owns a camera.
        /// </summary>
        public bool PreviewCamera
        {
            get => _previewCamera;
            set
            {
                if (_previewCamera == value) return;
                if (value)
                {
                    StashEditorCamera();
                    _previewCamera = true;
                    EditorGlobals.CinematicPreviewCameraActive = true;
                    SyncPreviewCameraButton();
                    if (CurrentCine != null)
                        PreviewCinematicCamera(CurrentCine.CurrentTime);
                }
                else
                {
                    _previewCamera = false;
                    EditorGlobals.CinematicPreviewCameraActive = false;
                    GameManager.AudioListenerCameraOverride = null;
                    SyncPreviewCameraButton();
                    RestoreEditorCamera();
                }
            }
        }

        public ICinematicEditor()
        {
            Title = "Cinematic Editor";
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f); // Dark theme
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            Size = new Vector2(900, 500);
            EnableScrollbar = false;

            // 1. Setup Menu
            _menu = new ICinematicEditorMainMenu();
            _menu.OnNew = NewCinematic;
            _menu.OnSave = SaveCinematic;
            _menu.OnLoad = LoadCinematic;
            _menu.OnAddSpriteTrack = () => AddTrack(new CineSpriteTrack());
            _menu.OnAddAudioTrack = () => AddTrack(new CineAudioTrack());
            _menu.OnAddCameraTrack = () => AddTrack(new CineCameraTrack());
            _menu.OnAddPostProcessTrack = () => AddTrack(new CinePostProcessTrack());
            _menu.OnAddScriptTrack = () => AddTrack(new CineScriptTrack { Name = "New Script Track" });
            _menu.OnAddNarrationTrack = () => AddTrack(new CineNarrationTrack { Name = "New Narration Track" });
            _menu.OnAdd3DNodeTrack = () => AddTrack(new Cine3DNodeTrack());
            _menu.OnAddParticleTrack = () => AddTrack(new CineParticleTrack());
            _menu.OnAdd3DSoundTrack = () => AddTrack(new Cine3DSoundTrack());
            _menu.OnAddSkeletalAnimTrack = () => AddTrack(new CineSkeletalAnimTrack());
            _menu.OnAddGameEventTrack = () => AddTrack(new CineGameEventTrack { Name = "New Game Event Track" });
            _menu.OnAddTimeTrack = () => AddTrack(new CineTimeTrack { Name = "New Time Track" });
            MainMenu = _menu;

            // 2. Setup Toolbar
            _toolbar = new IToolBar();
            
            _playButton = new TextButton { Text = "Play", Size = new Vector2(60, 24), ShowBody = true };
            _playButton.OnClick = TogglePlayback;
            _toolbar.AddTool(_playButton);
            
            var stopButton = new TextButton { Text = "Stop", Size = new Vector2(60, 24), ShowBody = true };
            stopButton.OnClick = StopPlayback;
            _toolbar.AddTool(stopButton);

            _toolbar.AddSeparator(12);

            _editModeButton = new TextButton
            {
                Text = "Edit Mode: On",
                Size = new Vector2(115, 24),
                ShowBody = true,
                Tooltip = "When on, scrubbing only moves the playhead — tracks do not update the scene."
            };
            _editModeButton.OnClick = () => EditMode = !EditMode;
            _toolbar.AddTool(_editModeButton);
            SyncEditModeButton();

            _previewCameraButton = new TextButton
            {
                Text = "Preview Camera: Off",
                Size = new Vector2(150, 24),
                ShowBody = true,
                Tooltip = "When on, scrubbing moves the SceneView editor camera to the first cinematic camera track."
            };
            _previewCameraButton.OnClick = () => PreviewCamera = !PreviewCamera;
            _toolbar.AddTool(_previewCameraButton);
            SyncPreviewCameraButton();

            _toolbar.AddSeparator(12);

            _skippableButton = new TextButton
            {
                Text = "Skippable: Off",
                Size = new Vector2(120, 24),
                ShowBody = true,
                Tooltip = "When on, Left Click or Space during play jumps to the end of the cinematic (saved in .cine)."
            };
            _skippableButton.OnClick = () =>
            {
                if (CurrentCine == null) return;
                CurrentCine.CanBeSkipped = !CurrentCine.CanBeSkipped;
                SyncSkippableButton();
            };
            _toolbar.AddTool(_skippableButton);
            SyncSkippableButton();
            
            _toolbar.AddSeparator(20);
            
            _toolbar.AddTool(new TextLabel { Text = "Length:", Size = new Vector2(50, 24), TextScale = 0.8f });
            _lengthInput = new NumberInput { Size = new Vector2(60, 24), Text = "30.0", Min = 0.1f, Max = 3600f };
            _lengthInput.OnTextChanged = (val) => 
            {
                if (CurrentCine != null && float.TryParse(val, out float duration))
                {
                    CurrentCine.Duration = duration;
                    CurrentCine.AutoDuration = false; // Manual override
                }
            };
            _toolbar.AddTool(_lengthInput);
            
            var tdRotateBtn = new TextButton { Text = "3D", Size = new Vector2(40, 24), ShowBody = true };
            tdRotateBtn.OnClick = () => {
                if (this.TDRotation.Y == 0) this.TDRotation = new Vector3(0, 30, 0);
                else this.TDRotation = Vector3.Zero;
            };
            _toolbar.AddTool(tdRotateBtn);
            
            ToolBar = _toolbar; // Use IWindow property for automatic layout

            _splitter = new ISplitter();
            _splitter.Orientation = SplitterOrientation.Horizontal;
            _splitter.KeepSplitPointFixed = true;
            _splitter.Size = new Vector2(Size.X - 2, 400); // Set size first to establish stable ratio
            _splitter.SplitPoint = 300; // Set SplitPoint second override any early scaling
            
            _view = new IScrollContainer();
            _view.Content = _splitter;
            AddChild(_view); // Automatically goes to _contentRoot

            // 3a. Tracks Pane (Left)
            _trackList = new CineTrackList(this) { StretchWidth = true, AutoSizeChildren = false, Interval = 0 };
            _trackList.BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 1.0f); // Dark background for tracks
            _trackList.Padding = new Vector4(0, 30, 0, 0); // Align with timeline's TimeGuideHeight (30px)
            _splitter.Control1 = _trackList;

            // 3b. Timeline Pane (Right)
            _timeline = new ICinematicTimeline();
            _timeline.OnRebuildRequested = RefreshTracks;
            _splitter.Control2 = _timeline;

            _timeline.OnRecordRequest = (track, time) => 
            {
                var map = GameManager.CurrentMap;
                var camera = TargetCamera ?? GameManager.Camera;

                if (map != null && track is CineSpriteTrack spriteTrack)
                {
                    var sprite = map.FindObject<GameSprite>(spriteTrack.SpriteName);
                    if (sprite != null)
                    {
                        spriteTrack.RecordKeyframe(time, sprite, threshold: 3.0f / _timeline.ZoomScale);
                        Console.WriteLine($"[ICinematicEditor] Context Menu Recorded keyframe for {spriteTrack.SpriteName} at {time}s.");
                    }
                }
                else if (track is CineCameraTrack cameraTrack)
                {
                    if (camera != null)
                    {
                        cameraTrack.RecordKeyframe(time, camera, 3.0f / _timeline.ZoomScale);
                        Console.WriteLine($"[ICinematicEditor] Context Menu Recorded camera at {time}s.");
                    }
                }
                else if (track is Cine3DNodeTrack nodeTrack)
                {
                    var node = ResolveGraphNode(nodeTrack.NodeName);
                    if (node != null)
                    {
                        nodeTrack.RecordKeyframe(time, node, 3.0f / _timeline.ZoomScale, GetRecordViewportCamera());
                        Console.WriteLine($"[ICinematicEditor] Context Menu Recorded 3D node '{nodeTrack.NodeName}' at {time}s.");
                    }
                }
                else if (track is CinePostProcessTrack ppTrack)
                {
                    if (map != null && map.PostProcesses != null)
                    {
                        ppTrack.RecordKeyframe(time, map.PostProcesses, 3.0f / _timeline.ZoomScale);
                        Console.WriteLine($"[ICinematicEditor] Context Menu Recorded post-processing at {time}s.");
                    }
                }
                else if (track is CineGameEventTrack gameEventTrack)
                {
                    gameEventTrack.AddKeyframe(time, "", replaceThreshold: 3.0f / _timeline.ZoomScale);
                }
                else if (track is CineParticleTrack particleTrack)
                {
                    particleTrack.RecordParamKeyframes(Math.Max(0f, time), 3.0f / _timeline.ZoomScale);
                    Console.WriteLine($"[ICinematicEditor] Recorded Particle FX params at {time}s.");
                    _timeline.RequestRebuild();
                }
                else if (track is Cine3DSoundTrack soundTrack)
                {
                    var sound = ResolveSoundNode(soundTrack);
                    if (sound != null)
                    {
                        soundTrack.RecordKeyframe(Math.Max(0f, time), sound, 3.0f / _timeline.ZoomScale);
                        Console.WriteLine($"[ICinematicEditor] Recorded 3D sound '{soundTrack.NodeName}' at {time}s.");
                        _timeline.RequestRebuild();
                    }
                    else
                    {
                        Console.WriteLine($"[ICinematicEditor] Warning: SoundNode '{soundTrack.NodeName}' not found for recording.");
                    }
                }
                else if (track is CineSkeletalAnimTrack skeletalTrack)
                {
                    // Placeholder empty clip block — drop an FBX onto the track to fill path/duration.
                    float t = Math.Max(0f, time);
                    skeletalTrack.Keyframes.Add(new CineSkeletalAnimKeyframe(t, "", "", 1f, AnimationPlaybackMode.Once));
                    skeletalTrack.SortKeyframes();
                    Console.WriteLine($"[ICinematicEditor] Added skeletal anim keyframe at {t}s (drop FBX to assign clip).");
                    _timeline.RequestRebuild();
                }
                else if (track is CineEventTrack eventTrack)
                {
                    eventTrack.AddKeyframe(time, "", replaceThreshold: 3.0f / _timeline.ZoomScale);
                }
            };

            _timeline.OnAnimRecordRequest = (track, time) =>
            {
                if (track is CineSpriteTrack spriteTrack)
                {
                    OpenAnimationSelector(spriteTrack, time);
                }
            };

            _timeline.OnScriptRecordRequest = (track, time) =>
            {
                OpenScriptMethodSelector(track, time);
            };

            _timeline.OnSeek = (time) =>
            {
                if (CurrentCine != null)
                {
                    CurrentCine.Seek(time, BuildPlaybackContext(), applyTracks: !_editMode);
                    if (_previewCamera)
                        PreviewCinematicCamera(time);
                }
            };

            _timeline.OnKeyframeSelected = (key) => 
            {
                // S3DEditor Properties panel binds to EditorGlobals.PropertyTarget.
                if (key is CineAudioTrack or CineTrackBase)
                {
                    EditorGlobals.SelectedNode = null;
                    EditorGlobals.SelectedObject = null;
                    EditorGlobals.PropertyTarget = key;
                    EditorGlobals.PropertyTargetPinned = true;
                }
                else if (key is GameObject kfGo)
                {
                    EditorGlobals.SelectedNode = null;
                    EditorGlobals.SelectedObject = kfGo;
                    EditorGlobals.PropertyTarget = kfGo;
                    EditorGlobals.PropertyTargetPinned = true;
                }

                if (OwnerUI != null)
                {
                    // Map editor / floating IPropertiesEditor path
                    var propEditor = OwnerUI.Roots.Find(r => r is IPropertiesEditor) as IPropertiesEditor;
                    if (propEditor == null) propEditor = OwnerUI.EditorRoots.Find(r => r is IPropertiesEditor) as IPropertiesEditor;
                    
                    if (propEditor != null)
                    {
                        propEditor.TargetObject = key;
                    }
                }
            };

            // Initialize with a blank cinematic
            NewCinematic();
        }

        private void OpenAnimationSelector(CineSpriteTrack track, float time)
        {
            var map = GameManager.CurrentMap;
            if (map == null) return;

            var sprite = map.FindObject<GameSprite>(track.SpriteName);
            if (sprite == null)
            {
                IMessageBox.Show(OwnerUI, "Error", $"Sprite '{track.SpriteName}' not found in current map.");
                return;
            }

            var selector = new IAnimationSelector(sprite)
            {
                Position = GetAbsolutePosition() + Size * 0.5f - new Vector2(120, 150)
            };
            selector.OnAnimationSelected = (animName) =>
            {
                sprite.PlayAnim(animName); // Apply to live object
                track.RecordKeyframe(time, sprite, threshold: 3.0f / _timeline.ZoomScale);
                Console.WriteLine($"[ICinematicEditor] Recorded animation '{animName}' and full pose for {track.SpriteName} at {time}s.");
            };
            OwnerUI?.AddEditorControl(selector);
        }

        private void OpenScriptMethodSelector(CineScriptTrack track, float time)
        {
            var type = Virtual3D.Scripting.ScriptManager.Instance.GetScriptType(track.ScriptClassName);
            if (type == null)
            {
                string errMsg = $"Could not find script class '{track.ScriptClassName}'. Is it compiled?";
                if (!string.IsNullOrEmpty(Virtual3D.Scripting.ScriptManager.Instance.LastCompilationError))
                {
                    errMsg += "\n\nCompilation Errors:\n" + Virtual3D.Scripting.ScriptManager.Instance.LastCompilationError;
                }
                IMessageBox.Show(OwnerUI, "Script Error", errMsg);
                return;
            }

            var menu = new IVerticalMenu();
            var methods = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
            
            if (methods.Length == 0)
            {
                menu.AddItem(new IMenuItem("No public methods found.", () => {}));
            }
            else
            {
                foreach (var m in methods)
                {
                    // Exclude properties and special generated methods
                    if (m.IsSpecialName) continue;

                    string methodName = m.Name;
                    menu.AddItem(new IMenuItem(methodName, () => {
                        track.AddKeyframe(time, methodName, 3.0f / _timeline.ZoomScale);
                        Console.WriteLine($"[ICinematicEditor] Recorded method '{methodName}' on '{track.ScriptClassName}' at {time}s.");
                    }));
                }
            }

            if (OwnerUI != null && !OwnerUI.Roots.Contains(menu)) OwnerUI.AddControl(menu);
            menu.Open(Virtual3D.Input.GameInput.MousePosition);
            menu.Focus();
        }

        public void NewCinematic()
        {
            SetCinematic(new GameCine 
            { 
                Name = "New Cinematic", 
                Duration = 30.0f, 
                AutoDuration = false // Default to manual duration so the user sees their 30s
            });
        }

        public void SetCinematic(GameCine cine)
        {
            CurrentCine = cine;
            _timeline.Cinematic = cine;
            
            // UI Sync
            if (CurrentCine != null)
            {
                CurrentCine.OnCompleted = () => { if (_playButton != null) _playButton.Text = "Play"; };
                if (_lengthInput != null) _lengthInput.Text = CurrentCine.Duration.ToString("0.###");
                SyncSkippableButton();
            }
            
            RefreshTracks();
        }

        private void TogglePlayback()
        {
            if (CurrentCine == null) return;
            
            if (CurrentCine.State == CinePlaybackState.Playing)
            {
                CurrentCine.Pause();
            }
            else
            {
                // Context must be set before Play so OnPlaybackStart can stash/activate cameras.
                CurrentCine.PlaybackContext = BuildPlaybackContext();
                CurrentCine.Play();
            }
            
            _playButton.Text = CurrentCine.State == CinePlaybackState.Playing ? "Pause" : "Play";
        }

        public void StopPlayback()
        {
            if (CurrentCine == null) return;
            CurrentCine.PlaybackContext = BuildPlaybackContext();
            CurrentCine.Stop();
            CurrentCine.Seek(0, CurrentCine.PlaybackContext, applyTracks: !_editMode);
            if (_previewCamera)
                PreviewCinematicCamera(0f);
            _playButton.Text = "Play";
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            if (CurrentCine != null)
            {
                var context = BuildPlaybackContext();
                CurrentCine.PlaybackContext = context;

                // Preview skip (same keys as in-game PlayCinematic).
                if (CurrentCine.CanBeSkipped
                    && CurrentCine.State == CinePlaybackState.Playing
                    && GameCine.WantsSkipInput())
                {
                    CurrentCine.SkipToEnd();
                    if (_playButton != null) _playButton.Text = "Play";
                }
                
                // Track update for scrubbing/preview (dt=0 if paused)
                float dt = (CurrentCine.State == CinePlaybackState.Playing)
                    ? GameManager.ScaledDeltaTime((float)args.Time)
                    : 0f;
                if (CurrentCine.State == CinePlaybackState.Playing)
                {
                    GameManager.ActiveCinematicContext = context;
                    GameManager.ActiveCinematic = CurrentCine;
                }
                else if (ReferenceEquals(GameManager.ActiveCinematic, CurrentCine))
                {
                    GameManager.ActiveCinematic = null;
                    GameManager.ActiveCinematicContext = null;
                }
                
                CurrentCine.Update(dt, context);

                if (_previewCamera && CurrentCine.State == CinePlaybackState.Playing)
                    PreviewCinematicCamera(CurrentCine.CurrentTime);
            }
            else if (GameManager.ActiveCinematic != null &&
                     !GameCine.IsAnyPlaying)
            {
                // Editor closed / no cine selected — clear only if nothing else is playing.
                GameManager.ActiveCinematic = null;
                GameManager.ActiveCinematicContext = null;
            }
        }

        private void SyncEditModeButton()
        {
            if (_editModeButton == null) return;
            _editModeButton.Text = _editMode ? "Edit Mode: On" : "Edit Mode: Off";
        }

        private void SyncPreviewCameraButton()
        {
            if (_previewCameraButton == null) return;
            _previewCameraButton.Text = _previewCamera ? "Preview Camera: On" : "Preview Camera: Off";
        }

        private void SyncSkippableButton()
        {
            if (_skippableButton == null) return;
            bool on = CurrentCine?.CanBeSkipped == true;
            _skippableButton.Text = on ? "Skippable: On" : "Skippable: Off";
        }

        private void StashEditorCamera()
        {
            var editorNode = EditorGlobals.EditorCamera?.Owner;
            if (editorNode == null)
            {
                _hasSavedEditorCam = false;
                return;
            }

            _savedEditorCamPos = editorNode.LocalPosition;
            _savedEditorCamRot = editorNode.LocalRotation;
            _savedEditorCamPitch = EditorGlobals.EditorCameraPitch;
            _savedEditorCamYaw = EditorGlobals.EditorCameraYaw;
            _hasSavedEditorCam = true;
        }

        private void RestoreEditorCamera()
        {
            if (!_hasSavedEditorCam) return;
            var editorNode = EditorGlobals.EditorCamera?.Owner;
            if (editorNode == null) return;

            editorNode.LocalPosition = _savedEditorCamPos;
            editorNode.LocalRotation = _savedEditorCamRot;
            EditorGlobals.EditorCameraPitch = _savedEditorCamPitch;
            EditorGlobals.EditorCameraYaw = _savedEditorCamYaw;
            editorNode.UpdateWorldTransform(Matrix4.Identity);
            _hasSavedEditorCam = false;
        }

        /// <summary>
        /// Snaps the SceneView editor camera to the first enabled 3D node track that owns a
        /// <see cref="CameraComponent"/> (prefers tracks with <c>ActivateCamera</c>).
        /// Also drives the 3D audio listener from that visible editor camera so distance
        /// attenuation matches what you see (preview does not rely on the track/main camera node).
        /// </summary>
        private void PreviewCinematicCamera(float time)
        {
            if (CurrentCine == null) return;

            var editorNode = EditorGlobals.EditorCamera?.Owner
                ?? GlobalWindows.SceneView?.EditorCameraNode;
            if (editorNode == null)
            {
                SyncAudioListenerToVisiblePreviewCamera();
                return;
            }

            Cine3DNodeTrack? chosen = null;
            GraphNode? chosenNode = null;
            CameraComponent? chosenCam = null;

            foreach (var track in CurrentCine.Tracks)
            {
                if (track is not Cine3DNodeTrack nodeTrack || !track.IsEnabled || track.IsMuted)
                    continue;
                if (nodeTrack.KeyframeCount == 0)
                    continue;

                var node = ResolveGraphNode(nodeTrack.NodeName);
                var cam = Cine3DNodeTrack.FindCameraOnNode(node);
                if (cam == null) continue;

                if (chosen == null || nodeTrack.ActivateCamera)
                {
                    chosen = nodeTrack;
                    chosenNode = node;
                    chosenCam = cam;
                    if (nodeTrack.ActivateCamera)
                        break;
                }
            }

            if (chosen == null || chosenNode == null || chosenCam?.Owner == null)
            {
                SyncAudioListenerToVisiblePreviewCamera();
                return;
            }

            // Edit Mode: evaluate the camera track only (don't leave the scene node permanently moved).
            // Edit Mode off: Seek already applied tracks — follow the live camera node.
            if (_editMode)
            {
                var saved = Cine3DNodePose.FromNode(chosenNode);
                chosen.Evaluate(time).ApplyTo(chosenNode);
                EditorNodeCommands.SnapEditorCameraToNode(editorNode, chosenCam.Owner);
                saved.ApplyTo(chosenNode);
            }
            else
            {
                EditorNodeCommands.SnapEditorCameraToNode(editorNode, chosenCam.Owner);
            }

            if (EditorGlobals.EditorCamera != null)
                EditorGlobals.EditorCamera.FieldOfView = chosenCam.FieldOfView;

            SyncAudioListenerToVisiblePreviewCamera();
        }

        /// <summary>
        /// Preview Camera moves the SceneView editor camera — use that for 3D sound distance,
        /// not the cine track / ActivateCamera node (which may stay put or be a different cam).
        /// </summary>
        private void SyncAudioListenerToVisiblePreviewCamera()
        {
            if (!_previewCamera)
            {
                EditorGlobals.CinematicPreviewCameraActive = false;
                GameManager.AudioListenerCameraOverride = null;
                return;
            }

            EditorGlobals.CinematicPreviewCameraActive = true;
            var listenerCam = EditorGlobals.EditorCamera
                ?? GlobalWindows.SceneView?.EditorCamera;
            GameManager.AudioListenerCameraOverride = listenerCam;
            if (listenerCam != null)
            {
                Virtual3D.Audio.GameAudio.UpdateListenerFromCamera(listenerCam);
                Virtual3D.Audio.SpatialAudio.RefreshAll();
            }
        }

        private CinePlaybackContext BuildPlaybackContext()
        {
            var context = new CinePlaybackContext(
                GameManager.CurrentMap,
                TargetCamera ?? GameManager.Camera,
                EditorGlobals.CurrentGraph);

            // Preserve in-flight camera stash across per-frame context rebuilds.
            if (CurrentCine?.PlaybackContext is CinePlaybackContext prev)
            {
                context.SavedActiveCamera3D = prev.SavedActiveCamera3D;
                context.Camera3DStashed = prev.Camera3DStashed;
                context.ActiveCamera3DOverride = prev.ActiveCamera3DOverride;
            }

            context.GetHostActiveCamera3D = () => EditorGlobals.ActiveGameCamera;

            context.SetHostActiveCamera3D = cam =>
            {
                // Restores FPS / play camera when cine ends (null → clear override back to editor cam).
                EditorGlobals.ActiveGameCamera = cam;
            };

            return context;
        }

        private static GraphNode? ResolveGraphNode(string nodeName)
        {
            if (string.IsNullOrEmpty(nodeName))
                return null;
            return CurrentScene.FindNodeByName(nodeName)
                ?? FindInGraph(EditorGlobals.CurrentGraph, nodeName);
        }

        private static SoundNode? ResolveSoundNode(Cine3DSoundTrack track)
        {
            if (!string.IsNullOrWhiteSpace(track.NodeStableId) && EditorGlobals.CurrentGraph != null)
            {
                foreach (var root in EditorGlobals.CurrentGraph.Roots)
                {
                    var found = FindSoundByStableId(root, track.NodeStableId);
                    if (found != null) return found;
                }
            }

            if (!string.IsNullOrWhiteSpace(track.NodeName))
            {
                if (CurrentScene.FindNodeByName(track.NodeName) is SoundNode byScene)
                    return byScene;
                if (FindInGraph(EditorGlobals.CurrentGraph, track.NodeName) is SoundNode byGraph)
                    return byGraph;
            }

            return null;
        }

        private static SoundNode? FindSoundByStableId(GraphNode node, string stableId)
        {
            if (node is SoundNode sound &&
                string.Equals(sound.StableId, stableId, StringComparison.Ordinal))
                return sound;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindSoundByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Camera used when recording 3D camera tracks: editor view while editing,
        /// active game camera while SceneView is playing.
        /// </summary>
        private static CameraComponent? GetRecordViewportCamera()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing && EditorGlobals.ActiveGameCamera != null)
                return EditorGlobals.ActiveGameCamera;
            return EditorGlobals.EditorCamera;
        }

        private static GraphNode? FindInGraph(GameGraph? graph, string name)
        {
            if (graph == null) return null;
            foreach (var root in graph.Roots)
            {
                var found = FindNodeRecursive(root, name);
                if (found != null) return found;
            }
            return null;
        }

        private static GraphNode? FindNodeRecursive(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindNodeRecursive(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        public void AddTrack(CineTrackBase track)
        {
            CurrentCine?.AddTrack(track);
            RefreshTracks();
        }

        public void SaveCinematic()
        {
            if (OwnerUI == null) return;

            string cinesDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Virtual3D.Core.ProjectInfo.CurrentProjectPath, "Assets/Cines")).Replace('/', '\\');
            if (!System.IO.Directory.Exists(cinesDir)) System.IO.Directory.CreateDirectory(cinesDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ICinematicEditor.Save",
                Title = "Save Cinematic",
                Mode = FileBrowserMode.Save,
                InitialDirectory = cinesDir,
                InitialFileName = CurrentCine?.Name + ".cine",
                Filter = "*.cine",
                FilterDisplayName = "Cinematic Files",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                CurrentCine.Save(path);
                EventPrecache.InvalidateCinematic(path);
                Console.WriteLine($"[ICinematicEditor] Saved cinematic to: {path}");
            });
        }

        public void LoadCinematic()
        {
            if (OwnerUI == null) return;

            string currentProject = Virtual3D.Core.ProjectInfo.CurrentProjectPath;
            string cinesDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(currentProject, "Assets/Cines")).Replace('/', '\\');
            if (!System.IO.Directory.Exists(cinesDir)) System.IO.Directory.CreateDirectory(cinesDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ICinematicEditor.Load",
                Title = "Load Cinematic",
                Mode = FileBrowserMode.Open,
                InitialDirectory = cinesDir,
                Filter = "*.cine",
                FilterDisplayName = "Cinematic Files",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                var loadedCine = ResourceManager.LoadCinematic(path);
                if (loadedCine == null)
                {
                    IMessageBox.Show(OwnerUI, "Load Failure",
                        $"Failed to load cinematic:\n{path}\n\nSee the console for details.");
                    return;
                }

                // Validation: Use CurrentMap for resolution
                var map = GameManager.CurrentMap;
                if (map != null)
                {
                    var validation = loadedCine.ValidateObjects(map);
                    if (!validation.isValid)
                    {
                        string msg = $"Unable to find cinematic linked object: '{validation.missingObject}'.\n\nPlease ensure the required sprites are present in the current map.";
                        IMessageBox.Show(OwnerUI, "Load Failure", msg);
                        return;
                    }
                }

                SetCinematic(loadedCine);
                Console.WriteLine($"[ICinematicEditor] Loaded cinematic: {path}");
            });
        }

        private void RefreshTracks()
        {
            _trackList.ClearChildren();
            if (CurrentCine != null)
            {
                foreach (var track in CurrentCine.Tracks)
                {
                    var node = new ICineTrackNode(track);
                    
                    if (track is CineSpriteTrack spriteTrack)
                    {
                        node.OnRecord = () => 
                        {
                            var map = GameManager.CurrentMap;
                            if (map != null && CurrentCine != null)
                            {
                                var sprite = map.FindObject<GameSprite>(spriteTrack.SpriteName);
                                if (sprite != null)
                                {
                                    float threshold = 3.0f / _timeline.ZoomScale;
                                    spriteTrack.RecordKeyframe(CurrentCine.CurrentTime, sprite, threshold: threshold);
                                    Console.WriteLine($"[ICinematicEditor] Recorded keyframe for {spriteTrack.SpriteName} at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                                }
                                else
                                {
                                    Console.WriteLine($"[ICinematicEditor] Warning: Sprite '{spriteTrack.SpriteName}' not found in map for recording.");
                                }
                            }
                        };
                        node.OnAnimRecord = () =>
                        {
                            if (CurrentCine != null)
                            {
                                OpenAnimationSelector(spriteTrack, CurrentCine.CurrentTime);
                            }
                        };
                    }
                    else if (track is CineCameraTrack cameraTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine != null)
                            {
                                var camera = TargetCamera ?? GameManager.Camera;
                                if (camera != null)
                                {
                                    float threshold = 3.0f / _timeline.ZoomScale;
                                    cameraTrack.RecordKeyframe(CurrentCine.CurrentTime, camera, threshold: threshold);
                                    Console.WriteLine($"[ICinematicEditor] Recorded camera keyframe at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                                }
                            }
                        };
                    }
                    else if (track is Cine3DNodeTrack node3dTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine == null) return;
                            var graphNode = ResolveGraphNode(node3dTrack.NodeName);
                            if (graphNode != null)
                            {
                                float threshold = 3.0f / _timeline.ZoomScale;
                                node3dTrack.RecordKeyframe(
                                    CurrentCine.CurrentTime,
                                    graphNode,
                                    threshold: threshold,
                                    viewportCamera: GetRecordViewportCamera());
                                Console.WriteLine($"[ICinematicEditor] Recorded 3D node '{node3dTrack.NodeName}' at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                            }
                            else
                            {
                                Console.WriteLine($"[ICinematicEditor] Warning: 3D node '{node3dTrack.NodeName}' not found in scene for recording.");
                            }
                        };
                    }
                    else if (track is CineParticleTrack particleTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine == null) return;
                            float threshold = 3.0f / _timeline.ZoomScale;
                            particleTrack.RecordParamKeyframes(CurrentCine.CurrentTime, threshold);
                            Console.WriteLine($"[ICinematicEditor] Recorded Particle FX params at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                            _timeline.RequestRebuild();
                        };
                    }
                    else if (track is Cine3DSoundTrack soundTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine == null) return;
                            var sound = ResolveSoundNode(soundTrack);
                            if (sound != null)
                            {
                                float threshold = 3.0f / _timeline.ZoomScale;
                                soundTrack.RecordKeyframe(CurrentCine.CurrentTime, sound, threshold);
                                Console.WriteLine($"[ICinematicEditor] Recorded 3D sound '{soundTrack.NodeName}' at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                                _timeline.RequestRebuild();
                            }
                            else
                            {
                                Console.WriteLine($"[ICinematicEditor] Warning: SoundNode '{soundTrack.NodeName}' not found for recording.");
                            }
                        };
                    }
                    else if (track is CinePostProcessTrack ppTrack)
                    {
                        node.OnRecord = () =>
                        {
                            var map = GameManager.CurrentMap;
                            if (map != null && CurrentCine != null)
                            {
                                float threshold = 3.0f / _timeline.ZoomScale;
                                ppTrack.RecordKeyframe(CurrentCine.CurrentTime, map.PostProcesses, threshold: threshold);
                                Console.WriteLine($"[ICinematicEditor] Recorded post-processing keyframe at {CurrentCine.CurrentTime}s (threshold: {threshold:F3}).");
                            }
                        };
                    }
                    else if (track is CineScriptTrack scriptTrack)
                    {
                        node.OnScriptRecord = () =>
                        {
                            if (CurrentCine != null)
                            {
                                OpenScriptMethodSelector(scriptTrack, CurrentCine.CurrentTime);
                            }
                        };
                    }

                    node.OnSelected = () =>
                    {
                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = null;
                        EditorGlobals.PropertyTarget = track;
                        EditorGlobals.PropertyTargetPinned = true;
                    };
                    
                    _trackList.AddChild(node);
                }
            }
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            
            if (_view != null && _splitter != null && _scrollContainer != null)
            {
                // The scrollContainer size already excludes the toolbar/menu height.
                // Do not subtract toolbarH again.
                float availableH = _scrollContainer.Size.Y;
                
                _view.Position = Vector2.Zero;
                _view.Size = new Vector2(_scrollContainer.Size.X, availableH);
                
                // Calculate required height for tracks (Header: 30px, Tracks: 40px each)
                float requiredH = 30;
                if (CurrentCine != null) requiredH += CurrentCine.Tracks.Count * 40;
                requiredH += 20; // Bottom padding
                
                // Splitter must be at least as tall as the view to avoid gaps, 
                // but expands to hold all tracks if there are many.
                float contentH = Math.Max(availableH, requiredH);
                _splitter.Size = new Vector2(_view.Size.X, contentH);

                // First real layout: lock the track list to a usable default width.
                // (KeepSplitPointFixed previously collapsed to 0 when growing from Size=0.)
                if (!_appliedInitialTrackSplit && _splitter.Size.X > DefaultTrackPaneWidth * 2f)
                {
                    _splitter.SplitPoint = DefaultTrackPaneWidth;
                    _appliedInitialTrackSplit = true;
                }

                _splitter.RecalculateLayout();
                
                // Note: We don't manually set _trackList and _timeline sizes here;
                // the splitter handles its Control1 and Control2 layout automatically.
            }
        }


        /// <summary>
        /// Specialized track list container that handles drag-and-drop of sprites from the Map Graph.
        /// </summary>
        private class CineTrackList : IVBox
        {
            private ICinematicEditor _editor;
            private bool _isDropTarget;

            public CineTrackList(ICinematicEditor editor)
            {
                _editor = editor;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                base.OnRender(renderer, font);
                
                // Draw drop target highlight
                if (_isDropTarget)
                {
                    renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 0, 0.8f), 2.0f);
                }
            }

            public override void OnDragEnter(object data)
            {
                base.OnDragEnter(data);
                if (data is GraphNode || data is GameObject)
                {
                    _isDropTarget = true;
                }
                else if (data is DragContent content)
                {
                    string ext = content.Extension.ToLower();
                    if (ext == ".cs")
                    {
                        _isDropTarget = true;
                    }
                    else if (ext == ".event")
                    {
                        _isDropTarget = true;
                    }
                }
            }

            public override void OnDragLeave(object data)
            {
                base.OnDragLeave(data);
                _isDropTarget = false;
            }

            public override void OnDrop(object data)
            {
                base.OnDrop(data);
                _isDropTarget = false;

                // GraphNode : GameObject — SoundNode → 3D sound track, particle FX → particle track,
                // skeletal → 3D Node + Skeletal Anim pair, everything else → 3D transform track.
                if (data is GraphNode graphNode)
                {
                    var soundTrack = Cine3DSoundTrack.TryCreateForGraphNode(graphNode);
                    if (soundTrack != null)
                        _editor.AddTrack(soundTrack);
                    else
                    {
                        var particleTrack = CineParticleTrack.TryCreateForGraphNode(graphNode);
                        if (particleTrack != null)
                            _editor.AddTrack(particleTrack);
                        else if (CineSkeletalAnimTrack.TryCreateForGraphNode(graphNode) is CineSkeletalAnimTrack skelTrack)
                        {
                            var transformTarget = CineSkeletalAnimTrack.ResolveTransformTarget(graphNode);
                            _editor.AddTrack(Cine3DNodeTrack.CreateForNode(transformTarget));
                            _editor.AddTrack(skelTrack);
                        }
                        else
                            _editor.AddTrack(Cine3DNodeTrack.CreateForNode(graphNode));
                    }
                }
                else if (data is GameObject obj)
                {
                    // Create a Sprite Track for the dropped map object.
                    var track = new CineSpriteTrack();
                    track.SpriteName = obj.Name;
                    track.Name = "Sprite: " + obj.Name;
                    
                    _editor.AddTrack(track);
                }
                else if (data is DragContent content)
                {
                    string ext = content.Extension.ToLower();
                    if (ext == ".cs")
                    {
                        var track = new CineScriptTrack();
                        track.ScriptClassName = System.IO.Path.GetFileNameWithoutExtension(content.FilePath);
                        track.Name = "C# Script: " + track.ScriptClassName;
                        _editor.AddTrack(track);
                    }
                    else if (ext == ".event")
                    {
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        var track = new CineGameEventTrack
                        {
                            Name = CineGameEventTrack.DisplayNameForPath(path)
                        };
                        track.AddKeyframe(0f, path);
                        _editor.AddTrack(track);
                    }
                }
            }
        }
    }
}
