using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Input;

namespace Virtual3D.World
{
    public static partial class CurrentScene
    {
        /// <summary>Advance scene helpers (timers, tweens, debug draw aging).</summary>
        public static void Tick(float dt)
        {
            SceneScheduler.Tick(dt);
            DebugDraw.Tick(dt);
        }

        // ---- Find (scene-wide; recursive) ------------------------------------

        public static T? FindNode<T>() where T : GraphNode
        {
            if (Graph == null) return null;
            foreach (var root in Graph.Roots)
            {
                var found = FindNodeRecursive<T>(root);
                if (found != null) return found;
            }
            return null;
        }

        public static List<T> FindNodes<T>() where T : GraphNode
        {
            var list = new List<T>();
            if (Graph == null) return list;
            foreach (var root in Graph.Roots)
                CollectNodesRecursive(root, list);
            return list;
        }

        public static GraphNode? FindNodeByName(string name, bool recursive = true)
        {
            if (Graph == null || string.IsNullOrEmpty(name)) return null;
            foreach (var root in Graph.Roots)
            {
                if (string.Equals(root.Name, name, StringComparison.OrdinalIgnoreCase))
                    return root;
                if (!recursive) continue;
                var found = FindNodeByNameRecursive(root, name);
                if (found != null) return found;
            }
            return null;
        }

        static readonly Dictionary<string, List<GraphNode>> _tagQueryCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, long> _tagQueryNextMs = new(StringComparer.OrdinalIgnoreCase);
        static GameGraph? _tagQueryGraph;
        const long TagQueryRefreshMs = 400;

        /// <summary>
        /// Scene-wide tag query. Results are cached ~400ms per tag so HUD (radar enemies)
        /// does not DFS+alloc the whole NYBridge every frame.
        /// Do not mutate the returned list.
        /// </summary>
        public static List<GraphNode> FindNodesWithTag(string tag)
        {
            var empty = s_emptyTagged;
            if (Graph == null || string.IsNullOrWhiteSpace(tag))
                return empty;

            if (!ReferenceEquals(_tagQueryGraph, Graph))
            {
                _tagQueryCache.Clear();
                _tagQueryNextMs.Clear();
                _tagQueryGraph = Graph;
            }

            long now = Environment.TickCount64;
            if (_tagQueryCache.TryGetValue(tag, out var cached)
                && _tagQueryNextMs.TryGetValue(tag, out var next)
                && now < next)
                return cached;

            if (!_tagQueryCache.TryGetValue(tag, out cached) || cached == null)
            {
                cached = new List<GraphNode>(16);
                _tagQueryCache[tag] = cached;
            }
            else
                cached.Clear();

            foreach (var root in Graph.Roots)
                CollectTaggedRecursive(root, tag, cached);
            _tagQueryNextMs[tag] = now + TagQueryRefreshMs;
            return cached;
        }

        static readonly List<GraphNode> s_emptyTagged = new(0);

        public static void InvalidateTagQueryCache()
        {
            _tagQueryCache.Clear();
            _tagQueryNextMs.Clear();
            _tagQueryGraph = null;
        }

        public static T? FindNearest<T>(Vector3 worldPosition, float maxDistance = float.MaxValue) where T : GraphNode
        {
            T? best = null;
            float bestDist = maxDistance;
            foreach (var n in FindNodes<T>())
            {
                float d = (n.WorldPosition - worldPosition).Length;
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = n;
                }
            }
            return best;
        }

        public static List<T> FindInRadius<T>(Vector3 worldPosition, float radius) where T : GraphNode
        {
            float r2 = radius * radius;
            var list = new List<T>();
            foreach (var n in FindNodes<T>())
            {
                if ((n.WorldPosition - worldPosition).LengthSquared <= r2)
                    list.Add(n);
            }
            return list;
        }

        // ---- Overlap / LOS / ground -----------------------------------------

        public static List<GraphNode> OverlapSphere(Vector3 center, float radius, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            var ignore = ignoreNodes != null ? new HashSet<GraphNode>(ignoreNodes) : null;
            var hits = new List<GraphNode>();
            if (Graph == null) return hits;

            void Walk(GraphNode node)
            {
                if (ignore != null && ignore.Contains(node)) return;
                if (TryGetWorldBounds(node, out var aabb) && GameMaths.SphereOverlapsAABB(center, radius, aabb))
                    hits.Add(node);
                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in Graph.Roots)
                Walk(root);
            return hits;
        }

        public static List<GraphNode> OverlapBox(Vector3 center, Vector3 halfExtents, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            var box = new BoundingBox(center - halfExtents, center + halfExtents);
            var ignore = ignoreNodes != null ? new HashSet<GraphNode>(ignoreNodes) : null;
            var hits = new List<GraphNode>();
            if (Graph == null) return hits;

            void Walk(GraphNode node)
            {
                if (ignore != null && ignore.Contains(node)) return;
                if (TryGetWorldBounds(node, out var aabb) && aabb.Intersects(box))
                    hits.Add(node);
                foreach (var child in node.GraphChildren)
                    Walk(child);
            }

            foreach (var root in Graph.Roots)
                Walk(root);
            return hits;
        }

        public static bool HasLineOfSight(Vector3 from, Vector3 to, IEnumerable<GraphNode>? ignoreNodes = null)
        {
            var hit = RayCast(from, to, ignoreNodes);
            return !hit.Hit;
        }

        public static bool HasLineOfSight(GraphNode from, GraphNode to)
        {
            if (from == null || to == null) return false;
            return HasLineOfSight(from.WorldPosition, to.WorldPosition, new[] { from, to });
        }

        public static RayCastHit GroundCast(Vector3 origin, float maxDistance = 1000f) =>
            RayCast(origin, -Vector3.UnitY, maxDistance);

        public static bool TryGetGround(Vector3 origin, out RayCastHit hit, float maxDistance = 1000f)
        {
            hit = GroundCast(origin, maxDistance);
            return hit.Hit;
        }

        // ---- Spawn / destroy / load ----------------------------------------

        public static T Spawn<T>(Vector3? position = null, string? name = null) where T : GraphNode, new()
        {
            var node = new T();
            if (!string.IsNullOrEmpty(name)) node.Name = name;
            if (position.HasValue) node.LocalPosition = position.Value;
            Graph?.AddRoot(node);
            return node;
        }

        public static GraphNode? SpawnModel(string modelPath, Vector3 position, string? name = null)
        {
            if (Graph == null || string.IsNullOrWhiteSpace(modelPath)) return null;
            var model = ResourceManager.LoadModel(modelPath);
            if (model?.RootNode == null) return null;
            var root = model.RootNode;
            if (!string.IsNullOrEmpty(name)) root.Name = name;
            root.LocalPosition = position;
            Graph.AddRoot(root);
            return root;
        }

        private const int PlayFxPoolMaxPerPath = 24;
        private static readonly Dictionary<string, Stack<ParticleFXNode>> PlayFxPool =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Drop pooled one-shot FX nodes (scene replace / New Scene).</summary>
        public static void ClearPlayFxPool()
        {
            foreach (var kv in PlayFxPool)
            {
                while (kv.Value.Count > 0)
                {
                    var n = kv.Value.Pop();
                    try { n.Shutdown(); } catch { /* ignore */ }
                }
            }
            PlayFxPool.Clear();
        }

        /// <summary>
        /// Return a finished AutoDestroy PlayFX node to the pool (keeps loaded FX layers).
        /// </summary>
        internal static bool TryRecyclePlayFx(ParticleFXNode node)
        {
            if (node == null || !node.IsPlayFxPooled || Graph == null)
                return false;
            string path = ResourceManager.NormalizePath(node.FxAssetPath ?? "");
            if (string.IsNullOrWhiteSpace(path))
                return false;

            if (!PlayFxPool.TryGetValue(path, out var stack))
            {
                stack = new Stack<ParticleFXNode>(PlayFxPoolMaxPerPath);
                PlayFxPool[path] = stack;
            }
            if (stack.Count >= PlayFxPoolMaxPerPath)
                return false; // caller ClearEffects + Destroy

            try { node.ParkForPlayFxPool(); }
            catch { return false; }

            if (node.Parent is GraphNode parent)
            {
                parent.RemoveChild(node);
                node.SetGraphInternal(null);
            }
            else if (Graph.Roots.Contains(node))
            {
                Graph.RemoveRoot(node);
            }

            stack.Push(node);
            return true;
        }

        public static ParticleFXNode? PlayFX(string fxAssetPath, Vector3 worldPosition, bool autoBegin = true)
        {
            if (Graph == null || string.IsNullOrWhiteSpace(fxAssetPath)) return null;
            if (!ParticleFXNode.IsParticleFxPath(fxAssetPath))
            {
                Console.WriteLine(
                    $"[CurrentScene.PlayFX] Rejected non-particle collision FX path '{fxAssetPath}'.");
                return null;
            }

            string path = ResourceManager.NormalizePath(fxAssetPath);
            var particles = ParticleSystem ?? GameRenderer.Current?.RasterManager?.ParticleSystem;

            ParticleFXNode? node = null;
            if (PlayFxPool.TryGetValue(path, out var stack) && stack.Count > 0)
            {
                node = stack.Pop();
                node.ReactivateFromPlayFxPool(worldPosition, particles);
            }
            else
            {
                node = new ParticleFXNode
                {
                    Name = ParticleFXNode.SuggestNodeName(path),
                    LocalPosition = worldPosition,
                    FxAssetPath = path,
                    AutoDestroyWhenFinished = true,
                    IsPlayFxPooled = true,
                    IsActive = true,
                    IsVisible = true
                };
            }

            Graph.AddRoot(node);
            // LocalPosition does not update WorldMatrix until this runs — without it,
            // GPU emitters spawn at the origin instead of worldPosition.
            node.UpdateWorldTransform(Matrix4.Identity);
            // Fresh node: bind loads FX layers. Pooled reuse keeps layers (Reactivate above).
            if (node.Effects.Count == 0)
                node.BindParticleSystem(particles);
            node.IsPlayFxPooled = true;
            // Binding / reuse: re-run hierarchy so GPU emitters get the contact-point transform.
            node.UpdateWorldTransform(Matrix4.Identity);
            foreach (var fx in node.Effects)
                fx.SyncGpuEmitters();
            if (node.Effects.Count == 0)
            {
                Console.WriteLine(
                    $"[CurrentScene.PlayFX] '{fxAssetPath}' spawned no FX layers — check the asset path.");
                Destroy(node);
                return null;
            }
            if (autoBegin)
                node.Begin();
            return node;
        }

        public static void Destroy(GraphNode? node)
        {
            if (node == null || Graph == null) return;
            ShutdownParticleFxInSubtree(node);
            if (node.Parent is GraphNode parent)
            {
                parent.RemoveChild(node);
                node.SetGraphInternal(null);
            }
            else
            {
                // RemoveRoot clears Graph + StructureDirty (Roots.Remove alone left stale BVH/ECS).
                Graph.RemoveRoot(node);
            }
        }

        private static void ShutdownParticleFxInSubtree(GraphNode node)
        {
            if (node is ParticleFXNode pfx)
                pfx.Shutdown();

            foreach (var child in node.GraphChildren.ToList())
                ShutdownParticleFxInSubtree(child);
        }

        public static bool Load(string scenePath)
        {
            if (Graph == null || string.IsNullOrWhiteSpace(scenePath)) return false;
            var result = ResourceManager.LoadScene(Graph, scenePath, GameRenderer.Current);
            return result != null;
        }

        /// <summary>
        /// Completely replace the bound scene with <paramref name="scenePath"/>.
        /// If a play session is active, tears down play without restoring the previous
        /// play snapshot, loads the new scene, then starts play again (editor play-mode
        /// restore JSON captured at StartPlay is left intact for Stop).
        /// </summary>
        public static bool Open(string scenePath, GameGraph? graph = null)
        {
            graph ??= Graph;
            if (graph == null || string.IsNullOrWhiteSpace(scenePath))
                return false;

            string path = ResourceManager.NormalizePath(scenePath);
            bool resumePlay = ProjectInfo.IsPlaySession
                || graph.State == GraphState.Playing
                || graph.State == GraphState.Paused;

            if (graph.State != GraphState.Stopped)
                graph.StopForSceneChange();

            IGameRenderer? renderer = GameRenderer.Current;
            SceneSerializer.LoadSceneResult? result;
            try
            {
                result = ResourceManager.LoadScene(graph, path, renderer);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CurrentScene.Open] Failed to load '{path}': {ex.Message}");
                return false;
            }

            if (result == null)
            {
                Console.WriteLine($"[CurrentScene.Open] Scene not found: '{path}'");
                return false;
            }

            CameraComponent? cam = null;
            if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                cam = FindCameraComponentByName(graph, result.ActiveGameCameraNodeName);
            cam ??= FindFirstGameCamera(graph);
            Bind(graph, cam);

            // SceneView play mode prefers the host play camera (EditorGlobals.ActiveGameCamera)
            // over CurrentScene.ActiveCamera. Cine Stop restores the pre-cine host camera, which
            // is usually a node from the *previous* scene that Roots.Clear() just dropped.
            // Without this sync, the viewport keeps looking through that dead camera — HUD/mines
            // from the new scene can still draw, but the player craft is off-frame.
            SyncHostPlayCamera(cam);

            if (resumePlay)
            {
                ProjectInfo.CurrentRunMode = RunMode.Playing;

                // Keep GameGlobal across map changes; only notify the new scene.
                bool hadGlobal = GameGlobalRuntime.Current != null;
                GameGlobalRuntime.EnsureStarted();
                if (hadGlobal)
                    GameGlobalRuntime.NotifySceneLoaded(graph);

                var ui = GameManager.PlayOrCurrentUI;
                if (ui != null)
                {
                    HudBase? hud = SceneHudRuntime.Current;
                    SceneHudRuntime.Stop(ref hud);
                    Vector2? viewport = ViewportSize.X > 1f && ViewportSize.Y > 1f ? ViewportSize : null;
                    SceneHudRuntime.TryStart(graph, ui, viewport);
                }

                graph.Play();
            }

            Console.WriteLine($"[CurrentScene.Open] Opened '{path}' (resumePlay={resumePlay}).");
            return true;
        }

        /// <summary>
        /// Push the active play camera to the editor/host hook so mid-play scene changes
        /// do not leave a destroyed previous-scene camera selected.
        /// </summary>
        private static void SyncHostPlayCamera(CameraComponent? cam)
        {
            if (cam == null)
                return;

            if (CinePlaybackContext.HostSetActiveCamera3D != null)
                CinePlaybackContext.HostSetActiveCamera3D(cam);
            else
                SetActiveCamera(cam);
        }

        private static CameraComponent? FindCameraComponentByName(GameGraph graph, string name)
        {
            foreach (var root in graph.Roots)
            {
                var cam = FindCameraComponentByName(root, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private static CameraComponent? FindCameraComponentByName(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                var cam = node.GetComponent<CameraComponent>();
                if (cam != null) return cam;
            }
            foreach (var child in node.GraphChildren)
            {
                var found = FindCameraComponentByName(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private static CameraComponent? FindFirstGameCamera(GameGraph graph)
        {
            foreach (var root in graph.Roots)
            {
                if (string.Equals(root.Name, "Editor Camera", StringComparison.OrdinalIgnoreCase))
                    continue;
                var cam = FindFirstGameCamera(root);
                if (cam != null) return cam;
            }
            return null;
        }

        private static CameraComponent? FindFirstGameCamera(GraphNode node)
        {
            if (!string.Equals(node.Name, "Editor Camera", StringComparison.OrdinalIgnoreCase))
            {
                var cam = node.GetComponent<CameraComponent>();
                if (cam != null) return cam;
            }
            foreach (var child in node.GraphChildren)
            {
                var found = FindFirstGameCamera(child);
                if (found != null) return found;
            }
            return null;
        }

        // ---- Audio / input -------------------------------------------------

        /// <summary>Play a non-positional (2D) one-shot. Use <see cref="PlaySoundAt"/> for 3D.</summary>
        public static Channel? PlaySound(string path, float volume = 1f, bool affectedByTimeTracks = true)
        {
            try
            {
                var sound = GameSound.FromFile(path);
                var ch = new Channel();
                ch.BindBuffer(sound.BufferId);
                ch.Volume = volume;
                ch.AffectedByTimeTracks = affectedByTimeTracks;
                // Channel defaults to 2D — no camera-distance attenuation.
                ch.Play();
                return ch;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CurrentScene.PlaySound] {ex.Message}");
                return null;
            }
        }

        /// <summary>Play a positional 3D one-shot at a world position (same spatial model as SoundNode).</summary>
        public static Channel? PlaySoundAt(string path, Vector3 worldPosition, float volume = 1f, float maxDistance = 50f, bool affectedByTimeTracks = true)
        {
            var ch = PlaySound(path, volume, affectedByTimeTracks);
            ch?.SetWorldPosition(worldPosition, maxDistance);
            return ch;
        }

        /// <summary>
        /// Plays a cached 3D collision one-shot at <paramref name="worldPosition"/>.
        /// Volume and pitch follow <see cref="CollisionImpactAudio"/> from impact strength (m/s).
        /// Not gated by collision FX minimum impact — every contact may play (possibly near-silent).
        /// </summary>
        public static Channel? PlayCollisionSoundAt(
            string path,
            Vector3 worldPosition,
            float impactStrength,
            float maxDistance = 50f)
        {
            if (string.IsNullOrWhiteSpace(path) || !SoundNode.IsAudioPath(path))
                return null;
            if (!GameAudio.IsInitialized)
                return null;

            float volume = CollisionImpactAudio.MapVolume(impactStrength);
            float pitch = CollisionImpactAudio.MapPitch(impactStrength);

            try
            {
                if (!GameSound.TryGetShared(path, out var sound))
                    return null;

                var ch = new Channel();
                ch.BindBuffer(sound.BufferId);
                ch.Volume = volume;
                ch.Pitch = pitch;
                ch.AffectedByTimeTracks = false;
                ch.SetWorldPosition(worldPosition, maxDistance);
                ch.Play();
                return ch;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CurrentScene.PlayCollisionSoundAt] {ex.Message}");
                return null;
            }
        }

        public static bool IsActionDown(string action) => GameInput.IsActionDown(action);
        public static bool IsActionPressed(string action) => GameInput.IsActionPressed(action);
        public static Vector2 GetMoveAxes() => GameInput.GetMovement();
        public static Vector2 GetLookAxes() => GameInput.GetLook();

        public static RayCastHit CursorRayCast() => MousePick();

        public static void AssertBound(string context = "CurrentScene")
        {
            if (Graph == null)
                Console.WriteLine($"[{context}] No scene graph bound.");
            if (ActiveCamera == null)
                Console.WriteLine($"[{context}] No active camera bound.");
        }

        public static void Shake(float amplitude, float durationSeconds)
        {
            if (ActiveCamera?.Owner == null || durationSeconds <= 0f) return;
            var camNode = ActiveCamera.Owner;
            Vector3 basePos = camNode.LocalPosition;
            SceneScheduler.Tween(durationSeconds, t =>
            {
                float falloff = 1f - t;
                Vector3 offset = GameRandom.InsideUnitSphere() * (amplitude * falloff);
                camNode.LocalPosition = basePos + offset;
            }, () => camNode.LocalPosition = basePos);
        }

        // ---- Internals -----------------------------------------------------

        private static T? FindNodeRecursive<T>(GraphNode node) where T : GraphNode
        {
            if (node is T match) return match;
            foreach (var child in node.GraphChildren)
            {
                var found = FindNodeRecursive<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        private static void CollectNodesRecursive<T>(GraphNode node, List<T> list) where T : GraphNode
        {
            if (node is T match) list.Add(match);
            foreach (var child in node.GraphChildren)
                CollectNodesRecursive(child, list);
        }

        private static GraphNode? FindNodeByNameRecursive(GraphNode node, string name)
        {
            foreach (var child in node.GraphChildren)
            {
                if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                    return child;
                var found = FindNodeByNameRecursive(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private static void CollectTaggedRecursive(GraphNode node, string tag, List<GraphNode> list)
        {
            if (node.HasTag(tag)) list.Add(node);
            foreach (var child in node.GraphChildren)
                CollectTaggedRecursive(child, tag, list);
        }

        internal static bool TryGetWorldBounds(GraphNode node, out BoundingBox aabb)
        {
            aabb = default;
            bool any = false;
            foreach (var comp in node.Components)
            {
                Mesh? m = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (m == null || node == null) continue;
                var world = m.LocalAABB.Transform(comp.Owner?.WorldMatrix ?? node.WorldMatrix);
                aabb = any ? BoundingBox.Union(aabb, world) : world;
                any = true;
            }
            return any;
        }
    }
}
