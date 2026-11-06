using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;

namespace Virtual3D.World
{
    /// <summary>
    /// Center-screen interaction targeting via ScenePickSystem (Vulkan compute mesh pick).
    /// Soft AABB / OpenCL / CPU mesh fallbacks have been removed.
    /// Also tracks Entered / Left for <see cref="CollisionBoxNode"/> volume overlap
    /// (not crosshair aim — aim only drives <see cref="CurrentTarget"/> and Clicked/Used).
    /// </summary>
    public static class NodeInteractionSystem
    {
        public static GraphNode? CurrentTarget { get; private set; }
        public static Vector3 HitPoint { get; private set; }
        public static float CurrentDistance { get; private set; }
        public static bool HasTarget => CurrentTarget != null;

        /// <summary>Name of the last node that received Clicked/Used (for Wait Until Interaction).</summary>
        public static string? LastInteractedNodeName { get; private set; }

        /// <summary>Increments on every Clicked/Used invocation.</summary>
        public static int InteractionGeneration { get; private set; }

        private static readonly List<GraphNode> InteractableScratch = new List<GraphNode>(32);
        private static readonly List<GraphNode> InteractableCache = new List<GraphNode>(64);
        private static GameGraph? _interactableCacheGraph;
        private static long _interactableCacheNextMs;
        private const long InteractableCacheRefreshMs = 250;
        private static readonly HashSet<NodeInteraction> ActiveEnteredInteractions = new HashSet<NodeInteraction>();
        private static readonly HashSet<NodeInteraction> DesiredEnteredInteractions = new HashSet<NodeInteraction>();
        private static readonly List<NodeInteraction> EnteredIxScratch = new List<NodeInteraction>(16);
        private static readonly List<GraphNode> NodeScratch = new List<GraphNode>(32);
        private static readonly List<EnterProbe> ProbeScratch = new List<EnterProbe>(16);

        private readonly struct EnterProbe
        {
            public readonly GameNode Node;
            public readonly Vector3 Position;
            public readonly float Radius;
            public readonly bool IsPlayer;

            public EnterProbe(GameNode node, Vector3 position, float radius, bool isPlayer)
            {
                Node = node;
                Position = position;
                Radius = radius;
                IsPlayer = isPlayer;
            }
        }

        /// <summary>
        /// Ray-picks the exact center of the current play/game viewport and updates
        /// <see cref="CurrentTarget"/> from a single ScenePickSystem cast.
        /// Also handles Interact (E) → <see cref="NodeInteraction.Clicked"/> when
        /// <paramref name="allowClickInput"/> is true, and volume Entered / Left transitions.
        /// </summary>
        /// <remarks>
        /// ScenePickSystem GPU mesh cast is authoritative. Soft AABB assist removed.
        /// </remarks>
        private static int _loseFocusFrames;
        private const int LoseFocusGraceFrames = 4;

        public static void UpdateCenterPick(bool allowClickInput = true)
        {
            if (GameCine.IsAnyPlaying)
            {
                ClearFocusImmediate();
                SyncEnteredLeft(null);
                return;
            }

            CameraComponent? camera = CurrentScene.ActiveCamera;
            GameGraph? graph = CurrentScene.Graph;
            if (graph == null || camera == null)
            {
                ClearFocusImmediate();
                SyncEnteredLeft(null);
                return;
            }

            Vector2 viewport = ResolveViewportSize();
            if (viewport.X < 1f || viewport.Y < 1f)
            {
                ClearFocusImmediate();
                SyncEnteredLeft(null);
                return;
            }

            Vector2 center = viewport * 0.5f;
            if (!CurrentScene.TryScreenToWorldRay(center, out Vector3 rayOrigin, out Vector3 rayEnd))
            {
                ClearFocusImmediate();
                SyncEnteredLeft(null);
                return;
            }

            Vector3 rayDir = rayEnd - rayOrigin;
            float rayLen = rayDir.Length;
            if (rayLen < 1e-6f)
            {
                ClearFocusImmediate();
                SyncEnteredLeft(null);
                return;
            }
            rayDir /= rayLen;

            float maxRange = 3f;
            RefreshInteractableCache(graph);
            InteractableScratch.Clear();
            InteractableScratch.AddRange(InteractableCache);
            for (int i = 0; i < InteractableScratch.Count; i++)
            {
                float r = InteractableScratch[i].InteractionRange;
                if (r > maxRange)
                    maxRange = r;
            }

            PlayerIgnoreScratch.Clear();
            foreach (var root in graph.Roots)
                CollectPlayerIgnore(root, PlayerIgnoreScratch);

            RayCastHit sceneHit = graph.RayCast(
                rayOrigin,
                rayOrigin + rayDir * maxRange,
                onlyGizmos: false,
                PlayerIgnoreScratch,
                ignoreSubtrees: true,
                RayCastQuery.InteractionAim);

            GraphNode? nextTarget = null;
            Vector3 nextHit = Vector3.Zero;
            float nextDist = float.MaxValue;
            float blockerDist = float.MaxValue;

            if (sceneHit.Hit && sceneHit.HitNode != null && sceneHit.HitNode.IsOmittedFromScenePick)
            {
                // Viewmodel clipped the ray. It is not a target and must not block the item behind it.
            }
            else if (sceneHit.Hit)
            {
                GraphNode? interactable = FindInteractableAncestor(sceneHit.HitNode);
                if (interactable != null)
                {
                    float range = interactable.InteractionRange > 0f ? interactable.InteractionRange : 3f;
                    if (sceneHit.Distance <= range)
                    {
                        nextTarget = interactable;
                        nextHit = sceneHit.Position;
                        nextDist = sceneHit.Distance;
                    }
                    else
                    {
                        blockerDist = sceneHit.Distance;
                    }
                }
                else
                {
                    blockerDist = sceneHit.Distance;
                }
            }

            // Interaction Collision Cube/Convex: cheap CPU AABB vs mesh bounds (no Vulkan pick).
            // Covers static interactables and nodes whose physics shape is hard to aim.
            TryCubeInteractionAssist(
                rayOrigin, rayDir, maxRange, blockerDist,
                ref nextTarget, ref nextHit, ref nextDist);

            if (nextTarget != null)
            {
                CommitFocus(nextTarget, nextHit, nextDist, allowClickInput);
            }
            else if (blockerDist < float.MaxValue)
            {
                ClearFocusImmediate();
            }
            else
            {
                CommitFocus(null, Vector3.Zero, float.MaxValue, allowClickInput);
            }

            SyncEnteredLeft(graph);
        }

        /// <summary>
        /// Aims <see cref="InteractionCollisionType.Cube"/> / Convex interactables via world AABB.
        /// CPU-only — does not use Vulkan mesh pick.
        /// </summary>
        private static void TryCubeInteractionAssist(
            Vector3 rayOrigin,
            Vector3 rayDir,
            float maxRange,
            float blockerDist,
            ref GraphNode? nextTarget,
            ref Vector3 nextHit,
            ref float nextDist)
        {
            for (int i = 0; i < InteractableScratch.Count; i++)
            {
                GraphNode node = InteractableScratch[i];
                if (node.IsOmittedFromScenePick)
                    continue;
                if (node.InteractionCollision != InteractionCollisionType.Cube
                    && node.InteractionCollision != InteractionCollisionType.Convex)
                    continue;
                if (!CurrentScene.TryGetWorldBounds(node, out BoundingBox aabb))
                    continue;
                if (!GameMaths.RayAABBIntersect(rayOrigin, rayDir, aabb, out float t)
                    || t < 0f
                    || t > maxRange
                    || t >= blockerDist
                    || t >= nextDist)
                    continue;

                float range = node.InteractionRange > 0f ? node.InteractionRange : 3f;
                if (t > range)
                    continue;

                nextTarget = node;
                nextHit = rayOrigin + rayDir * t;
                nextDist = t;
            }
        }

        private static void CommitFocus(GraphNode? next, Vector3 hitPoint, float distance, bool allowClickInput)
        {
            if (next != null)
            {
                _loseFocusFrames = 0;
                CurrentTarget = next;
                HitPoint = hitPoint;
                CurrentDistance = distance;

                if (allowClickInput && GameInput.IsActionPressed("Interact"))
                    TryInteract(next);
                return;
            }

            if (CurrentTarget == null)
                return;

            if (!CurrentTarget.IsActive || !CurrentTarget.IsAimHoverTarget)
            {
                ClearFocusImmediate();
                return;
            }

            _loseFocusFrames++;
            if (_loseFocusFrames >= LoseFocusGraceFrames)
                ClearFocusImmediate();
        }

        /// <summary>
        /// Fires Interaction Clicked. Carryable E is owned by the game project (NP FPS controller).
        /// </summary>
        private static void TryInteract(GraphNode target)
        {
            if (target.Carryable)
                return;
            if (target.Interaction && HasUsableInteraction(target))
                InvokeClicked(target);
        }

        /// <summary>
        /// True when the interaction owner has no scripts, or at least one
        /// <see cref="NodeInteraction.IsActive"/> script (usable for Use prompt / E).
        /// </summary>
        public static bool HasUsableInteraction(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null)
                return true;
            if (owner.Interactions.Count == 0)
                return true;
            for (int i = 0; i < owner.Interactions.Count; i++)
            {
                if (owner.Interactions[i].IsActive)
                    return true;
            }
            return false;
        }

        /// <summary>Clears center-aim focus (used after NP carry/drop).</summary>
        public static void ClearFocus() => ClearFocusImmediate();

        /// <summary>
        /// Optional play-mode outline target set by the game (e.g. NP carry/pickup hover).
        /// When null, play outline uses <see cref="CurrentTarget"/> if it wants hover outline.
        /// </summary>
        public static GraphNode? PlayHoverOutlineTarget { get; set; }

        private static void ClearFocusImmediate()
        {
            CurrentTarget = null;
            HitPoint = Vector3.Zero;
            CurrentDistance = float.MaxValue;
            _loseFocusFrames = 0;
        }

        private static readonly List<GraphNode> PlayerIgnoreScratch = new List<GraphNode>(4);

        private static void CollectPlayerIgnore(GraphNode node, List<GraphNode> list)
        {
            if (IsPlayerNode(node))
                list.Add(node);

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectPlayerIgnore(gn, list);
            }
        }

        private static void SyncEnteredLeft(GameGraph? graph)
        {
            DesiredEnteredInteractions.Clear();

            if (graph != null)
            {
                CollectEnterProbes(graph, ProbeScratch);

                NodeScratch.Clear();
                foreach (var root in graph.Roots)
                    CollectCollisionBoxes(root, NodeScratch);

                for (int b = 0; b < NodeScratch.Count; b++)
                {
                    if (NodeScratch[b] is not CollisionBoxNode box
                        || !box.IsActive
                        || !box.Interaction)
                        continue;

                    GraphNode? owner = FindInteractionOwner(box);
                    if (owner == null || owner.Interactions.Count == 0)
                        continue;

                    for (int p = 0; p < ProbeScratch.Count; p++)
                    {
                        EnterProbe probe = ProbeScratch[p];
                        if (!box.OverlapsSphere(probe.Position, probe.Radius))
                            continue;

                        for (int i = 0; i < owner.Interactions.Count; i++)
                        {
                            NodeInteraction ix = owner.Interactions[i];
                            if (!ix.IsActive)
                                continue;
                            if (ix.ColliderForPlayer && !probe.IsPlayer)
                                continue;
                            DesiredEnteredInteractions.Add(ix);
                        }
                    }
                }

                // Crosshair / CurrentTarget only selects and Clicked — not Entered/Left.
            }

            // Left first (interactions no longer desired).
            EnteredIxScratch.Clear();
            foreach (var ix in ActiveEnteredInteractions)
            {
                if (!DesiredEnteredInteractions.Contains(ix))
                    EnteredIxScratch.Add(ix);
            }
            for (int i = 0; i < EnteredIxScratch.Count; i++)
            {
                NodeInteraction ix = EnteredIxScratch[i];
                ActiveEnteredInteractions.Remove(ix);
                ix.DispatchLeft();
            }

            foreach (var ix in DesiredEnteredInteractions)
            {
                if (ActiveEnteredInteractions.Add(ix))
                    ix.DispatchEntered();
            }
        }

        /// <summary>True if <paramref name="node"/> or an ancestor GameNode has <see cref="GameNode.IsPlayer"/>.</summary>
        public static bool IsPlayerNode(GraphNode? node)
        {
            for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
            {
                if (n is GameNode gn && gn.IsPlayer)
                    return true;
            }
            return false;
        }

        private static void CollectEnterProbes(GameGraph graph, List<EnterProbe> list)
        {
            list.Clear();
            foreach (var root in graph.Roots)
                CollectEnterProbesRecursive(root, list);
        }

        private static void CollectEnterProbesRecursive(GraphNode node, List<EnterProbe> list)
        {
            if (node is GameNode gn
                && gn.IsActive
                && gn is not CollisionBoxNode
                && ShouldProbeGameNode(gn))
            {
                list.Add(new EnterProbe(gn, gn.WorldPosition, GetProbeRadius(gn), gn.IsPlayer));
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                    CollectEnterProbesRecursive(childNode, list);
            }
        }

        private static bool ShouldProbeGameNode(GameNode node)
        {
            if (node.IsPlayer)
                return true;
            if (node is FPSController)
                return true;
            return GraphNode.IsEffectivelyPhysicsEnabled(node) && node.PhysicsType != PhysicsType.None;
        }

        private static float GetProbeRadius(GameNode node)
        {
            if (node is FPSController fps)
                return MathHelper.Max(0.15f, fps.CapsuleRadius * MathHelper.Max(fps.LocalScale.X, fps.LocalScale.Z));

            Vector3 scale = node.WorldMatrix.ExtractScale();
            float s = MathHelper.Max(MathF.Abs(scale.X), MathHelper.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
            return MathHelper.Max(0.15f, 0.35f * s);
        }

        private static void CollectCollisionBoxes(GraphNode node, List<GraphNode> list)
        {
            if (node is CollisionBoxNode)
                list.Add(node);
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectCollisionBoxes(gn, list);
            }
        }

        static void RefreshInteractableCache(GameGraph graph)
        {
            long now = Environment.TickCount64;
            if (ReferenceEquals(_interactableCacheGraph, graph) && now < _interactableCacheNextMs)
                return;
            _interactableCacheGraph = graph;
            _interactableCacheNextMs = now + InteractableCacheRefreshMs;
            InteractableCache.Clear();
            foreach (var root in graph.Roots)
                CollectInteractables(root, InteractableCache);
        }

        private static void CollectInteractables(GraphNode node, List<GraphNode> list)
        {
            // Held weapons live under the player. They stay Pickupable until the bag
            // clears that flag; either way they must not win the aim hover outline.
            if (node.IsActive && node.IsAimHoverTarget && !IsPlayerNode(node))
                list.Add(node);

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectInteractables(gn, list);
            }
        }

        public static GraphNode? FindInteractableAncestor(GraphNode? node)
        {
            for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
            {
                if (IsPlayerNode(n))
                    return null;
                if (n.IsAimHoverTarget)
                    return n;
            }
            return null;
        }

        public static void InvokeEntered(GraphNode target, bool colliderIsPlayer = true)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null) return;
            foreach (var interaction in owner.Interactions)
            {
                if (interaction.ColliderForPlayer && !colliderIsPlayer)
                    continue;
                interaction.DispatchEntered();
            }
        }

        public static void InvokeLeft(GraphNode target, bool colliderIsPlayer = true)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null) return;
            foreach (var interaction in owner.Interactions)
            {
                if (interaction.ColliderForPlayer && !colliderIsPlayer)
                    continue;
                interaction.DispatchLeft();
            }
        }

        /// <summary>Runs <see cref="NodeInteraction.Clicked"/> on interactions attached to this node (or the nearest ancestor that has any).</summary>
        public static void InvokeClicked(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null)
                return;

            NoteInteraction(owner);
            foreach (var interaction in owner.Interactions)
                interaction.DispatchClicked();
        }

        /// <summary>
        /// Runs <see cref="NodeInteraction.Clicked"/> on only the first interaction on this node
        /// (or the nearest ancestor that has any).
        /// </summary>
        public static bool InvokeFirstClicked(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null || owner.Interactions.Count == 0)
                return false;

            NoteInteraction(owner);
            owner.Interactions[0].DispatchClicked();
            return true;
        }

        /// <summary>
        /// Runs <see cref="NodeInteraction.Used"/> on only the first interaction on this node
        /// (or the nearest ancestor that has any).
        /// </summary>
        public static bool InvokeFirstUsed(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null || owner.Interactions.Count == 0)
                return false;

            NoteInteraction(owner);
            owner.Interactions[0].DispatchUsed();
            return true;
        }

        /// <summary>
        /// Runs <see cref="NodeInteraction.DoubleClicked"/> on only the first interaction on this node
        /// (or the nearest ancestor that has any).
        /// </summary>
        public static bool InvokeFirstDoubleClicked(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null || owner.Interactions.Count == 0)
                return false;

            NoteInteraction(owner);
            owner.Interactions[0].DispatchDoubleClicked();
            return true;
        }

        /// <summary>
        /// Invokes Click / DoubleClick / Use on the first interaction of <paramref name="target"/>.
        /// </summary>
        public static bool InvokeFirst(GraphNode target, InteractionInvokeMode mode)
        {
            return mode switch
            {
                InteractionInvokeMode.DoubleClick => InvokeFirstDoubleClicked(target),
                InteractionInvokeMode.Use => InvokeFirstUsed(target),
                _ => InvokeFirstClicked(target)
            };
        }

        private static void NoteInteraction(GraphNode owner)
        {
            LastInteractedNodeName = owner.Name;
            InteractionGeneration++;
        }

        private static GraphNode? FindInteractionOwner(GraphNode target)
        {
            for (GraphNode? n = target; n != null; n = n.Parent as GraphNode)
            {
                if (n.Interactions.Count > 0)
                    return n;
            }
            return null;
        }

        /// <summary>
        /// Draws "Use:{name}" above the current hit point in screen space.
        /// <paramref name="screenOriginY"/> offsets into a parent window (e.g. SceneView title bar).
        /// </summary>
        public static void DrawPrompt(
            Draw2D renderer,
            Font? font,
            CameraComponent camera,
            Vector2 viewportSize,
            float screenOriginY = 0f)
        {
            if (!HasTarget || CurrentTarget == null || font == null || renderer == null || camera == null)
                return;
            bool showUse = CurrentTarget.Interaction
                && CurrentTarget.DisplayInteraction
                && HasUsableInteraction(CurrentTarget);
            GraphNode? hover = PlayHoverOutlineTarget ?? CurrentTarget;
            bool showCarry = hover != null && hover.Carryable && ReferenceEquals(hover, CurrentTarget);
            if (!showUse && !showCarry)
                return;
            if (viewportSize.X < 1f || viewportSize.Y < 1f)
                return;
            if (GameCine.IsAnyPlaying)
                return;
            // Cursor free / conversation GUI mode — no world Use: prompts.
            if (GameInput.MouseMode == MouseMode.GUI)
                return;

            if (!TryProjectToScreen(HitPoint, camera, viewportSize, out Vector2 screen))
                return;

            string text = showCarry && !showUse
                ? "Carry:" + CurrentTarget.Name
                : "Use:" + CurrentTarget.Name;
            float scale = 1.35f;
            Vector2 measured = font.MeasureString(text, scale);
            Vector2 pos = new Vector2(
                screen.X - measured.X * 0.5f,
                screenOriginY + screen.Y - measured.Y - 18f);

            // Soft shadow then bright prompt so it reads over any scene.
            font.DrawString(renderer, text, pos + new Vector2(1f, 1f), scale, new Vector4(0f, 0f, 0f, 0.75f));
            font.DrawString(renderer, text, pos, scale, new Vector4(1f, 0.92f, 0.35f, 1f));
        }

        public static bool TryProjectToScreen(
            Vector3 worldPos,
            CameraComponent camera,
            Vector2 viewportSize,
            out Vector2 screen)
        {
            screen = Vector2.Zero;
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0.0001f)
                return false;

            Vector3 ndc = clip.Xyz / clip.W;
            if (ndc.Z < -1f || ndc.Z > 1f)
                return false;

            screen = new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y);
            return true;
        }

        /// <summary>Same as <see cref="TryProjectToScreen"/> without an <c>out</c> parameter (Resonance).</summary>
        public static Vector2? ProjectToScreen(Vector3 worldPos, CameraComponent? camera, Vector2 viewportSize)
        {
            if (camera == null)
                return null;
            if (!TryProjectToScreen(worldPos, camera, viewportSize, out var screen))
                return null;
            return screen;
        }

        private static Vector2 ResolveViewportSize()
        {
            if (GameInput.PlayViewportSize.X >= 1f && GameInput.PlayViewportSize.Y >= 1f)
                return GameInput.PlayViewportSize;
            if (CurrentScene.ViewportSize.X >= 1f && CurrentScene.ViewportSize.Y >= 1f)
                return CurrentScene.ViewportSize;
            return Vector2.Zero;
        }

        /// <summary>Clears Entered tracking (e.g. on stop / scene unload).</summary>
        public static void ResetEnteredState()
        {
            ActiveEnteredInteractions.Clear();
            DesiredEnteredInteractions.Clear();
            CurrentTarget = null;
        }
    }
}
