using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Input;

namespace Virtual3D.World
{
    /// <summary>
    /// Static façade for querying the active 3D scene. Prefer GPU picking when the bound
    /// <see cref="GameGraph.PickingMode"/> is <see cref="PickingType.GPU"/>.
    /// Bind from the editor / <c>GameState</c> when the active graph or camera changes.
    /// </summary>
    public static partial class CurrentScene
    {
        public static GameGraph? Graph { get; private set; }
        public static CameraComponent? ActiveCamera { get; private set; }
        internal static Virtual3D.Draw.Particles.ParticleSystemManager? ParticleSystem { get; private set; }

        /// <summary>
        /// When set, play rendering draws this graph with <see cref="PreviewCamera"/>
        /// instead of the loaded scene. <see cref="Graph"/> stays bound.
        /// </summary>
        public static GameGraph? PreviewGraph { get; set; }

        /// <summary>Camera for <see cref="PreviewGraph"/>. Null uses the play camera.</summary>
        public static CameraComponent? PreviewCamera { get; set; }

        /// <summary>Skip play HUD and in-game UI drawing. The UI stays loaded.</summary>
        public static bool SuppressPlayUi { get; set; }

        /// <summary>
        /// Viewport size used by parameterless <see cref="MousePick()"/> when play viewport
        /// metrics are unavailable. Updated by the host (SceneView / GameState).
        /// </summary>
        public static Vector2 ViewportSize { get; set; }

        public static bool HasScene => Graph != null;

        /// <summary>Bind the active scene graph (and optionally its camera).</summary>
        public static void Bind(GameGraph? graph, CameraComponent? camera = null)
        {
            Graph = graph;
            if (camera != null || graph == null)
                ActiveCamera = camera;
        }

        public static void SetActiveCamera(CameraComponent? camera) =>
            ActiveCamera = camera;

        /// <summary>Bind the particle system owned by the renderer displaying this scene.</summary>
        public static void SetParticleSystem(Virtual3D.Draw.Particles.ParticleSystemManager? particles) =>
            ParticleSystem = particles;

        public static void Clear()
        {
            ClearPlayFxPool();
            Graph = null;
            ActiveCamera = null;
            ParticleSystem = null;
            Virtual3D.Draw.Particles.ParticleSceneCollision.ResetPreload();
        }

        /// <summary>Ensure GPU picking is preferred on the bound graph.</summary>
        public static void PreferGpuPicking()
        {
            if (Graph != null)
                Graph.PickingMode = PickingType.GPU;
        }

        public static RayCastHit RayCast(Vector3 from, Vector3 to) =>
            RayCast(from, to, ignoreNodes: null);

        public static RayCastHit RayCast(
            Vector3 from,
            Vector3 to,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
        {
            if (Graph == null)
                return RayCastHit.Miss;
            return Graph.RayCast(from, to, onlyGizmos: false, ignoreNodes, ignoreSubtrees, RayCastQuery.GameplayStatic);
        }

        public static RayCastHit RayCast(
            Vector3 origin,
            Vector3 direction,
            float maxDistance,
            IEnumerable<GraphNode>? ignoreNodes = null,
            bool ignoreSubtrees = true)
        {
            Vector3 dir = direction;
            float lenSq = dir.LengthSquared;
            if (lenSq < 1e-12f || maxDistance <= 0f)
                return RayCastHit.Miss;
            dir *= 1f / MathF.Sqrt(lenSq);
            return RayCast(origin, origin + dir * maxDistance, ignoreNodes, ignoreSubtrees);
        }

        public static RayCastHit[] RayCastBatch(Vector3[] starts, Vector3[] ends) =>
            RayCastBatch(starts, ends, ignoreNodes: null);

        public static RayCastHit[] RayCastBatch(
            Vector3[] starts,
            Vector3[] ends,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
        {
            if (Graph == null)
                return Array.Empty<RayCastHit>();
            return Graph.RayCastBatch(starts, ends, ignoreNodes, ignoreSubtrees);
        }

        /// <summary>Mouse-pick using <see cref="GameInput.PlayMousePosition"/> / play viewport when available.</summary>
        public static RayCastHit MousePick() =>
            MousePick(ResolveMousePosition(), ignoreNodes: null);

        public static RayCastHit MousePick(Vector2 screenPosition) =>
            MousePick(screenPosition, ignoreNodes: null);

        public static RayCastHit MousePick(
            Vector2 screenPosition,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
        {
            if (Graph == null || ActiveCamera == null)
                return RayCastHit.Miss;

            Vector2 viewport = ResolveViewportSize();
            return Graph.MousePick(
                screenPosition.X,
                screenPosition.Y,
                ActiveCamera,
                viewport,
                onlyGizmos: false,
                ignoreNodes,
                ignoreSubtrees);
        }

        /// <summary>Unproject a screen pixel to a world ray (near → far) using the active camera.</summary>
        public static bool TryScreenToWorldRay(Vector2 screenPosition, out Vector3 origin, out Vector3 end)
        {
            origin = Vector3.Zero;
            end = Vector3.Zero;
            if (ActiveCamera == null)
                return false;
            return GameGraph.TryScreenToWorldRay(ActiveCamera, screenPosition, ResolveViewportSize(), out origin, out end);
        }

        /// <summary>Cast from the active camera through a screen pixel.</summary>
        public static RayCastHit CameraPick(Vector2 screenPosition) =>
            MousePick(screenPosition);

        /// <summary>Cast from the active camera's world position along its forward axis.</summary>
        public static RayCastHit CameraRayCast(float maxDistance = 10000f)
        {
            if (ActiveCamera?.Owner == null || maxDistance <= 0f)
                return RayCastHit.Miss;

            Vector3 origin = ActiveCamera.Owner.WorldPosition;
            Vector3 forward = ActiveCamera.Owner.Forward;
            return RayCast(origin, forward, maxDistance);
        }

        private static Vector2 ResolveViewportSize()
        {
            if (GameInput.PlayViewportSize.X >= 1f && GameInput.PlayViewportSize.Y >= 1f)
                return GameInput.PlayViewportSize;
            if (ViewportSize.X >= 1f && ViewportSize.Y >= 1f)
                return ViewportSize;
            return new Vector2(1f, 1f);
        }

        private static Vector2 ResolveMousePosition()
        {
            if (GameInput.PlayViewportSize.X >= 1f && GameInput.PlayViewportSize.Y >= 1f)
                return GameInput.PlayMousePosition;
            return GameInput.MousePosition;
        }
    }
}
