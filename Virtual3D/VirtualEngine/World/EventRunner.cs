using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    /// <summary>Portable snapshot of an in-flight <see cref="EventRunner"/> for save/load.</summary>
    public sealed class EventRunnerSnapshot
    {
        public string? EventPath { get; set; }
        /// <summary>Index into the event's action list to resume from (current or next pending).</summary>
        public int ActionIndex { get; set; }
        public float WaitTimer { get; set; }
        /// <summary>True when the runner was blocked on the action at <see cref="ActionIndex"/>.</summary>
        public bool IsBlocking { get; set; }
        /// <summary>When blocked on <see cref="GameActionType.StartConversation"/>, mid-dialogue resume data.</summary>
        public ConversationRuntimeSnapshot? Conversation { get; set; }
    }

    public class EventRunner : GameObject
    {
        private readonly List<GameAction> _actions = new();
        private Queue<GameAction> _queue = new Queue<GameAction>();
        private float _waitTimer = 0;
        private GameAction? _currentAction;
        private GameMap? _map;
        private GameGraph? _graph;
        private GameCine? _activeCine;
        private EventRunner? _subRunner;
        private CustomEvent? _activeCustomEvent;
        private CustomEventContext? _customEventContext;
        private bool _isBlocking = false;
        private string? _eventPath;
        private int _waitInteractionGeneration;
        private bool _running = true;
        /// <summary>UI that received the current Fade In/Out (may differ from CurrentUI).</summary>
        private GameUI? _fadeHost;
        private bool _waitingOnDisplayText;
        /// <summary>Set when a save restored a StartConversation wait before the HUD existed.</summary>
        private ConversationRuntimeSnapshot? _pendingConversationResume;
        private bool _awaitingConversationMount;

        /// <summary>True while this runner is still registered with <see cref="GlobalEventHost"/>.</summary>
        public bool IsRunning => _running;

        /// <summary>Asset path this runner was started from, if any.</summary>
        public string? EventPath => _eventPath;

        private List<GameObject>? HostTimeObjects =>
            _map != null ? _map.GameTimeObjects : _graph?.GameTimeObjects;

        public EventRunner(GameMap map, GameEvent ev, string? eventPath = null, bool deferStart = false)
        {
            _map = map;
            _eventPath = eventPath;
            Init(ev, deferStart);
        }

        public EventRunner(GameGraph graph, GameEvent ev, string? eventPath = null, bool deferStart = false)
        {
            _graph = graph;
            _eventPath = eventPath;
            Init(ev, deferStart);
        }

        private void Init(GameEvent ev, bool deferStart = false)
        {
            Name = $"EventRunner_{ev.EventID}";
            IsEditorTransient = true; // Don't save this to the map/scene file

            // Isolate a copy of the action list so this runner never shares mutable
            // GameAction instances with EventPrecache or another runner.
            _actions.Clear();
            GameEvent isolated = CloneEventGraph(ev);
            if (isolated.Actions != null)
                _actions.AddRange(isolated.Actions);
            if (!deferStart)
            {
                RebuildQueueFrom(0);
                _running = true;
                GlobalEventHost.Register(this);
            }
        }

        private static GameEvent CloneEventGraph(GameEvent? source)
        {
            if (source == null)
                return new GameEvent();
            try
            {
                var options = new System.Text.Json.JsonSerializerOptions();
                options.Converters.Add(new Vector2Converter());
                options.Converters.Add(new Vector3Converter());
                options.Converters.Add(new Vector4Converter());
                string json = System.Text.Json.JsonSerializer.Serialize(source, options);
                return System.Text.Json.JsonSerializer.Deserialize<GameEvent>(json, options) ?? new GameEvent();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EventRunner] Event clone failed, using live actions: {ex.Message}");
                return source;
            }
        }

        /// <summary>Capture path + resume index for save games. Null when this runner has no asset path.</summary>
        public EventRunnerSnapshot? CaptureSnapshot()
        {
            if (string.IsNullOrWhiteSpace(_eventPath) || !_running)
                return null;

            int index = ResolveResumeActionIndex();
            ConversationRuntimeSnapshot? conv = null;
            if (_isBlocking && _currentAction?.Type == GameActionType.StartConversation)
                conv = ConversationRuntime.CaptureSnapshot();

            return new EventRunnerSnapshot
            {
                EventPath = _eventPath,
                ActionIndex = index,
                WaitTimer = _waitTimer,
                IsBlocking = _isBlocking && _currentAction != null,
                Conversation = conv
            };
        }

        private int ResolveResumeActionIndex()
        {
            if (_currentAction != null)
            {
                int cur = _actions.IndexOf(_currentAction);
                if (cur >= 0)
                    return cur;
            }

            if (_queue.Count > 0)
            {
                int next = _actions.IndexOf(_queue.Peek());
                if (next >= 0)
                    return next;
            }

            return _actions.Count;
        }

        private void ApplySnapshot(EventRunnerSnapshot snap)
        {
            int index = Math.Clamp(snap.ActionIndex, 0, _actions.Count);
            RebuildQueueFrom(index);
            _waitTimer = Math.Max(0f, snap.WaitTimer);
            _currentAction = null;
            _isBlocking = false;
            _running = true;
            GlobalEventHost.Register(this);

            // Resume a blocking wait/interaction without re-firing side effects of ExecuteAction.
            if (snap.IsBlocking && _queue.Count > 0)
            {
                _currentAction = _queue.Dequeue();
                _isBlocking = true;
                if (_currentAction.Type == GameActionType.Wait
                    || _currentAction.Type == GameActionType.WaitUntilInteraction
                    || _currentAction.Type == GameActionType.WaitUntilRegister)
                {
                    if (_waitTimer <= 0f && _currentAction.Duration > 0f)
                        _waitTimer = _currentAction.Duration;
                }
                else if (_currentAction.Type == GameActionType.StartConversation)
                {
                    // HUD is usually not ready yet during ApplyLoadedSave — mount after play HUD starts.
                    _pendingConversationResume = snap.Conversation;
                    _awaitingConversationMount = true;
                }
            }
        }

        /// <summary>
        /// After save load remounts the play HUD, resume any StartConversation waits
        /// (mid-dialogue snapshot, or restart from root if the snapshot was missing).
        /// </summary>
        public static void ResumePendingConversations()
        {
            foreach (EventRunner runner in GlobalEventHost.ActiveRunners)
                runner.TryMountPendingConversation();
        }

        private void TryMountPendingConversation()
        {
            if (!_awaitingConversationMount || _currentAction?.Type != GameActionType.StartConversation)
                return;

            var graph = _graph ?? CurrentScene.Graph;
            var hud = SceneHudRuntime.Current;
            string? uiPath = _pendingConversationResume?.ConversationUiPath ?? graph?.ConversationUI;
            string? convPath = _pendingConversationResume?.ConversationPath ?? _currentAction.ConversationPath;

            // Snapshot may predate ConversationUiPath — fill from the scene.
            if (_pendingConversationResume != null
                && string.IsNullOrWhiteSpace(_pendingConversationResume.ConversationUiPath)
                && !string.IsNullOrWhiteSpace(uiPath))
            {
                _pendingConversationResume.ConversationUiPath = uiPath;
            }

            bool started = false;
            if (_pendingConversationResume != null)
                started = ConversationRuntime.ResumeFromSnapshot(_pendingConversationResume, graph);

            if (!started && hud != null && !string.IsNullOrEmpty(uiPath) && !string.IsNullOrEmpty(convPath))
            {
                started = ConversationRuntime.Start(hud, uiPath, convPath!, graph: graph);
                if (started)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Re-started conversation '{convPath}' after load (no mid-node snapshot).");
            }

            _pendingConversationResume = null;
            _awaitingConversationMount = false;

            if (!started)
            {
                Console.WriteLine("[EventRunner] Failed to remount conversation after load — unblocking StartConversation.");
                _isBlocking = false;
            }
        }

        /// <summary>
        /// Loads and starts an event on the global host (persists beyond the cinematic / action that fired it).
        /// </summary>
        public static EventRunner? Start(string? eventPath, GameGraph? graph = null, GameMap? map = null)
        {
            if (string.IsNullOrWhiteSpace(eventPath))
                return null;

            graph ??= CurrentScene.Graph;
            map ??= GameManager.CurrentMap;

            try
            {
                EventPrecache.Precache(eventPath);
                var ev = EventPrecache.GetOrLoadEvent(eventPath);
                if (ev == null)
                {
                    Console.WriteLine($"[EventRunner] Failed to load event '{eventPath}'.");
                    return null;
                }

                if (graph != null)
                {
                    var runner = new EventRunner(graph, ev, eventPath);
                    // Run until first block so PostEvent / CompleteEvent side-effects
                    // (e.g. AddQuest) land in the same call — not deferred a frame.
                    runner.PumpUntilBlockedOrDone();
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Started global '{eventPath}'.");
                    return runner;
                }

                if (map != null)
                {
                    var runner = new EventRunner(map, ev, eventPath);
                    runner.PumpUntilBlockedOrDone();
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Started global '{eventPath}'.");
                    return runner;
                }

                Console.WriteLine($"[EventRunner] Cannot start '{eventPath}' — no GameGraph or GameMap host.");
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EventRunner] Failed to start event '{eventPath}': {ex.Message}");
                return null;
            }
        }

        /// <summary>Snapshots every active global event runner that has an asset path.</summary>
        public static List<EventRunnerSnapshot> ExportActiveSnapshots()
        {
            var list = new List<EventRunnerSnapshot>();
            foreach (EventRunner runner in GlobalEventHost.ActiveRunners)
            {
                EventRunnerSnapshot? snap = runner.CaptureSnapshot();
                if (snap != null)
                    list.Add(snap);
            }
            return list;
        }

        /// <summary>
        /// Clears active runners and resumes each snapshot on <paramref name="graph"/> (or the current map).
        /// Call after <see cref="Register.Import"/> so branch conditions see restored values.
        /// </summary>
        public static void RestoreSnapshots(IEnumerable<EventRunnerSnapshot>? snapshots, GameGraph? graph = null, GameMap? map = null)
        {
            GlobalEventHost.Clear();
            if (snapshots == null)
                return;

            graph ??= CurrentScene.Graph;
            map ??= GameManager.CurrentMap;

            foreach (EventRunnerSnapshot snap in snapshots)
            {
                if (snap == null || string.IsNullOrWhiteSpace(snap.EventPath))
                    continue;
                try
                {
                    ResumeFromSnapshot(snap, graph, map);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[EventRunner] Restore '{snap.EventPath}' failed: {ex.Message}");
                }
            }
        }

        private static EventRunner? ResumeFromSnapshot(EventRunnerSnapshot snap, GameGraph? graph, GameMap? map)
        {
            string eventPath = snap.EventPath!;
            EventPrecache.Precache(eventPath);
            GameEvent? ev = EventPrecache.GetOrLoadEvent(eventPath);
            if (ev == null)
            {
                Console.WriteLine($"[EventRunner] Restore failed — missing event '{eventPath}'.");
                return null;
            }

            EventRunner runner;
            if (graph != null)
                runner = new EventRunner(graph, ev, eventPath, deferStart: true);
            else if (map != null)
                runner = new EventRunner(map, ev, eventPath, deferStart: true);
            else
            {
                Console.WriteLine($"[EventRunner] Restore failed — no host for '{eventPath}'.");
                return null;
            }

            runner.ApplySnapshot(snap);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Restored '{eventPath}' at action {snap.ActionIndex}.");
            return runner;
        }

        /// <summary>Stops all active runners whose path matches <paramref name="eventPath"/>.</summary>
        public static int StopByPath(string? eventPath)
        {
            if (string.IsNullOrWhiteSpace(eventPath))
                return 0;

            string key = ResourceManager.NormalizePath(eventPath);
            var matches = GlobalEventHost.ActiveRunners
                .Where(r => !string.IsNullOrEmpty(r._eventPath)
                            && string.Equals(ResourceManager.NormalizePath(r._eventPath!), key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var r in matches)
                r.EndNow();
            return matches.Count;
        }

        /// <summary>Rebuilds the pending action queue starting at <paramref name="startIndex"/> (inclusive).</summary>
        private void RebuildQueueFrom(int startIndex)
        {
            _queue.Clear();
            for (int i = startIndex; i < _actions.Count; i++)
                _queue.Enqueue(_actions[i]);
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (_waitTimer > 0)
                _waitTimer -= dt;

            // Update active cinematic if we have one
            if (_activeCine != null)
            {
                if (_activeCine.PlaybackContext is CinePlaybackContext context)
                {
                    GameManager.ActiveCinematicContext = context;
                    GameManager.ActiveCinematic = _activeCine;
                }

                if (_activeCine.CanBeSkipped
                    && _activeCine.State == CinePlaybackState.Playing
                    && GameCine.WantsSkipInput())
                {
                    _activeCine.SkipToEnd();
                }
                else
                {
                    _activeCine.Update(dt, _activeCine.PlaybackContext);
                }

                if (_activeCine.State == CinePlaybackState.Stopped)
                {
                    _activeCine = null;
                    GameManager.ActiveCinematicContext = null;
                    GameManager.ActiveCinematic = null;
                }
            }

            if (_activeCustomEvent != null && _customEventContext != null)
            {
                _activeCustomEvent.Update(dt, _customEventContext);
                if (_activeCustomEvent.Complete)
                {
                    _activeCustomEvent = null;
                    _customEventContext = null;
                }
            }

            if (_isBlocking)
            {
                // Keep fade progressing even if this runner updates before GameUI.Update.
                if (_currentAction?.Type == GameActionType.FadeIn
                    || _currentAction?.Type == GameActionType.FadeOut)
                {
                    var fadeUi = _fadeHost ?? GameManager.PlayOrCurrentUI;
                    fadeUi?.TickFade(dt);
                }

                if (IsCurrentActionComplete())
                {
                    _isBlocking = false;
                    if (_currentAction?.Type == GameActionType.FadeIn
                        || _currentAction?.Type == GameActionType.FadeOut)
                        _fadeHost = null;
                    _waitingOnDisplayText = false;
                    ProcessNext();
                }
                return;
            }

            if (_currentAction == null && _queue.Count > 0)
            {
                ProcessNext();
            }

            if (_currentAction == null && _queue.Count == 0 && !_isBlocking)
            {
                // Queue empty and no blocks — detach from the global host (survives cine teardown).
                DetachFromHost();
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Finished event: {Name}");
            }
        }

        public override void OnStop()
        {
            base.OnStop();
            if (_activeCine != null)
            {
                _activeCine.Stop();
                _activeCine = null;
            }

            if (_currentAction?.Type == GameActionType.StartConversation)
                ConversationRuntime.Stop(invokeFinished: false);
        }

        private bool IsCurrentActionComplete()
        {
            if (_currentAction == null) return true;
            if (_currentAction.DoNotWait) return true;

            switch (_currentAction.Type)
            {
                case GameActionType.Wait:
                    return _waitTimer <= 0;

                case GameActionType.FadeIn:
                case GameActionType.FadeOut:
                    {
                        // Prefer the host we started; fall back if it was torn down.
                        var fadeUi = _fadeHost ?? GameManager.PlayOrCurrentUI;
                        if (fadeUi == null)
                            return true;
                        return !fadeUi.IsFading;
                    }

                case GameActionType.DisplayText:
                    // Wait only for fade-in to finish (text stays until ClearDisplayText).
                    if (_waitingOnDisplayText)
                        return !GameDisplayText.IsFadingIn;
                    return true;

                case GameActionType.PlayCinematic:
                    return _activeCine == null || _activeCine.State == CinePlaybackState.Stopped;

                case GameActionType.StartEvent:
                    return _subRunner == null || !_subRunner.IsRunning;

                case GameActionType.StartConversation:
                    // Do not complete while waiting for post-load HUD remount.
                    if (_awaitingConversationMount)
                        return false;
                    return !ConversationRuntime.IsActive;

                case GameActionType.CustomEvent:
                    return _activeCustomEvent == null || _activeCustomEvent.Complete;

                case GameActionType.WaitUntilRegister:
                    {
                        if (EvaluateBranchConditionPassed(_currentAction))
                            return true;
                        // Duration > 0 is a timeout; 0 means wait forever.
                        if (_currentAction.Duration > 0f && _waitTimer <= 0f)
                            return true;
                        return false;
                    }

                case GameActionType.WaitUntilInteraction:
                    {
                        if (NodeInteractionSystem.InteractionGeneration > _waitInteractionGeneration
                            && !string.IsNullOrEmpty(_currentAction.ObjectPath)
                            && string.Equals(NodeInteractionSystem.LastInteractedNodeName, _currentAction.ObjectPath, StringComparison.OrdinalIgnoreCase))
                            return true;
                        if (_currentAction.Duration > 0f && _waitTimer <= 0f)
                            return true;
                        return false;
                    }

                default:
                    return true;
            }
        }

        private void ProcessNext()
        {
            if (_queue.Count == 0)
            {
                _currentAction = null;
                return;
            }

            _currentAction = _queue.Dequeue();
            ExecuteAction(_currentAction);
        }

        /// <summary>
        /// Advance non-blocking actions immediately after <see cref="Start"/>.
        /// Stops when blocked (wait / conversation / cine) or the queue is empty.
        /// </summary>
        private void PumpUntilBlockedOrDone()
        {
            const int maxSteps = 64;
            for (int i = 0; i < maxSteps; i++)
            {
                if (!_running)
                    return;
                if (_isBlocking)
                    return;
                if (_currentAction == null && _queue.Count == 0)
                {
                    DetachFromHost();
                    return;
                }
                if (_currentAction == null && _queue.Count > 0)
                    ProcessNext();
                else
                    return;
            }
        }

        /// <summary>Stops this runner immediately — remaining actions are discarded.</summary>
        private void EndNow()
        {
            AbortActions();
            DetachFromHost();
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Ended event: {Name}");
        }

        /// <summary>
        /// Abort without unregistering from <see cref="GlobalEventHost"/> (host already cleared the list).
        /// </summary>
        internal void ForceStop()
        {
            AbortActions();
            _running = false;
            HostTimeObjects?.Remove(this);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Force-stopped event: {Name}");
        }

        private void AbortActions()
        {
            _queue.Clear();
            _currentAction = null;
            _isBlocking = false;
            _waitTimer = 0;
            _subRunner = null;
            _activeCustomEvent = null;
            _customEventContext = null;
            _fadeHost = null;
            _waitingOnDisplayText = false;

            if (_activeCine != null)
            {
                _activeCine.Stop();
                _activeCine = null;
                GameManager.ActiveCinematicContext = null;
                GameManager.ActiveCinematic = null;
            }
        }

        private void DetachFromHost()
        {
            if (!_running)
                return;
            _running = false;
            GlobalEventHost.Unregister(this);
            HostTimeObjects?.Remove(this);
        }

        private void ExecuteAction(GameAction action)
        {
            if (!action.Enabled)
            {
                ProcessNext();
                return;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Executing: {action.Type} ({action.Name})");

            switch (action.Type)
            {
                case GameActionType.Wait:
                    _waitTimer = action.Duration;
                    if (!action.DoNotWait) _isBlocking = true;
                    else ProcessNext();
                    break;

                case GameActionType.PlayMusic:
                    if (!string.IsNullOrEmpty(action.MusicPath))
                    {
                        float vol = Math.Clamp(action.Volume, 0f, 1f);
                        // OpeningFull leaves the bed running (StopAtEndOfCine=false) — kill it
                        // before ThemeMusic starts or both beds stack.
                        CineAudioTrack.StopAllActive();
                        var theme = Virtual3D.Core.GameManager.StateHost?.ThemeMusic;
                        if (theme == null)
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] PlayMusic: StateHost.ThemeMusic is null.");
                        else
                        {
                            theme.Resume();
                            theme.Play(action.MusicPath, vol > 0.001f ? vol : 0.5f);
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] PlayMusic: {action.MusicPath} vol={vol}");
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.StopMusic:
                    CineAudioTrack.StopAllActive();
                    Virtual3D.Core.GameManager.StateHost?.ThemeMusic.Stop();
                    ProcessNext();
                    break;

                case GameActionType.ActivateObject:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] ActivateObject: ObjectPath is empty.");
                        }
                        else if (!TrySetObjectActive(action.ObjectPath, active: true))
                        {
                            Console.WriteLine($"[EventRunner] ActivateObject: '{action.ObjectPath}' not found.");
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.DeactivateObject:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] DeactivateObject: ObjectPath is empty.");
                        }
                        else if (!TrySetObjectActive(action.ObjectPath, active: false))
                        {
                            Console.WriteLine($"[EventRunner] DeactivateObject: '{action.ObjectPath}' not found.");
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.StartEvent:
                    if (!string.IsNullOrEmpty(action.EventPath))
                    {
                        _subRunner = Start(action.EventPath, _graph, _map);
                        if (_subRunner == null)
                            Console.WriteLine($"[EventRunner] Failed to start nested event {action.EventPath}");
                    }

                    if (!action.DoNotWait && _subRunner != null) _isBlocking = true;
                    else ProcessNext();
                    break;

                case GameActionType.StopEvent:
                    if (string.IsNullOrWhiteSpace(action.EventPath))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] StopEvent: EventPath is empty.");
                    else
                    {
                        int n = StopByPath(action.EventPath);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] StopEvent: stopped {n} runner(s) for '{action.EventPath}'.");
                    }
                    ProcessNext();
                    break;

                case GameActionType.ShakeCamera:
                    {
                        float amplitude = 0.15f;
                        if (!string.IsNullOrWhiteSpace(action.Value)
                            && float.TryParse(action.Value, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out float parsedAmp))
                            amplitude = parsedAmp;
                        float dur = action.Duration > 0f ? action.Duration : 0.4f;
                        CurrentScene.Shake(amplitude, dur);
                    }
                    ProcessNext();
                    break;

                case GameActionType.CallScript:
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] CallScript is retired — use CustomEvent instead.");
                    ProcessNext();
                    break;

                case GameActionType.ChangeMap:
                case GameActionType.OpenScene:
                    {
                        // ChangeMap stores the .scene on Value; OpenScene uses ScenePath.
                        // Accept either so older/hand-edited events still resolve.
                        string? path = action.Type == GameActionType.ChangeMap
                            ? (action.Value ?? action.ScenePath)
                            : (action.ScenePath ?? action.Value);
                        if (string.IsNullOrWhiteSpace(path))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                                $"[EventRunner] {action.Type}: scene path is empty (Value/ScenePath).");
                            ProcessNext();
                            break;
                        }

                        path = ResourceManager.NormalizePath(path);

                        // Scene change clears GlobalEventHost — detach before teardown.
                        EndNow();

                        try
                        {
                            if (GameManager.StateHost?.GetCurrentState() is Virtual3D.States.GameState gameState)
                            {
                                gameState.SetScene(path);
                            }
                            else if (!CurrentScene.Open(path, _graph))
                            {
                                Console.WriteLine($"[EventRunner] {action.Type} failed for '{path}'.");
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[EventRunner] {action.Type} error: {ex.Message}");
                        }
                    }
                    break;

                case GameActionType.TeleportPlayer:
                    if (_map != null)
                    {
                        var player = FindObjectByNameRecursive(_map.Objects, "Player");
                        if (player != null)
                        {
                            player.WorldPosition = action.Position;
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.StartConversation:
                    {
                        var graph = _graph ?? CurrentScene.Graph;
                        var hud = SceneHudRuntime.Current;
                        string? uiPath = graph?.ConversationUI;

                        bool started = false;
                        if (hud != null && !string.IsNullOrEmpty(uiPath) && !string.IsNullOrEmpty(action.ConversationPath))
                        {
                            started = ConversationRuntime.Start(hud, uiPath, action.ConversationPath, graph: graph);
                            if (!started)
                                Console.WriteLine($"[EventRunner] StartConversation failed for '{action.ConversationPath}' (UI '{uiPath}').");
                        }
                        else
                        {
                            if (hud == null)
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] StartConversation: no active HUD (set SceneHud and/or ConversationUI).");
                            else if (string.IsNullOrEmpty(uiPath))
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] StartConversation: Scene ConversationUI is not set.");
                            else
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] StartConversation: ConversationPath is empty.");
                        }

                        if (!action.DoNotWait && started)
                            _isBlocking = true;
                        else
                            ProcessNext();
                        break;
                    }

                case GameActionType.FadeOut:
                    {
                        float duration = action.Duration > 0 ? action.Duration : 1.0f;
                        _fadeHost = GameManager.PlayOrCurrentUI;
                        if (_fadeHost != null)
                            _fadeHost.FadeOut(duration);
                        else
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] FadeOut: no PlayUI/CurrentUI.");

                        if (!action.DoNotWait)
                            _isBlocking = true;
                        else
                        {
                            _fadeHost = null;
                            ProcessNext();
                        }
                        break;
                    }

                case GameActionType.FadeIn:
                    {
                        float duration = action.Duration > 0 ? action.Duration : 1.0f;
                        _fadeHost = GameManager.PlayOrCurrentUI;
                        if (_fadeHost != null)
                            _fadeHost.FadeIn(duration);
                        else
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] FadeIn: no PlayUI/CurrentUI.");

                        if (!action.DoNotWait)
                            _isBlocking = true;
                        else
                        {
                            _fadeHost = null;
                            ProcessNext();
                        }
                        break;
                    }

                case GameActionType.DisplayText:
                    {
                        GameDisplayText.Show(
                            action.DisplayText,
                            action.Position,
                            action.FontSize > 0f ? action.FontSize : GameDisplayText.DefaultFontSize,
                            action.Color,
                            action.FadeLeftToRight);

                        if (!action.DoNotWait)
                        {
                            _waitingOnDisplayText = true;
                            _isBlocking = true;
                        }
                        else
                        {
                            _waitingOnDisplayText = false;
                            ProcessNext();
                        }
                        break;
                    }

                case GameActionType.ClearDisplayText:
                    GameDisplayText.Clear();
                    ProcessNext();
                    break;

                case GameActionType.PlayCinematic:
                    if (!string.IsNullOrEmpty(action.CinematicPath))
                    {
                        try
                        {
                            _activeCine = EventPrecache.GetOrLoadCinematic(action.CinematicPath);
                            if (_activeCine != null)
                            {
                                _activeCine.PlaybackContext = new CinePlaybackContext(_map, GameManager.Camera, _graph ?? CurrentScene.Graph)
                                {
                                    GetHostActiveCamera3D = () =>
                                        CinePlaybackContext.HostGetActiveCamera3D?.Invoke()
                                        ?? CurrentScene.ActiveCamera,
                                    SetHostActiveCamera3D = cam =>
                                    {
                                        CurrentScene.SetActiveCamera(cam);
                                        CinePlaybackContext.HostSetActiveCamera3D?.Invoke(cam);
                                    }
                                };
                                _activeCine.Play();
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[EventRunner] Failed to start cinematic {action.CinematicPath}: {ex.Message}");
                        }
                    }

                    if (!action.DoNotWait && _activeCine != null) _isBlocking = true;
                    else ProcessNext();
                    break;

                case GameActionType.SetVariable:
                    if (!string.IsNullOrEmpty(action.VariableName))
                    {
                        SetGlobalRegisterValue(action.VariableName, action.VariableValue);
                    }
                    else
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SetVariable: VariableName is empty.");
                    }
                    ProcessNext();
                    break;

                case GameActionType.SetRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SetRegister: VariableName is empty.");
                    }
                    else
                    {
                        ApplySetRegister(action);
                    }
                    ProcessNext();
                    break;

                case GameActionType.ToggleRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] ToggleRegister: VariableName is empty.");
                    }
                    else
                    {
                        bool next = !Register.GetOrDefault(action.VariableName, false);
                        Register.Set(action.VariableName, next);
                    }
                    ProcessNext();
                    break;

                case GameActionType.RemoveRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] RemoveRegister: VariableName is empty.");
                    else
                        Register.Remove(action.VariableName);
                    ProcessNext();
                    break;

                case GameActionType.AddRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] AddRegister: VariableName is empty.");
                    }
                    else
                    {
                        switch (action.RegisterType)
                        {
                            case RegisterValueType.Int:
                                Register.Add(action.VariableName, action.RegisterIntValue);
                                break;
                            case RegisterValueType.Float:
                                Register.Add(action.VariableName, action.RegisterFloatValue);
                                break;
                            default:
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] AddRegister: RegisterType must be Int or Float.");
                                break;
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.SetRegisterOnce:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SetRegisterOnce: VariableName is empty.");
                    else
                        ApplySetRegisterOnce(action);
                    ProcessNext();
                    break;

                case GameActionType.WaitUntilRegister:
                    if (action.DoNotWait)
                    {
                        ProcessNext();
                        break;
                    }
                    if (EvaluateBranchConditionPassed(action))
                    {
                        ProcessNext();
                        break;
                    }
                    _waitTimer = action.Duration > 0f ? action.Duration : 0f;
                    _isBlocking = true;
                    break;

                case GameActionType.CompareAndSetRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] CompareAndSetRegister: VariableName is empty.");
                    else
                        ApplyCompareAndSetRegister(action);
                    ProcessNext();
                    break;

                case GameActionType.CopyRegister:
                    if (string.IsNullOrWhiteSpace(action.VariableName) || string.IsNullOrWhiteSpace(action.RegisterDestName))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] CopyRegister: VariableName and RegisterDestName are required.");
                    }
                    else if (Register.TryGetDynamic(action.VariableName, out object? copied))
                    {
                        Register.SetDynamic(action.RegisterDestName, copied);
                    }
                    else
                    {
                        Console.WriteLine($"[EventRunner] CopyRegister: source '{action.VariableName}' not found.");
                    }
                    ProcessNext();
                    break;

                case GameActionType.ClearRegisters:
                    {
                        // VariableName = optional prefix. Empty clears the entire register.
                        int removed = Register.ClearByNamePrefix(action.VariableName);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] ClearRegisters: removed {removed} entries.");
                    }
                    ProcessNext();
                    break;

                case GameActionType.PlaySfx:
                    if (string.IsNullOrWhiteSpace(action.AudioPath))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] PlaySfx: AudioPath is empty.");
                    else
                        CurrentScene.PlaySound(action.AudioPath, Math.Clamp(action.Volume, 0f, 1f));
                    ProcessNext();
                    break;

                case GameActionType.PlaySfxAt:
                    {
                        if (string.IsNullOrWhiteSpace(action.AudioPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] PlaySfxAt: AudioPath is empty.");
                        }
                        else
                        {
                            Vector3 pos = Vector3.Zero;
                            if (!string.IsNullOrWhiteSpace(action.ObjectPath))
                            {
                                var node = FindSceneNode(action.ObjectPath);
                                if (node != null)
                                    pos = node.WorldPosition;
                                else
                                    Console.WriteLine($"[EventRunner] PlaySfxAt: node '{action.ObjectPath}' not found — playing at origin.");
                            }
                            CurrentScene.PlaySoundAt(action.AudioPath, pos, Math.Clamp(action.Volume, 0f, 1f),
                                action.MaxDistance > 0f ? action.MaxDistance : 50f);
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.BeginParticleFX:
                case GameActionType.StopParticleFX:
                    {
                        var fx = FindSceneNode(action.ObjectPath) as ParticleFXNode;
                        if (fx == null)
                            Console.WriteLine($"[EventRunner] {action.Type}: ParticleFXNode '{action.ObjectPath}' not found.");
                        else if (action.Type == GameActionType.BeginParticleFX)
                            fx.Begin();
                        else
                            fx.Stop();
                    }
                    ProcessNext();
                    break;

                case GameActionType.PlaySoundNode:
                case GameActionType.StopSoundNode:
                    {
                        var sound = FindSceneNode(action.ObjectPath) as SoundNode;
                        if (sound == null)
                            Console.WriteLine($"[EventRunner] {action.Type}: SoundNode '{action.ObjectPath}' not found.");
                        else if (action.Type == GameActionType.PlaySoundNode)
                            sound.Play();
                        else
                            sound.StopSound();
                    }
                    ProcessNext();
                    break;

                case GameActionType.SpawnPrefab:
                    SpawnPrefabAction(action);
                    ProcessNext();
                    break;

                case GameActionType.DestroyObject:
                    DestroyObjectAction(action);
                    ProcessNext();
                    break;

                case GameActionType.UseInteraction:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] UseInteraction: ObjectPath is empty.");
                        }
                        else
                        {
                            var node = FindSceneNode(action.ObjectPath);
                            if (node == null)
                                Console.WriteLine($"[EventRunner] UseInteraction: GraphNode '{action.ObjectPath}' not found.");
                            else if (!NodeInteractionSystem.InvokeFirst(node, action.InteractionMode))
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] UseInteraction: '{action.ObjectPath}' has no interactions.");
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.EnableInteraction:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] EnableInteraction: ObjectPath is empty.");
                        }
                        else
                        {
                            var node = FindSceneNode(action.ObjectPath);
                            if (node == null)
                                Console.WriteLine($"[EventRunner] EnableInteraction: GraphNode '{action.ObjectPath}' not found.");
                            else
                                node.Interaction = action.InteractionEnabled;
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.ToggleInteraction:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] ToggleInteraction: ObjectPath is empty.");
                        }
                        else
                        {
                            var node = FindSceneNode(action.ObjectPath);
                            if (node == null)
                                Console.WriteLine($"[EventRunner] ToggleInteraction: GraphNode '{action.ObjectPath}' not found.");
                            else
                                node.Interaction = !node.Interaction;
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.ActivateInteraction:
                case GameActionType.DeactivateInteraction:
                    {
                        bool active = action.Type == GameActionType.ActivateInteraction;
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {action.Type}: ObjectPath is empty.");
                        }
                        else
                        {
                            var node = FindSceneNode(action.ObjectPath);
                            if (node == null)
                                Console.WriteLine($"[EventRunner] {action.Type}: GraphNode '{action.ObjectPath}' not found.");
                            else
                                SetNodeInteractionEnabled(node, active);
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.Branch:
                case GameActionType.GotoLabel:
                    if (string.IsNullOrWhiteSpace(action.BranchLabel))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {action.Type}: BranchLabel is empty.");
                        ProcessNext();
                    }
                    else if (!TryJumpToLabel(action.BranchLabel))
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {action.Type}: no BranchLabel named '{action.BranchLabel}' found.");
                        ProcessNext();
                    }
                    break;

                case GameActionType.PrintLog:
                    Console.WriteLine($"[Event LOG]: {action.VariableValue}");
                    ProcessNext();
                    break;

                case GameActionType.SetLight:
                    SetLightAction(action);
                    ProcessNext();
                    break;

                case GameActionType.NavigateTo:
                    NavigateToAction(action);
                    ProcessNext();
                    break;

                case GameActionType.ShowUI:
                case GameActionType.HideUI:
                    {
                        var hud = SceneHudRuntime.Current;
                        if (hud == null)
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {action.Type}: no active HUD.");
                        else if (string.IsNullOrWhiteSpace(action.ObjectPath))
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {action.Type}: ObjectPath (control name) is empty.");
                        else
                        {
                            var control = hud.FindControl<Virtual3D.UI.UIControl>(action.ObjectPath);
                            if (control == null)
                                Console.WriteLine($"[EventRunner] {action.Type}: control '{action.ObjectPath}' not found.");
                            else
                                control.IsVisible = action.Type == GameActionType.ShowUI;
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.WaitUntilInteraction:
                    if (action.DoNotWait)
                    {
                        ProcessNext();
                        break;
                    }
                    _waitInteractionGeneration = NodeInteractionSystem.InteractionGeneration;
                    _waitTimer = action.Duration > 0f ? action.Duration : 0f;
                    _isBlocking = true;
                    break;

                case GameActionType.SetNodeActive:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SetNodeActive: ObjectPath is empty.");
                        }
                        else if (!TrySetObjectActive(action.ObjectPath, action.RegisterBoolValue))
                        {
                            Console.WriteLine($"[EventRunner] SetNodeActive: '{action.ObjectPath}' not found.");
                        }
                    }
                    ProcessNext();
                    break;

                case GameActionType.PlayAnimation:
                    {
                        var node = FindSceneNode(action.ObjectPath);
                        if (node == null)
                            Console.WriteLine($"[EventRunner] PlayAnimation: GraphNode '{action.ObjectPath}' not found.");
                        else if (string.IsNullOrWhiteSpace(action.Value))
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] PlayAnimation: Value (animation name) is empty.");
                        else
                            node.PlayAnimation(action.Value);
                    }
                    ProcessNext();
                    break;

                case GameActionType.BranchLabel:
                    // Marker only — continue. BranchIf jumps to this action and then falls through.
                    ProcessNext();
                    break;

                case GameActionType.BranchIf:
                    {
                        bool passed = EvaluateBranchCondition(action);
                        if (action.InvertCondition)
                            passed = !passed;

                        if (!passed)
                        {
                            ProcessNext();
                            break;
                        }

                        if (string.IsNullOrWhiteSpace(action.BranchLabel))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] BranchIf: BranchLabel target is empty.");
                            ProcessNext();
                            break;
                        }

                        if (!TryJumpToLabel(action.BranchLabel))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] BranchIf: no BranchLabel named '{action.BranchLabel}' found.");
                            ProcessNext();
                        }
                        break;
                    }

                case GameActionType.ClickInteraction:
                    {
                        if (string.IsNullOrWhiteSpace(action.ObjectPath))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] ClickInteraction: ObjectPath is empty.");
                        }
                        else
                        {
                            var graph = _graph ?? CurrentScene.Graph;
                            var node = graph != null ? FindGraphNodeByName(graph, action.ObjectPath) : null;
                            if (node == null)
                            {
                                Console.WriteLine($"[EventRunner] ClickInteraction: GraphNode '{action.ObjectPath}' not found.");
                            }
                            else if (!NodeInteractionSystem.InvokeFirstClicked(node))
                            {
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] ClickInteraction: '{action.ObjectPath}' has no interactions.");
                            }
                        }
                        ProcessNext();
                        break;
                    }

                case GameActionType.EndEvent:
                    EndNow();
                    break;

                case GameActionType.CustomEvent:
                    {
                        _activeCustomEvent = null;
                        _customEventContext = null;

                        var custom = CustomEvent.CreateInstance(action.CustomEventClass ?? action.ScriptName);
                        if (custom == null)
                        {
                            Console.WriteLine($"[EventRunner] Custom event class '{action.ScriptName}' not found.");
                            ProcessNext();
                            break;
                        }

                        CustomEvent.ApplyProperties(custom, action.CustomProperties);
                        if (custom is RlCustomEvent rlEv)
                            rlEv.ApplyRlProperties(action.CustomProperties);
                        _customEventContext = new CustomEventContext
                        {
                            Map = _map,
                            Graph = _graph ?? CurrentScene.Graph,
                            Action = action
                        };

                        try
                        {
                            custom.Execute(_customEventContext);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[EventRunner] Custom event '{action.ScriptName}' failed: {ex.Message}");
                            ProcessNext();
                            break;
                        }

                        if (custom.WaitUntilComplete && !custom.Complete)
                        {
                            _activeCustomEvent = custom;
                            _isBlocking = true;
                        }
                        else
                        {
                            ProcessNext();
                        }
                        break;
                    }

                default:
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] Action type {action.Type} not specifically implemented in EventRunner.");
                    ProcessNext();
                    break;
            }
        }

        private GameObject? FindObjectByNameRecursive(IEnumerable<GameObject> objects, string name)
        {
            foreach (var obj in objects)
            {
                if (obj.Name == name) return obj;
                var found = FindObjectByNameRecursive(obj.Children, name);
                if (found != null) return found;
            }
            return null;
        }

        private GraphNode? FindSceneNode(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var graph = _graph ?? CurrentScene.Graph;
            return graph != null ? FindGraphNodeByName(graph, name) : null;
        }

        /// <summary>
        /// Sets the inspector <see cref="GraphNode.Interaction"/> toggle on
        /// <paramref name="node"/> (or the nearest ancestor that owns interaction
        /// scripts). Also syncs attached script <see cref="GameObject.IsActive"/>
        /// so Use dispatch stays aligned.
        /// </summary>
        private static void SetNodeInteractionEnabled(GraphNode node, bool active)
        {
            GraphNode? owner = node;
            while (owner != null && owner.Interactions.Count == 0)
                owner = owner.Parent as GraphNode;
            owner ??= node;

            owner.Interaction = active;
            for (int i = 0; i < owner.Interactions.Count; i++)
                owner.Interactions[i].IsActive = active;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[EventRunner] {(active ? "Activate" : "Deactivate")}Interaction: " +
                $"'{owner.Name}' Interaction={active} ({owner.Interactions.Count} script(s)).");
        }

        /// <summary>
        /// Activate/deactivate a 3D <see cref="GraphNode"/> by name, falling back to a 2D map object.
        /// Toggling IsActive alone is not enough for 3D: BakeToECS only iterates AllRenderables,
        /// which skips inactive nodes only after a StructureDirty rebuild.
        /// </summary>
        private bool TrySetObjectActive(string objectPath, bool active)
        {
            var node = FindSceneNode(objectPath);
            // Legacy events still say "FPS Controller" while NP scenes use NPFpsController.
            if (node == null && LooksLikeFpsControllerPath(objectPath))
                node = FindFpsControllerNode(_graph ?? CurrentScene.Graph);

            if (node != null)
            {
                if (node.IsActive != active)
                    node.IsActive = active;

                if (active && node is FPSController fps)
                    EnsureFpsGameplayReady(fps);

                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {(active ? "Activate" : "Deactivate")}Object: GraphNode '{objectPath}' → '{node.Name}' IsActive={active}.");
                return true;
            }

            if (_map != null)
            {
                var target = FindObjectByNameRecursive(_map.Objects, objectPath);
                if (target != null)
                {
                    target.IsActive = active;
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] {(active ? "Activate" : "Deactivate")}Object: GameObject '{objectPath}' IsActive={active}.");
                    return true;
                }
            }

            return false;
        }

        private static bool LooksLikeFpsControllerPath(string objectPath)
        {
            if (string.IsNullOrWhiteSpace(objectPath))
                return false;
            string n = objectPath.Trim();
            return n.Equals("FPS Controller", StringComparison.OrdinalIgnoreCase)
                || n.Equals("FPSController", StringComparison.OrdinalIgnoreCase)
                || n.Equals("NPFpsController", StringComparison.OrdinalIgnoreCase)
                || n.Equals("RNFPSController", StringComparison.OrdinalIgnoreCase)
                || n.Equals("RlFpsController", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("FPS Controller ", StringComparison.OrdinalIgnoreCase);
        }

        private static GraphNode? FindFpsControllerNode(GameGraph? graph)
        {
            if (graph == null)
                return null;

            GraphNode? inactive = null;
            foreach (GraphNode root in graph.Roots)
            {
                GraphNode? found = FindFpsControllerRecursive(root, ref inactive);
                if (found != null)
                    return found;
            }
            return inactive;
        }

        private static GraphNode? FindFpsControllerRecursive(GraphNode node, ref GraphNode? inactive)
        {
            if (node is FPSController)
            {
                if (node.IsActive)
                    return node;
                inactive ??= node;
            }

            foreach (var child in node.Children)
            {
                if (child is not GraphNode gn)
                    continue;
                GraphNode? found = FindFpsControllerRecursive(gn, ref inactive);
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>
        /// After ActivateObject on an FPS: restore play camera + mouse look so BeginGameplay
        /// still works if the opening cine left a stale override or GUI cursor mode.
        /// </summary>
        private static void EnsureFpsGameplayReady(FPSController fps)
        {
            if (!fps.IsVisible)
                fps.IsVisible = true;
            if (!fps.UpdateEnabled)
                fps.UpdateEnabled = true;

            CameraComponent? cam = fps.GetCamera();
            if (cam != null)
            {
                CurrentScene.SetActiveCamera(cam);
                CinePlaybackContext.HostSetActiveCamera3D?.Invoke(cam);
            }

            if (ProjectInfo.CurrentRunMode == RunMode.Playing
                && Virtual3D.Input.GameInput.MouseMode != Virtual3D.Input.MouseMode.Game)
            {
                Virtual3D.Input.GameInput.SetMouseMode(
                    Virtual3D.Input.MouseMode.Game,
                    GameManager.StateHost);
            }
        }

        private void SpawnPrefabAction(GameAction action)
        {
            if (string.IsNullOrWhiteSpace(action.PrefabPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SpawnPrefab: PrefabPath is empty.");
                return;
            }

            var prefab = PrefabManager.InstantiatePrefab(action.PrefabPath);
            if (prefab == null)
            {
                Console.WriteLine($"[EventRunner] SpawnPrefab: failed to load '{action.PrefabPath}'.");
                return;
            }

            prefab.Position = action.Position;
            if (_map != null)
            {
                prefab.Name = GameObject.GetUniqueName(prefab.Name, _map.GetAllObjectNames());
                _map.Objects.Add(prefab);
            }
            else
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SpawnPrefab: map host required (3D graph prefabs not supported here yet).");
            }
        }

        private void DestroyObjectAction(GameAction action)
        {
            if (string.IsNullOrWhiteSpace(action.ObjectPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] DestroyObject: ObjectPath is empty.");
                return;
            }

            var graphNode = FindSceneNode(action.ObjectPath);
            if (graphNode != null)
            {
                var graph = _graph ?? CurrentScene.Graph;
                if (graphNode.Parent is GraphNode parent)
                    parent.RemoveChild(graphNode);
                else
                    graph?.Roots.Remove(graphNode);
                graphNode.OnDestroy();
                return;
            }

            if (_map != null)
            {
                var obj = FindObjectByNameRecursive(_map.Objects, action.ObjectPath);
                if (obj != null)
                {
                    if (obj.Parent != null)
                        obj.Parent.RemoveChild(obj);
                    else
                        _map.Objects.Remove(obj);
                    obj.OnDestroy();
                    return;
                }
            }

            Console.WriteLine($"[EventRunner] DestroyObject: '{action.ObjectPath}' not found.");
        }

        private void SetLightAction(GameAction action)
        {
            if (string.IsNullOrWhiteSpace(action.ObjectPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] SetLight: ObjectPath is empty.");
                return;
            }

            var node = FindSceneNode(action.ObjectPath);
            if (node != null)
            {
                var light3d = node.GetComponent<GameLight3D>();
                if (light3d != null)
                {
                    light3d.Intensity = action.RegisterFloatValue;
                    light3d.Color = action.Color.Xyz;
                    light3d.IsEnabled = action.RegisterBoolValue;
                    return;
                }
                // Toggle whole node if no light component
                TrySetObjectActive(action.ObjectPath, action.RegisterBoolValue);
                return;
            }

            if (_map != null)
            {
                var obj = FindObjectByNameRecursive(_map.Objects, action.ObjectPath);
                if (obj is GameLight light2d)
                {
                    light2d.Intensity = action.RegisterFloatValue;
                    light2d.Color = action.Color.Xyz;
                    light2d.IsActive = action.RegisterBoolValue;
                    return;
                }
                if (obj != null)
                {
                    obj.IsActive = action.RegisterBoolValue;
                    return;
                }
            }

            Console.WriteLine($"[EventRunner] SetLight: '{action.ObjectPath}' not found.");
        }

        private void NavigateToAction(GameAction action)
        {
            if (string.IsNullOrWhiteSpace(action.ObjectPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] NavigateTo: ObjectPath (agent) is empty.");
                return;
            }

            var agentNode = FindSceneNode(action.ObjectPath);
            var agent = agentNode?.GetComponent<NavAgent>();
            if (agent == null)
            {
                Console.WriteLine($"[EventRunner] NavigateTo: NavAgent on '{action.ObjectPath}' not found.");
                return;
            }

            Vector3 targetPos;
            if (!string.IsNullOrWhiteSpace(action.VariableValue))
            {
                var targetNode = FindSceneNode(action.VariableValue);
                if (targetNode == null)
                {
                    Console.WriteLine($"[EventRunner] NavigateTo: target node '{action.VariableValue}' not found.");
                    return;
                }
                targetPos = targetNode.WorldPosition;
            }
            else
            {
                targetPos = new Vector3(action.Position.X, 0f, action.Position.Y);
            }

            float speed = action.Speed > 0f ? action.Speed : 2f;
            agent.MoveTo(targetPos, speed, rotate: true);
        }

        private static GraphNode? FindGraphNodeByName(GameGraph graph, string name)
        {
            foreach (var root in graph.Roots)
            {
                var found = FindGraphNodeByNameRecursive(root, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static GraphNode? FindGraphNodeByNameRecursive(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindGraphNodeByNameRecursive(gn, name);
                    if (found != null)
                        return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Jumps execution to the first enabled <see cref="GameActionType.BranchLabel"/> with a matching label.
        /// Returns false if no such label exists.
        /// </summary>
        private bool TryJumpToLabel(string label)
        {
            for (int i = 0; i < _actions.Count; i++)
            {
                var a = _actions[i];
                if (!a.Enabled || a.Type != GameActionType.BranchLabel)
                    continue;
                if (!string.Equals(a.BranchLabel, label, StringComparison.OrdinalIgnoreCase))
                    continue;

                RebuildQueueFrom(i);
                ProcessNext();
                return true;
            }
            return false;
        }

        private static bool EvaluateBranchCondition(GameAction action)
        {
            string? registerName = action.VariableName;
            if (string.IsNullOrWhiteSpace(registerName))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EventRunner] BranchIf: VariableName (register) is empty.");
                return false;
            }

            bool exists = Register.ValueExists(registerName);
            Register.TryGetDynamic(registerName, out object? current);

            switch (action.BranchCondition)
            {
                case BranchCondition.Exists:
                    return exists;

                case BranchCondition.NotExists:
                    return !exists;

                case BranchCondition.IsTrue:
                    return exists && current is bool tb && tb;

                case BranchCondition.IsFalse:
                    return exists && current is bool fb && !fb;

                case BranchCondition.ValueIsBool:
                    return exists && Register.ValueIs<string, bool>(registerName);

                case BranchCondition.ValueIsInt:
                    return exists && Register.ValueIs<string, int>(registerName);

                case BranchCondition.ValueIsFloat:
                    return exists && Register.ValueIs<string, float>(registerName);

                case BranchCondition.ValueIsString:
                    return exists && Register.ValueIs<string, string>(registerName);

                case BranchCondition.Equals:
                    return exists && ValuesEqual(current, ParseRegisterValue(action.VariableValue));

                case BranchCondition.NotEquals:
                    return exists && !ValuesEqual(current, ParseRegisterValue(action.VariableValue));

                case BranchCondition.GreaterThan:
                    return TryCompareNumbers(current, ParseRegisterValue(action.VariableValue), out int gt) && gt > 0;

                case BranchCondition.GreaterOrEqual:
                    return TryCompareNumbers(current, ParseRegisterValue(action.VariableValue), out int ge) && ge >= 0;

                case BranchCondition.LessThan:
                    return TryCompareNumbers(current, ParseRegisterValue(action.VariableValue), out int lt) && lt < 0;

                case BranchCondition.LessOrEqual:
                    return TryCompareNumbers(current, ParseRegisterValue(action.VariableValue), out int le) && le <= 0;

                case BranchCondition.StringContains:
                    return TryGetString(current, out string? hayContains)
                           && hayContains!.Contains(action.VariableValue ?? "", StringComparison.OrdinalIgnoreCase);

                case BranchCondition.StringStartsWith:
                    return TryGetString(current, out string? hayStarts)
                           && hayStarts!.StartsWith(action.VariableValue ?? "", StringComparison.OrdinalIgnoreCase);

                case BranchCondition.StringEndsWith:
                    return TryGetString(current, out string? hayEnds)
                           && hayEnds!.EndsWith(action.VariableValue ?? "", StringComparison.OrdinalIgnoreCase);

                default:
                    return false;
            }
        }

        private static bool ValuesEqual(object? left, object right)
        {
            if (left == null)
                return false;

            if (left.Equals(right))
                return true;

            // Cross-numeric / string coercion for designer-entered compare values.
            if (TryCompareNumbers(left, right, out int cmp))
                return cmp == 0;

            return string.Equals(Convert.ToString(left), Convert.ToString(right), StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryCompareNumbers(object? left, object? right, out int comparison)
        {
            comparison = 0;
            if (!TryToDouble(left, out double a) || !TryToDouble(right, out double b))
                return false;
            comparison = a.CompareTo(b);
            return true;
        }

        private static bool TryToDouble(object? value, out double result)
        {
            switch (value)
            {
                case int i:
                    result = i;
                    return true;
                case long l:
                    result = l;
                    return true;
                case float f:
                    result = f;
                    return true;
                case double d:
                    result = d;
                    return true;
                case bool b:
                    result = b ? 1 : 0;
                    return true;
                case string s when double.TryParse(s, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double parsed):
                    result = parsed;
                    return true;
                default:
                    result = 0;
                    return false;
            }
        }

        private static bool TryGetString(object? value, out string? text)
        {
            if (value is string s)
            {
                text = s;
                return true;
            }
            text = value?.ToString();
            return text != null;
        }

        /// <summary>
        /// Parses <paramref name="raw"/> into bool/int/float/string and writes it to the global <see cref="Register"/>.
        /// </summary>
        private static void SetGlobalRegisterValue(string variableName, string? raw)
        {
            Register.SetDynamic(variableName, ParseRegisterValue(raw));
        }

        private static void ApplySetRegister(GameAction action)
        {
            string name = action.VariableName!;
            switch (action.RegisterType)
            {
                case RegisterValueType.Bool:
                    Register.Set(name, action.RegisterBoolValue);
                    break;
                case RegisterValueType.Int:
                    Register.Set(name, action.RegisterIntValue);
                    break;
                case RegisterValueType.Float:
                    Register.Set(name, action.RegisterFloatValue);
                    break;
                case RegisterValueType.String:
                    Register.Set(name, action.VariableValue ?? "");
                    break;
                default:
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] SetRegister: unsupported RegisterType {action.RegisterType}.");
                    break;
            }
        }

        private static void ApplySetRegisterOnce(GameAction action)
        {
            string name = action.VariableName!;
            switch (action.RegisterType)
            {
                case RegisterValueType.Bool:
                    Register.SetOnce(name, action.RegisterBoolValue);
                    break;
                case RegisterValueType.Int:
                    Register.SetOnce(name, action.RegisterIntValue);
                    break;
                case RegisterValueType.Float:
                    Register.SetOnce(name, action.RegisterFloatValue);
                    break;
                case RegisterValueType.String:
                    Register.SetOnce(name, action.VariableValue ?? "");
                    break;
                default:
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] SetRegisterOnce: unsupported RegisterType {action.RegisterType}.");
                    break;
            }
        }

        private static void ApplyCompareAndSetRegister(GameAction action)
        {
            string name = action.VariableName!;
            object expected = CoerceRegisterText(action.VariableValue, action.RegisterType);

            switch (action.RegisterType)
            {
                case RegisterValueType.Bool:
                    Register.CompareAndSet(name, (bool)expected, action.RegisterBoolValue);
                    break;
                case RegisterValueType.Int:
                    Register.CompareAndSet(name, (int)expected, action.RegisterIntValue);
                    break;
                case RegisterValueType.Float:
                    Register.CompareAndSet(name, (float)expected, action.RegisterFloatValue);
                    break;
                case RegisterValueType.String:
                    Register.CompareAndSet(name, (string)expected, action.RegisterNewValue ?? "");
                    break;
                default:
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EventRunner] CompareAndSetRegister: unsupported RegisterType {action.RegisterType}.");
                    break;
            }
        }

        private static object CoerceRegisterText(string? raw, RegisterValueType type)
        {
            raw ??= "";
            return type switch
            {
                RegisterValueType.Bool => bool.TryParse(raw, out bool b) && b,
                RegisterValueType.Int => int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int i) ? i : 0,
                RegisterValueType.Float => float.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 0f,
                _ => raw
            };
        }

        private static bool EvaluateBranchConditionPassed(GameAction action)
        {
            bool passed = EvaluateBranchCondition(action);
            return action.InvertCondition ? !passed : passed;
        }

        private static object ParseRegisterValue(string? raw)
        {
            if (raw == null)
                return string.Empty;

            if (bool.TryParse(raw, out bool b))
                return b;

            if (int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int i))
                return i;

            if (float.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float f))
                return f;

            return raw;
        }
    }
}
