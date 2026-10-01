using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Virtual3D.Draw;
using System.Diagnostics;
using Virtual3D.Graphs;
using Virtual3D.UI;
using Virtual3D.ECS;
using OpenTK.Mathematics;
using Virtual3D.Core;
using JoltPhysicsSharp;

namespace Virtual3D.World
{
    public enum PickingType
    {
        Standard,
        MultiThreaded,
        GPU
    }

    /// <summary>Controls raycast setup cost and which geometry participates in picking.</summary>
    public readonly struct RayCastQuery
    {
        public bool IncludeSkeletalMeshes { get; init; }
        /// <summary>When false, assumes <see cref="UpdateAnimationMatrices"/> already ran this simulation frame.</summary>
        public bool RefreshAnimation { get; init; }
        public bool RefreshSkeletalPickCache { get; init; }
        /// <summary>Use GPU pick (Vulkan compute preferred, OpenCL fallback) even if <see cref="PickingMode"/> is not GPU.</summary>
        public bool PreferOpenCL { get; init; }
        /// <summary>
        /// Rebuild/refit the pick BVH and refresh world AABBs. Overlay probes must leave
        /// this false — that walk races overlapped Vulkan (0xC0000409).
        /// </summary>
        public bool RebuildAcceleration { get; init; }
        /// <summary>
        /// Skip BVH and gather every pickable static mesh (debug / special probes only).
        /// </summary>
        public bool CollectAllStaticMeshes { get; init; }
        /// <summary>
        /// Interaction channel: always include static meshes under nearby Interaction nodes
        /// so BVH broadphase cannot drop Use targets. Occluders still come from the BVH.
        /// </summary>
        public bool InjectInteractableMeshes { get; init; }

        public static RayCastQuery Default => new()
        {
            IncludeSkeletalMeshes = true,
            RefreshAnimation = true,
            RefreshSkeletalPickCache = true,
            PreferOpenCL = true,
            RebuildAcceleration = true,
            CollectAllStaticMeshes = false,
            InjectInteractableMeshes = false
        };

        /// <summary>
        /// Editor selection / mouse pick. OpenCL GPU pick only (CPU mesh BVH retired).
        /// </summary>
        public static RayCastQuery EditorPick => new()
        {
            IncludeSkeletalMeshes = true,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = true
        };

        /// <summary>
        /// Follow-up probes for one editor framing solve. OpenCL GPU pick only.
        /// </summary>
        public static RayCastQuery EditorFrameProbe => new()
        {
            IncludeSkeletalMeshes = true,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = false
        };

        /// <summary>
        /// Viewport axis-guide rays during gizmo drag. Static OpenCL batch only;
        /// no BVH rebuild / skeletal refresh (those race overlapped Vulkan).
        /// </summary>
        public static RayCastQuery EditorOverlayGpu => new()
        {
            IncludeSkeletalMeshes = false,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = false
        };

        /// <summary>
        /// Overlay probes — OpenCL only (CPU mesh BVH retired).
        /// </summary>
        public static RayCastQuery EditorOverlayProbe => new()
        {
            IncludeSkeletalMeshes = false,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = false
        };

        /// <summary>
        /// Gameplay probes (grounding, camera collision, LOS). OpenCL GPU pick only —
        /// CPU mesh BVH picking is retired.
        /// </summary>
        public static RayCastQuery StaticOpenCL => new()
        {
            IncludeSkeletalMeshes = false,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = false
        };

        /// <summary>
        /// Center-screen interaction aim (Vulkan compute / OpenCL GPU pick).
        /// BVH occluders + forced interactable meshes; no per-frame AABB rebuild.
        /// </summary>
        public static RayCastQuery InteractionAim => new()
        {
            IncludeSkeletalMeshes = false,
            RefreshAnimation = false,
            RefreshSkeletalPickCache = false,
            PreferOpenCL = true,
            RebuildAcceleration = false,
            CollectAllStaticMeshes = false,
            InjectInteractableMeshes = true
        };
    }

    public class RayCastHit
    {
        public bool Hit { get; set; }
        public float Distance { get; set; } = float.MaxValue;
        /// <summary>0–1 along the cast segment when <see cref="Hit"/>; otherwise 0.</summary>
        public float Fraction { get; set; }
        public Vector3 Position { get; set; }
        /// <summary>World-space surface normal when available; otherwise zero. Always faces the ray.</summary>
        public Vector3 Normal { get; set; }
        /// <summary>
        /// True when the ray left the surface rather than ran into it (its geometric normal
        /// points along the ray). Lets callers walk out of geometry they started inside.
        /// </summary>
        public bool BackFacing { get; set; }
        public Vector3 RayOrigin { get; set; }
        public Vector3 RayDirection { get; set; }
        public GraphNode? HitNode { get; set; }
        public NodeComponent? HitComponent { get; set; }
        /// <summary>Triangle index into the hit mesh (0-based). -1 when unknown.</summary>
        public int TriangleIndex { get; set; } = -1;

        /// <summary>Owning <see cref="GameNode"/> for the hit, walking parents if needed.</summary>
        public GameNode? HitGameNode
        {
            get
            {
                for (GraphNode? n = HitNode; n != null; n = n.Parent as GraphNode)
                {
                    if (n is GameNode gn)
                        return gn;
                }
                return null;
            }
        }

        public static RayCastHit Miss => new RayCastHit { Hit = false, Distance = float.MaxValue };
    }

    public enum GraphState
    {
        Stopped,
        Playing,
        Paused
    }

    public static class Layers
    {
        public const ushort NonMoving = 0;
        public const ushort Moving = 1;
        public const ushort Player = 2;
        public const ushort Projectile = 3;
        /// <summary>Held Carryable — hits world statics only (not the player capsule).</summary>
        public const ushort Carried = 4;

        public static ObjectLayer Create(ushort val)
        {
            try { return (ObjectLayer)Activator.CreateInstance(typeof(ObjectLayer), new object[] { val })!; } catch {}
            try { return (ObjectLayer)Activator.CreateInstance(typeof(ObjectLayer), new object[] { (int)val })!; } catch {}
            return default!;
        }
    }

    public static class BroadPhaseLayers
    {
        public static readonly BroadPhaseLayer Static = (BroadPhaseLayer)Activator.CreateInstance(typeof(BroadPhaseLayer), new object[] { (byte)0 })!;
        public static readonly BroadPhaseLayer Dynamic = (BroadPhaseLayer)Activator.CreateInstance(typeof(BroadPhaseLayer), new object[] { (byte)1 })!;
        public const ushort StaticVal = 0;
        public const ushort DynamicVal = 1;
    }

    public class GameGraph : IDisposable
    {
        public PhysicsSystem? PhysicsSystem { get; private set; }
        public BodyInterface BodyInterface { get; private set; }
        private BroadPhaseLayerInterfaceTable? _bpLayerInterface;
        private ObjectLayerPairFilterTable? _objLayerPairFilter;
        private ObjectVsBroadPhaseLayerFilterTable? _objVsBpFilter;
        private JobSystemThreadPool? _jobSystem;
        private Dictionary<BodyID, GraphNode> _bodyToNode = new Dictionary<BodyID, GraphNode>();
        private readonly object _collisionQueueLock = new object();
        private readonly List<(BodyID id1, BodyID id2, CollisionContact contact)> _collisionQueue = new();
        private readonly HashSet<(BodyID, BodyID)> _collisionPairsQueuedThisFrame = new();
        private readonly Dictionary<(BodyID, BodyID), bool> _collisionPairsApproaching = new();
        private readonly ConcurrentDictionary<BodyID, System.Numerics.Vector3> _preStepLinearVelocities = new();

        private void CapturePreStepVelocities()
        {
            _preStepLinearVelocities.Clear();
            if (BodyInterface.IsNull)
                return;

            foreach (var id in _bodyToNode.Keys)
            {
                BodyInterface.GetLinearVelocity(id, out System.Numerics.Vector3 velocity);
                _preStepLinearVelocities[id] = velocity;
            }
        }

        private bool TryGetPreStepLinearVelocity(BodyID id, out System.Numerics.Vector3 velocity) =>
            _preStepLinearVelocities.TryGetValue(id, out velocity);

        private static Vector3 ToOpenTkVelocity(System.Numerics.Vector3 v) =>
            new Vector3(v.X, v.Y, v.Z);

        private static float ClosingSpeedAlongNormal(Vector3 v1, Vector3 v2, Vector3 normal)
        {
            float relN = (v2.X - v1.X) * normal.X +
                         (v2.Y - v1.Y) * normal.Y +
                         (v2.Z - v1.Z) * normal.Z;
            return MathF.Max(0f, -relN);
        }

        private static float RelativeSpeed(Vector3 v1, Vector3 v2)
        {
            float dx = v2.X - v1.X;
            float dy = v2.Y - v1.Y;
            float dz = v2.Z - v1.Z;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static float MaxClosingAlongNormals(Vector3 v1, Vector3 v2, Vector3 orientedNormal, Vector3 manifoldNormal)
        {
            float alongOriented = ClosingSpeedAlongNormal(v1, v2, orientedNormal);
            float alongManifold = ClosingSpeedAlongNormal(v1, v2, manifoldNormal);
            float alongFlippedManifold = ClosingSpeedAlongNormal(v1, v2, -manifoldNormal);
            return MathF.Max(alongOriented, MathF.Max(alongManifold, alongFlippedManifold));
        }

        private float ComputeImpactStrength(
            in Body body1,
            in Body body2,
            BodyID id1,
            BodyID id2,
            Vector3 orientedNormal,
            System.Numerics.Vector3 manifoldNormal,
            float penetrationDepth,
            bool isNewContact)
        {
            body1.GetLinearVelocity(out System.Numerics.Vector3 curLv1);
            body2.GetLinearVelocity(out System.Numerics.Vector3 curLv2);
            var cur1 = ToOpenTkVelocity(curLv1);
            var cur2 = ToOpenTkVelocity(curLv2);
            var manifoldN = new Vector3(manifoldNormal.X, manifoldNormal.Y, manifoldNormal.Z);
            float curImpact = MaxClosingAlongNormals(cur1, cur2, orientedNormal, manifoldN);

            if (!isNewContact)
                return curImpact;

            // Jolt contact callbacks often run after the solver has already applied the impulse,
            // so post-contact velocity reads ~0 on hard hits. Use the pre-step snapshot instead.
            Vector3 pre1 = cur1;
            Vector3 pre2 = cur2;
            if (TryGetPreStepLinearVelocity(id1, out var preLv1))
                pre1 = ToOpenTkVelocity(preLv1);
            if (TryGetPreStepLinearVelocity(id2, out var preLv2))
                pre2 = ToOpenTkVelocity(preLv2);

            float preImpact = MaxClosingAlongNormals(pre1, pre2, orientedNormal, manifoldN);
            float impact = MathF.Max(preImpact, curImpact);

            // If normal sign is ambiguous but this is a real overlap, fall back to |Δv|.
            if (penetrationDepth > 0.001f)
                impact = MathF.Max(impact, RelativeSpeed(pre1, pre2));

            return impact;
        }

        public void HandleContact(
            in Body body1,
            in Body body2,
            in ContactManifold manifold,
            bool isNewContact)
        {
            // Jolt fills the manifold point arrays only up to PointCount. Reading index 0 of an
            // empty manifold returns whatever that reused storage held from an earlier contact,
            // which places impact FX at a stale, unrelated position.
            uint pointCount = manifold.PointCount;
            if (pointCount == 0)
                return;

            var firstOn1 = manifold.GetWorldSpaceContactPointOn1(0);
            var firstOn2 = manifold.GetWorldSpaceContactPointOn2(0);

            BodyID id1 = body1.ID;
            BodyID id2 = body2.ID;
            var pair = CanonicalBodyPair(id1, id2);

            // Orient normal from body-1 contact toward body-2 contact so closing speed does not
            // depend on Jolt's body order or manifold normal sign (which caused hard hits to read
            // as ~0 m/s and resting corner jitter to exceed high thresholds).
            var contactNormal = OrientContactNormal(firstOn1, firstOn2, manifold.WorldSpaceNormal);

            // Floor contact for FPS grounding — runs on added and persisted contacts so we
            // never need a full-scene mesh ray every play frame.
            if (_bodyToNode.TryGetValue(id1, out var node1) && _bodyToNode.TryGetValue(id2, out var node2))
                NotifyPlayerGroundContact(node1, node2, contactNormal);

            float impactStrength = ComputeImpactStrength(
                in body1,
                in body2,
                id1,
                id2,
                contactNormal,
                manifold.WorldSpaceNormal,
                manifold.PenetrationDepth,
                isNewContact);
            bool approaching = impactStrength > 0.01f;

            bool impact;
            lock (_collisionQueueLock)
            {
                bool wasApproaching = _collisionPairsApproaching.TryGetValue(pair, out bool previous) &&
                                      previous;
                _collisionPairsApproaching[pair] = approaching;

                // OnContactAdded is the first impact. If Jolt keeps a speculative manifold
                // alive through a bounce, OnContactPersisted observes separating -> approaching
                // again and represents the next impact.
                impact = approaching && (isNewContact || !wasApproaching);
                if (!impact || !_collisionPairsQueuedThisFrame.Add(pair))
                    return;
            }

            // Average contact points only when we will actually queue impact FX.
            float sumX = 0f, sumY = 0f, sumZ = 0f;
            for (uint i = 0; i < pointCount; i++)
            {
                var ptOn1 = manifold.GetWorldSpaceContactPointOn1(i);
                var ptOn2 = manifold.GetWorldSpaceContactPointOn2(i);
                sumX += (float)(ptOn1.X + ptOn2.X) * 0.5f;
                sumY += (float)(ptOn1.Y + ptOn2.Y) * 0.5f;
                sumZ += (float)(ptOn1.Z + ptOn2.Z) * 0.5f;
            }

            float inv = 1f / pointCount;
            var point = new Vector3(sumX * inv, sumY * inv, sumZ * inv);
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                return;

            var contact = new CollisionContact
            {
                Point = point,
                Normal = contactNormal,
                PenetrationDepth = manifold.PenetrationDepth,
                ImpactStrength = impactStrength
            };

            lock (_collisionQueueLock)
            {
                _collisionQueue.Add((id1, id2, contact));
            }
        }

        private void HandleContactRemoved(in SubShapeIDPair subShapePair)
        {
            var pair = CanonicalBodyPair(subShapePair.Body1ID, subShapePair.Body2ID);
            lock (_collisionQueueLock)
                _collisionPairsApproaching.Remove(pair);
        }

        private static (BodyID, BodyID) CanonicalBodyPair(BodyID a, BodyID b) =>
            a.Index <= b.Index ? (a, b) : (b, a);

        private static void NotifyPlayerGroundContact(GraphNode node1, GraphNode node2, Vector3 normalFrom1To2)
        {
            // normalFrom1To2 points from body1's contact toward body2's. The support force on a
            // body is opposite that direction for body1, and along it for body2. Floor under the
            // player → upward force on the capsule.
            const float minUp = 0.45f;
            if (node1 is FPSController fps1 && Vector3.Dot(-normalFrom1To2, Vector3.UnitY) > minUp)
                fps1.NotifyPhysicsGrounded();
            if (node2 is FPSController fps2 && Vector3.Dot(normalFrom1To2, Vector3.UnitY) > minUp)
                fps2.NotifyPhysicsGrounded();
        }

        private static Vector3 OrientContactNormal(
            RVector3 on1,
            RVector3 on2,
            System.Numerics.Vector3 fallback)
        {
            float dx = (float)(on2.X - on1.X);
            float dy = (float)(on2.Y - on1.Y);
            float dz = (float)(on2.Z - on1.Z);
            float lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq < 1e-10f)
                return new Vector3(fallback.X, fallback.Y, fallback.Z);

            float invLen = 1f / MathF.Sqrt(lenSq);
            return new Vector3(dx * invLen, dy * invLen, dz * invLen);
        }

        private static CollisionContact ResolveContactPoint(
            GraphNode node1,
            GraphNode node2,
            in CollisionContact contact)
        {
            if (!CurrentScene.TryGetWorldBounds(node1, out var bounds1) ||
                !CurrentScene.TryGetWorldBounds(node2, out var bounds2))
                return contact;

            const float tolerance = 0.1f;
            static bool ContainsExpanded(Virtual3D.Core.BoundingBox bounds, Vector3 point, float pad) =>
                point.X >= bounds.Min.X - pad && point.X <= bounds.Max.X + pad &&
                point.Y >= bounds.Min.Y - pad && point.Y <= bounds.Max.Y + pad &&
                point.Z >= bounds.Min.Z - pad && point.Z <= bounds.Max.Z + pad;

            // A manifold point must lie on (or just inside) both colliders. Some native
            // manifold points have arrived stale after the threaded callback; reject those
            // instead of creating a correctly loaded FX at an unrelated world position.
            if (ContainsExpanded(bounds1, contact.Point, tolerance) &&
                ContainsExpanded(bounds2, contact.Point, tolerance))
                return contact;

            float minX = MathF.Max(bounds1.Min.X, bounds2.Min.X);
            float minY = MathF.Max(bounds1.Min.Y, bounds2.Min.Y);
            float minZ = MathF.Max(bounds1.Min.Z, bounds2.Min.Z);
            float maxX = MathF.Min(bounds1.Max.X, bounds2.Max.X);
            float maxY = MathF.Min(bounds1.Max.Y, bounds2.Max.Y);
            float maxZ = MathF.Min(bounds1.Max.Z, bounds2.Max.Z);
            if (minX > maxX + tolerance ||
                minY > maxY + tolerance ||
                minZ > maxZ + tolerance)
                return contact;

            return new CollisionContact
            {
                Point = new Vector3(
                    (minX + maxX) * 0.5f,
                    (minY + maxY) * 0.5f,
                    (minZ + maxZ) * 0.5f),
                Normal = contact.Normal,
                PenetrationDepth = contact.PenetrationDepth,
                ImpactStrength = contact.ImpactStrength
            };
        }

        private void ClearCollisionState()
        {
            lock (_collisionQueueLock)
            {
                _collisionQueue.Clear();
                _collisionPairsQueuedThisFrame.Clear();
                _collisionPairsApproaching.Clear();
            }
        }

        public GraphState State { get; private set; } = GraphState.Stopped;
        private List<EditorGraph> _logicGraphs = new List<EditorGraph>();
        private LogicContext _logicContext = new LogicContext();

        public List<GraphNode> Roots { get; } = new List<GraphNode>();
        public List<GraphNode> GizmoRoots { get; } = new List<GraphNode>();
        public bool IsDirty { get; set; } = true;
        public bool StructureDirty { get; set; } = true;

        /// <summary>
        /// Scene Graph folder headers that are collapsed in the editor (by <see cref="GraphNode.FolderName"/>).
        /// </summary>
        public List<string> CollapsedFolders { get; set; } = new List<string>();

        /// <summary>
        /// Named Scene Graph folders (including empty ones). Members are still keyed by
        /// <see cref="GraphNode.FolderName"/>; this list preserves folders with no members yet.
        /// </summary>
        public List<string> SceneFolders { get; set; } = new List<string>();

        /// <summary>Display name shown on loading screens (Tools → Scene Settings).</summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Name")]
        [System.ComponentModel.Description("Name shown while the scene loads in-game.")]
        public string? SceneName { get; set; }

        /// <summary>Optional loading-screen image (Tools → Scene Settings). Drag a texture from the Content Browser.</summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Image")]
        [System.ComponentModel.Description("Texture shown on loading screens (custom .ui control named SceneImage).")]
        public Virtual3D.Draw.Tex2D? SceneImage { get; set; }

        /// <summary>Scenario / blurb shown on loading screens (Tools → Scene Settings).</summary>
        [ShowInEditor]
        [MultilineText(5)]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Scenario")]
        [System.ComponentModel.Description("Multi-line text applied to ISmartText named SceneScenario on the loading UI.")]
        public string? SceneScenario { get; set; }

        /// <summary>Optional HudBase script class name for this scene (see Tools → Scene Settings).</summary>
        [ShowInEditor]
        [ClassReference(typeof(HudBase))]
        [System.ComponentModel.Category("HUD")]
        public string? SceneHud { get; set; }

        /// <summary>
        /// Designer <c>.ui</c> used for dialogue. Required widget names:
        /// ConversationText, Reply1–Reply3, SpeakerImage (optional).
        /// </summary>
        [ShowInEditor]
        [System.ComponentModel.Category("HUD")]
        [System.ComponentModel.Description("Conversation .ui overlay (ConversationText, Reply1-3, SpeakerImage). Added to the HUD when a conversation starts.")]
        public string? ConversationUI { get; set; }

        /// <summary>In-game UI theme (HUD / conversations). Edit via Tools → GUI Settings.</summary>
        [System.ComponentModel.Browsable(false)]
        public Virtual3D.UI.ThemeKind GuiTheme { get; set; } = Virtual3D.UI.ThemeKind.Dark;

        /// <summary>In-game UI font (.ttf). Edit via Tools → GUI Settings.</summary>
        [System.ComponentModel.Browsable(false)]
        public string? GuiFontPath { get; set; }

        private string? _startEvent;

        /// <summary>Optional .event asset fired when play begins (see Tools → Scene Settings).</summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Events")]
        [System.ComponentModel.Description("Event file that runs when the scene starts playing.")]
        public string? StartEvent
        {
            get => _startEvent;
            set
            {
                _startEvent = value;
                EventPrecache.Precache(_startEvent);
            }
        }

        /// <summary>Transient runners spawned during play (e.g. EventRunner). Cleared on Stop.</summary>
        public List<GameObject> GameTimeObjects { get; } = new List<GameObject>();
        
        // Flat render lists for optimized traversal
        public List<NodeComponent> AllRenderables { get; } = new List<NodeComponent>();
        public List<NodeComponent> VisibleOpaque { get; } = new List<NodeComponent>();
        public List<NodeComponent> VisibleTransparent { get; } = new List<NodeComponent>();
        public List<WaterComponent> WaterList { get; } = new List<WaterComponent>();

        private PickingType _pickingMode = PickingType.Standard;
        public PickingType PickingMode 
        { 
            get => _pickingMode;
            set
            {
                _pickingMode = value;
                if (_pickingMode == PickingType.GPU)
                {
                    EnsureGpuRaycasters();
                    foreach (var root in Roots)
                    {
                        _vkRaycaster?.PreloadNode(root);
                        _gpuRaycaster?.PreloadNode(root);
                    }
                }
            }
        }
        private VulkanComputeRaycaster? _vkRaycaster;
        private GPURaycaster? _gpuRaycaster;
        private bool _animationMatricesFresh;
        private bool _animationMatricesInProgress;
        /// <summary>
        /// Guards <see cref="AllRenderables"/> clear/rebuild vs. concurrent foreach
        /// (e.g. particle scene-collision RayCastBatch rebuilding BVH on the render thread
        /// while UpdateAnimationMatrices refreshes AABBs on the main thread).
        /// </summary>
        private readonly object _allRenderablesLock = new object();
        public SceneBVH BVH { get; } = new SceneBVH();
        private bool _bvhNeedsRebuild = true;
        public NavMesh? NavMesh { get; set; }
        public List<NavInfluence> Influences { get; } = new List<NavInfluence>();
        public List<NavAgent> Agents { get; } = new List<NavAgent>();
        public List<Vector3> DebugNavPath { get; } = new List<Vector3>();

        public void SetDebugNavPath(IReadOnlyList<Vector3>? path)
        {
            DebugNavPath.Clear();
            if (path == null || path.Count == 0)
                return;

            DebugNavPath.AddRange(path);
        }

        public float GetInfluenceAt(Vector3 point, NavAgent? ignoreAgent = null)
        {
            float total = 0;
            foreach (var influence in Influences) total += influence.GetInfluenceAt(point);
            
            // Dynamic Agent Repulsion (Path around other units)
            foreach (var agent in Agents)
            {
                if (agent == ignoreAgent) continue; // DO NOT AVOID SELF

                Vector3 agentPos = agent.Owner?.WorldMatrix.ExtractTranslation() ?? Vector3.Zero;
                float distSq = (agentPos - point).LengthSquared;
                float repelRadius = agent.AgentRadius * 1.5f; 
                if (distSq < repelRadius * repelRadius && distSq > 0.01f)
                {
                    total -= 5.0f; // Strongly discourage paths through other agents
                }
            }
            
            return total;
        }

        public void AddRoot(GraphNode node)
        {
            if (!Roots.Contains(node))
            {
                Roots.Add(node);
                _bvhNeedsRebuild = true;
                _vkRaycaster?.PreloadNode(node);
                _gpuRaycaster?.PreloadNode(node);
                node.SetGraphInternal(this);
                StructureDirty = true;
            }
        }

        public void InvalidateBVH()
        {
            _bvhNeedsRebuild = true;
        }

        /// <summary>Call once at the start of each simulation tick before <see cref="Update"/>.</summary>
        public void BeginSimulationFrame()
        {
            _animationMatricesFresh = false;
        }

        /// <summary>
        /// Editor gizmo / property transform edits must not keep a stale
        /// <see cref="_animationMatricesFresh"/> latch — that leaves WorldMatrix at the
        /// previous scale and picking only hits the unscaled core of the mesh.
        /// </summary>
        public void InvalidateTransformCache()
        {
            _animationMatricesFresh = false;
        }

        /// <summary>
        /// Warm Vulkan compute (preferred) / OpenCL mesh BVH caches for all scene roots.
        /// Ensures <see cref="PickingMode"/> is GPU and preloads every root.
        /// </summary>
        public void PreloadGpuPickMeshes()
        {
            PickingMode = PickingType.GPU;
            EnsureGpuRaycasters();
            foreach (var root in Roots)
            {
                _vkRaycaster?.PreloadNode(root);
                _gpuRaycaster?.PreloadNode(root);
            }
        }

        /// <summary>
        /// Rebuild world matrices for every root (full parent chain). Call after interactions
        /// or immediately before interaction aim so pick matches the drawn pose.
        /// </summary>
        public void RefreshPickWorldTransforms()
        {
            foreach (var root in Roots)
            {
                if (root != null)
                    root.UpdateWorldTransform(Matrix4.Identity);
            }
        }

        private void EnsureGpuRaycasters()
        {
            _vkRaycaster ??= new VulkanComputeRaycaster();
            _gpuRaycaster ??= new GPURaycaster();
        }

        /// <summary>True when Vulkan compute picking is ready and safe to submit.</summary>
        private bool TryVulkanPick(out VulkanComputeRaycaster raycaster)
        {
            EnsureGpuRaycasters();
            // Always false today — see VulkanComputeRaycaster.IsSafeToSubmit (AMD TDR).
            if (_vkRaycaster != null
                && _vkRaycaster.IsInitialized
                && VulkanComputeRaycaster.IsSafeToSubmit(this))
            {
                raycaster = _vkRaycaster;
                return true;
            }
            raycaster = null!;
            return false;
        }

        /// <summary>OpenCL fallback when Vulkan compute is unavailable.</summary>
        private bool TryOpenClPick(out GPURaycaster raycaster)
        {
            EnsureGpuRaycasters();
            if (_gpuRaycaster != null && _gpuRaycaster.IsInitialized)
            {
                raycaster = _gpuRaycaster;
                return true;
            }
            raycaster = null!;
            return false;
        }


        public void AddLogicGraph(EditorGraph graph)
        {
            if (!_logicGraphs.Contains(graph))
            {
                _logicGraphs.Add(graph);
            }
        }

        /// <summary>Increments each time play starts from stopped. Pause and resume leave it unchanged.</summary>
        public int PlaySession { get; private set; }

        public void Play()
        {
            if (State == GraphState.Playing) return;

            if (State == GraphState.Paused)
            {
                State = GraphState.Playing;
                return;
            }

            PlaySession++;
            
            // Save state of all scene graph roots and components before starting play/physics
            // ToList: SaveState may add runtime roots (e.g. InfiniteGround collider).
            foreach (var root in Roots.ToList())
            {
                root.SaveState();
            }

            State = GraphState.Playing;
            Virtual3D.UI.SceneGuiSettings.Apply(this);

            // Fresh play session — no save loaded yet, so gameplay flags start blank.
            Register.Clear();
            GlobalEventHost.Clear();

            if (PhysicsSystem == null)
            {
                Foundation.Init(true);

                _bpLayerInterface = new BroadPhaseLayerInterfaceTable(4, 2);
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(Layers.NonMoving), new BroadPhaseLayer((byte)BroadPhaseLayers.StaticVal));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(Layers.Moving), new BroadPhaseLayer((byte)BroadPhaseLayers.DynamicVal));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(Layers.Player), new BroadPhaseLayer((byte)BroadPhaseLayers.DynamicVal));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(Layers.Projectile), new BroadPhaseLayer((byte)BroadPhaseLayers.DynamicVal));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(Layers.Carried), new BroadPhaseLayer((byte)BroadPhaseLayers.DynamicVal));

                _objLayerPairFilter = new ObjectLayerPairFilterTable(5);
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.NonMoving), new ObjectLayer(Layers.Moving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Moving), new ObjectLayer(Layers.NonMoving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Moving), new ObjectLayer(Layers.Moving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.NonMoving), new ObjectLayer(Layers.Player));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Player), new ObjectLayer(Layers.NonMoving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Moving), new ObjectLayer(Layers.Player));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Player), new ObjectLayer(Layers.Moving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Player), new ObjectLayer(Layers.Player));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Projectile), new ObjectLayer(Layers.NonMoving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Projectile), new ObjectLayer(Layers.Moving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Projectile), new ObjectLayer(Layers.Player));
                // Carried props: collide with world only — not the player (avoids violent shake while held).
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.Carried), new ObjectLayer(Layers.NonMoving));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(Layers.NonMoving), new ObjectLayer(Layers.Carried));

                _objVsBpFilter = new ObjectVsBroadPhaseLayerFilterTable(_bpLayerInterface, 2, _objLayerPairFilter, 4);

                var settings = new PhysicsSystemSettings
                {
                    MaxBodies = 1024,
                    NumBodyMutexes = 0,
                    MaxBodyPairs = 1024,
                    MaxContactConstraints = 1024,
                    BroadPhaseLayerInterface = _bpLayerInterface,
                    ObjectLayerPairFilter = _objLayerPairFilter,
                    ObjectVsBroadPhaseLayerFilter = _objVsBpFilter
                };

                PhysicsSystem = new PhysicsSystem(settings);
                BodyInterface = PhysicsSystem.BodyInterface;

                PhysicsSystem.OnContactAdded += (PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings contactSettings) => {
                    HandleContact(in body1, in body2, in manifold, isNewContact: true);
                };
                PhysicsSystem.OnContactPersisted += (PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings contactSettings) => {
                    HandleContact(in body1, in body2, in manifold, isNewContact: false);
                };
                PhysicsSystem.OnContactRemoved += (PhysicsSystem system, ref SubShapeIDPair subShapePair) => {
                    HandleContactRemoved(in subShapePair);
                };

                try { _jobSystem = new JobSystemThreadPool(); }
                catch { _jobSystem = new JobSystemThreadPool(); }
            }

            // Include roots added during SaveState (runtime ground collider, etc.).
            foreach (var root in Roots.ToList())
            {
                root.UpdateWorldTransform(Matrix4.Identity);
                InitializePhysicsRecursive(root);
            }

            _logicContext.DeltaTime = 0.016f; // Initial tick
            _logicContext.Variables.Clear();

            // Initialize all variables from all active logic graphs into the execution context
            foreach (var graph in _logicGraphs)
            {
                foreach (var v in graph.Variables)
                {
                    if (v.DefaultValue != null)
                    {
                        _logicContext.Variables[v.Name] = v.DefaultValue;
                    }
                }
            }

            foreach (var graph in _logicGraphs)
            {
                foreach (var node in graph.Nodes.OfType<OnBeginPlayNode>())
                {
                    LogicNode.ExecuteStream(node, _logicContext);
                }
            }

            foreach (var root in Roots)
            {
                root.Play();
            }

            StartSceneEvent();
        }

        private void StartSceneEvent()
        {
            if (string.IsNullOrEmpty(StartEvent))
                return;

            try
            {
                EventRunner.Start(StartEvent, this);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameGraph] Failed to start event {StartEvent}: {ex.Message}");
            }
        }

        private Mesh? GetFirstMesh(GraphNode node)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm && sm.Mesh != null) return sm.Mesh;
                if (comp is SkeletalMeshComponent sk && sk.Mesh != null) return sk.Mesh;
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var m = GetFirstMesh(child);
                if (m != null) return m;
            }
            return null;
        }

        private static int CountMeshVertices(GraphNode node)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return 0;

            int count = 0;
            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled)
                    continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh?.Vertices != null)
                    count += mesh.Vertices.Length;
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                count += CountMeshVertices(child);
            return count;
        }

        private void CollectVerticesRecursive(GraphNode node, Matrix4 invRootTransformWithoutScale, List<System.Numerics.Vector3> points, int stride = 1)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            int step = Math.Max(1, stride);
            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled) continue;
                Mesh? m = null;
                if (comp is StaticMeshComponent sm) m = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) m = sk.Mesh;

                if (m != null && m.Vertices != null)
                {
                    Matrix4 nodeWorld = node.WorldMatrix;
                    var verts = m.Vertices;
                    for (int i = 0; i < verts.Length; i += step)
                    {
                        var worldV = Vector3.TransformPosition(verts[i].Position, nodeWorld);
                        var localV = Vector3.TransformPosition(worldV, invRootTransformWithoutScale);
                        points.Add(new System.Numerics.Vector3(localV.X, localV.Y, localV.Z));
                    }
                }
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                CollectVerticesRecursive(child, invRootTransformWithoutScale, points, step);
            }
        }

        private void CollectMeshShapeDataRecursive(GraphNode node, Matrix4 invRootTransformWithoutScale, List<System.Numerics.Vector3> vertices, List<IndexedTriangle> indices)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled) continue;
                Mesh? m = null;
                if (comp is StaticMeshComponent sm) m = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) m = sk.Mesh;

                if (m != null && m.Vertices != null && m.Indices != null)
                {
                    Matrix4 nodeWorld = node.WorldMatrix;
                    int startIndex = vertices.Count;
                    foreach (var v in m.Vertices)
                    {
                        var wv = Vector3.TransformPosition(v.Position, nodeWorld);
                        var lv = Vector3.TransformPosition(wv, invRootTransformWithoutScale);
                        vertices.Add(new System.Numerics.Vector3(lv.X, lv.Y, lv.Z));
                    }
                    for (int i = 0; i < m.Indices.Length; i += 3)
                    {
                        indices.Add(new IndexedTriangle((uint)(startIndex + m.Indices[i]), (uint)(startIndex + m.Indices[i + 1]), (uint)(startIndex + m.Indices[i + 2]), 0));
                    }
                }
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                CollectMeshShapeDataRecursive(child, invRootTransformWithoutScale, vertices, indices);
            }
        }

        private static bool HasShapeError(object shapeResult)
        {
            var prop = shapeResult.GetType().GetProperty("HasError");
            if (prop != null) return (bool)prop.GetValue(shapeResult)!;
            var field = shapeResult.GetType().GetField("HasError");
            if (field != null) return (bool)field.GetValue(shapeResult)!;
            var method = shapeResult.GetType().GetMethod("HasError");
            if (method != null) return (bool)method.Invoke(shapeResult, null)!;
            return false;
        }

        /// <summary>Mesh on this node only (not descendants) — used for Cube/Sphere so child visuals don't hijack the shape.</summary>
        private static Mesh? GetDirectMesh(GraphNode node)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm && sm.Mesh != null) return sm.Mesh;
                if (comp is SkeletalMeshComponent sk && sk.Mesh != null) return sk.Mesh;
            }
            return null;
        }

        private Shape? GetShapeForNode(GraphNode node)
        {
            if (node is CollisionBoxNode collisionBox)
            {
                Vector3 he = collisionBox.GetWorldHalfExtents();
                var boxSettings = new BoxShapeSettings(new System.Numerics.Vector3(he.X, he.Y, he.Z));
                var res = boxSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }

            // Cube/Sphere: prefer a mesh attached to this node so a huge child visual plane
            // (e.g. InfiniteGround) cannot become the collider AABB.
            Mesh? m = (node.PhysicsType == PhysicsType.Cube || node.PhysicsType == PhysicsType.Sphere)
                ? (GetDirectMesh(node) ?? GetFirstMesh(node))
                : GetFirstMesh(node);
            Vector3 size = (m != null) ? (m.LocalAABB.Max - m.LocalAABB.Min) : new Vector3(1, 1, 1);
            Vector3 scale = node.WorldMatrix.ExtractScale();
            Vector3 halfExtents = size * 0.5f * scale;

            if (halfExtents.X < 0.001f) halfExtents.X = 0.5f;
            if (halfExtents.Y < 0.001f) halfExtents.Y = 0.5f;
            if (halfExtents.Z < 0.001f) halfExtents.Z = 0.5f;

            if (node.PhysicsType == PhysicsType.Cube)
            {
                var boxSettings = new BoxShapeSettings(new System.Numerics.Vector3(halfExtents.X, halfExtents.Y, halfExtents.Z));
                var res = boxSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }
            else if (node.PhysicsType == PhysicsType.Sphere)
            {
                float radius = Math.Max(halfExtents.X, Math.Max(halfExtents.Y, halfExtents.Z));
                var sphereSettings = new SphereShapeSettings(radius);
                var res = sphereSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }
            else if (node.PhysicsType == PhysicsType.Capsule)
            {
                float radius;
                float halfHeight;
                if (node is FPSController fps)
                {
                    radius = MathF.Max(0.05f, fps.CapsuleRadius * MathF.Max(scale.X, scale.Z));
                    halfHeight = MathF.Max(0.1f, fps.CapsuleCylinderHeight * 0.5f * scale.Y);
                }
                else
                {
                    radius = MathF.Max(0.05f, node.CapsuleRadius * MathF.Max(scale.X, scale.Z));
                    halfHeight = MathF.Max(0.1f, node.CapsuleCylinderHeight * 0.5f * scale.Y);
                }
                var capsuleSettings = new CapsuleShapeSettings(halfHeight, radius);
                var res = capsuleSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }
            else if (node.PhysicsType == PhysicsType.Convex)
            {
                var points = new List<System.Numerics.Vector3>();
                var rootPos = node.WorldPosition;
                var rootRot = node.WorldMatrix.ExtractRotation();
                var invRootTransformWithoutScale = Matrix4.Invert(Matrix4.CreateFromQuaternion(rootRot) * Matrix4.CreateTranslation(rootPos));

                // Jolt only keeps a small hull. Stride a dense prop instead of copying every vertex.
                const int maxConvexPoints = 256;
                int vertexTotal = CountMeshVertices(node);
                int stride = Math.Max(1, vertexTotal / maxConvexPoints);
                CollectVerticesRecursive(node, invRootTransformWithoutScale, points, stride);
                if (points.Count < 4)
                {
                    points.Clear();
                    points.Add(new System.Numerics.Vector3(-0.5f, -0.5f, -0.5f));
                    points.Add(new System.Numerics.Vector3(0.5f, -0.5f, -0.5f));
                    points.Add(new System.Numerics.Vector3(-0.5f, 0.5f, -0.5f));
                    points.Add(new System.Numerics.Vector3(0.5f, 0.5f, -0.5f));
                    points.Add(new System.Numerics.Vector3(0.0f, 0.0f, 0.5f));
                }
                var convexSettings = new ConvexHullShapeSettings(points.ToArray());
                var res = convexSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }
            else if (node.PhysicsType == PhysicsType.Terrain)
            {
                return CreateTerrainHeightFieldShape(node);
            }
            else // TriMesh
            {
                var vertices = new List<System.Numerics.Vector3>();
                var indices = new List<IndexedTriangle>();
                var rootPos = node.WorldPosition;
                var rootRot = node.WorldMatrix.ExtractRotation();
                var invRootTransformWithoutScale = Matrix4.Invert(Matrix4.CreateFromQuaternion(rootRot) * Matrix4.CreateTranslation(rootPos));

                CollectMeshShapeDataRecursive(node, invRootTransformWithoutScale, vertices, indices);
                if (vertices.Count < 3)
                {
                    vertices.Clear(); indices.Clear();
                    vertices.Add(new System.Numerics.Vector3(0, 0, 0));
                    vertices.Add(new System.Numerics.Vector3(1, 0, 0));
                    vertices.Add(new System.Numerics.Vector3(0, 1, 0));
                    indices.Add(new IndexedTriangle(0, 1, 2, 0));
                }
                var meshSettings = new MeshShapeSettings(vertices.ToArray(), indices.ToArray());
                var res = meshSettings.Create();
                if (HasShapeError(res)) return null;
                return res;
            }
        }

        /// <summary>
        /// Jolt <see cref="HeightFieldShape"/> from a <see cref="TerrainData"/> heightmap.
        /// Always static; grid is square. Shape lives in body-local space (offset + cell scale).
        /// </summary>
        private Shape? CreateTerrainHeightFieldShape(GraphNode node)
        {
            if (node is not TerrainData terrain)
            {
                Console.WriteLine($"[Physics] PhysicsType.Terrain requires a TerrainData node ('{node.Name}').");
                return null;
            }

            if (terrain.HeightmapWidth < 2 || terrain.HeightmapHeight < 2)
            {
                Console.WriteLine($"[Physics] Terrain '{node.Name}' heightmap is too small for a height field.");
                return null;
            }

            float[] samples = terrain.CreatePhysicsHeightField(out int sampleCount, out Vector3 localOffset, out Vector3 localScale);
            Vector3 nodeScale = node.WorldMatrix.ExtractScale();
            var offset = new System.Numerics.Vector3(
                localOffset.X * nodeScale.X,
                localOffset.Y * nodeScale.Y,
                localOffset.Z * nodeScale.Z);
            var scale = new System.Numerics.Vector3(
                localScale.X * nodeScale.X,
                localScale.Y * nodeScale.Y,
                localScale.Z * nodeScale.Z);

            try
            {
                var settings = new HeightFieldShapeSettings(samples, offset, scale, (uint)sampleCount);
                Shape shape = settings.Create();
                if (HasShapeError(shape))
                {
                    Console.WriteLine($"[Physics] HeightFieldShape create reported an error for '{node.Name}'.");
                    return null;
                }
                return shape;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Physics] HeightFieldShape failed for '{node.Name}': {ex.Message}");
                return null;
            }
        }

        private void InitializePhysicsRecursive(GraphNode node)
        {
            TryCreatePhysicsBody(node);

            foreach (var child in node.Children.OfType<GraphNode>())
            {
                InitializePhysicsRecursive(child);
            }
        }

        /// <summary>
        /// Creates a Jolt body for <paramref name="node"/> if physics is enabled and no body exists yet.
        /// Safe to call after play has started (e.g. runtime-spawned colliders).
        /// </summary>
        public bool TryEnsurePhysicsBody(GraphNode node)
        {
            if (State != GraphState.Playing || BodyInterface.IsNull)
                return false;
            return TryCreatePhysicsBody(node);
        }

        /// <summary>Pushes the node's current world transform into an existing static/dynamic body.</summary>
        public void SyncPhysicsBodyTransform(GraphNode node)
        {
            TeleportPhysicsBody(node, System.Numerics.Vector3.Zero, setVelocity: false);
        }

        /// <summary>
        /// Writes the node's world pose into its body before the next physics step.
        /// Position and velocity are set together so a climb exit cannot keep the mount pose.
        /// </summary>
        public void TeleportPhysicsBody(GraphNode node, OpenTK.Mathematics.Vector3 linearVelocity)
        {
            var v = new System.Numerics.Vector3(linearVelocity.X, linearVelocity.Y, linearVelocity.Z);
            TeleportPhysicsBody(node, v, setVelocity: true);
        }

        private void TeleportPhysicsBody(GraphNode node, System.Numerics.Vector3 linearVelocity, bool setVelocity)
        {
            if (!node.PhysicsBodyID.HasValue || BodyInterface.IsNull)
                return;

            try
            {
                var id = node.PhysicsBodyID.Value;
                // Bodies are created with RVector3. This build uses Jolt's real-coordinate
                // API, so the Vector3 overload can fail and leave the old body pose intact.
                var pos = new RVector3(node.WorldPosition.X, node.WorldPosition.Y, node.WorldPosition.Z);
                var q = node.WorldMatrix.ExtractRotation();
                var rot = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
                if (setVelocity)
                {
                    BodyInterface.SetRPositionRotationAndVelocity(id, pos, rot, linearVelocity, System.Numerics.Vector3.Zero);
                }
                else
                {
                    BodyInterface.SetRPositionAndRotation(id, pos, rot, Activation.Activate);
                }
            }
            catch
            {
                // Binding differences across Jolt versions.
            }
        }

        private bool TryCreatePhysicsBody(GraphNode node)
        {
            if (!node.IsActive || !node.PhysicsEnabled || node.PhysicsType == PhysicsType.None || BodyInterface.IsNull)
                return false;
            if (node.PhysicsBodyID.HasValue)
                return true;

            MotionType motionType = (node.PhysicsType == PhysicsType.TriMesh
                || node.PhysicsType == PhysicsType.Terrain
                || node.IsStatic)
                ? MotionType.Static
                : MotionType.Dynamic;
            ObjectLayer objLayer = Layers.Create((ushort)((motionType == MotionType.Static) ? Layers.NonMoving : node.CollisionLayer));
            var shape = GetShapeForNode(node);
            if (shape == null)
                return false;

            var position = new RVector3(node.WorldPosition.X, node.WorldPosition.Y, node.WorldPosition.Z);
            var q = node.WorldMatrix.ExtractRotation();
            var rotation = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);

            var settings = new BodyCreationSettings(shape, position, rotation, motionType, objLayer);
            settings.Friction = node.Friction;
            settings.Restitution = node.Restitution;
            // The player velocity is rewritten every frame, so collision response never slows them down.
            // A 0.35 m capsule at Jolt's default density (1000 kg/m³) is ~600 kg and rams light props.
            // Weight 0 on the controller uses a person-sized mass instead of that shape mass.
            float mass = node.Mass;
            if (mass <= 0f && node is FPSController)
                mass = FPSController.DefaultMassKg;
            if (motionType == MotionType.Dynamic && mass > 0f)
            {
                settings.OverrideMassProperties = OverrideMassProperties.CalculateInertia;
                settings.MassPropertiesOverride = new MassProperties { Mass = mass };
            }
            if (node is FPSController || node.FreezePhysicsRotation)
            {
                // Force low-bounce character material even if a saved scene still has GraphNode defaults.
                settings.Friction = 0.8f;
                settings.Restitution = 0.1f;
                settings.LinearDamping = 0.05f;
                settings.MaxLinearVelocity = 50.0f;
            }
            if (node.FreezePhysicsRotation && motionType == MotionType.Dynamic)
            {
                settings.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationY | AllowedDOFs.TranslationZ;
            }

            Body body = BodyInterface.CreateBody(settings);
            BodyInterface.AddBody(body.ID, Activation.Activate);
            node.PhysicsBodyID = body.ID;
            _bodyToNode[body.ID] = node;
            return true;
        }

        /// <summary>Destroy this node's Jolt body. The node itself stays.</summary>
        public void ReleasePhysicsBody(GraphNode node)
        {
            if (node == null)
                return;
            if (!node.PhysicsBodyID.HasValue)
                return;

            var bodyID = node.PhysicsBodyID.Value;
            node.PhysicsBodyID = null;
            _bodyToNode.Remove(bodyID);
            if (BodyInterface.IsNull)
                return;
            try
            {
                BodyInterface.RemoveBody(bodyID);
                BodyInterface.DestroyBody(bodyID);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Physics] Release body for '{node.Name}' failed: {ex.Message}");
            }
        }

        private void CleanupPhysics()
        {
            if (PhysicsSystem != null && !BodyInterface.IsNull)
            {
                foreach (var bodyID in _bodyToNode.Keys)
                {
                    try
                    {
                        BodyInterface.RemoveBody(bodyID);
                        BodyInterface.DestroyBody(bodyID);
                    }
                    catch {}
                }
                _bodyToNode.Clear();
                ClearCollisionState();

                ResetPhysicsBodyIDRecursive();

                try { PhysicsSystem.Dispose(); } catch {}
                try { _jobSystem?.Dispose(); } catch {}
                try { Foundation.Shutdown(); } catch {}

                PhysicsSystem = null;
                BodyInterface = default;
                _jobSystem = null;
            }
        }

        private void ResetPhysicsBodyIDRecursive()
        {
            foreach (var root in Roots)
            {
                ResetPhysicsBodyIDRecursive(root);
            }
        }

        private void ResetPhysicsBodyIDRecursive(GraphNode node)
        {
            node.PhysicsBodyID = null;
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                ResetPhysicsBodyIDRecursive(child);
            }
        }

        /// <summary>Freeze simulation without tearing down play state (physics, events, sounds stay).</summary>
        public void Pause()
        {
            if (State != GraphState.Playing)
                return;
            State = GraphState.Paused;
        }

        /// <summary>Continue after <see cref="Pause"/>.</summary>
        public void Resume()
        {
            if (State != GraphState.Paused)
                return;
            State = GraphState.Playing;
        }

        public void Stop()
        {
            TearDownPlaySession(restoreSavedState: true);
        }

        /// <summary>
        /// Tear down play (physics, events, audio) without restoring pre-play node state.
        /// Used when replacing the scene mid-play so the old snapshot is discarded with the roots.
        /// </summary>
        public void StopForSceneChange()
        {
            TearDownPlaySession(restoreSavedState: false);
        }

        private void TearDownPlaySession(bool restoreSavedState)
        {
            State = GraphState.Stopped;
            ResetNavigation();

            Virtual3D.UI.SceneGuiSettings.Clear();
            Virtual3D.Core.GameManager.StateHost?.ThemeMusic.Stop();
            ConversationRuntime.Stop(invokeFinished: false);
            CineAudioTrack.StopAllActive();
            CineVideoTrack.StopAllActive();
            CineScreenColorTrack.StopAllActive();
            CineTextTrack.StopAllActive();
            GameManager.ResetTimeScale();
            GameManager.ActiveNarrationText = null;
            GameManager.ActiveNarrationProgress = 0f;

            // Drop cinematic camera overrides before runners ForceStop/restore — the restored
            // host camera is often about to be discarded by OpenScene / LoadScene.
            if (GameManager.ActiveCinematic?.PlaybackContext is CinePlaybackContext cineCtx)
            {
                cineCtx.ActiveCamera3DOverride = null;
                cineCtx.Camera3DStashed = false;
                cineCtx.SavedActiveCamera3D = null;
            }
            GameManager.ActiveCinematicContext = null;
            GameManager.ActiveCinematic = null;

            NodeInteractionSystem.ResetEnteredState();

            GlobalEventHost.Clear();

            foreach (var obj in GameTimeObjects)
            {
                obj.OnStop();
            }
            GameTimeObjects.Clear();

            CleanupPhysics();

            if (restoreSavedState)
            {
                foreach (var root in Roots)
                {
                    root.RestoreState();
                    root.UpdateWorldTransform(Matrix4.Identity);
                    root.ClearMovedFlag();
                }
            }

            foreach (var root in Roots)
            {
                root.Stop();
            }

            IsDirty = true;
            StructureDirty = true;
        }

        private void ResetNavigation()
        {
            Agents.Clear();
            SetDebugNavPath(null);

            foreach (var root in Roots)
                ResetNavigationRecursive(root);
        }

        private static void ResetNavigationRecursive(GraphNode node)
        {
            foreach (var component in node.Components)
            {
                if (component is NavAgent agent)
                    agent.StopNavigation();
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                ResetNavigationRecursive(child);
        }


        public void RemoveRoot(GraphNode node)
        {
            if (Roots.Remove(node))
            {
                _bvhNeedsRebuild = true;
                node.SetGraphInternal(null);
                StructureDirty = true;
            }
        }

        public RayCastHit RayCast(Vector3 start, Vector3 end, bool onlyGizmos = false)
            => RayCast(start, end, onlyGizmos, ignoreNodes: null, ignoreSubtrees: true);

        public RayCastHit RayCast(
            Vector3 start,
            Vector3 end,
            bool onlyGizmos,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true,
            RayCastQuery? query = null)
        {
            Profiler.ProfileCall("RayCast");
            try
            {
                RayCastQuery q = query ?? RayCastQuery.Default;
                HashSet<GraphNode>? ignoreSet = ToIgnoreSet(ignoreNodes);

                if (onlyGizmos)
                {
                    bool prevCpu = MeshPickUtility.AllowCpuMeshPick;
                    MeshPickUtility.AllowCpuMeshPick = true;
                    try
                    {
                        return FinalizeHit(InternalRayCast(start, end, onlyGizmos: true, ignoreSet, ignoreSubtrees, q), start, end);
                    }
                    finally
                    {
                        MeshPickUtility.AllowCpuMeshPick = prevCpu;
                    }
                }

                bool refreshAnim = q.RefreshAnimation;
                bool refreshSkelCache = q.RefreshSkeletalPickCache;
                if (ProjectInfo.Mode == EngineMode.Editor)
                {
                    var renderer = GameRenderer.Current;
                    if (renderer != null && (renderer.IsRenderTaskInFlight || !renderer.IsGpuFrameComplete()))
                    {
                        refreshAnim = false;
                        refreshSkelCache = false;
                    }
                }

                if (refreshAnim)
                {
                    Profiler.ProfileCall("RayCast.RefreshAnimation");
                    UpdateAnimationMatrices();
                    Profiler.EndCall("RayCast.RefreshAnimation");
                }
                else if (q.RebuildAcceleration && _bvhNeedsRebuild)
                    RebuildBVH();

                if (refreshSkelCache)
                {
                    Profiler.ProfileCall("RayCast.SkeletalPickCache");
                    VulkanRTManager.Current?.RefreshSkeletalPickCacheForPick();
                    Profiler.EndCall("RayCast.SkeletalPickCache");
                }

                if (q.RebuildAcceleration)
                {
                    if (q.IncludeSkeletalMeshes)
                    {
                        Profiler.ProfileCall("RayCast.EnsureSkeletalPick");
                        EnsureSkeletalPickSetup();
                        Profiler.EndCall("RayCast.EnsureSkeletalPick");
                    }
                    else
                    {
                        Profiler.ProfileCall("RayCast.EnsureStaticBounds");
                        EnsureStaticPickBounds();
                        Profiler.EndCall("RayCast.EnsureStaticBounds");
                    }
                }
                else if (q.InjectInteractableMeshes)
                {
                    // Interaction aim skips full EnsureStaticPickBounds (Vulkan race), but still
                    // needs a fresh parent-chain WorldMatrix after lid tweens / movers.
                    Profiler.ProfileCall("RayCast.RefreshPickWorld");
                    RefreshPickWorldTransforms();
                    Profiler.EndCall("RayCast.RefreshPickWorld");
                }

                Vector3 dir = end - start;
                float maxDist = dir.Length;
                MeshPickDebug.Section("GameGraph.RayCast");
                MeshPickDebug.Line($"PickingMode={PickingMode} preferOpenCL={q.PreferOpenCL} skeletal={q.IncludeSkeletalMeshes} allStatic={q.CollectAllStaticMeshes} injectIx={q.InjectInteractableMeshes} ignore={(ignoreSet?.Count ?? 0)}");
                MeshPickDebug.Line($"Ray start=({start.X:F3},{start.Y:F3},{start.Z:F3}) end=({end.X:F3},{end.Y:F3},{end.Z:F3}) length={maxDist:F3}");

                RayCastHit hit;
                // OpenCL mesh BVH pick. Vulkan compute is gated off (AMD TDR on WaitIdle).
                Profiler.ProfileCall("RayCast.GPU");
                if (TryVulkanPick(out var vkPick))
                    hit = vkPick.RayCast(this, start, end, ignoreSet, ignoreSubtrees, q.IncludeSkeletalMeshes, q.CollectAllStaticMeshes, q.InjectInteractableMeshes);
                else if (TryOpenClPick(out var clPick))
                    hit = clPick.RayCast(this, start, end, ignoreSet, ignoreSubtrees, q.IncludeSkeletalMeshes, q.CollectAllStaticMeshes, q.InjectInteractableMeshes);
                else
                    hit = RayCastHit.Miss;
                Profiler.EndCall("RayCast.GPU");

                hit = FinalizeHit(hit, start, end);

                if (hit.Hit)
                    MeshPickDebug.Line($"FINAL hit node='{hit.HitNode?.Name}' comp={hit.HitComponent?.GetType().Name} dist={hit.Distance:F4} pos=({hit.Position.X:F3},{hit.Position.Y:F3},{hit.Position.Z:F3})");
                else
                    MeshPickDebug.Line("FINAL miss (no hit)");

                return hit;
            }
            finally
            {
                Profiler.EndCall("RayCast");
            }
        }

        /// <summary>Backward-compatible overload for callers that only toggle skeletal pick-cache refresh.</summary>
        public RayCastHit RayCast(
            Vector3 start,
            Vector3 end,
            bool onlyGizmos,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees,
            bool refreshSkeletalPickCache)
            => RayCast(start, end, onlyGizmos, ignoreNodes, ignoreSubtrees, new RayCastQuery
            {
                IncludeSkeletalMeshes = true,
                RefreshAnimation = true,
                RefreshSkeletalPickCache = refreshSkeletalPickCache,
                PreferOpenCL = true
            });

        public RayCastHit[] RayCastBatch(Vector3[] starts, Vector3[] ends)
            => RayCastBatch(starts, ends, ignoreNodes: null, ignoreSubtrees: true);

        public RayCastHit[] RayCastBatch(
            Vector3[] starts,
            Vector3[] ends,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
            => RayCastBatch(starts, ends, ignoreNodes, ignoreSubtrees, RayCastQuery.Default);

        public RayCastHit[] RayCastBatch(
            Vector3[] starts,
            Vector3[] ends,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees,
            RayCastQuery query)
        {
            HashSet<GraphNode>? ignoreSet = ToIgnoreSet(ignoreNodes);

            if (query.PreferOpenCL)
            {
                if (query.RebuildAcceleration && _bvhNeedsRebuild)
                    RebuildBVH();

                RayCastHit[] hits;
                if (TryVulkanPick(out var vkPick))
                {
                    hits = (!query.RebuildAcceleration && !query.IncludeSkeletalMeshes)
                        ? vkPick.RayCastOverlayBatch(this, starts, ends, ignoreSet, ignoreSubtrees)
                        : vkPick.RayCastBatch(this, starts, ends, ignoreSet, ignoreSubtrees);
                }
                else if (TryOpenClPick(out var clPick))
                {
                    hits = (!query.RebuildAcceleration && !query.IncludeSkeletalMeshes)
                        ? clPick.RayCastOverlayBatch(this, starts, ends, ignoreSet, ignoreSubtrees)
                        : clPick.RayCastBatch(this, starts, ends, ignoreSet, ignoreSubtrees);
                }
                else
                {
                    hits = new RayCastHit[starts.Length];
                    for (int i = 0; i < hits.Length; i++)
                        hits[i] = RayCastHit.Miss;
                }

                for (int i = 0; i < hits.Length; i++)
                    hits[i] = FinalizeHit(hits[i], starts[i], ends[i]);
                return hits;
            }

            // PreferOpenCL=false is retired for scene batches.
            var retired = new RayCastHit[starts.Length];
            for (int i = 0; i < retired.Length; i++)
                retired[i] = FinalizeHit(RayCastHit.Miss, starts[i], ends[i]);
            return retired;
        }

        /// <summary>
        /// Batched GPU raycasts (Vulkan compute preferred, OpenCL fallback).
        /// Does not fall back to CPU triangle tests.
        /// </summary>
        public bool TryRayCastBatchGpu(
            Vector3[] starts,
            Vector3[] ends,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees,
            out RayCastHit[] hits)
        {
            hits = Array.Empty<RayCastHit>();
            if (starts == null || ends == null || starts.Length != ends.Length)
                return false;

            // Prefer already-ready GPU backends — do not force-init OpenCL as a side effect.
            // Never Vulkan-submit while Playing / render-in-flight (AMD DeviceLost).
            RayCastHit[]? raw = null;
            if (_vkRaycaster != null && _vkRaycaster.IsInitialized && VulkanComputeRaycaster.IsSafeToSubmit(this))
                raw = _vkRaycaster.RayCastBatch(this, starts, ends, ToIgnoreSet(ignoreNodes), ignoreSubtrees);
            else if (_gpuRaycaster != null && _gpuRaycaster.IsInitialized)
                raw = _gpuRaycaster.RayCastBatch(this, starts, ends, ToIgnoreSet(ignoreNodes), ignoreSubtrees);
            else
                return false;

            if (_bvhNeedsRebuild) RebuildBVH();
            hits = raw;
            for (int i = 0; i < hits.Length; i++)
                hits[i] = FinalizeHit(hits[i], starts[i], ends[i]);
            return true;
        }

        private RayCastHit InternalRayCast(
            Vector3 start,
            Vector3 end,
            bool onlyGizmos = false,
            HashSet<GraphNode>? ignoreNodes = null,
            bool ignoreSubtrees = true,
            RayCastQuery? query = null)
        {
            RayCastQuery q = query ?? RayCastQuery.Default;
            var result = new RayCastHit { Hit = false, Distance = float.MaxValue };
            Vector3 dir = end - start;
            float maxDist = dir.Length;
            if (maxDist > 0) dir /= maxDist;
            else return result;

            if (onlyGizmos)
            {
                var gizmoComps = new List<NodeComponent>();
                foreach (var root in GizmoRoots)
                    CollectRenderableComponentsRecursive(root, gizmoComps);

                foreach (var comp in gizmoComps)
                {
                    if (!comp.IsVisible || comp.Owner == null) continue;
                    if (IsIgnoredComponent(comp, ignoreNodes, ignoreSubtrees)) continue;

                    Mesh? m = null;
                    if (comp is StaticMeshComponent sm) m = sm.Mesh;
                    else if (comp is SkeletalMeshComponent sk) m = sk.Mesh;

                    if (m != null)
                    {
                        var worldAABB = m.LocalAABB.Transform(comp.Owner.WorldMatrix);
                        if (GameMaths.RayAABBIntersect(start, dir, worldAABB, out float gizmoTMin) && gizmoTMin < maxDist && gizmoTMin < result.Distance)
                        {
                            var hit = IntersectMesh(comp.Owner, comp, m, start, dir, maxDist);
                            if (hit.Hit && hit.Distance < result.Distance)
                                result = hit;
                        }
                    }
                }
                return result;
            }

            var candidates = new List<NodeComponent>();
            CollectPickCandidates(start, dir, maxDist, candidates, ignoreNodes, ignoreSubtrees, q.IncludeSkeletalMeshes);

            RayCastHit closestHit = result;
            foreach (var hitComp in candidates)
            {
                if (hitComp?.Owner == null) continue;
                if (!q.IncludeSkeletalMeshes && hitComp is SkeletalMeshComponent)
                    continue;

                Mesh? m = null;
                if (hitComp is StaticMeshComponent sm) m = sm.Mesh;
                else if (hitComp is SkeletalMeshComponent sk) m = sk.Mesh;

                if (m != null)
                {
                    var hit = IntersectMesh(hitComp.Owner, hitComp, m, start, dir, maxDist);
                    if (hit.Hit && hit.Distance < closestHit.Distance)
                        closestHit = hit;
                }
            }

            return closestHit.Hit ? closestHit : result;
        }

        private void CollectCollidables(GraphNode node, List<(GraphNode, NodeComponent, Mesh)> results)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            foreach (var comp in node.Components)
            {
                if (!comp.IsEnabled) continue;
                Mesh? m = null;
                if (comp is StaticMeshComponent sm) m = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) m = sk.Mesh;
                if (m != null && m.Vertices != null && m.Indices != null) results.Add((node, comp, m!));
            }
            foreach (var child in node.Children) if (child is GraphNode cn) CollectCollidables(cn, results);
        }

        private RayCastHit IntersectMesh(GraphNode node, NodeComponent component, Mesh mesh, Vector3 worldStart, Vector3 worldDir, float maxDist)
        {
            return MeshPickUtility.IntersectComponent(component, worldStart, worldDir, maxDist);
        }

        private void EnsureSkeletalPickSetup()
        {
            if (_bvhNeedsRebuild)
                RebuildBVH();

            foreach (var root in Roots)
                root.UpdateWorldTransform(Matrix4.Identity);

            // Refresh pick AABBs for every renderable before BVH refit.
            // Static meshes that move (e.g. FanInteraction) used to keep stale WorldAABB and
            // only skeletal bounds were updated — broad-phase then returned the wrong candidates.
            foreach (var comp in SnapshotAllRenderables())
            {
                if (comp.Owner == null) continue;

                if (comp is SkeletalMeshComponent sk && sk.Mesh != null)
                {
                    MeshPickUtility.EnsurePickSetup(sk);
                    comp.WorldAABB = MeshPickUtility.ComputeWorldBounds(sk, sk.Mesh);
                }
                else if (comp is StaticMeshComponent sm && sm.Mesh != null)
                {
                    comp.WorldAABB = MeshPickUtility.ComputeStaticWorldBounds(sm);
                }
            }

            BVH.RefitBounds();
        }

        private void EnsureStaticPickBounds()
        {
            if (_bvhNeedsRebuild)
                RebuildBVH();

            foreach (var root in Roots)
                root.UpdateWorldTransform(Matrix4.Identity);

            foreach (var comp in SnapshotAllRenderables())
            {
                if (comp.Owner == null) continue;
                if (comp is StaticMeshComponent sm && sm.Mesh != null)
                    comp.WorldAABB = MeshPickUtility.ComputeStaticWorldBounds(sm);
            }

            BVH.RefitBounds();
        }

        /// <summary>
        /// Broad-phase pick list. Static meshes use the scene BVH unless
        /// <paramref name="collectAllStaticMeshes"/> is set. Interaction aim also
        /// injects meshes under nearby Interaction nodes (dedicated pick channel).
        /// </summary>
        internal void CollectPickCandidates(
            Vector3 start,
            Vector3 dir,
            float maxDist,
            List<NodeComponent> candidates,
            IReadOnlyCollection<GraphNode>? ignoreNodes = null,
            bool ignoreSubtrees = true,
            bool includeSkeletalMeshes = true,
            bool collectAllStaticMeshes = false,
            bool injectInteractableMeshes = false)
        {
            candidates.Clear();
            int bvhCount = 0;
            int skeletalInjected = 0;
            int interactableInjected = 0;

            if (collectAllStaticMeshes)
            {
                foreach (var comp in SnapshotAllRenderables())
                {
                    if (comp is not StaticMeshComponent || !MeshPickUtility.IsPickable(comp))
                        continue;
                    candidates.Add(comp);
                }
            }
            else
            {
                // Structure rebuild only when dirty — never EnsureStaticPickBounds every frame
                // (that races Vulkan and was flickering Use).
                if (_bvhNeedsRebuild)
                    RebuildBVH();

                BVH.GetRayCandidates(start, dir, maxDist, candidates);
                bvhCount = candidates.Count;

                if (includeSkeletalMeshes)
                {
                    var seenSk = new HashSet<NodeComponent>(candidates);
                    foreach (var comp in SnapshotAllRenderables())
                    {
                        if (comp is not SkeletalMeshComponent || !MeshPickUtility.IsPickable(comp))
                            continue;

                        if (seenSk.Add(comp))
                        {
                            candidates.Add(comp);
                            skeletalInjected++;
                        }
                    }
                }
                else
                {
                    candidates.RemoveAll(c => c is SkeletalMeshComponent);
                }
            }

            if (injectInteractableMeshes)
            {
                var seen = new HashSet<NodeComponent>(candidates);
                foreach (var root in Roots)
                {
                    if (root == null) continue;
                    interactableInjected += InjectInteractablePickMeshes(root, start, maxDist, candidates, seen);
                }
            }

            if (ignoreNodes != null && ignoreNodes.Count > 0)
            {
                candidates.RemoveAll(c => IsIgnoredComponent(c, ignoreNodes, ignoreSubtrees));
            }

            // Keep broad-phase AABBs in sync with the matrices OpenCL will upload.
            foreach (var c in candidates)
            {
                if (c is StaticMeshComponent sm && sm.Mesh != null && sm.Owner != null)
                    c.WorldAABB = MeshPickUtility.ComputeStaticWorldBounds(sm);
            }

            int skeletal = 0, statik = 0;
            foreach (var c in candidates)
            {
                if (c is SkeletalMeshComponent) skeletal++;
                else if (c is StaticMeshComponent) statik++;
            }

            MeshPickDebug.Line($"CollectPickCandidates: allStatic={collectAllStaticMeshes} injectIx={injectInteractableMeshes} BVH={bvhCount} skeletalInjected={skeletalInjected} ixInjected={interactableInjected} total={candidates.Count} (skeletal={skeletal} static={statik}) ignore={ignoreNodes?.Count ?? 0}");
            foreach (var c in candidates)
            {
                string owner = c.Owner?.Name ?? "?";
                string type = c is SkeletalMeshComponent ? "Skeletal" : c is StaticMeshComponent ? "Static" : c.GetType().Name;
                bool aabbHit = GameMaths.RayAABBIntersect(start, dir, c.WorldAABB, out float tAabb);
                MeshPickDebug.Line($"  candidate [{type}] owner='{owner}' aabbHit={aabbHit} tAabb={tAabb:F3} aabbMin=({c.WorldAABB.Min.X:F2},{c.WorldAABB.Min.Y:F2},{c.WorldAABB.Min.Z:F2}) aabbMax=({c.WorldAABB.Max.X:F2},{c.WorldAABB.Max.Y:F2},{c.WorldAABB.Max.Z:F2})");
            }
        }

        /// <summary>
        /// Force-include static meshes under Interaction nodes near the ray origin so the
        /// OpenCL interaction channel cannot miss a Use target the BVH dropped.
        /// </summary>
        private static int InjectInteractablePickMeshes(
            GraphNode node,
            Vector3 start,
            float maxDist,
            List<NodeComponent> candidates,
            HashSet<NodeComponent> seen)
        {
            int injected = 0;
            if (node.IsActive && node.IsAimHoverTarget)
            {
                float range = node.InteractionRange > 0f ? node.InteractionRange : 3f;
                float reach = maxDist + range + 2f;
                float distSq = (node.WorldPosition - start).LengthSquared;
                if (distSq <= reach * reach)
                    injected += CollectSubtreeStaticPickMeshes(node, candidates, seen);
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    injected += InjectInteractablePickMeshes(gn, start, maxDist, candidates, seen);
            }

            return injected;
        }

        private static int CollectSubtreeStaticPickMeshes(
            GraphNode node,
            List<NodeComponent> candidates,
            HashSet<NodeComponent> seen)
        {
            int injected = 0;
            foreach (var c in node.Components)
            {
                if (c is not StaticMeshComponent sm || !MeshPickUtility.IsPickable(sm))
                    continue;

                // Fresh bounds for broadphase sorting / diagnostics; OpenCL uses the world matrix.
                sm.WorldAABB = MeshPickUtility.ComputeStaticWorldBounds(sm);
                if (seen.Add(sm))
                {
                    candidates.Add(sm);
                    injected++;
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    injected += CollectSubtreeStaticPickMeshes(gn, candidates, seen);
            }

            return injected;
        }

        internal static bool IsIgnoredComponent(
            NodeComponent comp,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees)
        {
            if (ignoreNodes == null || ignoreNodes.Count == 0)
                return false;

            GraphNode resolved = MeshPickUtility.ResolveSelectionNode(comp);
            if (ContainsNode(ignoreNodes, resolved))
                return true;

            GraphNode? n = comp.Owner;
            while (n != null)
            {
                if (ContainsNode(ignoreNodes, n))
                    return true;
                if (!ignoreSubtrees)
                    break;
                n = n.Parent as GraphNode;
            }

            return false;
        }

        private static bool ContainsNode(IReadOnlyCollection<GraphNode> set, GraphNode node)
        {
            if (set is HashSet<GraphNode> hash)
                return hash.Contains(node);
            foreach (var n in set)
            {
                if (ReferenceEquals(n, node))
                    return true;
            }
            return false;
        }

        private static HashSet<GraphNode>? ToIgnoreSet(IEnumerable<GraphNode>? ignoreNodes)
        {
            if (ignoreNodes == null)
                return null;
            var set = ignoreNodes as HashSet<GraphNode> ?? new HashSet<GraphNode>(ignoreNodes);
            return set.Count == 0 ? null : set;
        }

        private static RayCastHit FinalizeHit(RayCastHit? hit, Vector3 start, Vector3 end)
        {
            hit ??= new RayCastHit { Hit = false };
            Vector3 delta = end - start;
            float len = delta.Length;
            Vector3 dir = len > 1e-8f ? delta / len : Vector3.Zero;
            hit.RayOrigin = start;
            hit.RayDirection = dir;
            if (hit.Hit && len > 1e-8f)
                hit.Fraction = Math.Clamp(hit.Distance / len, 0f, 1f);
            else
                hit.Fraction = 0f;
            return hit;
        }

        /// <summary>
        /// Unprojects a screen-space pixel into a world-space ray segment (near → far plane).
        /// </summary>
        public static bool TryScreenToWorldRay(
            CameraComponent camera,
            Vector2 screenPosition,
            Vector2 viewportSize,
            out Vector3 rayOrigin,
            out Vector3 rayEnd)
        {
            rayOrigin = Vector3.Zero;
            rayEnd = Vector3.Zero;
            if (camera.Owner == null || viewportSize.X < 1f || viewportSize.Y < 1f)
                return false;

            // NDC from the same viewport the SDR blit uses. Aspect must match that
            // rectangle — camera.AspectRatio can be a frame behind after a resize.
            float x = (2.0f * (screenPosition.X + 0.5f)) / viewportSize.X - 1.0f;
            float y = 1.0f - (2.0f * (screenPosition.Y + 0.5f)) / viewportSize.Y;

            Matrix4 view = camera.GetViewMatrix();
            float aspect = Math.Max(viewportSize.X / viewportSize.Y, 1e-4f);
            Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView(
                MathHelper.DegreesToRadians(camera.FieldOfView),
                aspect,
                camera.NearPlane,
                camera.FarPlane);
            Matrix4 invVP = Matrix4.Invert(view * proj);

            Vector4 nearWorld = new Vector4(x, y, -1.0f, 1.0f) * invVP;
            Vector4 farWorld = new Vector4(x, y, 1.0f, 1.0f) * invVP;
            if (MathF.Abs(nearWorld.W) < 1e-8f || MathF.Abs(farWorld.W) < 1e-8f)
                return false;

            rayOrigin = nearWorld.Xyz / nearWorld.W;
            rayEnd = farWorld.Xyz / farWorld.W;
            return true;
        }

        public RayCastHit MousePick(float mouseX, float mouseY, CameraComponent camera, Vector2 viewportSize, bool onlyGizmos = false)
            => MousePick(mouseX, mouseY, camera, viewportSize, onlyGizmos, ignoreNodes: null, ignoreSubtrees: true);

        public RayCastHit MousePick(
            float mouseX,
            float mouseY,
            CameraComponent camera,
            Vector2 viewportSize,
            bool onlyGizmos,
            IEnumerable<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
        {
            if (camera.Owner == null) return RayCastHit.Miss;

            MeshPickDebug.BeginClickTrace();
            try
            {
                MeshPickDebug.Section($"MousePick ({mouseX:F0},{mouseY:F0}) onlyGizmos={onlyGizmos}");

                if (!TryScreenToWorldRay(camera, new Vector2(mouseX, mouseY), viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
                    return RayCastHit.Miss;

                return RayCast(rayStart, rayEnd, onlyGizmos, ignoreNodes, ignoreSubtrees, RayCastQuery.EditorPick);
            }
            finally
            {
                MeshPickDebug.EndClickTrace();
            }
        }

        private static void PrepareClimbPhysicsRecursive(GraphNode node)
        {
            if (node is FPSController fps)
                fps.PreparePhysicsStep();

            foreach (var child in node.Children.OfType<GraphNode>())
                PrepareClimbPhysicsRecursive(child);
        }

        /// <summary>Ignore small solver jitter so a resting body does not dirty the scene every frame.</summary>
        private const float PhysicsPoseEpsilonSq = 0.005f * 0.005f;

        private static bool RotationMeaningfullyChanged(Matrix4 current, Matrix4 next)
        {
            for (int row = 0; row < 3; row++)
            {
                Vector4 a = row == 0 ? current.Row0 : row == 1 ? current.Row1 : current.Row2;
                Vector4 b = row == 0 ? next.Row0 : row == 1 ? next.Row1 : next.Row2;
                if (MathF.Abs(a.X - b.X) > 1e-4f || MathF.Abs(a.Y - b.Y) > 1e-4f || MathF.Abs(a.Z - b.Z) > 1e-4f)
                    return true;
            }
            return false;
        }

        private void UpdatePhysicsTransformsRecursive(GraphNode node)
        {
            // Deactivated / hidden characters must not write LocalPosition from Jolt while
            // cinematics drive shared cameras / scene state.
            if (!GraphNode.IsEffectivelyVisible(node))
            {
                foreach (var child in node.Children.OfType<GraphNode>())
                    UpdatePhysicsTransformsRecursive(child);
                return;
            }

            // Ladder climb owns the node pose. The kinematic body stays at the
            // mount point, and copying it back would snap the jump to that spot.
            bool climbOwnsPose = node is FPSController climbing && climbing.IsClimbing;
            if (!climbOwnsPose && node.PhysicsEnabled && node.PhysicsType != PhysicsType.None && node.PhysicsBodyID.HasValue && !node.IsStatic && node.PhysicsType != PhysicsType.TriMesh && node.PhysicsType != PhysicsType.Terrain)
            {
                if (!BodyInterface.IsNull)
                {
                    var pos = BodyInterface.GetRPosition(node.PhysicsBodyID.Value);
                    var rot = BodyInterface.GetRotation(node.PhysicsBodyID.Value);

                    var worldPos = new OpenTK.Mathematics.Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
                    var worldRotQ = new OpenTK.Mathematics.Quaternion(rot.X, rot.Y, rot.Z, rot.W);
                    var worldRotM = Matrix4.CreateFromQuaternion(worldRotQ);
                    // The controller owns yaw. Copying Jolt's quaternion back is not
                    // bitwise-equal to CreateRotationY, so it dirtied the whole scene
                    // every play frame even while standing still.
                    bool copyRotation = !node.FreezePhysicsRotation;
                    bool skipTinyFpsDrift = false;
                    if (node is FPSController fpsNode
                        && fpsNode.HasRecentPhysicsGroundContact
                        && !copyRotation)
                    {
                        try
                        {
                            var lv = BodyInterface.GetLinearVelocity(node.PhysicsBodyID.Value);
                            float spdSq = lv.X * lv.X + lv.Y * lv.Y + lv.Z * lv.Z;
                            if (spdSq < 0.12f * 0.12f)
                            {
                                Vector3 cur = node.WorldPosition;
                                float driftSq = (worldPos - cur).LengthSquared;
                                // Resting capsule still jitters on TriMesh floors; keep the
                                // visual/camera pose put so CSM and clusters can reuse.
                                skipTinyFpsDrift = driftSq < 0.025f * 0.025f;
                            }
                        }
                        catch { /* binding differences */ }
                    }

                    if (skipTinyFpsDrift)
                    {
                        // leave LocalPosition / LocalRotation alone — do not refresh the
                        // camera subtree either, or CSM/water cache never settles.
                    }
                    else if (node.Parent is GraphNode parentNode)
                    {
                        var parentWorld = parentNode.WorldMatrix;
                        var invParentWorld = Matrix4.Invert(parentWorld);
                        var newWorld = Matrix4.CreateScale(node.LocalScale) * worldRotM * Matrix4.CreateTranslation(worldPos);
                        var newLocal = newWorld * invParentWorld;

                        Vector3 localPos = newLocal.ExtractTranslation();
                        if ((node.LocalPosition - localPos).LengthSquared > PhysicsPoseEpsilonSq)
                            node.LocalPosition = localPos;
                        if (copyRotation)
                        {
                            Matrix4 localRot = Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
                            if (RotationMeaningfullyChanged(node.LocalRotation, localRot))
                                node.LocalRotation = localRot;
                        }

                        // The camera is a child of the controller. Refresh it from the parent pose
                        // that was just taken from the body, so it cannot stay at the mount point.
                        if (node is FPSController)
                            node.UpdateWorldTransform(parentWorld);
                    }
                    else
                    {
                        if ((node.LocalPosition - worldPos).LengthSquared > PhysicsPoseEpsilonSq)
                            node.LocalPosition = worldPos;
                        if (copyRotation && RotationMeaningfullyChanged(node.LocalRotation, worldRotM))
                            node.LocalRotation = worldRotM;

                        if (node is FPSController)
                            node.UpdateWorldTransform(Matrix4.Identity);
                    }
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
            {
                UpdatePhysicsTransformsRecursive(child);
            }
        }

        public void Update(float dt)
        {
            Profiler.ProfileCall("GameGraph.Update");
            try
            {
                if (State == GraphState.Paused)
                    return;

                if (State == GraphState.Playing && PhysicsSystem != null && BodyInterface != null && _jobSystem != null)
                {
                    Profiler.ProfileCall("GameGraph.Physics");
                    // Clamp + substep so a hitch after SetScene/Play (Game Preview loads mid-frame)
                    // cannot tunnel dynamic capsules through TriMesh floors with a single huge step.
                    const float maxFrameDt = 1f / 20f;
                    const float stepDt = 1f / 60f;
                    float clamped = MathF.Min(MathF.Max(dt, 0f), maxFrameDt);
                    int collisionSteps = Math.Clamp((int)MathF.Ceiling(clamped / stepDt), 1, 8);
                    foreach (var root in Roots.ToList())
                        PrepareClimbPhysicsRecursive(root);
                    CapturePreStepVelocities();
                    Profiler.ProfileCall("GameGraph.Physics.Step");
                    PhysicsSystem.Update(clamped, collisionSteps, _jobSystem);
                    Profiler.EndCall("GameGraph.Physics.Step");

                    List<(BodyID id1, BodyID id2, CollisionContact contact)> pendingContacts;
                    lock (_collisionQueueLock)
                    {
                        pendingContacts = _collisionQueue.ToList();
                        _collisionQueue.Clear();
                        _collisionPairsQueuedThisFrame.Clear();
                    }

                    // Sync dynamic nodes before callbacks so collision handlers observe the
                    // resolved body pose rather than the position where Play began.
                    foreach (var node in Roots.ToList())
                    {
                        UpdatePhysicsTransformsRecursive(node);
                    }

                    foreach (var (id1, id2, contact) in pendingContacts)
                    {
                        if (_bodyToNode.TryGetValue(id1, out var node1) &&
                            _bodyToNode.TryGetValue(id2, out var node2))
                        {
                            var resolvedContact = ResolveContactPoint(node1, node2, in contact);
                            node1.OnCollisionEntered(node2, in resolvedContact);
                            node2.OnCollisionEntered(node1, in resolvedContact);
                        }
                    }
                    Profiler.EndCall("GameGraph.Physics");
                }

                // Standard node updates
                Profiler.ProfileCall("GameGraph.NodeUpdates");
                foreach (var node in Roots.ToList())
                {
                    node.Update(dt);
                }
                Profiler.EndCall("GameGraph.NodeUpdates");

                // Parents (starship, missiles, …) often call base.Update() first — children
                // tick at the old pose — then move. Refresh world matrices so attachments
                // (Particle FX, lights, audio) match the parent that was just drawn to ECS.
                foreach (var root in Roots)
                    root.UpdateWorldTransform(Matrix4.Identity);

                // Tick NodeInteractions while playing — independent of GraphNode.Update so
                // UpdateEnabled / child exceptions cannot skip FanInteraction etc.
                if (State == GraphState.Playing)
                {
                    Profiler.ProfileCall("GameGraph.Interactions");
                    foreach (var node in Roots.ToList())
                        TickInteractionsRecursive(node, dt);
                    Profiler.EndCall("GameGraph.Interactions");

                    // Interactions (crate lid tween, fans, …) only write Local/Euler.
                    // Refresh the full parent chain so center-pick / OpenCL match the drawn pose.
                    foreach (var root in Roots)
                        root.UpdateWorldTransform(Matrix4.Identity);
                }

                if (ReferenceEquals(CurrentScene.Graph, this))
                    CurrentScene.Tick(dt);

                // Logic graph execution
                if (State == GraphState.Playing)
                {
                    Profiler.ProfileCall("GameGraph.Logic+Events");
                    _logicContext.DeltaTime = dt;
                    _logicContext.ClearCache();

                    foreach (var graph in _logicGraphs)
                    {
                        foreach (var node in graph.Nodes.OfType<OnTickNode>())
                        {
                            LogicNode.ExecuteStream(node, _logicContext);
                        }
                    }

                    for (int i = GameTimeObjects.Count - 1; i >= 0; i--)
                    {
                        if (i < GameTimeObjects.Count)
                            GameTimeObjects[i].Update(dt);
                    }

                    GlobalEventHost.Update(dt);
                    Profiler.EndCall("GameGraph.Logic+Events");
                }

                // Listener AFTER cinematics (EventRunner) so distance matches the camera you see this frame.
                if (ReferenceEquals(CurrentScene.Graph, this))
                    Virtual3D.Audio.GameAudio.SyncListenerForFrame(dt);
            }
            finally
            {
                Profiler.EndCall("GameGraph.Update");
            }
        }

        private static void TickInteractionsRecursive(GraphNode node, float dt)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;

            node.TickInteractions(dt);
            foreach (var child in node.Children.OfType<GraphNode>())
                TickInteractionsRecursive(child, dt);
        }

        public void Dispose()
        {
            if (!BodyInterface.IsNull && PhysicsSystem != null)
            {
                foreach (var bodyID in _bodyToNode.Keys)
                {
                    try
                    {
                        BodyInterface.RemoveBody(bodyID);
                        BodyInterface.DestroyBody(bodyID);
                    }
                    catch {}
                }
                _bodyToNode.Clear();
                ClearCollisionState();

                try { PhysicsSystem.Dispose(); } catch {}
                try { _jobSystem?.Dispose(); } catch {}
                try { Foundation.Shutdown(); } catch {}

                PhysicsSystem = null;
                BodyInterface = default;
                _jobSystem = null;
            }
        }

        public void Render(Matrix4 view, Matrix4 proj)
        {
            if (ProjectInfo.Mode == EngineMode.Editor)
            {
                // Editor must render through GameRenderer (SceneView) — not this legacy forward path.
                return;
            }

            if (VulkanRTManager.Current != null)
            {
                VulkanRasterManager.Instance.RenderScene(this, view, proj);
            }
            else
            {
                // Fallback to legacy OpenGL if Vulkan is not initialized
                foreach (var node in Roots)
                {
                    node.Render();
                }
            }
        }

        public void UpdateAnimationMatrices()
        {
            Profiler.ProfileCall("UpdateAnimationMatrices");
            try
            {
                if (_animationMatricesInProgress)
                    return;

                bool fullRefresh = !_animationMatricesFresh;
                bool worldRefresh = fullRefresh;
                if (!worldRefresh)
                {
                    foreach (var root in Roots)
                    {
                        if (root == null)
                            continue;
                        if (root.HasMoved || root.BVHDirty)
                        {
                            worldRefresh = true;
                            break;
                        }
                    }
                }
                if (!worldRefresh)
                    return;

                _animationMatricesInProgress = true;
                try
                {
                    // 1. Update all world matrices top-down (single-threaded as they depend on parents)
                    bool motionDirty = false;
                    foreach (var root in Roots)
                    {
                        if (root == null)
                            continue;
                        root.UpdateWorldTransform(Matrix4.Identity);
                        // HasMoved without BVHDirty is a node that has no renderable
                        // (the FPS capsule). Refitting every static mesh AABB for that
                        // walk is what dropped play from ~230 to ~120.
                        if (root.BVHDirty)
                        {
                            motionDirty = true;
                            _bvhNeedsRebuild = true;
                        }
                    }

                    foreach (var root in GizmoRoots)
                    {
                        root?.UpdateWorldTransform(Matrix4.Identity);
                    }

                    // Gizmo drags only need LocalPosition → WorldMatrix for BakeToECS.
                    // A full bone/BVH pass here used to overlap an in-flight record (0xC0000409).
                    if (fullRefresh)
                    {
                        if (_bvhNeedsRebuild || motionDirty)
                        {
                            Profiler.ProfileCall("UpdateAnimationMatrices.BVH");
                            if (StructureDirty || BVH.Root == null || SnapshotAllRenderables().Length == 0)
                                RebuildBVH();
                            else
                                RefitBVHAfterMotion();
                            Profiler.EndCall("UpdateAnimationMatrices.BVH");
                        }

                        Profiler.ProfileCall("UpdateAnimationMatrices.Bones");
                        var boneComps = SnapshotAllRenderables();
                        bool anySkeletal = false;
                        for (int i = 0; i < boneComps.Length; i++)
                        {
                            if (boneComps[i] is SkeletalMeshComponent)
                            {
                                anySkeletal = true;
                                break;
                            }
                        }
                        if (anySkeletal)
                        {
                            Parallel.ForEach(boneComps, component =>
                            {
                                if (component is SkeletalMeshComponent skeletalMesh)
                                    skeletalMesh.UpdateBoneMatrices();
                            });
                        }
                        Profiler.EndCall("UpdateAnimationMatrices.Bones");
                    }

                    _animationMatricesFresh = true;
                }
                finally
                {
                    _animationMatricesInProgress = false;
                }
            }
            finally
            {
                Profiler.EndCall("UpdateAnimationMatrices");
            }
        }

        public int LastVisibleCount { get; private set; }
        public int LastTotalCount { get; private set; }

        public void UpdateCulling(Frustum frustum)
        {
            var sw = Stopwatch.StartNew();
            
            // 1. Ensure BVH is up to date
            if (_bvhNeedsRebuild)
            {
                RebuildBVH();
            }

            // 2. Reset visibility via BVH traversal
            
            // Reset visibility
            var renderables = SnapshotAllRenderables();
            foreach (var comp in renderables) comp.IsVisible = false;

            VisibleOpaque.Clear();
            VisibleTransparent.Clear();

            int visibleCount = 0;
            BVH.TraverseFrustum(frustum, (comp) =>
            {
                comp.IsVisible = true;
                visibleCount++;
                
                if (comp.Queue == RenderQueue.Opaque) VisibleOpaque.Add(comp);
                else if (comp.Queue == RenderQueue.Transparent) VisibleTransparent.Add(comp);
            });

            LastTotalCount = renderables.Length;
            LastVisibleCount = visibleCount;
            sw.Stop();

            if (Renderer.FrameCount % 60 == 0)
            {
                if (visibleCount == 0 && AllRenderables.Count > 0)
                {
                    Console.WriteLine($"[Culling WARNING] ALL {AllRenderables.Count} components culled!");
                }
                Console.WriteLine($"[BVH Culling] Visible: {LastVisibleCount} / {LastTotalCount} | Nodes: {BVH.GetNodeCount()} | Time: {sw.Elapsed.TotalMilliseconds:F4}ms");
            }
        }

        private bool _bvhRebuildInProgress;

        public void RebuildBVH()
        {
            if (_bvhRebuildInProgress)
                return;

            _bvhRebuildInProgress = true;
            try
            {
                RebuildBVHCore();
            }
            finally
            {
                _bvhRebuildInProgress = false;
            }
        }

        private void RebuildBVHCore()
        {
            lock (_allRenderablesLock)
            {
                AllRenderables.Clear();
                foreach (var root in Roots)
                {
                    if (root == null)
                        continue;
                    CollectRenderableComponentsRecursive(root, AllRenderables);
                    // root.ClearMovedFlag(); // REMOVED: Do not clear HasMoved prematurely before BakeToECS consumes it
                }

                RefreshRenderableWorldAABBsUnlocked(AllRenderables, onlyMoved: false);

                BVH.Build(AllRenderables);

                // Collect water components separately
                WaterList.Clear();
                foreach (var comp in AllRenderables)
                {
                    if (comp is WaterComponent w) WaterList.Add(w);
                }

                _bvhNeedsRebuild = false;
            }
        }

        private void RefitBVHAfterMotion()
        {
            RefreshRenderableWorldAABBs();
            BVH.RefitBounds();
            _bvhNeedsRebuild = false;
        }

        private NodeComponent[] SnapshotAllRenderables()
        {
            lock (_allRenderablesLock)
            {
                return AllRenderables.Count == 0
                    ? Array.Empty<NodeComponent>()
                    : AllRenderables.ToArray();
            }
        }

        private void RefreshRenderableWorldAABBs()
        {
            RefreshRenderableWorldAABBsUnlocked(SnapshotAllRenderables(), onlyMoved: true);
        }

        private static void RefreshRenderableWorldAABBsUnlocked(IReadOnlyList<NodeComponent> comps, bool onlyMoved)
        {
            for (int i = 0; i < comps.Count; i++)
            {
                var comp = comps[i];
                if (comp.Owner == null)
                    continue;
                if (onlyMoved && !comp.Owner.HasMoved)
                    continue;

                Mesh? mesh = null;
                if (comp is StaticMeshComponent sm) mesh = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) mesh = sk.Mesh;
                else if (comp is WaterComponent water)
                {
                    water.RefreshWorldAABB();
                    continue;
                }

                if (mesh == null)
                    continue;

                if (comp is SkeletalMeshComponent skeletal)
                {
                    MeshPickUtility.EnsurePickSetup(skeletal);
                    comp.WorldAABB = mesh.LocalAABB.Transform(MeshPickUtility.GetPickWorldMatrix(skeletal));
                }
                else
                {
                    comp.WorldAABB = mesh.LocalAABB.Transform(comp.Owner.WorldMatrix);
                }
            }
        }

        private void CollectRenderableComponentsRecursive(GraphNode node, List<NodeComponent> components)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;

            foreach (var component in node.Components)
            {
                if (component.IsEnabled && (component is StaticMeshComponent || component is SkeletalMeshComponent || component is WaterComponent))
                {
                    components.Add(component);
                }
            }
            
            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                {
                    CollectRenderableComponentsRecursive(childNode, components);
                }
            }
        }

        public void Clear()
        {
            Roots.Clear();
        }
        private void ResetComponentEntityIDsRecursive(GameObject node)
        {
            if (node is GraphNode gn)
            {
                foreach (var comp in gn.Components)
                {
                    comp.EntityID = -1;
                }
                foreach (var child in gn.Children)
                {
                    ResetComponentEntityIDsRecursive(child);
                }
            }
        }

        public void BakeToECS(ECSRegistry ecs)
        {
            Profiler.ProfileCall("BakeToECS");
            try
            {
                BakeToECSCore(ecs);
            }
            finally
            {
                Profiler.EndCall("BakeToECS");
            }
        }

        private void BakeToECSCore(ECSRegistry ecs)
        {
            if (StructureDirty)
            {
                ecs.Clear();
                // Scene load / graph rebuild replaces nodes but may not have traversed the BVH
                // yet; stale AllRenderables would skip new skeletal meshes in ECS entirely.
                RebuildBVH();
                foreach (var root in Roots)
                {
                    ResetComponentEntityIDsRecursive(root);
                }
            }

            // Traverse all renderables in the graph and bake/update them
            var liveRenderableEntities = new HashSet<int>();
            foreach (var component in SnapshotAllRenderables())
            {
                if (component.Owner == null) continue;
                if (!GraphNode.IsEffectivelyVisible(component.Owner)) continue;

                if (component is StaticMeshComponent smc)
                {
                    if (component.EntityID == -1 || !ecs.EntityActive[component.EntityID])
                    {
                        component.EntityID = ecs.CreateEntity();
                        ecs.AddTransform(component.EntityID, smc.Owner.WorldMatrix);
                        ecs.AddRenderable(component.EntityID, smc.Mesh!, smc.Material!);
                        ecs.Renderables[component.EntityID].RaytracedMaterial = smc.RaytracedMaterial;
                        ecs.Renderables[component.EntityID].RenderKind = smc.Owner.RenderKind;
                        ecs.Renderables[component.EntityID].UseODO = smc.Owner.UseODO;
                        ecs.Renderables[component.EntityID].EnvironmentMapping = smc.Owner.EnvironmentMapping;
                        ecs.Renderables[component.EntityID].IsSkeletal = false;
                        ecs.Renderables[component.EntityID].IsMoving = smc.Owner.Moving;
                        ecs.Renderables[component.EntityID].CastShadows =
                            smc.CastShadows && smc.Owner.CastShadows;
                    }
                    else
                    {
                        if (smc.Owner.HasMoved)
                        {
                            ref var transform = ref ecs.Transforms[component.EntityID];
                            transform.PrevMatrix = transform.WorldMatrix;
                            transform.WorldMatrix = smc.Owner.WorldMatrix;
                            transform.IsDirty = true;
                        }
                        ecs.Renderables[component.EntityID].Material = smc.Material;
                        ecs.Renderables[component.EntityID].RaytracedMaterial = smc.RaytracedMaterial;
                        ecs.Renderables[component.EntityID].Mesh = smc.Mesh;
                        ecs.Renderables[component.EntityID].RenderKind = smc.Owner.RenderKind;
                        ecs.Renderables[component.EntityID].UseODO = smc.Owner.UseODO;
                        ecs.Renderables[component.EntityID].EnvironmentMapping = smc.Owner.EnvironmentMapping;
                        ecs.Renderables[component.EntityID].IsSkeletal = false;
                        ecs.Renderables[component.EntityID].IsMoving = smc.Owner.Moving;
                        ecs.Renderables[component.EntityID].SkeletalComp = null;
                        ecs.Renderables[component.EntityID].CastShadows =
                            smc.CastShadows && smc.Owner.CastShadows;
                    }

                    // Initial AABB calculation
                    if (smc.Mesh != null && (smc.Owner.HasMoved || StructureDirty))
                    {
                        ecs.Renderables[component.EntityID].WorldAABB = smc.Mesh.LocalAABB.Transform(smc.Owner.WorldMatrix);
                    }
                }
                else if (component is SkeletalMeshComponent sk)
                {
                    GraphNode skRoot = MeshPickUtility.GetPickRoot(sk);
                    Matrix4 skWorld = skRoot.WorldMatrix;

                    if (component.EntityID == -1 || !ecs.EntityActive[component.EntityID])
                    {
                        component.EntityID = ecs.CreateEntity();
                        ecs.AddTransform(component.EntityID, skWorld);
                        ecs.AddRenderable(component.EntityID, sk.Mesh!, sk.Material!);
                        ecs.Renderables[component.EntityID].RaytracedMaterial = sk.RaytracedMaterial;
                        ecs.Renderables[component.EntityID].RenderKind = skRoot.RenderKind;
                        ecs.Renderables[component.EntityID].UseODO = skRoot.UseODO;
                        ecs.Renderables[component.EntityID].EnvironmentMapping = skRoot.EnvironmentMapping;
                        ecs.Renderables[component.EntityID].IsSkeletal = true;
                        ecs.Renderables[component.EntityID].IsMoving = skRoot.Moving;
                        ecs.Renderables[component.EntityID].BoneOffset = sk.BoneOffset;
                        ecs.Renderables[component.EntityID].SkeletalComp = sk;
                        ecs.Renderables[component.EntityID].CastShadows = skRoot.CastShadows;
                        if (sk.Mesh != null)
                        {
                            // Bone joint AABB for cull — LocalAABB is unreliable on Mixamo feet pivots.
                            ecs.Renderables[component.EntityID].WorldAABB =
                                MeshPickUtility.ComputeApproxWorldBoundsFromBones(sk, sk.Mesh);
                        }
                    }
                    else
                    {
                        ref var transform = ref ecs.Transforms[component.EntityID];
                        if (transform.WorldMatrix != skWorld)
                        {
                            transform.PrevMatrix = transform.WorldMatrix;
                            transform.WorldMatrix = skWorld;
                            transform.IsDirty = true;
                        }
                        ecs.Renderables[component.EntityID].Material = sk.Material;
                        ecs.Renderables[component.EntityID].RaytracedMaterial = sk.RaytracedMaterial;
                        ecs.Renderables[component.EntityID].Mesh = sk.Mesh;
                        ecs.Renderables[component.EntityID].RenderKind = skRoot.RenderKind;
                        ecs.Renderables[component.EntityID].UseODO = skRoot.UseODO;
                        ecs.Renderables[component.EntityID].EnvironmentMapping = skRoot.EnvironmentMapping;
                        ecs.Renderables[component.EntityID].IsSkeletal = true;
                        ecs.Renderables[component.EntityID].IsMoving = skRoot.Moving;
                        ecs.Renderables[component.EntityID].BoneOffset = sk.BoneOffset;
                        ecs.Renderables[component.EntityID].SkeletalComp = sk;
                        ecs.Renderables[component.EntityID].CastShadows = skRoot.CastShadows;
                    }

                    // Refresh cull AABB every frame (bones move even when root is still).
                    if (sk.Mesh != null)
                    {
                        ecs.Renderables[component.EntityID].WorldAABB =
                            MeshPickUtility.ComputeApproxWorldBoundsFromBones(sk, sk.Mesh);
                    }
                }

                if (component.EntityID >= 0)
                    liveRenderableEntities.Add(component.EntityID);
            }

            // Drop ECS renderables that left AllRenderables (deactivated/hidden subtrees).
            for (int i = 0; i < ecs.EntityCount; i++)
            {
                if (!ecs.EntityActive[i]) continue;
                if ((ecs.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                if (liveRenderableEntities.Contains(i)) continue;

                ecs.EntityActive[i] = false;
                ecs.ComponentMask[i] = (byte)(ecs.ComponentMask[i] & ~ECSRegistry.MaskRenderable);
            }

            // Traverse lights
            foreach (var node in Roots)
            {
                UpdateNodeLightsRecursive(node, ecs);
            }
            
            foreach (var root in Roots)
            {
                root.ClearMovedFlag();
            }

            StructureDirty = false;
        }

        private void UpdateNodeLightsRecursive(GraphNode node, ECSRegistry ecs)
        {
            // Hierarchical: hidden / inactive nodes (and their entire subtree) contribute no lights.
            if (!GraphNode.IsEffectivelyVisible(node))
            {
                PurgeNodeLightsRecursive(node, ecs);
                return;
            }

            var light = node.GetComponent<GameLight3D>();
            if (light != null)
            {
                // Disabled / inactive lights must leave the ECS light mask so DX + VK ignore them.
                if (!light.IsEnabled || !light.IsActive)
                {
                    RemoveNodeLightFromEcs(light, ecs);
                }
                else
                {
                    bool needCreate = light.EntityID < 0
                        || light.EntityID >= ECSRegistry.MaxEntities
                        || !ecs.EntityActive[light.EntityID];

                    if (needCreate)
                    {
                        light.EntityID = ecs.CreateEntity();
                        ecs.AddTransform(light.EntityID, node.WorldMatrix);
                    }

                    if ((ecs.ComponentMask[light.EntityID] & ECSRegistry.MaskLight) == 0)
                        ecs.AddLight(light.EntityID, light.Color, light.Intensity, light.Range);

                    ecs.Lights[light.EntityID].Color = light.Color;
                    ecs.Lights[light.EntityID].Intensity = light.Intensity;
                    ecs.Lights[light.EntityID].Range = light.Range;
                    ecs.Lights[light.EntityID].Type = light.Type;
                    ecs.Lights[light.EntityID].CastShadows = light.CastShadows;
                    ecs.Lights[light.EntityID].ShadowMap = light.ShadowMap;
                    ecs.Lights[light.EntityID].EnableVolumetric = light.EnableVolumetric;
                    ecs.Lights[light.EntityID].HasSpecular = light.HasSpecular;
                    // Use the light node's world forward (not light.Direction → Owner?.Forward),
                    // so a missing Owner cannot fall back to -Z and leave decks unlit while walls catch the sun.
                    ecs.Lights[light.EntityID].Direction = node.Forward;
                    ecs.Lights[light.EntityID].InnerAngle = light.InnerAngle;
                    ecs.Lights[light.EntityID].OuterAngle = light.OuterAngle;
                    ecs.Lights[light.EntityID].ShadowResolution = light.ShadowResolution;
                    ecs.Lights[light.EntityID].SourceRadius = light.SourceRadius;

                    ref var ecsTransform = ref ecs.Transforms[light.EntityID];
                    if (needCreate || ecsTransform.WorldMatrix != node.WorldMatrix)
                    {
                        if (!needCreate)
                            ecsTransform.PrevMatrix = ecsTransform.WorldMatrix;
                        ecsTransform.WorldMatrix = node.WorldMatrix;
                        ecsTransform.IsDirty = true;
                    }
                    ecs.Lights[light.EntityID].Position = node.WorldPosition;
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
            {
                UpdateNodeLightsRecursive(child, ecs);
            }
        }

        private static void PurgeNodeLightsRecursive(GraphNode node, ECSRegistry ecs)
        {
            var light = node.GetComponent<GameLight3D>();
            if (light != null)
                RemoveNodeLightFromEcs(light, ecs);

            foreach (var child in node.Children.OfType<GraphNode>())
                PurgeNodeLightsRecursive(child, ecs);
        }

        private static void RemoveNodeLightFromEcs(GameLight3D light, ECSRegistry ecs)
        {
            if (light.EntityID >= 0
                && light.EntityID < ECSRegistry.MaxEntities
                && ecs.EntityActive[light.EntityID]
                && (ecs.ComponentMask[light.EntityID] & ECSRegistry.MaskLight) != 0)
            {
                ecs.RemoveLight(light.EntityID);
            }
        }
    }
}
