using System;
using System.Collections.Generic;
using Vivid3D.Audio;
using Vivid3D.Core;
using Vivid3D.Input;
using Vivid3D.UI;

namespace Vivid3D.World
{
    /// <summary>Save/load snapshot of an in-progress conversation (path + node choice trail).</summary>
    public sealed class ConversationRuntimeSnapshot
    {
        public string? ConversationPath { get; set; }
        public string? ConversationUiPath { get; set; }
        /// <summary>Choice indices from <see cref="Conversation.RootNode"/> to the active node.</summary>
        public int[] NodePath { get; set; } = Array.Empty<int>();
    }

    /// <summary>
    /// Interactive conversation player. Loads the scene's ConversationUI (.ui) onto the
    /// active HUD and binds widgets by name:
    /// ConversationText, Reply1–Reply3, SpeakerImage.
    /// Streams node AudioPath voice-overs via GameMusic (PCM cache / OpenAL stream).
    /// When a node has voice, LongText is revealed in sync with audio position / length.
    /// </summary>
    public static class ConversationRuntime
    {
        public const string WidgetConversationText = "ConversationText";
        public const string WidgetReply1 = "Reply1";
        public const string WidgetReply2 = "Reply2";
        public const string WidgetReply3 = "Reply3";
        public const string WidgetSpeakerImage = "SpeakerImage";

        private static HudBase? _hud;
        private static GameGraph? _graph;
        private static UICollection? _ui;
        private static Conversation? _conversation;
        private static ConversationNode? _current;
        private static string? _conversationPath;
        private static string? _conversationUiPath;
        private static UIControl? _conversationText;
        private static readonly UIControl?[] _replies = new UIControl?[3];
        private static IImage? _speakerImage;
        private static Action? _onFinished;
        /// <summary>Mouse mode before the conversation forced GUI (null when not overriding).</summary>
        private static MouseMode? _savedMouseMode;
        private static GameMusic? _voice;
        private static string? _voicePath;

        private static string _fullText = "";
        private static bool _revealing;
        private static float _revealDuration;
        private static float _revealElapsed;
        /// <summary>Highest reveal fraction applied so far (never shrinks — stream end often resets position to 0).</summary>
        private static float _revealProgress;

        // Decipher / scramble FX (GSAP ScrambleText-style): random glyphs churn, then lock L→R.
        private static readonly Random _scrambleRng = new Random();
        private static readonly char[] AlienGlyphPool =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".ToCharArray();
        private static char[]? _noiseBuf;
        private static float _scramblePulse;
        private const float ScrambleHz = 11.2f; // 40% of prior 28 Hz glyph churn
        /// <summary>Audio-cursor characters of lag before a glyph locks to the real letter.</summary>
        private const float SettleChars = 4f;
        /// <summary>Seconds for a newly appeared glyph to fade 0 → 1 (50% quicker than 1.2s).</summary>
        private const float CharFadeInDuration = 0.6f;
        private static float[]? _charFade;
        private static int _visibleEnd;
        /// <summary>Audio cursor (in characters) from the last reveal build — fade frontier for alien alpha.</summary>
        private static float _revealCursor;

        public static bool IsActive => _ui != null;

        private static string _speakerActorName = "";
        private static GraphNode? _speakerActorNode;

        /// <summary>Name of the scene node speaking the current line (the node's ActorNode), or "" when no
        /// conversation is running or the line has no actor.</summary>
        public static string SpeakerActorName => IsActive ? (_current?.ActorNode ?? "") : "";

        /// <summary>
        /// The scene node speaking the current line, or null (no conversation, no actor set, or no node of that name
        /// in the scene). Resolved once per actor name and cached, so it is cheap to read every frame.
        /// </summary>
        public static GraphNode? SpeakerActor
        {
            get
            {
                string name = SpeakerActorName;
                if (string.IsNullOrWhiteSpace(name))
                {
                    _speakerActorName = "";
                    _speakerActorNode = null;
                    return null;
                }

                if (!string.Equals(name, _speakerActorName, StringComparison.Ordinal) || _speakerActorNode == null)
                {
                    _speakerActorName = name;
                    _speakerActorNode = CurrentScene.FindNodeByName(name.Trim());
                }
                return _speakerActorNode;
            }
        }

        /// <summary>
        /// Start a conversation using the scene ConversationUI path mounted on <paramref name="hud"/>.
        /// </summary>
        public static bool Start(HudBase hud, string conversationUiPath, string conversationPath, Action? onFinished = null, GameGraph? graph = null)
        {
            if (hud == null)
            {
                Console.WriteLine("[ConversationRuntime] No HUD host.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(conversationUiPath))
            {
                Console.WriteLine("[ConversationRuntime] Scene ConversationUI is not set.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(conversationPath))
            {
                Console.WriteLine("[ConversationRuntime] Conversation path is empty.");
                return false;
            }

            return BeginConversation(hud, conversationUiPath, conversationPath, onFinished, graph,
                nodePath: null, firePreEvent: true);
        }

        /// <summary>Capture the active conversation for save games, or null when idle.</summary>
        public static ConversationRuntimeSnapshot? CaptureSnapshot()
        {
            if (!IsActive || _conversation?.RootNode == null || _current == null
                || string.IsNullOrWhiteSpace(_conversationPath)
                || string.IsNullOrWhiteSpace(_conversationUiPath))
                return null;

            var path = new List<int>(8);
            if (!TryBuildNodePath(_conversation.RootNode, _current, path))
            {
                Console.WriteLine("[ConversationRuntime] CaptureSnapshot: could not resolve node path.");
                return null;
            }

            return new ConversationRuntimeSnapshot
            {
                ConversationPath = _conversationPath,
                ConversationUiPath = _conversationUiPath,
                NodePath = path.ToArray()
            };
        }

        /// <summary>
        /// Resume a saved conversation at the recorded node. Skips PreEvent on that node
        /// (already fired) so PostEvent still runs when the player leaves / finishes.
        /// </summary>
        public static bool ResumeFromSnapshot(ConversationRuntimeSnapshot snap, GameGraph? graph = null)
        {
            if (snap == null
                || string.IsNullOrWhiteSpace(snap.ConversationPath)
                || string.IsNullOrWhiteSpace(snap.ConversationUiPath))
                return false;

            HudBase? hud = SceneHudRuntime.Current;
            if (hud == null)
            {
                Console.WriteLine("[ConversationRuntime] ResumeFromSnapshot: no HUD.");
                return false;
            }

            bool ok = BeginConversation(hud, snap.ConversationUiPath!, snap.ConversationPath!, null, graph,
                snap.NodePath, firePreEvent: false);
            if (ok)
            {
                Console.WriteLine(
                    $"[ConversationRuntime] Resumed '{snap.ConversationPath}' at node path [{string.Join(",", snap.NodePath ?? Array.Empty<int>())}].");
            }
            return ok;
        }

        private static bool BeginConversation(
            HudBase hud,
            string conversationUiPath,
            string conversationPath,
            Action? onFinished,
            GameGraph? graph,
            int[]? nodePath,
            bool firePreEvent)
        {
            Stop(invokeFinished: false, restoreMouse: false);

            EventPrecache.PrecacheConversationAssets(conversationPath);
            var conversation = EventPrecache.GetOrLoadConversation(conversationPath)
                               ?? ResourceManager.LoadConversation(conversationPath);
            if (conversation?.RootNode == null)
            {
                Console.WriteLine($"[ConversationRuntime] Failed to load conversation: {conversationPath}");
                return false;
            }

            ConversationNode? startNode = ResolveNodeByPath(conversation.RootNode, nodePath);
            if (startNode == null)
            {
                Console.WriteLine("[ConversationRuntime] Node path invalid — using root.");
                startNode = conversation.RootNode;
                firePreEvent = true;
            }

            UICollection collection;
            try
            {
                collection = hud.AddUI(conversationUiPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ConversationRuntime] Failed to load ConversationUI '{conversationUiPath}': {ex.Message}");
                return false;
            }

            _hud = hud;
            _graph = graph ?? CurrentScene.Graph;
            _ui = collection;
            _conversation = conversation;
            _conversationPath = conversationPath;
            _conversationUiPath = conversationUiPath;
            _onFinished = onFinished;

            hud.MarkConversationUI(collection);

            if (_savedMouseMode == null)
            {
                // A game that runs with a free cursor (SuppressHostCursorGrab, e.g. a top-down overworld) keeps the
                // mode it is in; only look-mode games are assumed to be in Game mode while playing.
                _savedMouseMode = ProjectInfo.CurrentRunMode == RunMode.Playing && !GameInput.SuppressHostCursorGrab
                    ? MouseMode.Game
                    : GameInput.MouseMode;
            }
            GameInput.SetMouseMode(MouseMode.GUI, GameManager.StateHost);

            BindWidgets(hud, collection);
            Console.WriteLine($"[ConversationRuntime] Started '{conversation.ConversationID}' with UI '{conversationUiPath}' " +
                              $"(text={_conversationText?.GetType().Name ?? "missing"}, " +
                              $"replies={(_replies[0] != null ? 1 : 0)+(_replies[1] != null ? 1 : 0)+(_replies[2] != null ? 1 : 0)}, " +
                              $"speaker={(_speakerImage != null ? "ok" : "missing")})");
            ShowNode(startNode, firePreEvent);
            return true;
        }

        private static bool TryBuildNodePath(ConversationNode root, ConversationNode target, List<int> path)
        {
            if (ReferenceEquals(root, target))
                return true;

            for (int i = 0; i < root.Choices.Count; i++)
            {
                path.Add(i);
                if (TryBuildNodePath(root.Choices[i], target, path))
                    return true;
                path.RemoveAt(path.Count - 1);
            }

            return false;
        }

        private static ConversationNode? ResolveNodeByPath(ConversationNode root, int[]? path)
        {
            ConversationNode node = root;
            if (path == null || path.Length == 0)
                return node;

            for (int i = 0; i < path.Length; i++)
            {
                int idx = path[i];
                if (idx < 0 || idx >= node.Choices.Count)
                    return null;
                node = node.Choices[idx];
            }

            return node;
        }

        /// <summary>
        /// Cinematic HUD suppression can leave the dialogue panel root hidden while
        /// reply buttons (separate roots) were forced visible by <see cref="ShowNode"/>.
        /// Walk parents of the text / speaker widgets and make them visible.
        /// </summary>
        private static void EnsureDialoguePanelVisible()
        {
            EnsureAncestorsVisible(_conversationText);
            EnsureAncestorsVisible(_speakerImage);
        }

        private static void EnsureAncestorsVisible(UIControl? control)
        {
            for (UIControl? c = control; c != null; c = c.Parent as UIControl)
                c.IsVisible = true;
        }

        /// <summary>Per-frame tick: advances audio-synced text reveal while a conversation is active.</summary>
        public static void Update(float dt)
        {
            dt = GameManager.ScaledDeltaTime(dt);

            if (!IsActive)
                return;

            _voice?.Update(dt);

            if (!_revealing || _conversationText == null)
                return;

            _revealElapsed += Math.Max(0f, dt);

            _scramblePulse += Math.Max(0f, dt);
            if (_scramblePulse >= 1f / ScrambleHz)
            {
                _scramblePulse = 0f;
                RerollAlienNoise();
            }

            float progress = ResolveRevealProgress();
            if (progress < 1f)
            {
                ApplyRevealProgress(progress);
            }
            else if (_conversationText != null)
            {
                // Audio finished — keep full text and let in-flight fades finish.
                EnsureScrambleBuffers();
                _revealCursor = _fullText.Length;
                if (_charFade != null && _fullText.Length > 0 && _visibleEnd < _fullText.Length)
                {
                    for (int j = _visibleEnd; j < _fullText.Length && j < _charFade.Length; j++)
                        _charFade[j] = 0f;
                    _visibleEnd = _fullText.Length;
                }
                _conversationText.Text = _fullText;
            }

            AdvanceCharFades(dt);

            bool fadesPending = HasPendingCharFades();
            if (_conversationText != null && !string.IsNullOrEmpty(_conversationText.Text) && (_revealing || fadesPending))
                SyncCharAlphasToControl(_conversationText.Text.Length);

            if (progress >= 1f && !fadesPending)
            {
                _revealing = false;
                ClearCharAlphasOnControl();
            }
        }

        /// <summary>End the active conversation and remove its UI from the HUD.</summary>
        public static void Stop(bool invokeFinished = true, bool restoreMouse = true)
        {
            if (_ui == null && _hud == null)
            {
                _onFinished = null;
                _graph = null;
                ClearRevealState();
                // Still restore if a prior Stop(restoreMouse:false) left an override pending.
                if (restoreMouse)
                    RestoreMouseMode();
                return;
            }

            ClearWidgetHandlers();
            StopVoice();
            ClearRevealState();

            if (_hud != null && _ui != null)
            {
                try
                {
                    _hud.ClearConversationUI(_ui);
                    _hud.RemoveUI(_ui);
                }
                catch (Exception ex) { Console.WriteLine($"[ConversationRuntime] RemoveUI failed: {ex.Message}"); }
            }

            _hud = null;
            _graph = null;
            _ui = null;
            _conversation = null;
            _current = null;
            _conversationPath = null;
            _conversationUiPath = null;
            _conversationText = null;
            _replies[0] = _replies[1] = _replies[2] = null;
            _speakerImage = null;

            if (restoreMouse)
                RestoreMouseMode();

            var finished = _onFinished;
            _onFinished = null;
            if (invokeFinished)
                finished?.Invoke();
        }

        private static void RestoreMouseMode()
        {
            MouseMode restore = _savedMouseMode
                ?? (ProjectInfo.CurrentRunMode == RunMode.Playing ? MouseMode.Game : MouseMode.GUI);
            _savedMouseMode = null;

            // Dialogue returns to look mode while the scene is still playing, unless the game runs with a free
            // cursor (SuppressHostCursorGrab): then it goes back to the mode saved when the conversation started.
            if (ProjectInfo.CurrentRunMode == RunMode.Playing && !GameInput.SuppressHostCursorGrab)
                restore = MouseMode.Game;

            GameInput.SetMouseMode(restore, GameManager.StateHost);
        }

        private static void BindWidgets(HudBase hud, UICollection collection)
        {
            // Match by Name only — FindControl also matches Text, so after Reply1.Text becomes
            // "Continue"/"OK" a later lookup for another widget can bind the wrong control.
            _conversationText = FindControlByName(collection, WidgetConversationText)
                                ?? hud.FindControl<UIControl>(collection, WidgetConversationText);

            _replies[0] = FindControlByName(collection, WidgetReply1);
            _replies[1] = FindControlByName(collection, WidgetReply2);
            _replies[2] = FindControlByName(collection, WidgetReply3);

            _speakerImage = FindControlByName(collection, WidgetSpeakerImage) as IImage
                            ?? hud.FindControl<IImage>(collection, WidgetSpeakerImage)
                            ?? collection.FindControl<IImage>(WidgetSpeakerImage);

            if (_conversationText == null)
                Console.WriteLine($"[ConversationRuntime] Missing widget '{WidgetConversationText}'.");
            if (_replies[0] == null && _replies[1] == null && _replies[2] == null)
                Console.WriteLine("[ConversationRuntime] Missing Reply1/2/3 widgets.");
            else
                Console.WriteLine(
                    $"[ConversationRuntime] Reply widgets: " +
                    $"R1={_replies[0]?.GetType().Name ?? "null"} " +
                    $"R2={_replies[1]?.GetType().Name ?? "null"} " +
                    $"R3={_replies[2]?.GetType().Name ?? "null"}");
        }

        private static UIControl? FindControlByName(UICollection collection, string name)
        {
            if (collection == null || string.IsNullOrEmpty(name))
                return null;

            foreach (var root in collection)
            {
                var found = FindControlByNameRecursive(root, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static UIControl? FindControlByNameRecursive(UIControl control, string name)
        {
            if (string.Equals(control.Name, name, StringComparison.OrdinalIgnoreCase))
                return control;

            foreach (var child in control.Children)
            {
                var found = FindControlByNameRecursive(child, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>
        /// Empty terminal node: no dialogue text and no replies — conversation ends immediately.
        /// </summary>
        private static bool IsEmptyEndNode(ConversationNode node)
        {
            int choiceCount = node.Choices?.Count ?? 0;
            return choiceCount == 0 && string.IsNullOrWhiteSpace(node.LongText);
        }

        private static void ShowNode(ConversationNode node, bool firePreEvent = true)
        {
            _current = node;
            if (firePreEvent)
                StartNodeEvent(node.PreEvent);

            // Empty leaf = conversation over: tear down UI and restore mouse mode.
            if (IsEmptyEndNode(node))
            {
                StartNodeEvent(node.PostEvent);
                Stop(invokeFinished: true);
                return;
            }

            PlayNodeVoice(node);
            BeginTextReveal(node);

            // Text panel is not the dismiss control — OK / Continue reply buttons own advancement.
            if (_conversationText != null)
                BindClick(_conversationText, null);

            if (_speakerImage != null)
            {
                if (!string.IsNullOrWhiteSpace(node.SpeakerImagePath))
                {
                    _speakerImage.IsVisible = true;
                    _speakerImage.TexturePath = node.SpeakerImagePath;
                }
                else
                {
                    _speakerImage.IsVisible = false;
                }
            }

            int choiceCount = node.Choices?.Count ?? 0;
            int shownReplies = 0;
            for (int i = 0; i < _replies.Length; i++)
            {
                var reply = _replies[i];
                if (reply == null)
                    continue;

                if (i < choiceCount)
                {
                    var choice = node.Choices![i];
                    ShowReplyButton(reply, choice.ShortText ?? "Continue");
                    // Warm next-line VO so advancing a reply starts without a hitch.
                    if (!string.IsNullOrWhiteSpace(choice.AudioPath))
                        GameMusic.Precache(choice.AudioPath);
                    int captured = i;
                    BindClick(reply, () =>
                    {
                        if (_current == null || captured >= _current.Choices.Count)
                            return;

                        // Leaving this node via a reply choice.
                        StartNodeEvent(_current.PostEvent);
                        ShowNode(_current.Choices[captured]);
                    });
                    shownReplies++;
                }
                else
                {
                    HideReplyButton(reply);
                }
            }

            // No choice buttons for this line → programmed OK (same Reply1 widget/size as Continue).
            // Empty end nodes already returned above; any text line with nowhere to go gets OK.
            if (shownReplies == 0)
            {
                var ok = _replies[0];
                if (ok != null)
                {
                    string? endPost = node.PostEvent;
                    ShowReplyButton(ok, "OK");
                    BindClick(ok, () =>
                    {
                        StartNodeEvent(endPost ?? _current?.PostEvent);
                        Stop(invokeFinished: true);
                    });
                    shownReplies = 1;
                }
            }

            EnsureDialoguePanelVisible();

            // Nowhere to click — end immediately.
            if (shownReplies == 0 && _conversationText == null)
            {
                StartNodeEvent(node.PostEvent);
                Stop(invokeFinished: true);
            }
        }

        private static void ShowReplyButton(UIControl reply, string label)
        {
            reply.IsActive = true;
            reply.IsVisible = true;
            reply.IsEnabled = true;
            reply.Text = label ?? "";
            EnsureAncestorsVisible(reply);
        }

        private static void HideReplyButton(UIControl reply)
        {
            reply.IsVisible = false;
            reply.IsEnabled = false;
            reply.Text = "";
            BindClick(reply, null);
        }

        private static void BeginTextReveal(ConversationNode node)
        {
            _fullText = node.LongText ?? "";
            _revealElapsed = 0f;
            _revealProgress = 0f;
            _scramblePulse = 0f;
            _visibleEnd = 0;
            EnsureScrambleBuffers();
            ResetCharFades();
            RerollAlienNoise();

            bool hasAudio = !string.IsNullOrWhiteSpace(node.AudioPath);
            if (_conversationText == null || !hasAudio || string.IsNullOrEmpty(_fullText))
            {
                _revealing = false;
                _revealDuration = 0f;
                if (_conversationText != null)
                {
                    _conversationText.Text = _fullText;
                    ClearCharAlphasOnControl();
                }
                return;
            }

            _revealDuration = ResolveAudioDuration(node);
            if (_revealDuration <= 0.001f)
            {
                _revealing = false;
                _conversationText.Text = _fullText;
                ClearCharAlphasOnControl();
                return;
            }

            _revealing = true;
            _conversationText.Text = "";
            ClearCharAlphasOnControl();
            ApplyRevealProgress(0f);
        }

        private static float ResolveAudioDuration(ConversationNode node)
        {
            if (_voice != null && _voice.ClipDuration > 0.001f)
                return _voice.ClipDuration;

            if (!string.IsNullOrWhiteSpace(node.AudioPath)
                && GameMusic.TryGetCached(node.AudioPath, out var cached)
                && cached.Duration > 0.001f)
            {
                node.AudioDuration = cached.Duration;
                return cached.Duration;
            }

            if (node.AudioDuration > 0.001f)
                return node.AudioDuration;

            return node.Duration > 0.001f ? node.Duration : 3f;
        }

        private static float ResolveRevealProgress()
        {
            float sample = _revealProgress;

            if (_voice != null && !string.IsNullOrEmpty(_voicePath))
            {
                float clip = _voice.ClipDuration > 0.001f ? _voice.ClipDuration : _revealDuration;

                if (_voice.IsPlaying && clip > 0.001f)
                {
                    sample = Math.Clamp(_voice.PlaybackPosition / clip, 0f, 1f);
                }
                else if (_revealProgress > 0.001f && !_voice.IsPlaying)
                {
                    // Stream finished / channel disposed — OpenAL SecOffset often snaps to 0.
                    // Keep the full line visible instead of wiping it.
                    sample = 1f;
                }
                else if (clip <= 0.001f)
                {
                    sample = 0f; // still decoding
                }
                else if (_revealDuration > 0.001f)
                {
                    // Fallback if we miss IsPlaying transitions
                    sample = Math.Clamp(_revealElapsed / _revealDuration, 0f, 1f);
                }
            }
            else if (_revealDuration > 0.001f)
            {
                sample = Math.Clamp(_revealElapsed / _revealDuration, 0f, 1f);
            }
            else
            {
                sample = 1f;
            }

            _revealProgress = Math.Max(_revealProgress, sample);
            return _revealProgress;
        }

        private static void ApplyRevealProgress(float progress)
        {
            if (_conversationText == null)
                return;

            if (string.IsNullOrEmpty(_fullText) || progress >= 1f)
            {
                _conversationText.Text = _fullText;
                ClearCharAlphasOnControl();
                return;
            }

            EnsureScrambleBuffers();
            string display = BuildAlienDecodedText(_fullText.Length * progress);
            _conversationText.Text = display;
            SyncCharAlphasToControl(display.Length);
        }

        /// <summary>
        /// Decipher reveal: when the audio cursor hits a word's first letter, the whole word
        /// appears as churning A–Z/0–9 glyphs; characters lock to the real text as the cursor
        /// advances (classic scramble/decode pattern).
        /// </summary>
        private static string BuildAlienDecodedText(float cursor)
        {
            int len = _fullText.Length;
            _revealCursor = cursor;
            if (len == 0 || cursor <= 0f)
            {
                _visibleEnd = 0;
                return "";
            }

            // Extend display through any word that has started (word appears at first character).
            int displayEnd = 0;
            int i = 0;
            while (i < len)
            {
                char c = _fullText[i];
                if (!IsWordChar(c))
                {
                    if (cursor >= i)
                        displayEnd = i + 1;
                    else
                        break;
                    i++;
                    continue;
                }

                int wordStart = i;
                while (i < len && IsWordChar(_fullText[i]))
                    i++;
                int wordEnd = i;

                if (cursor < wordStart)
                    break;

                displayEnd = wordEnd;
            }

            if (displayEnd <= 0)
            {
                _visibleEnd = 0;
                return "";
            }

            // First time a slot becomes visible → start fade at 0.
            if (_charFade != null)
            {
                for (int j = _visibleEnd; j < displayEnd && j < _charFade.Length; j++)
                    _charFade[j] = 0f;
            }
            _visibleEnd = displayEnd;

            var buf = new char[displayEnd];
            for (int j = 0; j < displayEnd; j++)
            {
                char final = _fullText[j];
                if (!IsWordChar(final))
                {
                    buf[j] = final;
                    continue;
                }

                // Lock once the audio cursor is SettleChars past this glyph.
                float age = cursor - j;
                if (age >= SettleChars)
                    buf[j] = final;
                else
                    buf[j] = _noiseBuf != null && j < _noiseBuf.Length ? _noiseBuf[j] : NextAlienGlyph();
            }

            return new string(buf);
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c);

        private static void EnsureScrambleBuffers()
        {
            int len = _fullText.Length;
            if (len <= 0)
            {
                _noiseBuf = null;
                _charFade = null;
                return;
            }

            if (_noiseBuf == null || _noiseBuf.Length != len)
                _noiseBuf = new char[len];
            if (_charFade == null || _charFade.Length != len)
                _charFade = new float[len];
        }

        private static void ResetCharFades()
        {
            EnsureScrambleBuffers();
            if (_charFade == null)
                return;
            Array.Fill(_charFade, 0f);
            _visibleEnd = 0;
        }

        private static void AdvanceCharFades(float dt)
        {
            if (_charFade == null || _visibleEnd <= 0 || CharFadeInDuration <= 0.001f)
                return;

            float step = dt / CharFadeInDuration;
            int n = Math.Min(_visibleEnd, _charFade.Length);
            for (int i = 0; i < n; i++)
            {
                if (_charFade[i] < 1f)
                    _charFade[i] = Math.Min(1f, _charFade[i] + step);
            }
        }

        private static bool HasPendingCharFades()
        {
            if (_charFade == null || _visibleEnd <= 0)
                return false;

            int n = Math.Min(_visibleEnd, _charFade.Length);
            for (int i = 0; i < n; i++)
            {
                if (_charFade[i] < 0.999f)
                    return true;
            }
            return false;
        }

        private static void SyncCharAlphasToControl(int displayLen)
        {
            if (_conversationText == null)
                return;

            if (_charFade == null || displayLen <= 0)
            {
                _conversationText.CharacterAlphas = null;
                return;
            }

            var alphas = _conversationText.CharacterAlphas;
            if (alphas == null || alphas.Length != displayLen)
                alphas = new float[displayLen];

            float frontier = _revealCursor;
            float settle = Math.Max(SettleChars, 0.001f);
            int n = Math.Min(displayLen, _charFade.Length);
            for (int i = 0; i < n; i++)
            {
                float a = _charFade[i];
                char final = i < _fullText.Length ? _fullText[i] : ' ';
                // Still-scrambling glyphs: offset alpha by distance ahead of the fade frontier
                // so aliens further from the currently fading characters stay more transparent.
                if (IsWordChar(final) && (frontier - i) < SettleChars)
                {
                    float ahead = Math.Max(0f, i - frontier);
                    float distanceOffset = ahead / settle;
                    a = Math.Clamp(a - distanceOffset, 0f, 1f);
                }
                alphas[i] = a;
            }
            for (int i = n; i < displayLen; i++)
                alphas[i] = 1f;

            _conversationText.CharacterAlphas = alphas;
        }

        private static void ClearCharAlphasOnControl()
        {
            if (_conversationText != null)
                _conversationText.CharacterAlphas = null;
        }

        private static void RerollAlienNoise()
        {
            if (_noiseBuf == null || string.IsNullOrEmpty(_fullText))
                return;

            int n = Math.Min(_noiseBuf.Length, _fullText.Length);
            for (int i = 0; i < n; i++)
            {
                char final = _fullText[i];
                _noiseBuf[i] = IsWordChar(final) ? NextAlienGlyph() : final;
            }
        }

        private static char NextAlienGlyph()
            => AlienGlyphPool[_scrambleRng.Next(AlienGlyphPool.Length)];

        private static void ClearRevealState()
        {
            ClearCharAlphasOnControl();
            _fullText = "";
            _revealing = false;
            _revealDuration = 0f;
            _revealElapsed = 0f;
            _revealProgress = 0f;
            _scramblePulse = 0f;
            _noiseBuf = null;
            _charFade = null;
            _visibleEnd = 0;
            _revealCursor = 0f;
        }

        /// <summary>OpenAL gain for conversation node voice-overs (1 = unity; &gt;1 boosts quiet clips).</summary>
        private const float VoiceVolume = 4.5f;

        private static void PlayNodeVoice(ConversationNode node)
        {
            string? path = node.AudioPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                StopVoice();
                return;
            }

            string key = ResourceManager.NormalizePath(path);
            if (_voicePath == key && _voice != null)
                return;

            _voice ??= new GameMusic { IsLooping = false };
            try
            {
                // Hit PCM cache when EventPrecache / reply warm-up already decoded; otherwise
                // GameMusic.Play streams after an async decode (no main-thread hitch).
                _voice.AffectedByTimeTracks = true;
                _voice.Play(key, VoiceVolume);
                _voicePath = key;
                // Base pitch 1; TimedAudio applies TimeScale while AffectedByTimeTracks is true.
                _voice.SetPitch(1f);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ConversationRuntime] Voice failed '{key}': {ex.Message}");
                StopVoice();
            }
        }

        /// <summary>Refresh conversation voice pitch via TimedAudio (voice sources opt in by default).</summary>
        public static void ApplyVoicePitch(float pitch)
        {
            TimedAudio.ApplyTimeScale(pitch);
        }

        private static void StopVoice()
        {
            _voice?.Stop();
            _voicePath = null;
        }

        private static void StartNodeEvent(string? eventPath)
        {
            if (string.IsNullOrWhiteSpace(eventPath))
                return;

            var graph = _graph ?? CurrentScene.Graph;
            if (graph == null)
            {
                Console.WriteLine($"[ConversationRuntime] Cannot start event '{eventPath}' — no GameGraph.");
                return;
            }

            Console.WriteLine($"[ConversationRuntime] Node event → '{eventPath}'");
            var runner = EventRunner.Start(eventPath, graph);
            if (runner == null)
                Console.WriteLine($"[ConversationRuntime] Node event failed to start '{eventPath}'.");
        }

        private static void ClearWidgetHandlers()
        {
            BindClick(_conversationText, null);
            foreach (var reply in _replies)
                BindClick(reply, null);
        }

        private static void BindClick(UIControl? control, Action? handler)
        {
            if (control == null)
                return;

            // IButton shadows OnClick — must set the derived property for clicks to fire.
            if (control is IButton button)
                button.OnClick = handler;
            else
                control.OnClick = handler;
        }
    }
}
