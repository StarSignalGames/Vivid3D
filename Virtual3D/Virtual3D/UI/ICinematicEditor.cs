using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VirtualEditor;
using VirtualEditor.Localization;
using Virtual3D.Video;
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
        private TextButton _snapButton;
        private TextButton _recordButton;
        private TextButton _rangeButton;
        private TextButton _audioScrubButton;
        private bool _audioScrubEnabled = true;
        // When the user hits Stop while dragging the playhead, timeline mouse-move
        // events can keep invoking audio scrubbing and restart music.
        // Suppress scrubbing until the current seek/drag session ends (OnAudioScrubEnd).
        private bool _suppressAudioScrubPreview;
        private ICineExportDialog? _exportDialog;
        private CineVideoExportSession? _exportSession;
        private bool _exportFinishedNotified;
        private string? _exportOutputPath;
        private GameRenderer? _exportPrevRenderer;
        private NumberInput _lengthInput;
        private string _folderLayoutSignature = "";
        private readonly List<CineTrackBase> _selectedTracks = new();
        private CineTrackBase? PrimarySelectedTrack =>
            _selectedTracks.Count > 0 ? _selectedTracks[_selectedTracks.Count - 1] : null;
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
            _menu.OnAddVideoTrack = () => AddTrack(new CineVideoTrack());
            _menu.OnAddCinematicTrack = () => AddTrack(new CineCinematicTrack());
            _menu.OnAddTextTrack = () => AddTrack(new CineTextTrack());
            _menu.OnAddScreenColorTrack = () => AddTrack(new CineScreenColorTrack());
            _menu.OnAddCameraTrack = () => AddTrack(new CineCameraTrack());
            _menu.OnAddPostProcessTrack = () => AddTrack(new CinePostProcessTrack());
            _menu.OnAddScriptTrack = () => AddTrack(new CineScriptTrack { Name = "New Script Track" });
            _menu.OnAddNarrationTrack = () => AddTrack(new CineNarrationTrack { Name = "New Narration Track" });
            _menu.OnAdd3DNodeTrack = () => AddTrack(new Cine3DNodeTrack());
            _menu.OnAddParticleTrack = () => AddTrack(new CineParticleTrack());
            _menu.OnAddParticleOneShotTrack = () => AddTrack(new CineParticleOneShotTrack());
            _menu.OnAdd3DSoundTrack = () => AddTrack(new Cine3DSoundTrack());
            _menu.OnAddSkeletalAnimTrack = () => AddTrack(new CineSkeletalAnimTrack());
            _menu.OnAddGameEventTrack = () => AddTrack(new CineGameEventTrack { Name = "New Game Event Track" });
            _menu.OnAddTimeTrack = () => AddTrack(new CineTimeTrack { Name = "New Time Track" });
            _menu.OnAddCameraShotTrack = () => AddTrack(new CineCameraShotTrack());
            _menu.OnUndo = () => HistoryManager.Undo();
            _menu.OnRedo = () => HistoryManager.Redo();
            _menu.OnExportCineToVideo = ShowExportCineDialog;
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
                Tooltip = "When on, scrubbing only moves the playhead â€” tracks do not update the scene."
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

            _snapButton = new TextButton
            {
                Text = Loc.T("Snap: On"),
                Size = new Vector2(90, 24),
                ShowBody = true,
                Tooltip = Loc.T("Snap keyframe drags to markers and other keys. Hold Shift to disable.")
            };
            _snapButton.OnClick = () =>
            {
                _timeline.SnapEnabled = !_timeline.SnapEnabled;
                SyncSnapButton();
            };
            _toolbar.AddTool(_snapButton);

            _recordButton = new TextButton
            {
                Text = Loc.T("Record"),
                Size = new Vector2(70, 24),
                ShowBody = true,
                Tooltip = Loc.T("Record selected track pose at the playhead (K)")
            };
            _recordButton.OnClick = RecordSelectedTrackAtPlayhead;
            _toolbar.AddTool(_recordButton);

            _rangeButton = new TextButton
            {
                Text = Loc.T("Range: Off"),
                Size = new Vector2(100, 24),
                ShowBody = true,
                Tooltip = Loc.T("Loop playback inside In/Out. Right-click the ruler to set In/Out.")
            };
            _rangeButton.OnClick = () =>
            {
                if (CurrentCine == null) return;
                CurrentCine.UsePlayRange = !CurrentCine.UsePlayRange;
                if (CurrentCine.UsePlayRange && CurrentCine.PlayRangeOut <= CurrentCine.PlayRangeIn)
                {
                    CurrentCine.PlayRangeIn = 0f;
                    CurrentCine.PlayRangeOut = CurrentCine.GetEffectiveDuration();
                }
                CurrentCine.EnsurePlayheadInPlayRange();
                SyncRangeButton();
            };
            _toolbar.AddTool(_rangeButton);

            _audioScrubButton = new TextButton
            {
                Text = Loc.T("Audio Scrub: On"),
                Size = new Vector2(130, 24),
                ShowBody = true,
                Tooltip = Loc.T("Hear music and VO while dragging the playhead.")
            };
            _audioScrubButton.OnClick = () =>
            {
                _audioScrubEnabled = !_audioScrubEnabled;
                SyncAudioScrubButton();
            };
            _toolbar.AddTool(_audioScrubButton);
            
            _toolbar.AddSeparator(20);
            
            _toolbar.AddTool(new TextLabel { Text = Loc.T("Length:"), Size = new Vector2(50, 24), TextScale = 0.8f });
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

            var toEndButton = new TextButton
            {
                Text = Loc.T("To End"),
                Size = new Vector2(64, 24),
                ShowBody = true,
                Tooltip = Loc.T("Set length to 0.1s after the last keyframe. Ignores audio tracks longer than 10s (music).")
            };
            toEndButton.OnClick = FitLengthToLastKeyframe;
            _toolbar.AddTool(toEndButton);
            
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
            _trackList.Padding = new Vector4(0, 30, 0, 0); // Align with timeline's TimeGuideHeight (30px)
            _splitter.Control1 = _trackList;

            // 3b. Timeline Pane (Right)
            _timeline = new ICinematicTimeline();
            _timeline.OnRebuildRequested = RefreshTracks;
            _splitter.Control2 = _timeline;
            SyncSnapButton();

            _timeline.OnRecordRequest = (track, time) => 
            {
                RecordWithUndo(track, () =>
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
                    // Placeholder empty clip block â€” drop an FBX onto the track to fill path/duration.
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
                else if (track is CineCameraShotTrack shotTrack)
                {
                    // Record cut to first audible camera-bearing 3D node track.
                    string target = "";
                    foreach (var t in CurrentCine?.Tracks ?? Enumerable.Empty<CineTrackBase>())
                    {
                        if (t is Cine3DNodeTrack n && CurrentCine!.IsTrackAudible(n)
                            && Cine3DNodeTrack.FindCameraOnNode(ResolveGraphNode(n.NodeName)) != null)
                        {
                            target = n.Name;
                            break;
                        }
                    }
                    shotTrack.AddKeyframe(Math.Max(0f, time), target, 3.0f / _timeline.ZoomScale);
                }
                });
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
                    var ctx = BuildPlaybackContext();
                    CurrentCine.Seek(time, ctx, applyTracks: !_editMode);
                    // Edit Mode skips full Seek Apply — still preview parent overlays,
                    // and fully evaluate nested cinematic clips (all track kinds).
                    if (_editMode)
                    {
                        ApplyOverlayPreviewTracks(time, includeParticleOneShots: false);
                        ApplySubCinematicsForScrub(time, ctx);
                    }
                    if (_previewCamera)
                        PreviewCinematicCamera(time);
                }
            };
            _timeline.OnScrubFrame = (time) =>
            {
                if (CurrentCine == null) return;
                ApplyParticleOneShotScrub(time);
                // Keep nested particle / continuous state live under seek rate-limiting.
                if (_editMode)
                    ApplySubCinematicsForScrub(time);
            };

            _timeline.OnAudioScrubBegin = () =>
            {
                if (CurrentCine == null || !_audioScrubEnabled) return;
                if (_suppressAudioScrubPreview) return;
                // Stay true for the whole LMB drag — cleared only in OnAudioScrubEnd.
                GameCine.IsAudioScrubbing = true;
            };
            _timeline.OnAudioScrub = time =>
            {
                if (CurrentCine == null || !_audioScrubEnabled) return;
                if (_suppressAudioScrubPreview) return;
                var ctx = BuildPlaybackContext();
                GameCine.IsAudioScrubbing = true;
                foreach (var track in CurrentCine.Tracks)
                {
                    if (track is not (CineAudioTrack or CineNarrationTrack))
                        continue;

                    // Muted / not-soloed / disabled — skip. Do not Stop() every mouse move.
                    if (!CurrentCine.IsTrackAudible(track))
                        continue;

                    track.ScrubAudio(time, ctx);
                }

                // Nested clips: ScrubAudio runs inside ApplyForEditorScrub when IsAudioScrubbing.
                if (_editMode)
                    ApplySubCinematicsForScrub(time, ctx);
            };
            _timeline.OnAudioScrubEnd = () =>
            {
                GameCine.IsAudioScrubbing = false;
                if (CurrentCine == null) return;
                _suppressAudioScrubPreview = false;

                // Mouse-up ends the scrub preview — silence every audible track type.
                // If the cinematic is still Playing, the next per-frame Apply will re-start
                // whichever clips should be active at the playhead.
                void StopAudioTracks(GameCine cine)
                {
                    foreach (var track in cine.Tracks)
                    {
                        if (track is CineAudioTrack or CineNarrationTrack or Cine3DSoundTrack)
                            track.Stop();
                        else if (track is CineCinematicTrack cinematicTrack
                                 && cinematicTrack.TryGetNestedAt(cine.CurrentTime, out var nested, out _)
                                 && nested != null)
                            StopAudioTracks(nested);
                    }
                }
                StopAudioTracks(CurrentCine);

                // Extra safety: streaming music can outlive track handles via the static registry
                // or an async Play() that finished after Stop — kill the registry too.
                CineAudioTrack.StopAllActive();
                CineNarrationTrack.StopAllLive();
                GameManager.ActiveNarrationText = null;
                GameManager.ActiveNarrationProgress = 0f;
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
                SyncLengthInput();
                SyncSkippableButton();
            }
            
            RefreshTracks();
        }

        private void FitLengthToLastKeyframe()
        {
            if (CurrentCine == null) return;
            CurrentCine.FitDurationToLastKeyframe(0.1f);
            SyncLengthInput();
            // Clamp playhead if it was past the new length.
            CurrentCine.Seek(CurrentCine.CurrentTime, applyTracks: false);
        }

        private void SyncLengthInput()
        {
            if (_lengthInput == null || CurrentCine == null) return;
            _lengthInput.Text = CurrentCine.Duration.ToString("0.###");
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
            _suppressAudioScrubPreview = true;
            GameCine.IsAudioScrubbing = false;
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
            MaybeRefreshFolderLayout();
            SyncTrackSelectionHighlight();
            _trackList.BackgroundColor = GameUI.CurrentTheme.TimelineSidebarBgColor;

            if (TickExportSession())
                return;
            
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

                // K = record selected track at playhead (viewport / camera / node pose).
                if (Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.K)
                    && !IsTypingIntoTextField())
                {
                    RecordSelectedTrackAtPlayhead();
                }
            }
            else if (GameManager.ActiveCinematic != null &&
                     !GameCine.IsAnyPlaying)
            {
                // Editor closed / no cine selected â€” clear only if nothing else is playing.
                GameManager.ActiveCinematic = null;
                GameManager.ActiveCinematicContext = null;
            }
        }

        private static bool IsTypingIntoTextField()
        {
            var focused = GameUI.FocusedControl;
            return focused is TextInput or ITextEditor or NumberInput;
        }

        private void SyncSnapButton()
        {
            if (_snapButton == null || _timeline == null) return;
            _snapButton.Text = _timeline.SnapEnabled ? Loc.T("Snap: On") : Loc.T("Snap: Off");
        }

        private void SyncRangeButton()
        {
            if (_rangeButton == null) return;
            bool on = CurrentCine?.UsePlayRange == true;
            _rangeButton.Text = on ? Loc.T("Range: On") : Loc.T("Range: Off");
        }

        private void SyncAudioScrubButton()
        {
            if (_audioScrubButton == null) return;
            _audioScrubButton.Text = _audioScrubEnabled ? Loc.T("Audio Scrub: On") : Loc.T("Audio Scrub: Off");
        }

        private static HashSet<object> SnapshotKeyframes(CineTrackBase track)
        {
            var set = new HashSet<object>();
            track.VisitKeyframes((_, kf, __) => set.Add(kf));
            return set;
        }

        private void RecordWithUndo(CineTrackBase track, Action recordAction)
        {
            var before = SnapshotKeyframes(track);
            recordAction();
            var after = SnapshotKeyframes(track);
            var added = new List<AddKeyframesCommand.KeyframeData>();
            foreach (var kf in after)
            {
                if (!before.Contains(kf))
                    added.Add(new AddKeyframesCommand.KeyframeData(track, kf));
            }
            if (added.Count > 0)
                HistoryManager.PushExecuted(new AddKeyframesCommand(added));
        }

        private void RecordSelectedTrackAtPlayhead()
        {
            if (CurrentCine == null || _timeline == null) return;
            CineTrackBase? track = null;
            if (EditorGlobals.PropertyTarget is CineTrackBase t)
                track = t;
            else
            {
                foreach (var child in _trackList.Children)
                {
                    if (child is ICineTrackNode node && node.IsSelected)
                    {
                        track = node.Track;
                        break;
                    }
                }
            }

            if (track == null || track.IsLocked) return;
            _timeline.OnRecordRequest?.Invoke(track, CurrentCine.CurrentTime);
            _timeline.RequestRebuild();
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

        /// <summary>
        /// Fully evaluate nested cinematic clips at the playhead (poses, skeletal, PP, sprites,
        /// audio scrub, particle one-shot scrub, and deeper nested clips).
        /// </summary>
        private void ApplySubCinematicsForScrub(float time, CinePlaybackContext? ctx = null)
        {
            if (CurrentCine == null) return;
            ctx ??= BuildPlaybackContext();
            foreach (var track in CurrentCine.Tracks)
            {
                if (track is not CineCinematicTrack cinematicTrack)
                    continue;
                if (!CurrentCine.IsTrackAudible(track))
                    continue;
                cinematicTrack.ApplyForScrub(time, ctx);
            }
        }

        /// <summary>
        /// Apply visual overlay tracks while scrubbing. Edit Mode uses applyTracks:false so
        /// scene nodes stay put, but credits / narration / video must still update in Scene View.
        /// Nested cinematics use <see cref="ApplySubCinematicsForScrub"/> (full track apply).
        /// Particle one-shots are optional — prefer <see cref="ApplyParticleOneShotScrub"/> every
        /// frame while seeking so FX stay live under seek rate-limiting.
        /// </summary>
        private void ApplyOverlayPreviewTracks(float time, bool includeParticleOneShots = true)
        {
            if (CurrentCine == null) return;
            var ctx = BuildPlaybackContext();
            GameCine.RunWithSuppressedOneShots(() =>
            {
                foreach (var track in CurrentCine.Tracks)
                {
                    if (track is CineParticleOneShotTrack oneShot)
                    {
                        if (!includeParticleOneShots)
                            continue;
                        if (!CurrentCine.IsTrackAudible(track))
                            continue;
                        oneShot.ScrubPreview(time, ctx, ApplyPosePreviewTracks);
                        continue;
                    }

                    if (track is not (CineTextTrack or CineScreenColorTrack or CineNarrationTrack or CineVideoTrack
                        or CineSkeletalAnimTrack or Cine3DNodeTrack or CineCameraShotTrack
                        or CinePostProcessTrack or CineSpriteTrack or CineCameraTrack
                        or Cine3DSoundTrack or CineTimeTrack or CineAudioTrack))
                        continue;

                    if (!CurrentCine.IsTrackAudible(track))
                        continue;

                    track.Apply(time, ctx);
                }
            });
        }

        /// <summary>Live particle one-shot scrub preview at the current playhead time.</summary>
        private void ApplyParticleOneShotScrub(float time)
        {
            if (CurrentCine == null) return;
            var ctx = BuildPlaybackContext();
            foreach (var track in CurrentCine.Tracks)
            {
                if (track is not CineParticleOneShotTrack oneShot)
                    continue;
                if (!CurrentCine.IsTrackAudible(track))
                    continue;
                // Pose skeletal / 3D nodes at the one-shot key time before seek so spawn
                // origin freezes there; ScrubPreview restores the playhead pose afterwards
                // (only when the active key changes — age-only updates are cheap).
                oneShot.ScrubPreview(time, ctx, ApplyPosePreviewTracks);
            }
        }

        /// <summary>
        /// Apply only pose-driving tracks at <paramref name="time"/> (skeletal + 3D node +
        /// camera shot). Used by particle one-shot scrub so FX spawn at the key-time pose.
        /// </summary>
        private void ApplyPosePreviewTracks(float time)
        {
            if (CurrentCine == null) return;
            var ctx = BuildPlaybackContext();
            foreach (var track in CurrentCine.Tracks)
            {
                if (track is not (CineSkeletalAnimTrack or Cine3DNodeTrack or CineCameraShotTrack))
                    continue;
                if (!CurrentCine.IsTrackAudible(track))
                    continue;
                track.Apply(time, ctx);
            }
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

            var ctx = BuildPlaybackContext();

            // Nested cinematic clips own the camera while the playhead is inside them.
            foreach (var track in CurrentCine.Tracks)
            {
                if (track is not CineCinematicTrack cinematicTrack || !CurrentCine.IsTrackAudible(track))
                    continue;

                if (!cinematicTrack.TryGetNestedAt(time, out var nested, out float localTime) || nested == null)
                    continue;

                // Nested clip may itself host cinematic tracks — prefer those first.
                foreach (var nestedTrack in nested.Tracks)
                {
                    if (nestedTrack is not CineCinematicTrack nestedCineTrack || !nested.IsTrackAudible(nestedTrack))
                        continue;
                    if (!nestedCineTrack.TryGetNestedAt(localTime, out var deep, out float deepLocal) || deep == null)
                        continue;
                    ctx.Cinematic = deep;
                    if (TrySnapPreviewToCine(deep, deepLocal, editorNode, ctx))
                        return;
                }

                ctx.Cinematic = nested;
                if (TrySnapPreviewToCine(nested, localTime, editorNode, ctx))
                    return;
            }

            ctx.Cinematic = CurrentCine;
            if (TrySnapPreviewToCine(CurrentCine, time, editorNode, ctx))
                return;

            SyncAudioListenerToVisiblePreviewCamera();
        }

        private bool TrySnapPreviewToCine(GameCine cine, float time, GraphNode editorNode, CinePlaybackContext ctx)
        {
            if (cine.HasAudibleCameraShotTrack())
            {
                foreach (var track in cine.Tracks)
                {
                    if (track is not CineCameraShotTrack shot || !cine.IsTrackAudible(shot))
                        continue;
                    if (!shot.TryResolveShot(time, ctx, out var fromTrack, out var toTrack, out var fromNode, out var toNode, out var fromCam, out var toCam, out float blendT))
                        continue;
                    if (toTrack == null || toNode == null || toCam?.Owner == null)
                        continue;

                    if (_editMode)
                    {
                        if (blendT > 0.001f && fromTrack != null && fromNode != null)
                        {
                            var fromPose = fromTrack.Evaluate(time);
                            var toPose = toTrack.Evaluate(time);
                            var saved = Cine3DNodePose.FromNode(toNode);
                            Cine3DNodePose.Lerp(fromPose, toPose, blendT, EasingType.Linear).ApplyTo(toNode);
                            EditorNodeCommands.SnapEditorCameraToNode(editorNode, toCam.Owner);
                            saved.ApplyTo(toNode);
                        }
                        else
                        {
                            var saved = Cine3DNodePose.FromNode(toNode);
                            toTrack.Evaluate(time).ApplyTo(toNode);
                            EditorNodeCommands.SnapEditorCameraToNode(editorNode, toCam.Owner);
                            saved.ApplyTo(toNode);
                        }
                    }
                    else
                    {
                        EditorNodeCommands.SnapEditorCameraToNode(editorNode, toCam.Owner);
                    }

                    if (EditorGlobals.EditorCamera != null)
                        EditorGlobals.EditorCamera.FieldOfView = toCam.FieldOfView;
                    SyncAudioListenerToVisiblePreviewCamera();
                    return true;
                }
            }

            Cine3DNodeTrack? chosen = null;
            GraphNode? chosenNode = null;
            CameraComponent? chosenCam = null;

            foreach (var track in cine.Tracks)
            {
                if (track is not Cine3DNodeTrack nodeTrack || !cine.IsTrackAudible(track))
                    continue;
                if (nodeTrack.KeyframeCount == 0)
                    continue;

                var node = nodeTrack.ResolveNode(ctx);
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
                return false;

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
            return true;
        }

        /// <summary>
        /// Preview Camera moves the SceneView editor camera â€” use that for 3D sound distance,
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
                EditorGlobals.CurrentGraph)
            {
                Cinematic = CurrentCine
            };

            // Preserve in-flight camera stash and nested-clip depth across per-frame rebuilds.
            if (CurrentCine?.PlaybackContext is CinePlaybackContext prev)
            {
                context.SavedActiveCamera3D = prev.SavedActiveCamera3D;
                context.Camera3DStashed = prev.Camera3DStashed;
                context.ActiveCamera3DOverride = prev.ActiveCamera3DOverride;
                context.CinematicNestLevel = prev.CinematicNestLevel;
            }

            context.GetHostActiveCamera3D = () => EditorGlobals.ActiveGameCamera;

            context.SetHostActiveCamera3D = cam =>
            {
                // Restores FPS / play camera when cine ends (null â†’ clear override back to editor cam).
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

        private void ShowExportCineDialog()
        {
            if (CurrentCine == null)
            {
                if (OwnerUI != null)
                    IMessageBox.Show(OwnerUI, Loc.T("Export"), Loc.T("No cinematic is loaded."));
                return;
            }

            if (GlobalWindows.SceneView?.GameRenderer == null || EditorGlobals.CurrentGraph == null)
            {
                if (OwnerUI != null)
                    IMessageBox.Show(OwnerUI, Loc.T("Export"), Loc.T("Open the 3D Scene View with a loaded scene before exporting."));
                return;
            }

            if (_exportDialog == null)
            {
                _exportDialog = new ICineExportDialog();
                _exportDialog.OnBeginExport = settings => BeginExportCineToVideo(settings);
                _exportDialog.OnCancelExport = () => _exportSession?.Cancel();
                if (OwnerUI != null)
                    OwnerUI.AddControl(_exportDialog);
            }

            _exportDialog.ResetProgress();
            _exportDialog.Position = Position + new Vector2(Size.X * 0.5f - 210f, 40f);
            _exportDialog.IsVisible = true;
            _exportDialog.IsEnabled = true;
        }

        private void BeginExportCineToVideo(CineExportSettings settings)
        {
            if (CurrentCine == null || OwnerUI == null || _exportDialog == null)
                return;

            var sceneView = GlobalWindows.SceneView;
            if (sceneView?.GameRenderer == null || EditorGlobals.CurrentGraph == null)
            {
                _exportDialog.ReportProgress(0f, Loc.T("Open the 3D Scene View with a loaded scene before exporting."));
                _exportDialog.SetBusy(false);
                return;
            }

            string moviesDir = Path.GetFullPath(Path.Combine(ProjectInfo.CurrentProjectPath, "Assets/Movies")).Replace('\\', '/');
            if (!Directory.Exists(moviesDir))
                Directory.CreateDirectory(moviesDir);

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ICinematicEditor.ExportVideo",
                Title = Loc.T("Export Cinematic to Video"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = moviesDir,
                InitialFileName = (CurrentCine.Name ?? "Cinematic") + ".mp4",
                Filter = "*.mp4",
                FilterDisplayName = Loc.T("Video Files"),
                SelectButtonText = Loc.T("Export")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    _exportDialog.SetBusy(false);
                    return;
                }

                if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    path += ".mp4";

                StartCineVideoExport(path, settings);
            });
        }

        private void StartCineVideoExport(string outputPath, CineExportSettings settings)
        {
            if (CurrentCine == null || _exportDialog == null)
                return;

            var sceneView = GlobalWindows.SceneView;
            if (sceneView?.GameRenderer == null)
            {
                _exportDialog.ReportProgress(0f, Loc.T("Export failed — Scene View is not available."));
                _exportDialog.SetBusy(false);
                return;
            }

            if (CurrentCine.State == CinePlaybackState.Playing)
            {
                CurrentCine.Pause();
                if (_playButton != null) _playButton.Text = "Play";
            }

            sceneView.GameRenderer?.Wait();

            _exportSession?.Dispose();
            _exportSession = null;
            _exportFinishedNotified = false;
            _exportOutputPath = outputPath;

            var context = BuildPlaybackContext();
            _exportPrevRenderer = GameRenderer.Current;

            if (sceneView.GameRenderer is GameRendererRust rustBackend)
                GameRendererRust.BindCurrent(rustBackend);
            else if (sceneView.GameRenderer is GameRenderer csharpRenderer)
                GameRenderer.Current = csharpRenderer;

            _exportSession = new CineVideoExportSession();
            if (!_exportSession.Begin(
                    CurrentCine,
                    context,
                    settings,
                    outputPath,
                    sceneView.TryCaptureCinematicExportFrame))
            {
                _exportDialog.ReportProgress(0f, Loc.T("Export failed — see the console for details."));
                _exportDialog.SetBusy(false);
                GameRenderer.Current = _exportPrevRenderer;
                _exportPrevRenderer = null;
                _exportSession.Dispose();
                _exportSession = null;
                return;
            }

            _exportDialog.SetBusy(true);
            _exportDialog.ReportProgress(0f, _exportSession.StatusMessage);
        }

        /// <returns>True while export is actively capturing (skips normal timeline updates).</returns>
        private bool TickExportSession()
        {
            if (_exportSession == null)
                return false;

            if (_exportSession.IsActive)
                _exportSession.TickMainThread();

            _exportSession.PollCompletion();

            if (_exportDialog != null)
                _exportDialog.ReportProgress(_exportSession.Progress, _exportSession.StatusMessage);

            if (!_exportFinishedNotified &&
                (_exportSession.Phase == CineVideoExportPhase.Succeeded ||
                 _exportSession.Phase == CineVideoExportPhase.Failed))
            {
                _exportFinishedNotified = true;
                FinishExportSessionUi();
                return false;
            }

            return _exportSession.IsActive;
        }

        private void FinishExportSessionUi()
        {
            if (_exportSession == null)
                return;

            GameRenderer.Current = _exportPrevRenderer;
            _exportPrevRenderer = null;

            var phase = _exportSession.Phase;
            string? errorMessage = _exportSession.ErrorMessage;
            string? outputPath = _exportOutputPath;

            // Drop export RT + recreate Scene View GPU (FrameSync heal) BEFORE clearing
            // CineExportInProgress and BEFORE the modal dialog.
            GlobalWindows.SceneView?.FinishCinematicExportSession();
            _exportSession.Dispose();
            _exportSession = null;
            _exportOutputPath = null;

            if (phase == CineVideoExportPhase.Succeeded)
            {
                _exportDialog?.ReportProgress(1f, Loc.T("Export complete."));
                if (OwnerUI != null && !string.IsNullOrWhiteSpace(outputPath))
                {
                    IMessageBox.Show(OwnerUI, Loc.T("Export"),
                        Loc.Tf("Saved cinematic video to:\n{0}", outputPath));
                }
            }
            else
            {
                _exportDialog?.ReportProgress(0f, Loc.T("Export failed — see the console for details."));
                if (OwnerUI != null)
                {
                    string detail = errorMessage ?? Loc.T("Cinematic export failed. See the console for details.");
                    IMessageBox.Show(OwnerUI, Loc.T("Export"), detail);
                }
            }

            _exportDialog?.SetBusy(false);
        }

        private static string BuildFolderLayoutSignature(GameCine? cine)
        {
            if (cine?.Tracks == null) return "";
            return string.Join("\n", cine.Tracks.Select(t => (t.FolderName ?? "").Trim()));
        }

        private void MaybeRefreshFolderLayout()
        {
            if (CurrentCine == null) return;
            string sig = BuildFolderLayoutSignature(CurrentCine);
            if (sig == _folderLayoutSignature) return;
            RefreshTracks();
        }

        private void ClearTrackSelectionHighlight()
        {
            foreach (var child in _trackList.Children)
            {
                if (child is ICineTrackNode n)
                    n.IsSelected = false;
            }
        }

        private void SyncTrackSelectionHighlight()
        {
            var selectedSet = new HashSet<CineTrackBase>(_selectedTracks);
            foreach (var t in EditorGlobals.PropertyTargets)
            {
                if (t is CineTrackBase ct)
                    selectedSet.Add(ct);
            }

            foreach (var child in _trackList.Children)
            {
                if (child is ICineTrackNode n)
                    n.IsSelected = selectedSet.Contains(n.Track);
            }
        }

        private void ApplyTrackPropertyTargets()
        {
            if (_selectedTracks.Count == 0)
            {
                if (EditorGlobals.PropertyTarget is CineTrackBase)
                {
                    EditorGlobals.PropertyTarget = null;
                    EditorGlobals.PropertyTargetPinned = false;
                }
                return;
            }

            EditorGlobals.SelectedNode = null;
            EditorGlobals.SelectedObject = null;
            EditorGlobals.SetPropertyTargets(_selectedTracks, PrimarySelectedTrack, pinPropertyTarget: true);
        }

        private static bool IsShiftHeld()
        {
            return Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
        }

        private void SelectTrackFromSidebar(ICineTrackNode node)
        {
            var track = node.Track;
            bool shift = IsShiftHeld();
            bool alreadySelected = _selectedTracks.Exists(t => ReferenceEquals(t, track));

            if (shift)
            {
                if (alreadySelected)
                {
                    _selectedTracks.RemoveAll(t => ReferenceEquals(t, track));
                }
                else
                {
                    _selectedTracks.Add(track);
                }

                ApplyTrackPropertyTargets();
                SyncTrackSelectionHighlight();
                return;
            }

            // Plain click: toggle clear if this is the only selection; otherwise replace.
            if (alreadySelected && _selectedTracks.Count == 1)
            {
                ClearTrackSelectionHighlight();
                _selectedTracks.Clear();
                ApplyTrackPropertyTargets();
                return;
            }

            _selectedTracks.Clear();
            _selectedTracks.Add(track);
            ApplyTrackPropertyTargets();
            SyncTrackSelectionHighlight();
        }

        private void RefreshTracks()
        {
            _trackList.ClearChildren();
            if (CurrentCine == null)
            {
                _folderLayoutSignature = "";
                _selectedTracks.Clear();
                return;
            }

            // Drop selection for tracks that no longer exist in this cine.
            var alive = new HashSet<CineTrackBase>(CurrentCine.Tracks);
            _selectedTracks.RemoveAll(t => !alive.Contains(t));

            SyncRangeButton();
            _folderLayoutSignature = BuildFolderLayoutSignature(CurrentCine);

            var collapsed = new HashSet<string>(CurrentCine.CollapsedFolders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var lane in CurrentCine.BuildEditorLanes())
            {
                if (lane.IsFolderHeader)
                {
                    string folder = lane.FolderName;
                    bool isCollapsed = collapsed.Contains(folder);
                    var header = new TextButton
                    {
                        Text = (isCollapsed ? "> " : "v ") + folder,
                        Size = new Vector2(200, GameCine.EditorFolderHeaderHeight),
                        ShowBody = true,
                        Tooltip = Loc.T("Click to expand/collapse folder")
                    };
                    string folderCapture = folder;
                    header.OnClick = () =>
                    {
                        if (CurrentCine.CollapsedFolders.Contains(folderCapture))
                            CurrentCine.CollapsedFolders.Remove(folderCapture);
                        else
                            CurrentCine.CollapsedFolders.Add(folderCapture);
                        RefreshTracks();
                    };
                    _trackList.AddChild(header);
                    continue;
                }

                var track = lane.Track!;
                var node = new ICineTrackNode(track);
                node.Size = new Vector2(200, GameCine.EditorTrackRowHeight);
                node.OnFlagsChanged = () => { };
                WireTrackRecordHandlers(node, track);
                node.OnSelected = () => SelectTrackFromSidebar(node);
                node.IsSelected = _selectedTracks.Exists(t => ReferenceEquals(t, track))
                    || EditorGlobals.PropertyTargets.Any(pt => pt is CineTrackBase ct && ReferenceEquals(ct, track));

                if (!string.IsNullOrEmpty(lane.FolderName))
                    node.Position = new Vector2(12, 0);

                _trackList.AddChild(node);
            }
        }

        private void WireTrackRecordHandlers(ICineTrackNode node, CineTrackBase track)
        {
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
                                    RecordWithUndo(spriteTrack, () =>
                                    {
                                        float threshold = 3.0f / _timeline.ZoomScale;
                                        spriteTrack.RecordKeyframe(CurrentCine.CurrentTime, sprite, threshold: threshold);
                                    });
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
                                    RecordWithUndo(cameraTrack, () =>
                                    {
                                        float threshold = 3.0f / _timeline.ZoomScale;
                                        cameraTrack.RecordKeyframe(CurrentCine.CurrentTime, camera, threshold: threshold);
                                    });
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
                                RecordWithUndo(node3dTrack, () =>
                                {
                                    float threshold = 3.0f / _timeline.ZoomScale;
                                    node3dTrack.RecordKeyframe(
                                        CurrentCine.CurrentTime,
                                        graphNode,
                                        threshold: threshold,
                                        viewportCamera: GetRecordViewportCamera());
                                });
                            }
                        };
                    }
                    else if (track is CineParticleTrack particleTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine == null) return;
                            RecordWithUndo(particleTrack, () =>
                            {
                                float threshold = 3.0f / _timeline.ZoomScale;
                                particleTrack.RecordParamKeyframes(CurrentCine.CurrentTime, threshold);
                            });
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
                                RecordWithUndo(soundTrack, () =>
                                {
                                    float threshold = 3.0f / _timeline.ZoomScale;
                                    soundTrack.RecordKeyframe(CurrentCine.CurrentTime, sound, threshold);
                                });
                                _timeline.RequestRebuild();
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
                                RecordWithUndo(ppTrack, () =>
                                {
                                    float threshold = 3.0f / _timeline.ZoomScale;
                                    ppTrack.RecordKeyframe(CurrentCine.CurrentTime, map.PostProcesses, threshold: threshold);
                                });
                            }
                        };
                    }
                    else if (track is CineCameraShotTrack shotTrack)
                    {
                        node.OnRecord = () =>
                        {
                            if (CurrentCine == null) return;
                            RecordWithUndo(shotTrack, () =>
                            {
                                string target = "";
                                foreach (var t in CurrentCine.Tracks)
                                {
                                    if (t is Cine3DNodeTrack n && CurrentCine.IsTrackAudible(n)
                                        && Cine3DNodeTrack.FindCameraOnNode(ResolveGraphNode(n.NodeName)) != null)
                                    {
                                        target = n.Name;
                                        break;
                                    }
                                }
                                shotTrack.AddKeyframe(CurrentCine.CurrentTime, target, 3.0f / _timeline.ZoomScale);
                            });
                            _timeline.RequestRebuild();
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
                
                // Calculate required height for tracks (ruler + shared editor lanes)
                float requiredH = 30;
                if (CurrentCine != null) requiredH += CurrentCine.GetEditorLanesHeight();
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
                    else if (CineCinematicTrack.IsCineExtension(ext))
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

                // GraphNode : GameObject â€” SoundNode â†’ 3D sound track, particle FX â†’ particle track,
                // skeletal â†’ 3D Node + Skeletal Anim pair, everything else â†’ 3D transform track.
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
                    else if (CineCinematicTrack.IsCineExtension(ext))
                    {
                        var track = new CineCinematicTrack();
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        if (track.TryAddClip(0f, path) != null)
                            _editor.AddTrack(track);
                    }
                }
            }
        }
    }
}
