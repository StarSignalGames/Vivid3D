using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Base class for scene HUDs. Project scripts inherit this, call <see cref="AddUI"/> from
    /// <see cref="OnInit"/> with local <c>.ui</c> paths, drive widgets in <see cref="OnUpdate"/>,
    /// and draw custom overlays in <see cref="OnDrawHud"/>.
    /// </summary>
    public abstract class HudBase
    {
        private readonly List<UICollection> _uis = new List<UICollection>();
        private readonly Dictionary<UICollection, List<UIControl>> _mountedRootsByUi =
            new Dictionary<UICollection, List<UIControl>>();
        private readonly List<UIControl> _hudRoots = new List<UIControl>();
        private GameUI? _mountedUi;
        private Draw2D? _hudDraw;
        private bool _chromeSuppressed;
        private UICollection? _conversationUi;

        /// <summary>
        /// Output size to scale the .ui into (Scene View play size, or full game window).
        /// Set by <see cref="SceneHudRuntime.TryStart"/> before <see cref="OnInit"/>,
        /// and kept in sync with the live play surface while playing.
        /// </summary>
        public Vector2? TargetResolution { get; set; }

        /// <summary>All UI collections currently added via <see cref="AddUI"/>.</summary>
        public IReadOnlyList<UICollection> UIs => _uis;

        /// <summary>Live <see cref="GameUI"/> this HUD is mounted on, if any.</summary>
        protected GameUI? HostUI => _mountedUi;

        /// <summary>Public alias of <see cref="HostUI"/> for Resonance HostBridge / GameHud.rl.</summary>
        public GameUI? MountedUI => _mountedUi;

        /// <summary>
        /// Add a code-built HUD root (e.g. quick-slot strip). Tracked for cinematic /
        /// overlay hide like designer <see cref="AddUI"/> roots. Does not switch mouse mode.
        /// </summary>
        protected void AddHudRoot(UIControl control)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));
            if (_mountedUi == null)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[HudBase] AddHudRoot: HostUI is null — mount the HUD first.");
                return;
            }
            if (_hudRoots.Contains(control))
                return;
            _mountedUi.AddControl(control);
            _hudRoots.Add(control);
            if (_chromeSuppressed)
                control.IsVisible = false;
        }

        /// <summary>Remove a root previously added with <see cref="AddHudRoot"/>.</summary>
        protected void RemoveHudRoot(UIControl? control)
        {
            if (control == null)
                return;
            _hudRoots.Remove(control);
            if (_mountedUi != null)
            {
                _mountedUi.Roots.Remove(control);
                _mountedUi.Overlays.Remove(control);
                control.OwnerUI = null;
            }
            try { control.Dispose(); }
            catch (Exception ex) { Console.WriteLine($"[HudBase] Dispose hud root failed: {ex.Message}"); }
        }

        /// <summary>
        /// Load a designer <c>.ui</c> file, scale it from GUI canvas space to the current
        /// play output size, and add it to the live HUD. Returns the loaded collection so
        /// the caller can later pass it to <see cref="RemoveUI"/>.
        /// </summary>
        public UICollection AddUI(string localPath, Vector2? targetResolution = null)
        {
            if (string.IsNullOrWhiteSpace(localPath))
                throw new ArgumentException("UI path is required.", nameof(localPath));

            Vector2? target = ResolveTargetResolution(targetResolution);
            if (target.HasValue)
                TargetResolution = target;

            var collection = ResourceManager.LoadUI(localPath, target);
            _uis.Add(collection);

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[HudBase] AddUI '{localPath}'. Roots: {collection.Count}, Target: {target}");
            foreach (var root in collection)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[HudBase] Collection Root: {root.GetType().Name} (Name: {root.Name})");

            if (_mountedUi != null)
                AttachCollection(_mountedUi, collection);

            return collection;
        }

        /// <summary>Remove a previously <see cref="AddUI"/>-loaded collection from the HUD.</summary>
        public void RemoveUI(UICollection? collection)
        {
            if (collection == null)
                return;

            DetachCollection(collection, dispose: true);
            _uis.Remove(collection);
        }

        /// <summary>Remove every UI currently added to this HUD.</summary>
        public void ClearUI()
        {
            foreach (var collection in _uis.ToList())
                DetachCollection(collection, dispose: true);
            _uis.Clear();
            _mountedRootsByUi.Clear();
            foreach (var root in _hudRoots.ToList())
                RemoveHudRoot(root);
            _hudRoots.Clear();
        }

        /// <summary>Add loaded UI roots to a live <see cref="GameUI"/>.</summary>
        public void Mount(GameUI ui)
        {
            if (ui == null) throw new ArgumentNullException(nameof(ui));

            if (_mountedUi != null && _mountedUi != ui)
            {
                foreach (var collection in _uis)
                    DetachCollection(collection, dispose: false);
            }

            _mountedUi = ui;
            foreach (var collection in _uis)
                AttachCollection(ui, collection);
            foreach (var root in _hudRoots)
            {
                if (root == null)
                    continue;
                if (!ui.Roots.Contains(root) && !ui.Overlays.Contains(root))
                    ui.AddControl(root);
                if (_chromeSuppressed)
                    root.IsVisible = false;
            }
        }

        /// <summary>Remove all HUD roots from the mounted UI and clear loaded collections.</summary>
        public void Unmount()
        {
            ClearUI();
            _mountedUi = null;
        }

        public virtual void OnInit() { }

        public virtual void OnUpdate(float dt) { }

        /// <summary>
        /// Per-frame custom HUD draw (crosshairs, etc.). Called after designer UI is rendered.
        /// Use <see cref="LoadTexture"/> / <see cref="RenderTexture"/> / <see cref="GetScreenSize"/>.
        /// </summary>
        public virtual void OnDrawHud() { }

        public virtual void OnDestroy() { }

        /// <summary>
        /// Mark a collection as conversation UI so cinematic HUD suppression does not hide it.
        /// </summary>
        public void MarkConversationUI(UICollection collection)
        {
            _conversationUi = collection;
            if (collection == null || !_mountedRootsByUi.TryGetValue(collection, out var roots))
                return;

            // Dialogue panel roots must be visible; reply buttons are owned by ConversationRuntime.ShowNode.
            foreach (var root in roots)
            {
                if (root.Name != null && root.Name.StartsWith("Reply", StringComparison.OrdinalIgnoreCase))
                    continue;
                root.IsVisible = true;
            }
        }

        /// <summary>Clear the conversation UI mark when the conversation ends.</summary>
        public void ClearConversationUI(UICollection? collection)
        {
            if (collection != null && ReferenceEquals(_conversationUi, collection))
                _conversationUi = null;
            else if (collection == null)
                _conversationUi = null;
        }

        /// <summary>
        /// Host update entry: hides play HUD chrome while a cinematic or
        /// <see cref="GameManager.ActiveUI"/> overlay is up, then always runs
        /// <see cref="OnUpdate"/> so systems like toasts keep multitasking over menus.
        /// </summary>
        public void UpdateFrame(float dt)
        {
            SyncMountedChromeVisibility();
            OnUpdate(dt);
        }

        /// <summary>
        /// Current play output size: Scene View content size in editor play,
        /// or the full game client size in a standalone game build (not editor chrome).
        /// </summary>
        public Vector2 GetScreenSize()
        {
            if (IsValidSize(TargetResolution))
                return TargetResolution!.Value;

            if (GameInput.PlayViewportSize.X > 0f && GameInput.PlayViewportSize.Y > 0f)
                return GameInput.PlayViewportSize;

            if (_mountedUi != null && IsValidSize(_mountedUi.Size))
                return _mountedUi.Size;

            if (IsValidSize(GameManager.ScreenSize))
                return GameManager.ScreenSize;

            return Vector2.Zero;
        }

        /// <summary>Load a project-local texture for custom HUD drawing (e.g. <c>ui/crosshair.png</c>).</summary>
        public Tex2D LoadTexture(string localPath)
        {
            if (string.IsNullOrWhiteSpace(localPath))
                throw new ArgumentException("Texture path is required.", nameof(localPath));

            return ResourceManager.LoadTexture(localPath, forGuiPreview: true);
        }

        /// <summary>Draw a texture in HUD space. Only valid inside <see cref="OnDrawHud"/>.</summary>
        public void RenderTexture(Tex2D? texture, Vector2 position, Vector2 size)
            => RenderTexture(texture, position, size, Vector4.One);

        /// <summary>Draw a textured quad with tint. Only valid inside <see cref="OnDrawHud"/>.</summary>
        public void RenderTexture(Tex2D? texture, Vector2 position, Vector2 size, Vector4 tint)
        {
            if (_hudDraw == null || texture == null)
                return;
            if (size.X <= 0f || size.Y <= 0f)
                return;

            _hudDraw.DrawRect(position, size, tint, texture);
        }

        /// <summary>Draw a solid-color rectangle. Only valid inside <see cref="OnDrawHud"/>.</summary>
        public void RenderRect(Vector2 position, Vector2 size, Vector4 color)
        {
            if (_hudDraw == null)
                return;
            if (size.X <= 0f || size.Y <= 0f)
                return;

            _hudDraw.DrawRect(position, size, color, null);
        }

        /// <summary>Draw a rectangle outline. Only valid inside <see cref="OnDrawHud"/>.</summary>
        public void RenderRectOutline(Vector2 position, Vector2 size, Vector4 color, float thickness = 1f)
        {
            if (_hudDraw == null)
                return;
            if (size.X <= 0f || size.Y <= 0f)
                return;

            _hudDraw.DrawRectOutline(position, size, color, thickness);
        }

        /// <summary>Draw a line segment. Only valid inside <see cref="OnDrawHud"/>.</summary>
        public void RenderLine(Vector2 start, Vector2 end, Vector4 color, float thickness = 1f)
        {
            if (_hudDraw == null)
                return;

            _hudDraw.DrawLine(start, end, color, thickness);
        }

        /// <summary>Find a control across all added UIs by name/text.</summary>
        public T? FindControl<T>(string textOrName) where T : UIControl
        {
            foreach (var ui in _uis)
            {
                var found = ui.FindControl<T>(textOrName);
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>Find a control within a specific <see cref="AddUI"/> collection.</summary>
        public T? FindControl<T>(UICollection collection, string textOrName) where T : UIControl
            => collection?.FindControl<T>(textOrName);

        /// <summary>Invoked by the play host each frame to run <see cref="OnDrawHud"/>.</summary>
        public void DrawFrame(Draw2D renderer)
        {
            if (renderer == null) return;
            SyncMountedChromeVisibility();
            // Conversation / cinematic / SetActiveUI owns the screen — hide crosshair / custom HUD chrome.
            if (ConversationRuntime.IsActive || _chromeSuppressed)
                return;

            _hudDraw = renderer;
            try
            {
                OnDrawHud();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[HudBase] OnDrawHud failed: {ex.Message}");
            }
            finally
            {
                _hudDraw = null;
            }
        }

        /// <summary>
        /// Hide or restore designer play-HUD roots while a cinematic is playing
        /// or <see cref="GameManager.SetActiveUI"/> has an overlay up.
        /// Conversation UI is excluded — reply visibility stays under ConversationRuntime.
        /// </summary>
        private void SyncMountedChromeVisibility()
        {
            bool suppress = GameCine.IsAnyPlaying || GameManager.ActiveUI != null;
            if (suppress == _chromeSuppressed)
                return;

            _chromeSuppressed = suppress;
            foreach (var kvp in _mountedRootsByUi)
            {
                if (ReferenceEquals(kvp.Key, _conversationUi))
                    continue;

                foreach (var root in kvp.Value)
                    root.IsVisible = !suppress;
            }

            foreach (var root in _hudRoots)
                root.IsVisible = !suppress;
        }

        private Vector2? ResolveTargetResolution(Vector2? overrideTarget)
        {
            if (IsValidSize(overrideTarget))
                return overrideTarget;

            if (IsValidSize(TargetResolution))
                return TargetResolution;

            if (_mountedUi != null && IsValidSize(_mountedUi.Size))
                return _mountedUi.Size;

            if (IsValidSize(GameManager.ScreenSize))
                return GameManager.ScreenSize;

            return null;
        }

        private static bool IsValidSize(Vector2? size) =>
            size.HasValue && size.Value.X > 0f && size.Value.Y > 0f;

        private void AttachCollection(GameUI ui, UICollection collection)
        {
            if (_mountedRootsByUi.ContainsKey(collection))
                return;

            var roots = new List<UIControl>();
            ui.AddCollection(collection);
            foreach (var control in collection)
            {
                if (control.Parent == null && ui.Roots.Contains(control))
                {
                    // Hide play HUD during cine, but never hide conversation UI roots here —
                    // ConversationRuntime.ShowNode owns reply visibility.
                    if (_chromeSuppressed && !ReferenceEquals(collection, _conversationUi))
                        control.IsVisible = false;
                    roots.Add(control);
                }
            }
            _mountedRootsByUi[collection] = roots;
        }

        private void DetachCollection(UICollection collection, bool dispose)
        {
            if (!_mountedRootsByUi.TryGetValue(collection, out var roots))
            {
                // Not mounted yet — still dispose roots if requested.
                if (dispose)
                {
                    foreach (var control in collection)
                    {
                        try { control.Dispose(); }
                        catch (Exception ex) { Console.WriteLine($"[HudBase] Dispose failed: {ex.Message}"); }
                    }
                }
                return;
            }

            if (_mountedUi != null)
            {
                foreach (var control in roots)
                {
                    _mountedUi.Roots.Remove(control);
                    _mountedUi.EditorRoots.Remove(control);
                    _mountedUi.Overlays.Remove(control);
                    control.OwnerUI = null;
                    if (dispose)
                    {
                        try { control.Dispose(); }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[HudBase] Dispose failed: {ex.Message}");
                        }
                    }
                }
            }

            _mountedRootsByUi.Remove(collection);
        }
    }

    /// <summary>Empty HUD used when a scene has ConversationUI but no SceneHud script.</summary>
    public class DefaultSceneHud : HudBase
    {
    }

    /// <summary>Shared create / stop helpers for editor play and standalone GameState.</summary>
    public static class SceneHudRuntime
    {
        /// <summary>Currently mounted play-mode HUD, if any.</summary>
        public static HudBase? Current { get; private set; }

        /// <summary>
        /// Temporary A/B: skip GameHud/radar/compass mount so play stutter can be
        /// tested without HUD draw/bake. Set false to restore normal play HUD.
        /// </summary>
        public static bool DisabledForDiagnostics { get; set; } = false;

        public static HudBase? TryStart(GameGraph? graph, GameUI ui, Vector2? targetResolution = null)
        {
            if (graph == null || ui == null)
                return null;

            if (DisabledForDiagnostics)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[SceneHud] DisabledForDiagnostics — skipping GameHud/radar mount.");
                return null;
            }

            bool hasSceneHud = !string.IsNullOrWhiteSpace(graph.SceneHud);
            bool hasConversationUI = !string.IsNullOrWhiteSpace(graph.ConversationUI);
            if (!hasSceneHud && !hasConversationUI)
                return null;

            HudBase? hud = null;

            if (hasSceneHud)
            {
                var hudName = graph.SceneHud!.Trim();

                // Prefer Resonance HudBase when a matching .rl exists (full RL ports).
                try
                {
                    var session = VirtualEngine.Resonance.ResonanceSession.Current;
                    if (session.TryFindScriptForClass(hudName, out var rlPath, out _) &&
                        session.IsRlClassOfKind(hudName, "HudBase"))
                    {
                        hud = new RlHudBase(rlPath, hudName);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[SceneHud] Using RL HudBase '{hudName}' ({Path.GetFileName(rlPath)})");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SceneHud] RL resolve failed for '{hudName}': {ex.Message}");
                }

                if (hud == null)
                {
                    var type = Scripting.ScriptManager.Instance?.GetScriptType(hudName);
                    if (type == null || !typeof(HudBase).IsAssignableFrom(type) || type.IsAbstract)
                    {
                        Console.WriteLine($"[SceneHud] Could not resolve HudBase type '{hudName}'.");
                    }
                    else
                    {
                        try
                        {
                            hud = Activator.CreateInstance(type) as HudBase;
                            if (hud == null)
                                Console.WriteLine($"[SceneHud] Failed to create instance of '{type.Name}'.");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[SceneHud] Start failed for '{hudName}': {ex.Message}");
                        }
                    }
                }
            }

            // Conversation UI still needs a HUD host even without a SceneHud script.
            if (hud == null && hasConversationUI)
                hud = new DefaultSceneHud();

            if (hud == null)
                return null;

            try
            {
                // Prefer explicit output size; fall back to the GameUI host size (ClientSize).
                Vector2? target = targetResolution;
                if (!target.HasValue || target.Value.X <= 0f || target.Value.Y <= 0f)
                {
                    var uiSize = ui.Size;
                    if (uiSize.X > 0f && uiSize.Y > 0f)
                        target = uiSize;
                }

                ui.UseGameChrome = true;
                SceneGuiSettings.Apply(graph);

                hud.TargetResolution = target;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[SceneHud] Starting '{hud.GetType().Name}' with target resolution {target}");
                // Mount first so AddUI during OnInit attaches immediately.
                hud.Mount(ui);
                hud.OnInit();
                Current = hud;
                return hud;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneHud] Start failed: {ex.Message}");
                SceneGuiSettings.Clear();
                return null;
            }
        }

        public static void Stop(ref HudBase? hud)
        {
            ConversationRuntime.Stop(invokeFinished: false);
            SceneGuiSettings.Clear();

            if (hud == null)
            {
                Current = null;
                return;
            }

            try { hud.OnDestroy(); }
            catch (Exception ex) { Console.WriteLine($"[SceneHud] OnDestroy failed: {ex.Message}"); }

            try { hud.Unmount(); }
            catch (Exception ex) { Console.WriteLine($"[SceneHud] Unmount failed: {ex.Message}"); }

            if (ReferenceEquals(Current, hud))
                Current = null;

            hud = null;
        }
    }
}
