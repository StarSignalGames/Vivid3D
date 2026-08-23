using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;

namespace Virtual3D.World
{
    /// <summary>
    /// Center-screen interaction targeting: picks the view center each frame and
    /// tracks interactable nodes within <see cref="GraphNode.InteractionRange"/>
    /// using each node's <see cref="GraphNode.InteractionCollision"/> shape.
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

        /// <summary>
        /// Ray-picks the exact center of the current play/game viewport and updates
        /// <see cref="CurrentTarget"/> when an Interaction-enabled node is hit by its
        /// collision type within <see cref="GraphNode.InteractionRange"/>.
        /// Also handles RMB → <see cref="NodeInteraction.Clicked"/> when
        /// <paramref name="allowClickInput"/> is true.
        /// </summary>
        public static void UpdateCenterPick(bool allowClickInput = true)
        {
            CurrentTarget = null;
            HitPoint = Vector3.Zero;
            CurrentDistance = float.MaxValue;

            if (GameCine.IsAnyPlaying)
                return;

            CameraComponent? camera = CurrentScene.ActiveCamera;
            GameGraph? graph = CurrentScene.Graph;
            if (graph == null || camera == null)
                return;

            Vector2 viewport = ResolveViewportSize();
            if (viewport.X < 1f || viewport.Y < 1f)
                return;

            Vector2 center = viewport * 0.5f;
            if (!CurrentScene.TryScreenToWorldRay(center, out Vector3 rayOrigin, out Vector3 rayEnd))
                return;

            Vector3 rayDir = rayEnd - rayOrigin;
            float rayLen = rayDir.Length;
            if (rayLen < 1e-6f)
                return;
            rayDir /= rayLen;

            InteractableScratch.Clear();
            foreach (var root in graph.Roots)
                CollectInteractables(root, InteractableScratch);

            GraphNode? bestNode = null;
            float bestDist = float.MaxValue;
            Vector3 bestHit = Vector3.Zero;

            for (int i = 0; i < InteractableScratch.Count; i++)
            {
                GraphNode node = InteractableScratch[i];
                float range = node.InteractionRange > 0f ? node.InteractionRange : 3.0f;
                if (!InteractionCollisionPick.TryHit(node, rayOrigin, rayDir, range, out float dist, out Vector3 hitPos))
                    continue;
                if (dist >= bestDist)
                    continue;

                bestDist = dist;
                bestNode = node;
                bestHit = hitPos;
            }

            if (bestNode == null)
                return;

            CurrentTarget = bestNode;
            HitPoint = bestHit;
            CurrentDistance = bestDist;

            if (allowClickInput && GameInput.IsButtonPressed((int)MouseButton.Right))
                InvokeClicked(bestNode);
        }

        private static void CollectInteractables(GraphNode node, List<GraphNode> list)
        {
            if (node.IsActive && node.Interaction)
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
                if (n.Interaction)
                    return n;
            }
            return null;
        }

        /// <summary>Runs <see cref="NodeInteraction.Clicked"/> on interactions attached to this node (or the nearest ancestor that has any).</summary>
        public static void InvokeClicked(GraphNode target)
        {
            GraphNode? owner = FindInteractionOwner(target);
            if (owner == null)
                return;

            NoteInteraction(owner);
            foreach (var interaction in owner.Interactions)
            {
                try
                {
                    interaction.Clicked();
                }
                catch (System.Exception ex)
                {
                    System.Console.WriteLine($"[NodeInteraction] Clicked() threw on {interaction.GetType().Name}: {ex.Message}");
                }
            }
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
            var interaction = owner.Interactions[0];
            try
            {
                interaction.Clicked();
                return true;
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"[NodeInteraction] Clicked() threw on {interaction.GetType().Name}: {ex.Message}");
                return false;
            }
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
            var interaction = owner.Interactions[0];
            try
            {
                interaction.Used();
                return true;
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"[NodeInteraction] Used() threw on {interaction.GetType().Name}: {ex.Message}");
                return false;
            }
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
            var interaction = owner.Interactions[0];
            try
            {
                interaction.DoubleClicked();
                return true;
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"[NodeInteraction] DoubleClicked() threw on {interaction.GetType().Name}: {ex.Message}");
                return false;
            }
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
            if (viewportSize.X < 1f || viewportSize.Y < 1f)
                return;
            if (GameCine.IsAnyPlaying)
                return;
            // Cursor free / conversation GUI mode — no world Use: prompts.
            if (GameInput.MouseMode == MouseMode.GUI)
                return;

            if (!TryProjectToScreen(HitPoint, camera, viewportSize, out Vector2 screen))
                return;

            string text = "Use:" + CurrentTarget.Name;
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

        private static Vector2 ResolveViewportSize()
        {
            if (GameInput.PlayViewportSize.X >= 1f && GameInput.PlayViewportSize.Y >= 1f)
                return GameInput.PlayViewportSize;
            if (CurrentScene.ViewportSize.X >= 1f && CurrentScene.ViewportSize.Y >= 1f)
                return CurrentScene.ViewportSize;
            return Vector2.Zero;
        }
    }
}
