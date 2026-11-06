using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// One vertical lane in the cinematic editor (folder header or track row).
    /// Shared by the left track list and the right timeline.
    /// </summary>
    public sealed class CineEditorLane
    {
        public bool IsFolderHeader { get; init; }
        public string FolderName { get; init; } = "";
        public CineTrackBase? Track { get; init; }
        public float Height { get; init; }
    }

    /// <summary>
    /// Playback state of a cinematic.
    /// </summary>
    public enum CinePlaybackState
    {
        Stopped,
        Playing,
        Paused
    }

    /// <summary>
    /// Represents a single cinematic — a timeline of tracks that control visuals,
    /// sound, camera, and game events. Supports both 2D cinematics (images/music/sounds)
    /// and in-game cinematics (maps and GameSprite).
    /// </summary>
    public class GameCine
    {
        public static int ActivePlaybackCount { get; private set; }
        public static bool IsAnyPlaying => ActivePlaybackCount > 0;

        /// <summary>Unique identifier for this cinematic.</summary>
        public string Name { get; set; } = "New Cinematic";

        /// <summary>Total duration in seconds. Auto-calculated from tracks if AutoDuration is true.</summary>
        public float Duration { get; set; } = 30f;

        /// <summary>If true, Duration is automatically set to the longest track.</summary>
        public bool AutoDuration { get; set; } = true;

        /// <summary>Whether the cinematic loops back to the start on completion.</summary>
        public bool IsLooping { get; set; } = false;

        /// <summary>
        /// When true, Left Mouse or Space during play jumps to the end (final track state),
        /// then stops — matching natural completion (audio/narration teardown).
        /// </summary>
        public bool CanBeSkipped { get; set; } = false;

        /// <summary>Playback speed multiplier (1.0 = normal).</summary>
        public float PlaybackSpeed { get; set; } = 1.0f;

        /// <summary>All tracks in this cinematic.</summary>
        public List<CineTrackBase> Tracks { get; set; } = new List<CineTrackBase>();

        /// <summary>Named timeline markers (beats / cuts).</summary>
        public List<CineMarker> Markers { get; set; } = new List<CineMarker>();

        /// <summary>When true, playback is clamped / looped to <see cref="PlayRangeIn"/>–<see cref="PlayRangeOut"/>.</summary>
        public bool UsePlayRange { get; set; } = false;

        /// <summary>Inclusive play-range start (seconds).</summary>
        public float PlayRangeIn { get; set; } = 0f;

        /// <summary>Exclusive play-range end (seconds). 0 while unset → use effective duration.</summary>
        public float PlayRangeOut { get; set; } = 0f;

        /// <summary>When true with <see cref="UsePlayRange"/>, reaching Out loops back to In.</summary>
        public bool LoopPlayRange { get; set; } = true;

        /// <summary>Collapsed folder names in the editor (not runtime).</summary>
        public List<string> CollapsedFolders { get; set; } = new List<string>();

        /// <summary>True while the editor is scrubbing audio under the playhead.</summary>
        [JsonIgnore]
        public static bool IsAudioScrubbing { get; set; }

        /// <summary>True when at least one track is soloed.</summary>
        [JsonIgnore]
        public bool AnyTrackSoloed
        {
            get
            {
                foreach (var t in Tracks)
                {
                    if (t.IsSoloed) return true;
                }
                return false;
            }
        }

        /// <summary>Whether <paramref name="track"/> should apply during playback / end-time calc.</summary>
        public bool IsTrackAudible(CineTrackBase track)
        {
            if (!track.IsEnabled || track.IsMuted)
                return false;
            if (AnyTrackSoloed && !track.IsSoloed)
                return false;
            return true;
        }

        // ── Runtime State ──────────────────────────────

        /// <summary>Current playback position in seconds.</summary>
        [JsonIgnore]
        public float CurrentTime { get; private set; } = 0f;

        /// <summary>Current playback state.</summary>
        [JsonIgnore]
        public CinePlaybackState State { get; private set; } = CinePlaybackState.Stopped;

        /// <summary>Optional context (e.g. GameMap) used during playback to find objects.</summary>
        [JsonIgnore]
        public object? PlaybackContext { get; set; }

        /// <summary>Fired when the cinematic completes (not called if looping).</summary>
        [JsonIgnore]
        public Action? OnCompleted { get; set; }

        /// <summary>Fired every frame during playback with the current time.</summary>
        [JsonIgnore]
        public Action<float>? OnTimeChanged { get; set; }

        /// <summary>
        /// True while <see cref="Seek"/> re-applies tracks. One-shot tracks (scripts, game events)
        /// must not spawn side effects during scrub.
        /// </summary>
        [JsonIgnore]
        public static bool SuppressOneShotEvents { get; private set; }

        /// <summary>Run <paramref name="action"/> without one-shot tracks firing (editor scrub preview).</summary>
        public static void RunWithSuppressedOneShots(Action action)
        {
            if (action == null)
                return;
            bool prev = SuppressOneShotEvents;
            SuppressOneShotEvents = true;
            try { action(); }
            finally { SuppressOneShotEvents = prev; }
        }

        /// <summary>
        /// True while <see cref="FinishPlayback"/> is tearing down after applying the end time.
        /// Continuous tracks (3D nodes, etc.) should keep their final evaluated state instead of
        /// restoring the pre-cine snapshot.
        /// </summary>
        [JsonIgnore]
        public static bool CommittingFinalState { get; private set; }

        /// <summary>
        /// Wall-clock hitches (scene load, first play frame) must not advance the playhead
        /// by seconds — that skips opening camera holds (e.g. cine1 key at 0 → key at 3s).
        /// </summary>
        private const float MaxUpdateDelta = 1f / 15f;

        [JsonIgnore]
        private bool _skipNextTimeAdvance;

        // ── Playback Controls ──────────────────────────

        /// <summary>Start or resume playback from the current position.</summary>
        public void Play()
        {
            bool wasStopped = State == CinePlaybackState.Stopped;
            bool resuming = State == CinePlaybackState.Paused;

            if (wasStopped)
            {
                // Previous cine may have left music running (StopAtEndOfCine = false) — end it now.
                CineAudioTrack.StopPersistedMusic();

                // Editor timeline scrub can leave this stuck true if End never fired — mute all cine music.
                IsAudioScrubbing = false;

                // Editor scrub leaves pinned particle overlays in the GPU pool; clear before play.
                VulkanRasterManager.ClearAllScrubParticleOverlays();

                ActivePlaybackCount++;
                CurrentTime = UsePlayRange ? GetResolvedPlayRangeIn() : 0f;
                CineCinematicTrack.ClearApplyStack();
                if (PlaybackContext is CinePlaybackContext playCtx)
                    playCtx.CinematicNestLevel = 0;
                ResetEventTracks();
                foreach (var track in Tracks) track.OnPlaybackStart(PlaybackContext);
            }

            State = CinePlaybackState.Playing;
            if (wasStopped)
            {
                // Evaluate t=0 immediately so the first camera key is on screen before the
                // next Update(), which may carry a multi-second hitch dt from scene load.
                ApplyAllTracks(CurrentTime, PlaybackContext);
                _skipNextTimeAdvance = true;
            }
            if (resuming)
            {
                foreach (var track in Tracks)
                    track.Resume();
            }
        }

        /// <summary>Pause playback at the current position.</summary>
        public void Pause()
        {
            if (State == CinePlaybackState.Playing)
            {
                // Keep ActivePlaybackCount so IsAnyPlaying stays true while frozen
                // (camera / listener / HUD still treat the cinematic as active).
                State = CinePlaybackState.Paused;
                foreach (var track in Tracks) track.Pause();
            }
        }

        /// <summary>Stop playback and reset to the beginning.</summary>
        public void Stop()
        {
            if (State == CinePlaybackState.Playing || State == CinePlaybackState.Paused)
            {
                ActivePlaybackCount--;
            }
            State = CinePlaybackState.Stopped;
            // Keep the playhead on-screen when a play range is active (0 is often scrolled away).
            CurrentTime = UsePlayRange ? GetResolvedPlayRangeIn() : 0f;
            _skipNextTimeAdvance = false;
            foreach (var track in Tracks) track.OnPlaybackStop(PlaybackContext);
            foreach (var track in Tracks) track.Stop();
            ResetEventTracks();
            GameManager.ResetTimeScale();

            // Natural end (FinishPlayback) honors StopAtEndOfCine so music can persist into
            // gameplay. Manual Stop (editor Stop button, abort, skip teardown without commit)
            // must always silence — including music handed off when StopAtEndOfCine is false.
            if (!CommittingFinalState)
                CineAudioTrack.StopAllActive();
            CineVideoTrack.StopAllActive();
            CineScreenColorTrack.StopAllActive();
            CineTextTrack.StopAllActive();

            // Narration VO always ends with the cinematic; music tracks honor StopAtEndOfCine
            // (false → music keeps playing until the next cinematic starts, another music
            // track Plays, or StopAllActive / leave play mode).
            GameManager.ActiveNarrationText = null;
            GameManager.ActiveNarrationProgress = 0f;

            if (ReferenceEquals(GameManager.ActiveCinematic, this))
            {
                GameManager.ActiveCinematic = null;
                GameManager.ActiveCinematicContext = null;
            }

            // Failsafe: restore host camera if a track activated one but nothing cleared the stash.
            if (PlaybackContext is CinePlaybackContext ctx && ctx.Camera3DStashed)
                ctx.RestoreHostCamera(ctx.SavedActiveCamera3D);
        }

        /// <summary>Jump to a specific time without changing the playback state.</summary>
        /// <param name="applyTracks">
        /// When false, only the playhead time moves (editor Edit Mode scrubbing).
        /// When true (default), tracks are re-applied at the new time.
        /// </param>
        public void Seek(float time, object? context = null, bool applyTracks = true)
        {
            float max = GetEffectiveDuration();
            if (UsePlayRange)
            {
                float inn = GetResolvedPlayRangeIn();
                float outt = GetResolvedPlayRangeOut();
                CurrentTime = Math.Clamp(time, inn, outt);
            }
            else
            {
                CurrentTime = Math.Clamp(time, 0f, max);
            }

            if (applyTracks)
            {
                SuppressOneShotEvents = true;
                try
                {
                    ResetEventTracks();

                    // Use provided context or fall back to the stored PlaybackContext
                    object? effectiveContext = context ?? PlaybackContext;
                    if (effectiveContext is CinePlaybackContext playback)
                        playback.Cinematic = this;
                    ApplyAllTracks(CurrentTime, effectiveContext);
                }
                finally
                {
                    SuppressOneShotEvents = false;
                }
            }

            OnTimeChanged?.Invoke(CurrentTime);
        }

        /// <summary>
        /// Applies tracks at <paramref name="time"/> without moving the editor playhead or firing <see cref="OnTimeChanged"/>.
        /// Used by offline MP4 export so the Scene View / timeline stay frozen.
        /// </summary>
        public void ApplyTracksAtTime(float time, object? context = null)
        {
            SuppressOneShotEvents = true;
            try
            {
                object? effectiveContext = context ?? PlaybackContext;
                bool offlineExport = effectiveContext is CinePlaybackContext { OfflineExport: true };

                // Offline export advances sequentially — do not reset trigger state every frame.
                if (!offlineExport)
                    ResetEventTracks();

                if (effectiveContext is CinePlaybackContext playback)
                    playback.Cinematic = this;
                ApplyAllTracks(time, effectiveContext);

                if (effectiveContext is CinePlaybackContext exportCtx && exportCtx.OfflineExport)
                    SyncOfflineExportCamera(time, exportCtx);
            }
            finally
            {
                SuppressOneShotEvents = false;
            }
        }

        /// <summary>
        /// Prepare tracks for offline MP4 export (camera stash, skeletal baselines, etc.).
        /// Does not change editor playhead or <see cref="State"/>.
        /// </summary>
        public void BeginOfflineExport(CinePlaybackContext context)
        {
            PlaybackContext = context;
            context.Cinematic = this;
            // Scrub overlays from timeline seeking must not appear in the MP4.
            VulkanRasterManager.ClearAllScrubParticleOverlays();
            // Editor camera may be far from the opening shot — drop wet-map history so
            // persist-Y cannot stamp dark rectangular basins on the export ground.
            RainWeatherGpu.Current?.InvalidateWetHistory();
            ResetEventTracks();
            foreach (var track in Tracks)
            {
                if (IsTrackAudible(track))
                    track.OnPlaybackStart(context);
            }
        }

        /// <summary>Tear down offline export track state and restore scene poses / host camera.</summary>
        public void EndOfflineExport(CinePlaybackContext context)
        {
            foreach (var track in Tracks)
                track.OnPlaybackStop(context);
            foreach (var track in Tracks)
                track.Stop();
            ResetEventTracks();
        }

        /// <summary>
        /// Pick the render camera for offline export (mirrors Play + Preview Camera selection).
        /// Skipped when a camera-shot director track is active — it sets the override in Apply.
        /// </summary>
        public void SyncOfflineExportCamera(float time, CinePlaybackContext context)
        {
            if (HasAudibleCameraShotTrack())
                return;

            Cine3DNodeTrack? chosen = null;
            CameraComponent? chosenCam = null;
            GraphNode? chosenNode = null;

            foreach (var track in Tracks)
            {
                if (track is not Cine3DNodeTrack nodeTrack || !IsTrackAudible(nodeTrack))
                    continue;
                if (nodeTrack.KeyframeCount == 0)
                    continue;

                GraphNode? node = nodeTrack.ResolveNode(context);
                CameraComponent? cam = Cine3DNodeTrack.FindCameraOnNode(node);
                if (cam == null)
                    continue;

                if (chosen == null || nodeTrack.ActivateCamera)
                {
                    chosen = nodeTrack;
                    chosenCam = cam;
                    chosenNode = node;
                    if (nodeTrack.ActivateCamera)
                        break;
                }
            }

            if (chosen == null || chosenCam == null || chosenNode == null)
                return;

            // Ensure the active camera node's pose matches this export time before render.
            chosen.Evaluate(time).ApplyTo(chosenNode);

            if (!context.Camera3DStashed)
            {
                context.SavedActiveCamera3D = context.CaptureActiveCamera3D();
                context.Camera3DStashed = true;
            }

            context.ApplyCinematicCameraOverride(chosenCam);
        }

        /// <summary>
        /// Skip to the playback end: apply the final moment (continuous tracks + remaining one-shots),
        /// then stop. Same path as natural completion.
        /// </summary>
        public void SkipToEnd()
        {
            if (State != CinePlaybackState.Playing && State != CinePlaybackState.Paused)
                return;

            FinishPlayback(PlaybackContext);
        }

        /// <summary>True when Left Mouse or Space was pressed this frame (skip input).</summary>
        public static bool WantsSkipInput()
        {
            return Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space)
                || Virtual3D.Input.GameInput.IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left);
        }

        /// <summary>
        /// Apply end time (fires remaining event/script keyframes, snaps continuous tracks),
        /// then stop. Continuous animated state is kept; camera/narration/time-scale tear down as usual.
        /// </summary>
        private void FinishPlayback(object? context)
        {
            object? effectiveContext = context ?? PlaybackContext;
            CurrentTime = GetPlaybackEndTime();

            CommittingFinalState = true;
            try
            {
                ApplyAllTracks(CurrentTime, effectiveContext);
                Stop();
            }
            finally
            {
                CommittingFinalState = false;
            }

            OnCompleted?.Invoke();
        }

        public float GetResolvedPlayRangeIn() => Math.Max(0f, PlayRangeIn);

        public float GetResolvedPlayRangeOut()
        {
            float dur = GetEffectiveDuration();
            float outt = PlayRangeOut > 0.01f ? PlayRangeOut : dur;
            float inn = GetResolvedPlayRangeIn();
            if (outt <= inn + 0.01f)
                outt = Math.Min(dur, inn + 0.1f);
            return Math.Min(dur, outt);
        }

        /// <summary>
        /// Clamp the playhead into the active play range after In/Out changes.
        /// While playing, avoids landing exactly on Out (which would end playback on the next tick).
        /// </summary>
        public void EnsurePlayheadInPlayRange()
        {
            if (!UsePlayRange) return;

            float inn = GetResolvedPlayRangeIn();
            float outt = GetResolvedPlayRangeOut();
            if (outt <= inn + 0.01f) return;

            float prev = CurrentTime;
            float maxT = State == CinePlaybackState.Playing
                ? Math.Max(inn, outt - 0.001f)
                : outt;
            float clamped = Math.Clamp(CurrentTime, inn, maxT);
            if (Math.Abs(clamped - prev) < 0.0001f)
                return;

            CurrentTime = clamped;
            if (State == CinePlaybackState.Playing && CurrentTime < prev - 0.0001f)
                ResetEventTracks();
            OnTimeChanged?.Invoke(CurrentTime);
        }

        /// <summary>True when an audible camera-shot director track is present.</summary>
        public bool HasAudibleCameraShotTrack()
        {
            foreach (var track in Tracks)
            {
                if (track is CineCameraShotTrack shot && IsTrackAudible(shot) && shot.KeyframeCount > 0)
                    return true;
            }
            return false;
        }

        /// <summary>Get the effective duration (auto-calculated or manual).</summary>
        public float GetEffectiveDuration()
        {
            if (!AutoDuration) return Duration;

            float maxDuration = 0.1f; // Sensible floor for empty timelines
            foreach (var track in Tracks)
            {
                if (track.Duration > maxDuration)
                    maxDuration = track.Duration;
            }
            return maxDuration;
        }

        /// <summary>
        /// Latest content end across tracks that have keyframes (clip tails included where
        /// <see cref="CineTrackBase.Duration"/> reports them). Empty cine → 0.
        /// Audio tracks longer than 10s are ignored (treated as background music).
        /// </summary>
        public float GetLastKeyframeEndTime()
        {
            const float musicAudioIgnoreSeconds = 10f;
            float max = 0f;
            bool any = false;
            foreach (var track in Tracks)
            {
                if (track == null || track.KeyframeCount <= 0)
                    continue;

                float end = track.Duration;
                if (track is CineAudioTrack && end > musicAudioIgnoreSeconds)
                    continue;

                any = true;
                if (end > max)
                    max = end;
            }
            return any ? max : 0f;
        }

        /// <summary>
        /// Sets <see cref="Duration"/> to <paramref name="paddingSeconds"/> after the last keyframe end
        /// and switches to manual length (<see cref="AutoDuration"/> = false).
        /// </summary>
        public void FitDurationToLastKeyframe(float paddingSeconds = 0.1f)
        {
            float pad = Math.Max(0f, paddingSeconds);
            Duration = Math.Max(0.1f, GetLastKeyframeEndTime() + pad);
            AutoDuration = false;
        }

        /// <summary>
        /// Playback end time. Matches the timeline Length / auto duration so Play
        /// continues through music, video, and text clip extents — not just the last
        /// discrete keyframe (which for audio is often only the Play trigger, and for
        /// text is the first credits block).
        /// When a play range is active, ends at Out.
        /// </summary>
        public float GetPlaybackEndTime()
        {
            if (UsePlayRange)
                return GetResolvedPlayRangeOut();

            return Math.Max(0.1f, GetEffectiveDuration());
        }

        // ── Update Loop ────────────────────────────────

        /// <summary>
        /// Advance playback by deltaTime seconds. Call this every frame.
        /// </summary>
        public void Update(float deltaTime, object? context = null)
        {
            if (State != CinePlaybackState.Playing) return;

            // Use provided context or fall back to stored one
            object? effectiveContext = context ?? PlaybackContext;
            if (effectiveContext != null)
                PlaybackContext = effectiveContext;

            if (_skipNextTimeAdvance)
            {
                _skipNextTimeAdvance = false;
                ApplyAllTracks(CurrentTime, effectiveContext);
                OnTimeChanged?.Invoke(CurrentTime);
                return;
            }

            float dt = Math.Min(Math.Max(0f, deltaTime), MaxUpdateDelta);
            CurrentTime += dt * PlaybackSpeed;

            // Play-range In/Out may have moved since last frame — stay inside the window.
            if (UsePlayRange)
            {
                float inn = GetResolvedPlayRangeIn();
                if (CurrentTime < inn)
                {
                    CurrentTime = inn;
                    ResetEventTracks();
                }
            }

            float endTime = GetPlaybackEndTime();

            if (CurrentTime >= endTime)
            {
                if (UsePlayRange && LoopPlayRange)
                {
                    CurrentTime = GetResolvedPlayRangeIn();
                    ResetEventTracks();
                }
                else if (!UsePlayRange && IsLooping)
                {
                    CurrentTime = 0f;
                    ResetEventTracks();
                }
                else
                {
                    // Hit the last keyframe/content once, then restore pre-cine state.
                    FinishPlayback(effectiveContext);
                    return;
                }
            }

            ApplyAllTracks(CurrentTime, effectiveContext);
            OnTimeChanged?.Invoke(CurrentTime);
        }

        // ── Track Management ───────────────────────────

        /// <summary>Editor lane height for folder headers (must match left track list).</summary>
        public const float EditorFolderHeaderHeight = 28f;

        /// <summary>Editor lane height for track rows (must match left track list / timeline).</summary>
        public const float EditorTrackRowHeight = 40f;

        /// <summary>
        /// Builds the editor left/right lane order: optional folder headers + tracks.
        /// Both the track list and timeline must use this so rows stay aligned.
        /// </summary>
        public List<CineEditorLane> BuildEditorLanes()
        {
            var result = new List<CineEditorLane>();
            var collapsed = new HashSet<string>(CollapsedFolders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var groups = Tracks
                .Select((t, i) => (track: t, index: i))
                .GroupBy(x => string.IsNullOrWhiteSpace(x.track.FolderName) ? "" : x.track.FolderName.Trim())
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups)
            {
                string folder = group.Key;
                if (!string.IsNullOrEmpty(folder))
                {
                    result.Add(new CineEditorLane
                    {
                        IsFolderHeader = true,
                        FolderName = folder,
                        Height = EditorFolderHeaderHeight
                    });
                    if (collapsed.Contains(folder))
                        continue;
                }

                foreach (var item in group.OrderBy(x => x.index))
                {
                    result.Add(new CineEditorLane
                    {
                        Track = item.track,
                        FolderName = folder,
                        Height = EditorTrackRowHeight
                    });
                }
            }

            return result;
        }

        /// <summary>Total height of all editor lanes (no time-ruler).</summary>
        public float GetEditorLanesHeight()
        {
            float h = 0f;
            foreach (var lane in BuildEditorLanes())
                h += lane.Height;
            return h;
        }

        /// <summary>Add a track to this cinematic.</summary>
        public void AddTrack(CineTrackBase track)
        {
            Tracks.Add(track);
        }

        /// <summary>Remove a track by reference.</summary>
        public bool RemoveTrack(CineTrackBase track)
        {
            return Tracks.Remove(track);
        }

        /// <summary>Remove a track by index.</summary>
        public void RemoveTrackAt(int index)
        {
            if (index >= 0 && index < Tracks.Count)
                Tracks.RemoveAt(index);
        }

        /// <summary>Move a track up in the list (lower index = rendered first).</summary>
        public void MoveTrackUp(int index)
        {
            if (index > 0 && index < Tracks.Count)
            {
                var track = Tracks[index];
                Tracks.RemoveAt(index);
                Tracks.Insert(index - 1, track);
            }
        }

        /// <summary>Move a track down in the list.</summary>
        public void MoveTrackDown(int index)
        {
            if (index >= 0 && index < Tracks.Count - 1)
            {
                var track = Tracks[index];
                Tracks.RemoveAt(index);
                Tracks.Insert(index + 1, track);
            }
        }

        /// <summary>Find a track by name.</summary>
        public CineTrackBase? FindTrack(string name)
        {
            foreach (var track in Tracks)
            {
                if (track.Name == name) return track;
            }
            return null;
        }

        // ── Internal ───────────────────────────────────

        private void ApplyAllTracks(float time, object? context = null)
        {
            // Prefer a real playback context so nested NestLevel / camera stash work.
            // Falling back to `this` (GameCine) skips NestLevel++ and breaks overlapping nests.
            object? effectiveContext = context ?? PlaybackContext;
            if (effectiveContext == null)
                effectiveContext = GameManager.ActiveCinematicContext;
            if (effectiveContext == null)
                effectiveContext = this;
            if (effectiveContext is not CinePlaybackContext
                && PlaybackContext is CinePlaybackContext storedCtx)
                effectiveContext = storedCtx;

            if (effectiveContext is CinePlaybackContext playbackCtx)
                playbackCtx.Cinematic = this;

            // Register early so shot tracks can resolve sibling camera tracks during Apply.
            GameManager.ActiveCinematic = this;
            if (effectiveContext is CinePlaybackContext playbackCtx2)
                GameManager.ActiveCinematicContext = playbackCtx2;

            // Aggregate time-scale windows across all time tracks (latest start wins).
            if (State == CinePlaybackState.Playing)
            {
                float scale = 1f;
                float bestStart = float.NegativeInfinity;
                bool hasTimeTrack = false;
                foreach (var track in Tracks)
                {
                    if (track is not CineTimeTrack timeTrack) continue;
                    hasTimeTrack = true;
                    if (!IsTrackAudible(timeTrack)) continue;
                    var active = timeTrack.FindActiveKeyframe(time);
                    if (active == null) continue;
                    if (active.Time >= bestStart)
                    {
                        bestStart = active.Time;
                        scale = active.TimeFactor;
                    }
                }
                if (hasTimeTrack)
                    GameManager.TimeScale = scale;
            }

            foreach (var track in Tracks)
            {
                if (track is CineCinematicTrack)
                    continue;
                if (IsTrackAudible(track))
                    track.Apply(time, effectiveContext);
            }

            // Nested clips: earlier start first, then re-apply the latest-starting active
            // nest so overlapping sibling tracks (OpeningFull BirdFlyBy → NyBridge_Opening)
            // cannot leave shared Camera 1 on the ending clip's last/restored pose.
            var nested = new List<(CineCinematicTrack Track, float Start)>();
            foreach (var track in Tracks)
            {
                if (track is not CineCinematicTrack cinematicTrack || !IsTrackAudible(track))
                    continue;
                var clip = cinematicTrack.FindClipAt(time) ?? cinematicTrack.ActiveClip;
                float start = clip?.Time ?? float.MaxValue;
                nested.Add((cinematicTrack, start));
            }
            nested.Sort((a, b) => a.Start.CompareTo(b.Start));
            foreach (var (cinematicTrack, _) in nested)
                cinematicTrack.Apply(time, effectiveContext);

            CineCinematicTrack? winner = null;
            float winnerStart = float.NegativeInfinity;
            foreach (var (cinematicTrack, _) in nested)
            {
                var active = cinematicTrack.ActiveClip;
                if (active == null || cinematicTrack.ActiveNestedCine == null)
                    continue;
                if (active.Time >= winnerStart)
                {
                    winnerStart = active.Time;
                    winner = cinematicTrack;
                }
            }
            winner?.ReapplyActiveNested(time, effectiveContext);

            // Listener is synced once per frame after EventRunner (GameAudio.SyncListenerForFrame).
            // Still refresh here so scrubbing / Apply without a full graph tick hears the new pose.
            Virtual3D.Audio.GameAudio.SyncListenerForFrame();
        }

        /// <summary>Reset one-shot / event firing so a nested clip or seek can re-evaluate.</summary>
        public void ResetOneShotTracks() => ResetEventTracks();

        /// <summary>
        /// Start this cinematic as a nested clip of a parent timeline.
        /// Does not change <see cref="State"/> or <see cref="ActivePlaybackCount"/>.
        /// </summary>
        public void BeginNestedPlayback(object? context)
        {
            // Mark as playing so audio / video / time tracks treat this like a live cine,
            // without touching ActivePlaybackCount (the parent already owns that).
            State = CinePlaybackState.Playing;
            CurrentTime = 0f;

            var playback = context as CinePlaybackContext
                ?? GameManager.ActiveCinematicContext
                ?? PlaybackContext as CinePlaybackContext;
            if (playback != null)
            {
                playback.Cinematic = this;
                playback.CinematicNestLevel++;
                GameManager.ActiveCinematicContext = playback;
            }

            GameManager.ActiveCinematic = this;
            ResetEventTracks();
            foreach (var track in Tracks)
            {
                if (IsTrackAudible(track))
                    track.OnPlaybackStart(playback ?? context);
            }
        }

        /// <summary>
        /// Evaluate nested tracks at a local time. This cine stays
        /// <see cref="GameManager.ActiveCinematic"/> for the rest of the frame so
        /// SceneView / shot tracks / audio resolve against the clip that is actually playing.
        /// <see cref="CurrentTime"/> is set first so listener / camera re-eval
        /// (<c>SyncListenerForFrame</c>) uses the nested playhead, not t=0.
        /// </summary>
        public void ApplyNested(float localTime, object? context)
        {
            CurrentTime = Math.Max(0f, localTime);
            ApplyAllTracks(CurrentTime, context);
        }

        /// <summary>
        /// Full editor scrub of this cinematic: every audible track (poses, PP, sprites,
        /// audio scrub, particle one-shot scrub, and nested cinematic clips).
        /// Game-event tracks are skipped so scrubbing does not fire gameplay.
        /// Used when a parent timeline scrub applies sub-cines under Edit Mode.
        /// </summary>
        public void ApplyForEditorScrub(float time, object? context = null)
        {
            CurrentTime = Math.Max(0f, time);
            object? effectiveContext = context ?? this;
            if (effectiveContext is CinePlaybackContext playbackCtx)
                playbackCtx.Cinematic = this;

            GameManager.ActiveCinematic = this;
            if (effectiveContext is CinePlaybackContext playbackCtx2)
                GameManager.ActiveCinematicContext = playbackCtx2;

            // Poses / visuals / audio first so one-shot scrub can sample world matrices.
            foreach (var track in Tracks)
            {
                if (track is CineCinematicTrack or CineParticleOneShotTrack or CineGameEventTrack)
                    continue;
                if (!IsTrackAudible(track))
                    continue;

                track.Apply(CurrentTime, effectiveContext);

                if (IsAudioScrubbing && track is CineAudioTrack or CineNarrationTrack)
                    track.ScrubAudio(CurrentTime, effectiveContext);
            }

            void ApplyPosesAt(float poseTime)
            {
                foreach (var track in Tracks)
                {
                    if (track is not (Cine3DNodeTrack or CineSkeletalAnimTrack
                        or CineCameraTrack or CineCameraShotTrack))
                        continue;
                    if (!IsTrackAudible(track))
                        continue;
                    track.Apply(poseTime, effectiveContext);
                }
            }

            foreach (var track in Tracks)
            {
                if (track is CineParticleOneShotTrack oneShot && IsTrackAudible(track))
                    oneShot.ScrubPreview(CurrentTime, effectiveContext, ApplyPosesAt);
            }

            foreach (var track in Tracks)
            {
                if (track is CineCinematicTrack cinematicTrack && IsTrackAudible(track))
                    cinematicTrack.ApplyForScrub(CurrentTime, effectiveContext);
            }

            Virtual3D.Audio.GameAudio.SyncListenerForFrame();
        }

        /// <summary>
        /// Stop nested playback. When another nested clip is still live (overlapping sibling
        /// cinematic tracks), skip scene pose restore so shared nodes (Camera 1) keep the
        /// remaining nest's animation.
        /// </summary>
        public void EndNestedPlayback(object? context)
        {
            var playback = context as CinePlaybackContext
                ?? GameManager.ActiveCinematicContext
                ?? PlaybackContext as CinePlaybackContext;

            // NestLevel not decremented yet: >1 ⇒ a sibling nest still owns shared nodes.
            bool siblingsRemain = playback != null && playback.CinematicNestLevel > 1;
            if (siblingsRemain && playback != null)
                playback.SuppressNestedPoseRestore = true;

            State = CinePlaybackState.Stopped;
            CurrentTime = 0f;
            try
            {
                object? stopCtx = playback ?? context;
                foreach (var track in Tracks)
                    track.OnPlaybackStop(stopCtx);
                foreach (var track in Tracks)
                    track.Stop();
                ResetEventTracks();
            }
            finally
            {
                if (playback != null)
                    playback.SuppressNestedPoseRestore = false;
            }

            if (ReferenceEquals(GameManager.ActiveCinematic, this))
            {
                GameManager.ActiveCinematic = null;
                // Keep the shared playback context so SceneView does not fall through to FPS
                // while another nested clip is still applying this frame / next frames.
                if (playback == null || playback.CinematicNestLevel <= 1)
                    GameManager.ActiveCinematicContext = null;
            }

            if (playback != null)
                playback.CinematicNestLevel = Math.Max(0, playback.CinematicNestLevel - 1);
        }

        private void ResetEventTracks()
        {
            foreach (var track in Tracks)
            {
                if (track is CineEventTrack eventTrack)
                    eventTrack.ResetPlayback();
                else if (track is CineParticleTrack particleTrack)
                    particleTrack.TriggerTrack.ResetPlayback();
                else if (track is CineAudioTrack audioTrack)
                    audioTrack.TriggerTrack.ResetPlayback();
                else if (track is CineCinematicTrack cinematicTrack)
                    cinematicTrack.ResetNestedOneShots();
            }
        }

        // ── Serialization ──────────────────────────────

        public static JsonSerializerOptions CreateJsonOptions(bool writing = true)
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNameCaseInsensitive = true
            };
            options.Converters.Add(new Virtual3D.Core.Vector2Converter());
            options.Converters.Add(new Virtual3D.Core.Vector3Converter());
            options.Converters.Add(new Virtual3D.Core.Vector4Converter());
            options.Converters.Add(new CineAudioTriggerTrackJsonConverter());
            return options;
        }

        /// <summary>Save the cinematic to a JSON file.</summary>
        public void Save(string path)
        {
            string json = JsonSerializer.Serialize(this, CreateJsonOptions());
            File.WriteAllText(path, json);
        }

        /// <summary>Load a cinematic from a JSON string.</summary>
        public static GameCine? Load(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<GameCine>(json, CreateJsonOptions());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameCine] Failed to load cinematic: {ex.Message}");
                if (ex.InnerException != null)
                    Console.WriteLine($"[GameCine] Inner: {ex.InnerException.Message}");
                return null;
            }
        }

        /// <summary>
        /// Validates that all objects referenced by tracks in this cinematic exist in the given map.
        /// Returns true if valid, or the name of the first missing object if invalid.
        /// </summary>
        public (bool isValid, string? missingObject) ValidateObjects(GameMap map)
        {
            foreach (var track in Tracks)
            {
                if (track is CineSpriteTrack spriteTrack)
                {
                    var sprite = map.FindObject<GameSprite>(spriteTrack.SpriteName);
                    if (sprite == null)
                    {
                        return (false, spriteTrack.SpriteName);
                    }
                }
            }
            return (true, null);
        }

        /// <summary>Load a cinematic from a file path.</summary>
        public static GameCine? LoadFromFile(string path)
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return Load(json);
        }
    }
}
