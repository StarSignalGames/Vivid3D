using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.States;
using Vivid3D.UI;
using Vivid3D.Vulkan;

namespace Vivid3D.World
{
    /// <summary>
    /// Leave the running scene for another one, and come back to it exactly as it was.
    ///
    ///   <c>SceneSwap.Push("scenes/Landing/Desert/Badlands.scene")</c>
    ///       Takes a snapshot of the scene that is playing now (the whole graph as the serializer writes it, so every
    ///       node's current transform, visibility and saved script properties, plus the event Register), then replaces
    ///       it with the new scene, as an OpenScene event does.
    ///   <c>SceneSwap.Pop()</c>
    ///       Replaces the current scene with the snapshot and starts it playing again, WITHOUT the scene's start event
    ///       (it is not a new game). The nodes are new objects, so their scripts start again (OnInit / OnPlay).
    ///
    /// What the snapshot does not carry is a script's private runtime state (an order list, a velocity...). Scripts keep
    /// what they need themselves: stash it before <see cref="Push"/>, and take it back in OnPlay while
    /// <see cref="IsRestoring"/> is true. Anything that lives outside the scene (the player's stats and profile, static
    /// script state, music) is untouched by a swap, so it simply persists, including whatever is changed while away.
    /// The event Register is cleared by every scene start, so it is merged: the overworld's values from when it was left,
    /// with anything set while away laid over them.
    ///
    /// One level only: a second Push while a snapshot is held is refused. Safe to call from any thread (the work is done
    /// on the main UI thread).
    /// </summary>
    public static class SceneSwap
    {
        private sealed class Snapshot
        {
            public string Json = "";
            public string Name = "Scene";
            public RegisterSnapshot? Register;          // the overworld's, taken when leaving
            public RegisterSnapshot? LandedRegister;    // what was set while away, taken when coming back
        }

        private static Snapshot? _snapshot;
        private static volatile bool _busy;
        private static volatile bool _restoring;

        /// <summary>A snapshot is held (a Push happened and has not been popped).</summary>
        public static bool HasSnapshot => _snapshot != null;

        /// <summary>A push or pop is in progress.</summary>
        public static bool IsBusy => _busy;

        /// <summary>True while a popped snapshot is starting up: scripts use it in OnPlay to take back what they stashed.</summary>
        public static bool IsRestoring => _restoring;

        /// <summary>Forget the held snapshot (a fresh game starts).</summary>
        public static void Clear()
        {
            if (!_busy)
                _snapshot = null;
        }

        // ------------------------------------------------------------------ push

        public static bool Push(string scenePath) => Push(scenePath, "");

        /// <summary>
        /// As <see cref="Push(string)"/>, and <paramref name="refreshNodes"/> (node names, comma separated) are NOT kept
        /// as they are now: on return each is put back as it is in the scene's authored file, so a script that builds
        /// itself from its saved properties (a generated background, say) starts again from its authored seed instead
        /// of from whatever it had become.
        /// </summary>
        public static bool Push(string scenePath, string refreshNodes)
        {
            if (_busy || _snapshot != null || string.IsNullOrWhiteSpace(scenePath))
                return false;
            GameUI? ui = GameManager.PlayOrCurrentUI;
            if (ui == null)
                return false;

            _busy = true;
            ui.Post(() =>
            {
                try { DoPush(scenePath, refreshNodes ?? ""); }
                catch (Exception ex)
                {
                    _snapshot = null;
                    Console.WriteLine("[SceneSwap] Push failed: " + ex.Message);
                }
                finally { _busy = false; }
            });
            return true;
        }

        private static void DoPush(string scenePath, string refreshNodes)
        {
            GameGraph? graph = CurrentScene.Graph;
            if (graph == null)
            {
                Console.WriteLine("[SceneSwap] Push: no active scene.");
                return;
            }

            string json = SceneSerializer.SaveSceneToString(graph, CurrentScene.ActiveCamera);
            json = RefreshFromAuthored(json, graph.SourceScenePath, refreshNodes);
            _snapshot = new Snapshot
            {
                Json = json,
                Name = string.IsNullOrWhiteSpace(graph.SceneName) ? "Scene" : graph.SceneName,
                Register = Register.Export()
            };

            string path = ResourceManager.NormalizePath(scenePath);
            Console.WriteLine($"[SceneSwap] Snapshot taken ({json.Length / 1024} KB); opening '{path}'.");

            if (GameManager.StateHost?.GetCurrentState() is GameState gameState)
            {
                gameState.SetScene(path);
            }
            else if (!CurrentScene.Open(path, graph))
            {
                Console.WriteLine($"[SceneSwap] Push: could not open '{path}'.");
                _snapshot = null;
            }
        }

        /// <summary>
        /// In the snapshot JSON, replace each node named in <paramref name="names"/> with the same node from the scene's
        /// authored file (children included). Unknown names, or an unreadable file, leave the snapshot as it is.
        /// </summary>
        private static string RefreshFromAuthored(string json, string? authoredPath, string names)
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in names.Split(','))
                if (n.Trim().Length > 0)
                    wanted.Add(n.Trim());
            if (wanted.Count == 0 || string.IsNullOrWhiteSpace(authoredPath))
                return json;

            try
            {
                byte[]? bytes = ResourceManager.LoadVFileData(authoredPath);
                if (bytes == null || bytes.Length == 0)
                {
                    Console.WriteLine($"[SceneSwap] Cannot refresh {names}: '{authoredPath}' not readable.");
                    return json;
                }

                JsonNode? authored = JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('﻿'));
                JsonNode? snapshot = JsonNode.Parse(json);
                if (authored?["Roots"] is not JsonArray authoredRoots || snapshot?["Roots"] is not JsonArray snapshotRoots)
                    return json;

                var fresh = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
                CollectNamed(authoredRoots, wanted, fresh);
                int replaced = ReplaceNamed(snapshotRoots, fresh);
                Console.WriteLine($"[SceneSwap] Refreshed {replaced} node(s) from '{authoredPath}' ({names}).");
                return replaced > 0 ? snapshot.ToJsonString() : json;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[SceneSwap] Refresh from the authored scene failed: " + ex.Message);
                return json;
            }
        }

        private static string? NameOf(JsonNode? node) =>
            node is JsonObject o && o["Name"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

        private static void CollectNamed(JsonArray nodes, HashSet<string> wanted, Dictionary<string, JsonNode> into)
        {
            foreach (JsonNode? node in nodes)
            {
                string? name = NameOf(node);
                if (name != null && wanted.Contains(name) && !into.ContainsKey(name))
                    into[name] = node!.DeepClone();
                if (node is JsonObject o && o["Children"] is JsonArray children)
                    CollectNamed(children, wanted, into);
            }
        }

        private static int ReplaceNamed(JsonArray nodes, Dictionary<string, JsonNode> fresh)
        {
            int replaced = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                JsonNode? node = nodes[i];
                string? name = NameOf(node);
                if (name != null && fresh.TryGetValue(name, out JsonNode? authored))
                {
                    nodes[i] = authored.DeepClone();
                    replaced++;
                }
                else if (node is JsonObject o && o["Children"] is JsonArray children)
                {
                    replaced += ReplaceNamed(children, fresh);
                }
            }
            return replaced;
        }

        // ------------------------------------------------------------------ pop

        public static bool Pop()
        {
            if (_busy || _snapshot == null)
                return false;
            var gameState = GameManager.StateHost?.GetCurrentState() as GameState;
            if (gameState != null && gameState.IsSceneLoading)
                return false;
            GameUI? ui = gameState?.UI ?? GameManager.PlayUI;
            if (ui == null || CurrentScene.Graph == null)
                return false;

            _busy = true;
            Snapshot snap = _snapshot;
            ui.Post(() =>
            {
                try { BeginPop(snap, gameState, ui); }
                catch (Exception ex)
                {
                    _busy = false;
                    Console.WriteLine("[SceneSwap] Pop failed: " + ex.Message);
                }
            });
            return true;
        }

        private static void BeginPop(Snapshot snap, GameState? gameState, GameUI ui)
        {
            GameGraph graph = CurrentScene.Graph!;
            // Whatever the Register holds now was set while away. Play clears the Register, so keep it to lay over the
            // overworld's own once that is back: changes made while away win, nothing from the overworld is lost.
            snap.LandedRegister = Register.Export();

            // The normal route: exactly the same teardown, loading screen, renderer Bake and HUD start as opening any scene
            // (GameState.SetScene). A hand-made restore that skipped the Bake left the renderer drawing a scene that no longer
            // existed, which is what lost the GPU device on take-off.
            if (gameState != null)
            {
                WaitGpuIdle("before restore");
                Console.WriteLine($"[SceneSwap] Restoring '{snap.Name}' (GameState route)...");
                bool started = gameState.SetSceneFromJson(
                    snap.Json, snap.Name, fireStartEvent: false,
                    beforePlay: () => { _restoring = true; },
                    afterPlay: () =>
                    {
                        if (snap.Register != null)
                            Register.Import(snap.Register, merge: false);
                        if (snap.LandedRegister != null)
                            Register.Import(snap.LandedRegister, merge: true);   // matching names take the value set while away
                    },
                    onFinished: () =>
                    {
                        _busy = false;
                        ui.Post(() =>
                        {
                            _restoring = false;
                            _snapshot = null;
                            Console.WriteLine("[SceneSwap] Restore complete.");
                        });
                    });
                if (!started)
                {
                    _busy = false;
                    Console.WriteLine("[SceneSwap] Restore could not start (a scene is already loading).");
                }
                return;
            }

            GameManager.ClearActiveUI();
            if (gameState != null)
            {
                gameState.BeginLoadingScreen(snap.Name);
                gameState.ReportLoadingProgress(0.02f);
            }

            int mainThreadId = Environment.CurrentManagedThreadId;
            void RunOnMain(Action action)
            {
                if (Environment.CurrentManagedThreadId == mainThreadId)
                {
                    action();
                    return;
                }
                using var done = new ManualResetEventSlim(false);
                Exception? error = null;
                ui.Post(() =>
                {
                    try { action(); }
                    catch (Exception ex) { error = ex; }
                    finally { done.Set(); }
                });
                done.Wait();
                if (error != null)
                    throw new InvalidOperationException(error.Message, error);
            }

            Console.WriteLine($"[SceneSwap] Restoring '{snap.Name}'...");
            Task.Run(() =>
            {
                try
                {
                    gameState?.ReportLoadingProgress(0.05f);
                    // The current scene is torn down on the main thread (physics, play state).
                    RunOnMain(() =>
                    {
                        // Let the GPU finish the frame it is on before the scene it is drawing is torn down and the
                        // next one is built: tearing down under a busy render target is what makes a driver time out.
                        try { GameRenderer.Current?.Wait(); } catch (Exception ex) { Console.WriteLine("[SceneSwap] Wait: " + ex.Message); }
                        WaitGpuIdle("before teardown");
                        if (graph.State != GraphState.Stopped)
                            graph.StopForSceneChange();
                        WaitGpuIdle("after teardown");
                    });

                    var options = new SceneSerializer.SceneLoadOptions
                    {
                        OnProgress = (fraction, _) => gameState?.ReportLoadingProgress(0.08f + Math.Clamp(fraction, 0f, 1f) * 0.72f),
                        RunOnMainThread = RunOnMain
                    };
                    SceneSerializer.LoadSceneResult? result =
                        SceneSerializer.LoadSceneFromJson(graph, snap.Json, GameRenderer.Current, "", options);
                    gameState?.ReportLoadingProgress(0.82f);

                    RunOnMain(() =>
                    {
                        try
                        {
                            Apply(graph, gameState, ui, snap, result);
                            gameState?.ReportLoadingProgress(1f);
                        }
                        finally
                        {
                            gameState?.EndLoadingScreen();
                        }
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[SceneSwap] Restore failed: " + ex);
                    try { RunOnMain(() => gameState?.EndLoadingScreen()); } catch { /* ignore */ }
                }
                finally
                {
                    _busy = false;
                }
            });
        }

        /// <summary>Wait for EVERY queue (graphics, transfer, ray tracing), not just the main renderer: the scene being left
        /// can have work in flight anywhere, and freeing its buffers and textures under it is how a device is lost.</summary>
        private static void WaitGpuIdle(string when)
        {
            try { Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle(); }
            catch (Exception ex) { Console.WriteLine($"[SceneSwap] DeviceWaitIdle ({when}): {ex.Message}"); }
        }

        /// <summary>The restored graph is loaded: camera, play, register, HUD. Main thread.</summary>
        private static void Apply(GameGraph graph, GameState? gameState, GameUI ui, Snapshot snap, SceneSerializer.LoadSceneResult? result)
        {
            CameraComponent? cam = null;
            if (result != null && !string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                cam = FindCamera(graph, result.ActiveGameCameraNodeName);
            cam ??= FindFirstGameCamera(graph);

            CurrentScene.Bind(graph, cam);
            if (cam != null)
            {
                CurrentScene.SetActiveCamera(cam);
                CinePlaybackContext.HostSetActiveCamera3D?.Invoke(cam);
            }

            ProjectInfo.CurrentRunMode = RunMode.Playing;

            // Scripts take their stash in OnPlay while this is set. It stays set until the next UI update, so any
            // OnPlay deferred to the first frame still sees it.
            _restoring = true;
            try
            {
                // Not a new game: no start event.
                graph.Play(fireStartEvent: false, fireBeginPlayLogic: true);
                if (snap.Register != null)
                    Register.Import(snap.Register, merge: false);
                if (snap.LandedRegister != null)
                    Register.Import(snap.LandedRegister, merge: true);   // matching names take the value set while away

                if (gameState != null)
                {
                    gameState.AdoptPlayCamera(cam);
                    gameState.RestartPlayHud();
                }
                else
                {
                    RestartEditorPlayHud(graph, ui);
                }
                GameGlobalRuntime.NotifySceneLoaded(graph);
            }
            finally
            {
                ui.Post(() =>
                {
                    _restoring = false;
                    _snapshot = null;
                    Console.WriteLine("[SceneSwap] Restore complete.");
                });
            }
        }

        // Editor "Full Play" has no GameState: remount the scene's HUD on the play UI.
        private static void RestartEditorPlayHud(GameGraph graph, GameUI ui)
        {
            HudBase? hud = SceneHudRuntime.Current;
            SceneHudRuntime.Stop(ref hud);
            Vector2 viewport = ui.FadeOverlaySize;
            if (viewport.X < 1f || viewport.Y < 1f)
                viewport = CurrentScene.ViewportSize.X > 1f ? CurrentScene.ViewportSize : new Vector2(1280f, 720f);
            ui.UseGameChrome = true;
            ui.AllowInputDuringPlay = true;
            ui.HandleInputInUpdate = true;
            ui.FadeOverlaySize = viewport;
            SceneGuiSettings.Apply(graph);
            SceneHudRuntime.TryStart(graph, ui, viewport);
        }

        private static CameraComponent? FindCamera(GameGraph graph, string name)
        {
            foreach (GraphNode root in graph.Roots)
            {
                CameraComponent? found = FindCamera(root, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static CameraComponent? FindCamera(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                CameraComponent? cam = node.GetComponent<CameraComponent>();
                if (cam != null)
                    return cam;
            }
            foreach (GraphNode child in node.GraphChildren)
            {
                CameraComponent? found = FindCamera(child, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static CameraComponent? FindFirstGameCamera(GameGraph graph)
        {
            foreach (GraphNode root in graph.Roots)
            {
                if (string.Equals(root.Name, "Editor Camera", StringComparison.OrdinalIgnoreCase))
                    continue;
                CameraComponent? cam = FindFirst(root);
                if (cam != null)
                    return cam;
            }
            return null;
        }

        private static CameraComponent? FindFirst(GraphNode node)
        {
            CameraComponent? cam = node.GetComponent<CameraComponent>();
            if (cam != null)
                return cam;
            foreach (GraphNode child in node.GraphChildren)
            {
                CameraComponent? found = FindFirst(child);
                if (found != null)
                    return found;
            }
            return null;
        }
    }
}
