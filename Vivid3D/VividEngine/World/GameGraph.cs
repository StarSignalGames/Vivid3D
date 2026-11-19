using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Vivid3D.Draw;
using System.Diagnostics;
using Vivid3D.Graphs;
using Vivid3D.UI;
using Vivid3D.ECS;
using OpenTK.Mathematics;
using Vivid3D.Core;
using JoltPhysicsSharp;

namespace Vivid3D.World
{
    public enum PickingType
    {
        Standard,
        MultiThreaded,
        GPU
    }

        /// <summary>Controls optional pre-work before a ScenePickSystem cast (animation refresh, etc.).</summary>
        public readonly struct RayCastQuery
        {
            public RayCastQuery() { }

            public bool IncludeSkeletalMeshes { get; init; }
            /// <summary>
            /// When true (default), meshes on <see cref="GraphNode.IsStatic"/> nodes are included.
            /// When false, only non-static (dynamic) mesh nodes are tested.
            /// </summary>
            public bool IncludeStaticMeshes { get; init; } = true;
            /// <summary>When false, assumes <see cref="UpdateAnimationMatrices"/> already ran this simulation frame.</summary>
            public bool RefreshAnimation { get; init; }
            public bool RefreshSkeletalPickCache { get; init; }
            /// <summary>When true, refreshes WorldMatrix / AABB before casting.</summary>
            public bool RebuildAcceleration { get; init; }
            /// <summary>
            /// When true, always use Vulkan compute triangle pick (ignore
            /// <see cref="GlobalPhysics.PickBackend"/>). Editor selection needs
            /// per-tri mesh hits; many Jolt bodies are box/capsule/convex only.
            /// </summary>
            public bool ForceVulkanMeshPick { get; init; }

            public static RayCastQuery Default => new()
            {
                IncludeSkeletalMeshes = true,
                IncludeStaticMeshes = true,
                RefreshAnimation = true,
                RefreshSkeletalPickCache = true,
                RebuildAcceleration = true
            };

            /// <summary>Editor selection / mouse pick (always Vulkan mesh tris).</summary>
            public static RayCastQuery EditorPick => new()
            {
                IncludeSkeletalMeshes = true,
                IncludeStaticMeshes = true,
                // Bind-pose BVH is useless for Tripo/Assimp skins (verts crumpled at origin).
                // Refresh bone matrices; CPU posed pick on click (no per-frame GPU readback).
                RefreshAnimation = true,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = true,
                ForceVulkanMeshPick = true
            };

            /// <summary>Follow-up probes for one editor framing solve (always Vulkan mesh tris).</summary>
            public static RayCastQuery EditorFrameProbe => new()
            {
                IncludeSkeletalMeshes = true,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = false,
                ForceVulkanMeshPick = true
            };

            /// <summary>Viewport axis-guide rays during gizmo drag (always Vulkan mesh tris).</summary>
            public static RayCastQuery EditorOverlayGpu => new()
            {
                IncludeSkeletalMeshes = false,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = false,
                ForceVulkanMeshPick = true
            };

            /// <summary>Gameplay overlay probes (respects PickBackend).</summary>
            public static RayCastQuery EditorOverlayProbe => new()
            {
                IncludeSkeletalMeshes = false,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = false
            };

            /// <summary>
            /// Nav mesh bake probes — always Vulkan mesh tris (editor has no Jolt bodies).
            /// </summary>
            public static RayCastQuery NavBake => new()
            {
                IncludeSkeletalMeshes = false,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = true,
                ForceVulkanMeshPick = true
            };

            /// <summary>
            /// Gameplay probes (grounding, camera collision, LOS) against static+dynamic scene meshes.
            /// </summary>
            public static RayCastQuery GameplayStatic => new()
            {
                IncludeSkeletalMeshes = false,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = false
            };

            /// <summary>
            /// Center-screen interaction aim. Includes static physics meshes so walls / crate
            /// tri-meshes occlude items behind them (<see cref="NodeInteractionSystem"/> treats
            /// non-interactable hits as blockers). Static interactables
            /// (<see cref="GraphNode.IsAimHoverTarget"/>) remain valid targets.
            /// Needs a physics body (Physics Type). Cube Interaction Collision also has a
            /// cheap AABB assist in <see cref="NodeInteractionSystem"/>.
            /// </summary>
            public static RayCastQuery InteractionAim => new()
            {
                IncludeSkeletalMeshes = false,
                IncludeStaticMeshes = true,
                RefreshAnimation = false,
                RefreshSkeletalPickCache = false,
                RebuildAcceleration = false
            };
    }

    public class RayCastHit
    {
        public bool Hit { get; set; }
        public float Distance { get; set; } = float.MaxValue;
        /// <summary>0â€“1 along the cast segment when <see cref="Hit"/>; otherwise 0.</summary>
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
        /// <summary>Held Carryable â€” hits world statics only (not the player capsule).</summary>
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

    public partial class GameGraph : IDisposable
    {
        private static int _shadowPoseSerial;
        private static int _shadowDynamicPoseSerial;
        private static int _shadowStaticPoseSerial;

        /// <summary>
        /// Bumped when any shadow caster pose is committed (static or dynamic).
        /// Prefer <see cref="ShadowDynamicPoseSerial"/> / <see cref="ShadowStaticPoseSerial"/>
        /// when the update policy differs by <see cref="MovementType"/>.
        /// </summary>
        public static uint ShadowPoseSerial => (uint)System.Threading.Volatile.Read(ref _shadowPoseSerial);

        /// <summary>
        /// Bumped only for <see cref="MovementType.Dynamic"/> caster pose / create.
        /// Directional clipmaps refresh dynamics from this without touching static pages.
        /// </summary>
        public static uint ShadowDynamicPoseSerial => (uint)System.Threading.Volatile.Read(ref _shadowDynamicPoseSerial);

        /// <summary>
        /// Bumped for <see cref="MovementType.Static"/> caster pose / create.
        /// Clipmaps refresh that caster's pages. Geometry add/remove/mesh still
        /// goes through the shadow geometry epoch.
        /// </summary>
        public static uint ShadowStaticPoseSerial => (uint)System.Threading.Volatile.Read(ref _shadowStaticPoseSerial);

        internal static void NotifyShadowPoseChanged() => NotifyShadowPoseChanged(MovementType.Dynamic);

        internal static void NotifyShadowPoseChanged(MovementType movement)
        {
            // Bake refresh can fan out across workers — keep serials monotonic.
            System.Threading.Interlocked.Increment(ref _shadowPoseSerial);
            if (movement == MovementType.Dynamic)
                System.Threading.Interlocked.Increment(ref _shadowDynamicPoseSerial);
            else
                System.Threading.Interlocked.Increment(ref _shadowStaticPoseSerial);
        }

        public GameGraph()
        {
            _updateRootAt = UpdateRootAt;
            _refreshMovedRootAt = RefreshMovedRootAt;
            _tickInteractionsAt = TickInteractionsAt;
            _tickLogicsAt = TickLogicsAt;
            _refreshInteractionMovedAt = RefreshInteractionMovedAt;
            _refreshAnimRootAt = RefreshAnimRootAt;
            _refreshFrustumRootAt = RefreshFrustumRootAt;
            _clearMovedAt = ClearMovedAt;
            _bakeRefreshAt = BakeRefreshAt;
            _updateBonesAt = UpdateBonesAt;
        }

        public PhysicsSystem? PhysicsSystem { get; private set; }
        public BodyInterface BodyInterface { get; private set; }

        /// <summary>
        /// When false during play, Jolt is not stepped (bodies freeze). Backed by
        /// <see cref="GlobalPhysics.SimulationEnabled"/> (Tools → Physics).
        /// </summary>
        public bool PhysicsSimulationEnabled
        {
            get => GlobalPhysics.Current.SimulationEnabled;
            set => GlobalPhysics.Current.SimulationEnabled = value;
        }

        /// <summary>Bodies currently registered with the play-mode physics world.</summary>
        public int PhysicsBodyCount => _bodyToNode.Count;

        /// <summary>Resolves a Jolt body to its owning scene node (for ScenePick Jolt backend).</summary>
        public bool TryGetNodeFromBody(BodyID bodyId, out GraphNode node)
            => _bodyToNode.TryGetValue(bodyId, out node!);

        /// <summary>Last frame's Jolt <see cref="PhysicsSystem.Update"/> cost in milliseconds (0 when skipped).</summary>
        public float LastPhysicsStepMs { get; private set; }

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

            // If normal sign is ambiguous but this is a real overlap, fall back to |Î”v|.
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

            // Floor contact for FPS grounding â€” runs on added and persisted contacts so we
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
            // player â†’ upward force on the capsule.
            const float minUp = 0.45f;
            if (node1 is FPSController fps1 && Vector3.Dot(-normalFrom1To2, Vector3.UnitY) > minUp)
                fps1.NotifyPhysicsGrounded();
            if (node2 is FPSController fps2 && Vector3.Dot(normalFrom1To2, Vector3.UnitY) > minUp)
                fps2.NotifyPhysicsGrounded();
        }

        private static Vector3 OrientContactNormal(
            System.Numerics.Vector3 on1,
            System.Numerics.Vector3 on2,
            System.Numerics.Vector3 fallback)
        {
            float dx = on2.X - on1.X;
            float dy = on2.Y - on1.Y;
            float dz = on2.Z - on1.Z;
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
            static bool ContainsExpanded(Vivid3D.Core.BoundingBox bounds, Vector3 point, float pad) =>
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
        /// <summary>Increments each Play() from Stopped (not resume from Pause).</summary>
        public int PlaySession { get; private set; }
        private List<EditorGraph> _logicGraphs = new List<EditorGraph>();
        private LogicContext _logicContext = new LogicContext();

        public List<GraphNode> Roots { get; } = new List<GraphNode>();
        public List<GraphNode> GizmoRoots { get; } = new List<GraphNode>();
        public bool IsDirty { get; set; } = true;

        private bool _structureDirty = true;
        /// <summary>True when entity/component hierarchy needs an ECS rebake.</summary>
        public bool StructureDirty
        {
            get => _structureDirty;
            set
            {
                if (value)
                {
                    StructureVersion++;
                    // Roots.Add / Roots.Clear + AddRoot skip AddChild, so the light registry would otherwise
                    // keep pointing at the previous load's GameLight3D instances (e.g. after Play→Stop restore).
                    BumpLightStructure();
                    // Reparent / add-remove / visibility structure — drop cached IsEffectivelyVisible.
                    InvalidateEffectiveVisibilityCache();
                }
                _structureDirty = value;
            }
        }

        /// <summary>
        /// Increments whenever <see cref="StructureDirty"/> is set true (add/remove/reparent).
        /// Editor scene graph can skip full-tree hashing when this is unchanged.
        /// </summary>
        public int StructureVersion { get; private set; }

        /// <summary>
        /// Bump display structure version without forcing an ECS rebake
        /// (e.g. Scene Graph folder create/rename).
        /// </summary>
        public void BumpStructureVersion() => StructureVersion++;

        /// <summary>
        /// Scene Graph folder headers that are collapsed in the editor (by <see cref="GraphNode.FolderName"/>).
        /// </summary>
        public List<string> CollapsedFolders { get; set; } = new List<string>();

        /// <summary>
        /// Named Scene Graph folders (including empty ones). Members are still keyed by
        /// <see cref="GraphNode.FolderName"/>; this list preserves folders with no members yet.
        /// </summary>
        public List<string> SceneFolders { get; set; } = new List<string>();

        /// <summary>
        /// Nested layer parents: child layer key → parent layer key.
        /// Missing / empty parent means the layer is top-level in the Scene Graph.
        /// Keys match <see cref="SceneFolders"/> / <see cref="GraphNode.FolderName"/> (case-insensitive).
        /// </summary>
        public Dictionary<string, string> SceneFolderParents { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Per-layer render enable (Scene Graph eye). Missing key = true.
        /// Effective state ANDs this with every ancestor layer (off wins).
        /// </summary>
        public Dictionary<string, bool> SceneFolderVisible { get; set; } =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Per-layer physics enable. Missing key = true. Off wins up the nest chain.
        /// </summary>
        public Dictionary<string, bool> SceneFolderPhysicsEnabled { get; set; } =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Per-layer update enable. Missing key = true. Off wins up the nest chain.
        /// </summary>
        public Dictionary<string, bool> SceneFolderUpdateEnabled { get; set; } =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private static string NormalizeLayerKey(string? folder)
            => string.IsNullOrWhiteSpace(folder) ? "" : folder.Trim();

        private static bool GetLayerFlag(Dictionary<string, bool>? map, string key, bool defaultValue = true)
        {
            if (map == null || string.IsNullOrEmpty(key))
                return defaultValue;
            return map.TryGetValue(key, out bool value) ? value : defaultValue;
        }

        private static void SetLayerFlag(Dictionary<string, bool> map, string key, bool value)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (value)
                map.Remove(key); // absent = true
            else
                map[key] = false;
        }

        public bool GetFolderVisible(string? folderKey)
            => GetLayerFlag(SceneFolderVisible, NormalizeLayerKey(folderKey));

        public bool GetFolderPhysicsEnabled(string? folderKey)
            => GetLayerFlag(SceneFolderPhysicsEnabled, NormalizeLayerKey(folderKey));

        public bool GetFolderUpdateEnabled(string? folderKey)
            => GetLayerFlag(SceneFolderUpdateEnabled, NormalizeLayerKey(folderKey));

        public void SetFolderVisible(string? folderKey, bool value)
        {
            SetLayerFlag(SceneFolderVisible ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                NormalizeLayerKey(folderKey), value);
            InvalidateLayerEffectiveCache();
        }

        public void SetFolderPhysicsEnabled(string? folderKey, bool value)
        {
            SetLayerFlag(SceneFolderPhysicsEnabled ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                NormalizeLayerKey(folderKey), value);
            InvalidateLayerEffectiveCache();
        }

        public void SetFolderUpdateEnabled(string? folderKey, bool value)
        {
            SetLayerFlag(SceneFolderUpdateEnabled ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                NormalizeLayerKey(folderKey), value);
            InvalidateLayerEffectiveCache();
        }

        /// <summary>Call after mutating <see cref="SceneFolderParents"/> or replacing layer flag maps.</summary>
        public void InvalidateLayerEffectiveCache()
        {
            _layerEffSerial++;
            InvalidateEffectiveVisibilityCache();
        }

        /// <summary>
        /// Bumped when node active/visible/reparent/layer flags change.
        /// <see cref="GraphNode.IsEffectivelyVisible"/> caches against this serial.
        /// </summary>
        public int EffectiveVisibilitySerial { get; private set; }

        public void InvalidateEffectiveVisibilityCache() => EffectiveVisibilitySerial++;

        private int _layerEffSerial;
        private int _layerEffBuilt = -1;
        private Dictionary<string, LayerEffectiveFlags>? _layerEffCache;
        private readonly HashSet<string> _layerWalkSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _layerEffKeyScratch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private struct LayerEffectiveFlags
        {
            public bool Vis;
            public bool Phys;
            public bool Upd;
        }

        /// <summary>
        /// Walks <paramref name="folderKey"/> and every parent layer; returns false if any is off.
        /// Results are cached until layer flags / parents change.
        /// </summary>
        public bool IsFolderEffectivelyVisible(string? folderKey)
            => GetCachedLayerEffective(folderKey).Vis;

        public bool IsFolderEffectivelyPhysicsEnabled(string? folderKey)
            => GetCachedLayerEffective(folderKey).Phys;

        public bool IsFolderEffectivelyUpdateEnabled(string? folderKey)
            => GetCachedLayerEffective(folderKey).Upd;

        private LayerEffectiveFlags GetCachedLayerEffective(string? folderKey)
        {
            string key = NormalizeLayerKey(folderKey);
            if (string.IsNullOrEmpty(key))
                return new LayerEffectiveFlags { Vis = true, Phys = true, Upd = true };

            EnsureLayerEffectiveCache();
            if (_layerEffCache!.TryGetValue(key, out var cached))
                return cached;

            // Unregistered folder name: compute once and remember.
            var computed = new LayerEffectiveFlags
            {
                Vis = WalkLayerFlagEffective(key, SceneFolderVisible),
                Phys = WalkLayerFlagEffective(key, SceneFolderPhysicsEnabled),
                Upd = WalkLayerFlagEffective(key, SceneFolderUpdateEnabled)
            };
            _layerEffCache[key] = computed;
            return computed;
        }

        private void EnsureLayerEffectiveCache()
        {
            if (_layerEffCache != null && _layerEffBuilt == _layerEffSerial)
                return;

            _layerEffBuilt = _layerEffSerial;
            _layerEffCache ??= new Dictionary<string, LayerEffectiveFlags>(StringComparer.OrdinalIgnoreCase);
            _layerEffCache.Clear();

            _layerEffKeyScratch.Clear();
            void AddKey(string? raw)
            {
                string k = NormalizeLayerKey(raw);
                if (!string.IsNullOrEmpty(k))
                    _layerEffKeyScratch.Add(k);
            }

            if (SceneFolders != null)
            {
                for (int i = 0; i < SceneFolders.Count; i++)
                    AddKey(SceneFolders[i]);
            }
            if (SceneFolderParents != null)
            {
                foreach (var kv in SceneFolderParents)
                {
                    AddKey(kv.Key);
                    AddKey(kv.Value);
                }
            }
            if (SceneFolderVisible != null)
            {
                foreach (var kv in SceneFolderVisible)
                    AddKey(kv.Key);
            }
            if (SceneFolderPhysicsEnabled != null)
            {
                foreach (var kv in SceneFolderPhysicsEnabled)
                    AddKey(kv.Key);
            }
            if (SceneFolderUpdateEnabled != null)
            {
                foreach (var kv in SceneFolderUpdateEnabled)
                    AddKey(kv.Key);
            }

            foreach (var key in _layerEffKeyScratch)
            {
                _layerEffCache[key] = new LayerEffectiveFlags
                {
                    Vis = WalkLayerFlagEffective(key, SceneFolderVisible),
                    Phys = WalkLayerFlagEffective(key, SceneFolderPhysicsEnabled),
                    Upd = WalkLayerFlagEffective(key, SceneFolderUpdateEnabled)
                };
            }
        }

        private bool WalkLayerFlagEffective(string folderKey, Dictionary<string, bool>? map)
        {
            string cur = folderKey;
            _layerWalkSeen.Clear();
            while (!string.IsNullOrEmpty(cur) && _layerWalkSeen.Add(cur))
            {
                if (!GetLayerFlag(map, cur))
                    return false;

                if (SceneFolderParents == null
                    || !SceneFolderParents.TryGetValue(cur, out var parentRaw))
                    break;
                cur = NormalizeLayerKey(parentRaw);
            }
            return true;
        }

        /// <summary>Layer chain for a node: its <see cref="GraphNode.FolderName"/> and ancestors.</summary>
        public bool IsNodeLayerVisible(GraphNode? node)
        {
            if (node == null) return true;
            string key = NormalizeLayerKey(node.FolderName);
            return string.IsNullOrEmpty(key) || IsFolderEffectivelyVisible(key);
        }

        public bool IsNodeLayerPhysicsEnabled(GraphNode? node)
        {
            if (node == null) return true;
            string key = NormalizeLayerKey(node.FolderName);
            return string.IsNullOrEmpty(key) || IsFolderEffectivelyPhysicsEnabled(key);
        }

        public bool IsNodeLayerUpdateEnabled(GraphNode? node)
        {
            if (node == null) return true;
            string key = NormalizeLayerKey(node.FolderName);
            return string.IsNullOrEmpty(key) || IsFolderEffectivelyUpdateEnabled(key);
        }

        /// <summary>Child layer keys that list <paramref name="parentKey"/> as parent.</summary>
        public List<string> GetChildFolderKeys(string? parentKey)
        {
            var result = new List<string>();
            string parent = NormalizeLayerKey(parentKey);
            if (string.IsNullOrEmpty(parent) || SceneFolderParents == null)
                return result;
            foreach (var kv in SceneFolderParents)
            {
                if (string.Equals(NormalizeLayerKey(kv.Value), parent, StringComparison.OrdinalIgnoreCase))
                {
                    string child = NormalizeLayerKey(kv.Key);
                    if (!string.IsNullOrEmpty(child))
                        result.Add(child);
                }
            }
            return result;
        }

        /// <summary>Display name shown on loading screens (Tools â†’ Scene Settings).</summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Name")]
        [System.ComponentModel.Description("Name shown while the scene loads in-game.")]
        public string? SceneName { get; set; }

        /// <summary>Project-relative .scene this graph was loaded from. A save reload uses it to find the nav sidecar.</summary>
        [System.ComponentModel.Browsable(false)]
        public string? SourceScenePath { get; set; }

        // Do NOT key this on StructureVersion — Flux/LOD bumps that every frame on NYBridge.
        Dictionary<string, GraphNode>? _stableIdIndex;

        /// <summary>O(1) StableId lookup. Built once per graph load; call <see cref="InvalidateStableIdIndex"/> after structural edits if needed.</summary>
        public bool TryFindByStableId(string? stableId, out GraphNode? node)
        {
            node = null;
            if (string.IsNullOrWhiteSpace(stableId))
                return false;
            EnsureStableIdIndex();
            if (_stableIdIndex != null
                && (_stableIdIndex.TryGetValue(stableId, out var hit)
                    || TryFindStableIdIgnoreCase(stableId, out hit)))
            {
                node = hit;
                return true;
            }
            return false;
        }

        public void InvalidateStableIdIndex() => _stableIdIndex = null;

        bool TryFindStableIdIgnoreCase(string stableId, out GraphNode hit)
        {
            hit = null!;
            if (_stableIdIndex == null)
                return false;
            foreach (var kv in _stableIdIndex)
            {
                if (string.Equals(kv.Key, stableId, StringComparison.OrdinalIgnoreCase))
                {
                    hit = kv.Value;
                    return true;
                }
            }
            return false;
        }

        void EnsureStableIdIndex()
        {
            if (_stableIdIndex != null)
                return;
            _stableIdIndex = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
            foreach (var root in Roots)
                IndexStableIdsRecursive(root, _stableIdIndex);
        }

        static void IndexStableIdsRecursive(GraphNode node, Dictionary<string, GraphNode> map)
        {
            if (!string.IsNullOrEmpty(node.StableId))
                map[node.StableId] = node;
            for (int i = 0; i < node.Children.Count; i++)
            {
                if (node.Children[i] is GraphNode child)
                    IndexStableIdsRecursive(child, map);
            }
        }

        /// <summary>Project-relative .navigation last applied to this graph.</summary>
        [System.ComponentModel.Browsable(false)]
        public string? NavigationPath { get; set; }

        /// <summary>Optional loading-screen image (Tools â†’ Scene Settings). Drag a texture from the Content Browser.</summary>
        [ShowInEditor]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Image")]
        [System.ComponentModel.Description("Texture shown on loading screens (custom .ui control named SceneImage).")]
        public Vivid3D.Draw.Tex2D? SceneImage { get; set; }

        /// <summary>Scenario / blurb shown on loading screens (Tools â†’ Scene Settings).</summary>
        [ShowInEditor]
        [MultilineText(5)]
        [System.ComponentModel.Category("Scene")]
        [System.ComponentModel.DisplayName("Scene Scenario")]
        [System.ComponentModel.Description("Multi-line text applied to ISmartText named SceneScenario on the loading UI.")]
        public string? SceneScenario { get; set; }

        /// <summary>Optional HudBase script class name for this scene (see Tools â†’ Scene Settings).</summary>
        [ShowInEditor]
        [ClassReference(typeof(HudBase))]
        [System.ComponentModel.Category("HUD")]
        public string? SceneHud { get; set; }

        /// <summary>
        /// Designer <c>.ui</c> used for dialogue. Required widget names:
        /// ConversationText, Reply1â€“Reply3, SpeakerImage (optional).
        /// </summary>
        [ShowInEditor]
        [System.ComponentModel.Category("HUD")]
        [System.ComponentModel.Description("Conversation .ui overlay (ConversationText, Reply1-3, SpeakerImage). Added to the HUD when a conversation starts.")]
        public string? ConversationUI { get; set; }

        /// <summary>In-game UI theme (HUD / conversations). Edit via Tools â†’ GUI Settings.</summary>
        [System.ComponentModel.Browsable(false)]
        public Vivid3D.UI.ThemeKind GuiTheme { get; set; } = Vivid3D.UI.ThemeKind.Dark;

        /// <summary>In-game UI font (.ttf). Edit via Tools â†’ GUI Settings.</summary>
        [System.ComponentModel.Browsable(false)]
        public string? GuiFontPath { get; set; }

        private string? _startEvent;

        /// <summary>Optional .event asset fired when play begins (see Tools â†’ Scene Settings).</summary>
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

        /// <summary>
        /// Clears Tools → Scene Settings and related scene-level metadata so a New Scene
        /// does not inherit StartEvent / HUD / load UI / folders from the previous graph.
        /// </summary>
        public void ResetSceneSettings()
        {
            SceneName = null;
            SceneImage = null;
            SceneScenario = null;
            SceneHud = null;
            ConversationUI = null;
            StartEvent = null;
            GuiTheme = Vivid3D.UI.ThemeKind.Dark;
            GuiFontPath = null;
            SourceScenePath = null;
            NavigationPath = null;
            CollapsedFolders?.Clear();
            SceneFolders?.Clear();
            SceneFolderParents?.Clear();
            SceneFolderVisible?.Clear();
            SceneFolderPhysicsEnabled?.Clear();
            SceneFolderUpdateEnabled?.Clear();
            InvalidateLayerEffectiveCache();
            BumpStructureVersion();
        }

        /// <summary>Transient runners spawned during play (e.g. EventRunner). Cleared on Stop.</summary>
        public List<GameObject> GameTimeObjects { get; } = new List<GameObject>();
        
        // Flat render lists for optimized traversal
        public List<NodeComponent> AllRenderables { get; } = new List<NodeComponent>();
        public List<NodeComponent> VisibleOpaque { get; } = new List<NodeComponent>();
        public List<NodeComponent> VisibleTransparent { get; } = new List<NodeComponent>();
        public List<WaterComponent> WaterList { get; } = new List<WaterComponent>();

        private PickingType _pickingMode = PickingType.GPU;
        public PickingType PickingMode 
        { 
            get => _pickingMode;
            set
            {
                _pickingMode = value;
                if (_pickingMode == PickingType.GPU)
                    EnsureScenePick().PreloadReady();
            }
        }
        private ScenePickSystem? _scenePick;
        /// <summary>Sole mesh raycast backend (Vulkan compute).</summary>
        public ScenePickSystem ScenePick => EnsureScenePick();
        private bool _animationMatricesFresh;
        private bool _animationMatricesInProgress;
        /// <summary>
        /// Guards <see cref="AllRenderables"/> clear/rebuild vs. concurrent foreach
        /// (e.g. particle scene-collision RayCastBatch rebuilding BVH on the render thread
        /// while UpdateAnimationMatrices refreshes AABBs on the main thread).
        /// </summary>
        private readonly object _allRenderablesLock = new object();
        private readonly List<NodeComponent> _renderablesSnapshot = new List<NodeComponent>(256);
        private readonly List<GraphNode> _rootsSnapshot = new List<GraphNode>(64);
        private float _frameDt;
        private readonly Action<int> _updateRootAt;
        private readonly Action<int> _refreshMovedRootAt;
        private readonly Action<int> _tickInteractionsAt;
        private readonly Action<int> _tickLogicsAt;
        private readonly Action<int> _refreshInteractionMovedAt;
        private readonly Action<int> _refreshAnimRootAt;
        private readonly Action<int> _refreshFrustumRootAt;
        private readonly Action<int> _clearMovedAt;
        private readonly Action<int> _bakeRefreshAt;
        private readonly Action<int> _updateBonesAt;
        private List<NodeComponent>? _bakeRenderables;
        private ECSRegistry? _bakeEcs;
        private bool _bakeStructureDirty;
        private List<NodeComponent>? _boneComps;
        private readonly List<(BodyID id1, BodyID id2, CollisionContact contact)> _pendingContactsScratch = new();
        private bool[] _liveRenderableFlagsScratch = Array.Empty<bool>();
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
                StructureDirty = true;
                _scenePick?.InvalidateStructure();
                _scenePick?.PreloadNode(node);
                node.SetGraphInternal(this);
                StructureDirty = true;
            }
        }

        public void AddLogicGraph(EditorGraph graph)
        {
            if (!_logicGraphs.Contains(graph))
            {
                _logicGraphs.Add(graph);
            }
        }

        public void Play(bool fireStartEvent = true, bool fireBeginPlayLogic = true)
        {
            if (State == GraphState.Playing)
            {
                return;
            }
            if (State == GraphState.Paused)
            {
                State = GraphState.Playing;
                return;
            }
            PlaySession++;
            foreach (GraphNode item in Roots.ToList())
            {
                item.SaveState();
            }
            State = GraphState.Playing;
            LastPhysicsStepMs = 0f;
            SceneGuiSettings.Apply(this);
            Register.Clear();
            GlobalEventHost.Clear();
            if (PhysicsSystem == null)
            {
                try
                {
                // Linux NuGet ships single-precision libjoltc.so only. Init(true) still
                // "succeeds" but GetRPosition returns corrupt Y/Z (FPS camera at origin).
                PhysicsJolt.InitFoundation();
                // 5 object layers: NonMoving, Moving, Player, Projectile, Carried.
                _bpLayerInterface = new BroadPhaseLayerInterfaceTable(5u, 2u);
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(0u), new BroadPhaseLayer(0));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(1u), new BroadPhaseLayer(1));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(2u), new BroadPhaseLayer(1));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(3u), new BroadPhaseLayer(1));
                _bpLayerInterface.MapObjectToBroadPhaseLayer(new ObjectLayer(4u), new BroadPhaseLayer(1));
                _objLayerPairFilter = new ObjectLayerPairFilterTable(5u);
                _objLayerPairFilter.EnableCollision(new ObjectLayer(0u), new ObjectLayer(1u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(1u), new ObjectLayer(0u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(1u), new ObjectLayer(1u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(0u), new ObjectLayer(2u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(2u), new ObjectLayer(0u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(1u), new ObjectLayer(2u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(2u), new ObjectLayer(1u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(2u), new ObjectLayer(2u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(3u), new ObjectLayer(0u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(3u), new ObjectLayer(1u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(3u), new ObjectLayer(2u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(4u), new ObjectLayer(0u));
                _objLayerPairFilter.EnableCollision(new ObjectLayer(0u), new ObjectLayer(4u));
                _objVsBpFilter = new ObjectVsBroadPhaseLayerFilterTable(_bpLayerInterface, 2u, _objLayerPairFilter, 5u);
                PhysicsSystemSettings physicsSystemSettings = new PhysicsSystemSettings();
                physicsSystemSettings.MaxBodies = 1024;
                physicsSystemSettings.NumBodyMutexes = 0;
                physicsSystemSettings.MaxBodyPairs = 1024;
                physicsSystemSettings.MaxContactConstraints = 1024;
                physicsSystemSettings.BroadPhaseLayerInterface = _bpLayerInterface;
                physicsSystemSettings.ObjectLayerPairFilter = _objLayerPairFilter;
                physicsSystemSettings.ObjectVsBroadPhaseLayerFilter = _objVsBpFilter;
                PhysicsSystemSettings settings = physicsSystemSettings;
                PhysicsSystem = new PhysicsSystem(settings);
                BodyInterface = PhysicsSystem.BodyInterface;
                PhysicsSystem.OnContactAdded += delegate(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings contactSettings)
                {
                    HandleContact(in body1, in body2, in manifold, isNewContact: true);
                };
                PhysicsSystem.OnContactPersisted += delegate(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings contactSettings)
                {
                    HandleContact(in body1, in body2, in manifold, isNewContact: false);
                };
                PhysicsSystem.OnContactRemoved += delegate(PhysicsSystem system, ref SubShapeIDPair subShapePair)
                {
                    HandleContactRemoved(in subShapePair);
                };
                _jobSystem = new JobSystemThreadPool();
            }
            catch
            {
                _jobSystem = new JobSystemThreadPool();
            }
        }
        foreach (GraphNode item2 in Roots.ToList())
        {
            item2.UpdateWorldTransform(Matrix4.Identity);
            InitializePhysicsRecursive(item2);
        }
        _logicContext.DeltaTime = 0.016f;
        _logicContext.Variables.Clear();
        foreach (EditorGraph logicGraph in _logicGraphs)
        {
            foreach (GraphVariable variable in logicGraph.Variables)
            {
                if (variable.DefaultValue != null)
                {
                    _logicContext.Variables[variable.Name] = variable.DefaultValue;
                }
            }
        }
        if (fireBeginPlayLogic)
        {
            foreach (EditorGraph logicGraph2 in _logicGraphs)
            {
                var beginNodes = logicGraph2.Nodes;
                for (int bi = 0; bi < beginNodes.Count; bi++)
                {
                    if (beginNodes[bi] is OnBeginPlayNode item3)
                        LogicNode.ExecuteStream(item3, _logicContext);
                }
            }
        }
        foreach (GraphNode root in Roots)
        {
            root.Play();
        }
        if (fireStartEvent)
            StartSceneEvent();
    }

    private void StartSceneEvent()
    {
        if (string.IsNullOrEmpty(StartEvent))
        {
            return;
        }
        try
        {
            EventRunner.Start(StartEvent, this);
        }
        catch (Exception ex)
        {
            Console.WriteLine("[GameGraph] Failed to start event " + StartEvent + ": " + ex.Message);
        }
    }

    private Mesh? GetFirstMesh(GraphNode node)
    {
        foreach (NodeComponent component in node.Components)
        {
            if (component is StaticMeshComponent { Mesh: not null } staticMeshComponent)
            {
                return staticMeshComponent.Mesh;
            }
            if (component is SkeletalMeshComponent { Mesh: not null } skeletalMeshComponent)
            {
                return skeletalMeshComponent.Mesh;
            }
        }
        foreach (GraphNode item in node.GraphChildren)
        {
            Mesh firstMesh = GetFirstMesh(item);
            if (firstMesh != null)
            {
                return firstMesh;
            }
        }
        return null;
    }

    private static int CountMeshVertices(GraphNode node)
    {
        if (!GraphNode.IsEffectivelyVisible(node))
        {
            return 0;
        }
        int num = 0;
        foreach (NodeComponent component in node.Components)
        {
            if (component.IsEnabled)
            {
                Mesh mesh;
                if (component is StaticMeshComponent staticMeshComponent)
                {
                    mesh = staticMeshComponent.Mesh;
                }
                else
                {
                    mesh = ((component is SkeletalMeshComponent skeletalMeshComponent) ? skeletalMeshComponent.Mesh : null);
                }
                if (mesh?.Vertices != null)
                {
                    num += mesh.Vertices.Length;
                }
            }
        }
        foreach (GraphNode item in node.GraphChildren)
        {
            num += CountMeshVertices(item);
        }
        return num;
    }

    private void CollectVerticesRecursive(GraphNode node, Matrix4 invRootTransformWithoutScale, List<System.Numerics.Vector3> points, int stride = 1)
    {
        if (!GraphNode.IsEffectivelyVisible(node))
        {
            return;
        }
        int num = Math.Max(1, stride);
        foreach (NodeComponent component in node.Components)
        {
            if (!component.IsEnabled)
            {
                continue;
            }
            Mesh mesh = null;
            if (component is StaticMeshComponent staticMeshComponent)
            {
                mesh = staticMeshComponent.Mesh;
            }
            else if (component is SkeletalMeshComponent skeletalMeshComponent)
            {
                mesh = skeletalMeshComponent.Mesh;
            }
            if (mesh != null && mesh.Vertices != null)
            {
                Matrix4 worldMatrix = node.WorldMatrix;
                Vertex[] vertices = mesh.Vertices;
                for (int i = 0; i < vertices.Length; i += num)
                {
                    OpenTK.Mathematics.Vector3 vector = OpenTK.Mathematics.Vector3.TransformPosition(OpenTK.Mathematics.Vector3.TransformPosition(vertices[i].Position, worldMatrix), invRootTransformWithoutScale);
                    points.Add(new System.Numerics.Vector3(vector.X, vector.Y, vector.Z));
                }
            }
        }
        foreach (GraphNode item in node.GraphChildren)
        {
            CollectVerticesRecursive(item, invRootTransformWithoutScale, points, num);
        }
    }

    private void CollectMeshShapeDataRecursive(GraphNode node, Matrix4 invRootTransformWithoutScale, List<System.Numerics.Vector3> vertices, List<IndexedTriangle> indices)
    {
        if (!GraphNode.IsEffectivelyVisible(node))
        {
            return;
        }
        foreach (NodeComponent component in node.Components)
        {
            if (!component.IsEnabled)
            {
                continue;
            }
            Mesh mesh = null;
            if (component is StaticMeshComponent staticMeshComponent)
            {
                mesh = staticMeshComponent.Mesh;
            }
            else if (component is SkeletalMeshComponent skeletalMeshComponent)
            {
                mesh = skeletalMeshComponent.Mesh;
            }
            if (mesh != null && mesh.Vertices != null && mesh.Indices != null)
            {
                Matrix4 worldMatrix = node.WorldMatrix;
                int count = vertices.Count;
                Vertex[] vertices2 = mesh.Vertices;
                for (int i = 0; i < vertices2.Length; i++)
                {
                    OpenTK.Mathematics.Vector3 vector = OpenTK.Mathematics.Vector3.TransformPosition(OpenTK.Mathematics.Vector3.TransformPosition(vertices2[i].Position, worldMatrix), invRootTransformWithoutScale);
                    vertices.Add(new System.Numerics.Vector3(vector.X, vector.Y, vector.Z));
                }
                for (int j = 0; j < mesh.Indices.Length; j += 3)
                {
                    indices.Add(new IndexedTriangle((uint)(count + mesh.Indices[j]), (uint)(count + mesh.Indices[j + 1]), (uint)(count + mesh.Indices[j + 2])));
                }
            }
        }
        foreach (GraphNode item in node.GraphChildren)
        {
            CollectMeshShapeDataRecursive(item, invRootTransformWithoutScale, vertices, indices);
        }
    }

    private static bool HasShapeError(object shapeResult)
    {
        PropertyInfo property = shapeResult.GetType().GetProperty("HasError");
        if (property != null)
        {
            return (bool)property.GetValue(shapeResult);
        }
        FieldInfo field = shapeResult.GetType().GetField("HasError");
        if (field != null)
        {
            return (bool)field.GetValue(shapeResult);
        }
        MethodInfo method = shapeResult.GetType().GetMethod("HasError");
        if (method != null)
        {
            return (bool)method.Invoke(shapeResult, null);
        }
        return false;
    }

    private static Mesh? GetDirectMesh(GraphNode node)
    {
        foreach (NodeComponent component in node.Components)
        {
            if (component is StaticMeshComponent { Mesh: not null } staticMeshComponent)
            {
                return staticMeshComponent.Mesh;
            }
            if (component is SkeletalMeshComponent { Mesh: not null } skeletalMeshComponent)
            {
                return skeletalMeshComponent.Mesh;
            }
        }
        return null;
    }

    private Shape? GetShapeForNode(GraphNode node)
    {
        if (node is CollisionBoxNode collisionBoxNode)
        {
            OpenTK.Mathematics.Vector3 worldHalfExtents = collisionBoxNode.GetWorldHalfExtents();
            Shape shape = new BoxShapeSettings(new System.Numerics.Vector3(worldHalfExtents.X, worldHalfExtents.Y, worldHalfExtents.Z)).Create();
            if (HasShapeError(shape))
            {
                return null;
            }
            return shape;
        }
        Mesh mesh = ((node.PhysicsType == PhysicsType.Cube || node.PhysicsType == PhysicsType.Sphere) ? (GetDirectMesh(node) ?? GetFirstMesh(node)) : GetFirstMesh(node));
        OpenTK.Mathematics.Vector3 vector = ((mesh != null) ? (mesh.LocalAABB.Max - mesh.LocalAABB.Min) : new OpenTK.Mathematics.Vector3(1f, 1f, 1f));
        OpenTK.Mathematics.Vector3 vector2 = node.WorldMatrix.ExtractScale();
        OpenTK.Mathematics.Vector3 vector3 = vector * 0.5f * vector2;
        if (vector3.X < 0.001f)
        {
            vector3.X = 0.5f;
        }
        if (vector3.Y < 0.001f)
        {
            vector3.Y = 0.5f;
        }
        if (vector3.Z < 0.001f)
        {
            vector3.Z = 0.5f;
        }
        if (node.PhysicsType == PhysicsType.Cube)
        {
            Shape shape2 = new BoxShapeSettings(new System.Numerics.Vector3(vector3.X, vector3.Y, vector3.Z)).Create();
            if (HasShapeError(shape2))
            {
                return null;
            }
            return shape2;
        }
        if (node.PhysicsType == PhysicsType.Sphere)
        {
            // An explicit radius (set by the game) wins over the mesh-derived one.
            float sphereRadius = node.PhysicsSphereRadius > 0f
                ? node.PhysicsSphereRadius
                : Math.Max(vector3.X, Math.Max(vector3.Y, vector3.Z));
            Shape shape3 = new SphereShapeSettings(sphereRadius).Create();
            if (HasShapeError(shape3))
            {
                return null;
            }
            return shape3;
        }
        if (node.PhysicsType == PhysicsType.Capsule)
        {
            float radius;
            float halfHeightOfCylinder;
            if (node is FPSController fPSController)
            {
                radius = MathF.Max(0.05f, fPSController.CapsuleRadius * MathF.Max(vector2.X, vector2.Z));
                halfHeightOfCylinder = MathF.Max(0.1f, fPSController.CapsuleCylinderHeight * 0.5f * vector2.Y);
            }
            else
            {
                radius = MathF.Max(0.05f, node.CapsuleRadius * MathF.Max(vector2.X, vector2.Z));
                halfHeightOfCylinder = MathF.Max(0.1f, node.CapsuleCylinderHeight * 0.5f * vector2.Y);
            }
            Shape shape4 = new CapsuleShapeSettings(halfHeightOfCylinder, radius).Create();
            if (HasShapeError(shape4))
            {
                return null;
            }
            return shape4;
        }
        if (node.PhysicsType == PhysicsType.Convex)
        {
            List<System.Numerics.Vector3> list = new List<System.Numerics.Vector3>();
            OpenTK.Mathematics.Vector3 worldPosition = node.WorldPosition;
            Matrix4 invRootTransformWithoutScale = Matrix4.Invert(Matrix4.CreateFromQuaternion(node.WorldMatrix.ExtractRotation()) * Matrix4.CreateTranslation(worldPosition));
            int num = CountMeshVertices(node);
            int stride = Math.Max(1, num / 256);
            CollectVerticesRecursive(node, invRootTransformWithoutScale, list, stride);
            if (list.Count < 4)
            {
                list.Clear();
                list.Add(new System.Numerics.Vector3(-0.5f, -0.5f, -0.5f));
                list.Add(new System.Numerics.Vector3(0.5f, -0.5f, -0.5f));
                list.Add(new System.Numerics.Vector3(-0.5f, 0.5f, -0.5f));
                list.Add(new System.Numerics.Vector3(0.5f, 0.5f, -0.5f));
                list.Add(new System.Numerics.Vector3(0f, 0f, 0.5f));
            }
            Shape shape5 = new ConvexHullShapeSettings(list.ToArray()).Create();
            if (HasShapeError(shape5))
            {
                return null;
            }
            return shape5;
        }
        if (node.PhysicsType == PhysicsType.Vehicle)
        {
            return CreateVehicleChassisShape(node);
        }
        if (node.PhysicsType == PhysicsType.Terrain)
        {
            return CreateTerrainHeightFieldShape(node);
        }
        List<System.Numerics.Vector3> list2 = new List<System.Numerics.Vector3>();
        List<IndexedTriangle> list3 = new List<IndexedTriangle>();
        OpenTK.Mathematics.Vector3 worldPosition2 = node.WorldPosition;
        Matrix4 invRootTransformWithoutScale2 = Matrix4.Invert(Matrix4.CreateFromQuaternion(node.WorldMatrix.ExtractRotation()) * Matrix4.CreateTranslation(worldPosition2));
        CollectMeshShapeDataRecursive(node, invRootTransformWithoutScale2, list2, list3);
        if (list2.Count < 3)
        {
            list2.Clear();
            list3.Clear();
            list2.Add(new System.Numerics.Vector3(0f, 0f, 0f));
            list2.Add(new System.Numerics.Vector3(1f, 0f, 0f));
            list2.Add(new System.Numerics.Vector3(0f, 1f, 0f));
            list3.Add(new IndexedTriangle(0, 1, 2));
        }
        Shape shape6 = new MeshShapeSettings(list2.ToArray(), list3.ToArray()).Create();
        if (HasShapeError(shape6))
        {
            return null;
        }
        return shape6;
    }

    private Shape? CreateTerrainHeightFieldShape(GraphNode node)
    {
        if (!(node is TerrainData terrainData))
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[Physics] PhysicsType.Terrain requires a TerrainData node ('" + node.Name + "').");
            return null;
        }
        if (terrainData.HeightmapWidth < 2 || terrainData.HeightmapHeight < 2)
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[Physics] Terrain '" + node.Name + "' heightmap is too small for a height field.");
            return null;
        }
        float[] array = terrainData.CreatePhysicsHeightField(out var sampleCount, out var localOffset, out var localScale);
        OpenTK.Mathematics.Vector3 vector = node.WorldMatrix.ExtractScale();
        System.Numerics.Vector3 offset = new System.Numerics.Vector3(localOffset.X * vector.X, localOffset.Y * vector.Y, localOffset.Z * vector.Z);
        System.Numerics.Vector3 scale = new System.Numerics.Vector3(localScale.X * vector.X, localScale.Y * vector.Y, localScale.Z * vector.Z);
        try
        {
            Shape shape = new HeightFieldShapeSettings(array, in offset, in scale, (uint)sampleCount).Create();
            if (HasShapeError(shape))
            {
                Console.WriteLine("[Physics] HeightFieldShape create reported an error for '" + node.Name + "'.");
                return null;
            }
            return shape;
        }
        catch (Exception ex)
        {
            Console.WriteLine("[Physics] HeightFieldShape failed for '" + node.Name + "': " + ex.Message);
            return null;
        }
    }

    private void InitializePhysicsRecursive(GraphNode node)
    {
        TryCreatePhysicsBody(node);
        foreach (GraphNode item in node.GraphChildren)
        {
            InitializePhysicsRecursive(item);
        }
    }

    public bool TryEnsurePhysicsBody(GraphNode node)
    {
        if (State != GraphState.Playing || BodyInterface.IsNull)
        {
            return false;
        }
        return TryCreatePhysicsBody(node);
    }

    public void SyncPhysicsBodyTransform(GraphNode node)
    {
        TeleportPhysicsBody(node, System.Numerics.Vector3.Zero, setVelocity: false);
    }

    public void TeleportPhysicsBody(GraphNode node, OpenTK.Mathematics.Vector3 linearVelocity)
    {
        System.Numerics.Vector3 linearVelocity2 = new System.Numerics.Vector3(linearVelocity.X, linearVelocity.Y, linearVelocity.Z);
        TeleportPhysicsBody(node, linearVelocity2, setVelocity: true);
    }

    private void TeleportPhysicsBody(GraphNode node, System.Numerics.Vector3 linearVelocity, bool setVelocity)
    {
        if (!node.PhysicsBodyID.HasValue || BodyInterface.IsNull)
        {
            return;
        }
        try
        {
            BodyID bodyID = node.PhysicsBodyID.Value;
            OpenTK.Mathematics.Quaternion quaternion = node.WorldMatrix.ExtractRotation();
            System.Numerics.Quaternion rotation = new System.Numerics.Quaternion(quaternion.X, quaternion.Y, quaternion.Z, quaternion.W);
            PhysicsJolt.SetBodyPose(
                BodyInterface,
                bodyID,
                node.WorldPosition,
                rotation,
                linearVelocity,
                setVelocity);
        }
        catch
        {
        }
    }

    private bool TryCreatePhysicsBody(GraphNode node)
    {
        if (!node.IsActive || !GraphNode.IsEffectivelyPhysicsEnabled(node) || node.PhysicsType == PhysicsType.None || BodyInterface.IsNull)
        {
            return false;
        }
        if (node.PhysicsBodyID.HasValue)
        {
            return true;
        }
        MotionType motionType = ((node.PhysicsType != PhysicsType.TriMesh && node.PhysicsType != PhysicsType.Terrain && !node.IsStatic) ? MotionType.Dynamic : MotionType.Static);
        ObjectLayer objectLayer = Layers.Create((ushort)((motionType != MotionType.Static) ? node.CollisionLayer : 0));
        Shape shapeForNode = GetShapeForNode(node);
        if (shapeForNode == null)
        {
            return false;
        }
        OpenTK.Mathematics.Quaternion quaternion = node.WorldMatrix.ExtractRotation();
        OpenTK.Mathematics.Vector3 bodyPosition = node.WorldPosition;
        if (node.PhysicsBodyWorldY.HasValue)
            bodyPosition.Y = node.PhysicsBodyWorldY.Value;   // e.g. a planet's sphere centred on the play plane
        BodyCreationSettings bodyCreationSettings = PhysicsJolt.CreateBodySettings(
            shapeForNode,
            bodyPosition,
            new System.Numerics.Quaternion(quaternion.X, quaternion.Y, quaternion.Z, quaternion.W),
            motionType,
            objectLayer);
        bodyCreationSettings.Friction = node.Friction;
        bodyCreationSettings.Restitution = node.Restitution;
        float num = node.Mass;
        if (num <= 0f && node.PhysicsType == PhysicsType.Vehicle)
            num = DefaultVehicleMass;
        if (num <= 0f && node is FPSController)
        {
            num = 80f;
        }
        if (motionType == MotionType.Dynamic && num > 0f)
        {
            bodyCreationSettings.OverrideMassProperties = OverrideMassProperties.CalculateInertia;
            bodyCreationSettings.MassPropertiesOverride = new MassProperties
            {
                Mass = num
            };
        }
        if (node is FPSController || node.FreezePhysicsRotation)
        {
            bodyCreationSettings.Friction = 0.8f;
            bodyCreationSettings.Restitution = 0.1f;
            bodyCreationSettings.LinearDamping = 0.05f;
            bodyCreationSettings.MaxLinearVelocity = 50f;
        }
        if (node.FreezePhysicsRotation && motionType == MotionType.Dynamic)
        {
            bodyCreationSettings.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationY | AllowedDOFs.TranslationZ;
        }
        if (motionType == MotionType.Dynamic)
        {
            // Per-node tuning (e.g. a spaceship: no gravity, no drag, locked to the XZ plane).
            bodyCreationSettings.GravityFactor = node.PhysicsGravityScale;
            if (node.PhysicsLinearDamping >= 0f)
                bodyCreationSettings.LinearDamping = node.PhysicsLinearDamping;
            if (node.PhysicsAngularDamping >= 0f)
                bodyCreationSettings.AngularDamping = node.PhysicsAngularDamping;
            if (node.PhysicsPlanarXZ)
                bodyCreationSettings.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationZ | AllowedDOFs.RotationY;
        }
        Body body = BodyInterface.CreateBody(bodyCreationSettings);
        BodyInterface.AddBody(body.ID, Activation.Activate);
        node.PhysicsBodyID = body.ID;
        _bodyToNode[body.ID] = node;
        if (node.PhysicsType == PhysicsType.Vehicle)
            TryCreateVehicle(node, body);
        return true;
    }

    /// <summary>
    /// Drop <paramref name="node"/>'s Jolt body (if any) and create a fresh one from its current physics settings.
    /// Use after changing PhysicsType / Mass / the Physics* tuning properties while playing.
    /// </summary>
    public bool RebuildPhysicsBody(GraphNode node)
    {
        if (node == null || BodyInterface.IsNull)
        {
            return false;
        }
        ReleasePhysicsBody(node);
        return TryCreatePhysicsBody(node);
    }

    public void ReleasePhysicsBody(GraphNode node)
    {
        if (node == null || !node.PhysicsBodyID.HasValue)
        {
            return;
        }
        DisposeVehicle(node);
        BodyID bodyID = node.PhysicsBodyID.Value;
        node.PhysicsBodyID = null;
        _bodyToNode.Remove(bodyID);
        if (BodyInterface.IsNull)
        {
            return;
        }
        try
        {
            BodyInterface.RemoveBody(in bodyID);
            BodyInterface.DestroyBody(in bodyID);
        }
        catch (Exception ex)
        {
            Console.WriteLine("[Physics] Release body for '" + node.Name + "' failed: " + ex.Message);
        }
    }

    private void CleanupPhysics()
    {
        DisposeAllVehicles();
        if (PhysicsSystem == null || BodyInterface.IsNull)
        {
            return;
        }
        foreach (BodyID key in _bodyToNode.Keys)
        {
            BodyID bodyID = key;
            try
            {
                BodyInterface.RemoveBody(in bodyID);
                BodyInterface.DestroyBody(in bodyID);
            }
            catch
            {
            }
        }
        _bodyToNode.Clear();
        ClearCollisionState();
        ResetPhysicsBodyIDRecursive();
        try
        {
            PhysicsSystem.Dispose();
        }
        catch
        {
        }
        try
        {
            _jobSystem?.Dispose();
        }
        catch
        {
        }
        try
        {
            Foundation.Shutdown();
        }
        catch
        {
        }
        PhysicsSystem = null;
        BodyInterface = default;
        _jobSystem = null;
    }

    private void ResetPhysicsBodyIDRecursive()
    {
        foreach (GraphNode root in Roots)
        {
            ResetPhysicsBodyIDRecursive(root);
        }
    }

    private void ResetPhysicsBodyIDRecursive(GraphNode node)
    {
        node.PhysicsBodyID = null;
        foreach (GraphNode item in node.GraphChildren)
        {
            ResetPhysicsBodyIDRecursive(item);
        }
    }

    public void Pause()
    {
        if (State == GraphState.Playing)
        {
            State = GraphState.Paused;
        }
    }

    public void Resume()
    {
        if (State == GraphState.Paused)
        {
            State = GraphState.Playing;
        }
    }

    public void Stop()
    {
        TearDownPlaySession(restoreSavedState: true);
    }

    public void StopForSceneChange()
    {
        TearDownPlaySession(restoreSavedState: false);
    }

    /// <summary>
    /// Stop before the editor reloads this graph from its play-start snapshot. Skips RestoreState and the
    /// world-transform pass over every root (seconds on scenes with thousands of runtime quads), because
    /// the reload discards these nodes anyway.
    /// </summary>
    public void StopForSceneReload()
    {
        TearDownPlaySession(restoreSavedState: false, fast: true);
    }

    /// <summary>
    /// Fast exit for a scene that will not be shown again (end of an intro, leaving a level for good).
    /// Stops audio / cinematics / physics and each node's logic, then drops the scene: no state restore,
    /// no world-transform pass, and runtime-generated nodes (e.g. thousands of background quads) are
    /// never walked. Do NOT use in the editor: it leaves the scene empty instead of back at its authored state.
    /// </summary>
    public void ExitScene()
    {
        TearDownPlaySession(restoreSavedState: false, fast: true);
        Roots.Clear();
        GizmoRoots.Clear();
    }

    private void TearDownPlaySession(bool restoreSavedState, bool fast = false)
    {
        long tdT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        State = GraphState.Stopped;
        LastPhysicsStepMs = 0f;
        FPSController.InvalidateFindPlayerCache();
        CurrentScene.InvalidateTagQueryCache();
        InvalidateStableIdIndex();
        ResetNavigation();
        Console.WriteLine($"[LoadTiming] TearDown: navigation reset {System.Diagnostics.Stopwatch.GetElapsedTime(tdT0).TotalMilliseconds:F0} ms");
        SceneGuiSettings.Clear();
        GameManager.StateHost?.ThemeMusic.Stop();
        ConversationRuntime.Stop(invokeFinished: false);
        CineAudioTrack.StopAllActive();
        CineVideoTrack.StopAllActive();
        CineScreenColorTrack.StopAllActive();
        CineTextTrack.StopAllActive();
        GameManager.ResetTimeScale();
        GameManager.ActiveNarrationText = null;
        GameManager.ActiveNarrationProgress = 0f;
        if (GameManager.ActiveCinematic?.PlaybackContext is CinePlaybackContext cinePlaybackContext)
        {
            cinePlaybackContext.ActiveCamera3DOverride = null;
            cinePlaybackContext.Camera3DStashed = false;
            cinePlaybackContext.SavedActiveCamera3D = null;
        }
        GameManager.ActiveCinematicContext = null;
        GameManager.ActiveCinematic = null;
        NodeInteractionSystem.ResetEnteredState();
        GlobalEventHost.Clear();
        foreach (GameObject gameTimeObject in GameTimeObjects)
        {
            gameTimeObject.OnStop();
        }
        GameTimeObjects.Clear();
        // The star field is drawn from whatever a script last uploaded; with this scene's scripts gone, nothing would
        // ever replace it, so it would keep drawing this scene's stars in the next one.
        Vivid3D.Draw.StarFieldRenderer.Current?.ClearStars();
        long tdPhys = System.Diagnostics.Stopwatch.GetTimestamp();
        CleanupPhysics();
        Console.WriteLine($"[LoadTiming] TearDown: physics cleanup {System.Diagnostics.Stopwatch.GetElapsedTime(tdPhys).TotalMilliseconds:F0} ms");
        if (restoreSavedState)
        {
            long tdRestore = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (GraphNode root in Roots)
            {
                root.RestoreState();
                root.UpdateWorldTransform(Matrix4.Identity);
                root.ClearMovedFlag();
            }
            Console.WriteLine($"[LoadTiming] TearDown: restore state/transforms {System.Diagnostics.Stopwatch.GetElapsedTime(tdRestore).TotalMilliseconds:F0} ms");
        }
        long tdStop = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (GraphNode root2 in Roots)
        {
            if (fast) root2.StopForExit();
            else root2.Stop();
        }
        Console.WriteLine($"[LoadTiming] TearDown: node Stop {System.Diagnostics.Stopwatch.GetElapsedTime(tdStop).TotalMilliseconds:F0} ms (total {System.Diagnostics.Stopwatch.GetElapsedTime(tdT0).TotalMilliseconds:F0} ms)");
        IsDirty = true;
        StructureDirty = true;
    }

    private void ResetNavigation()
    {
        Agents.Clear();
        SetDebugNavPath(null);
        foreach (GraphNode root in Roots)
        {
            ResetNavigationRecursive(root);
        }
    }

    private static void ResetNavigationRecursive(GraphNode node)
    {
        foreach (NodeComponent component in node.Components)
        {
            if (component is NavAgent navAgent)
            {
                navAgent.StopNavigation();
            }
        }
        foreach (GraphNode item in node.GraphChildren)
        {
            ResetNavigationRecursive(item);
        }
    }

    public void RemoveRoot(GraphNode node)
    {
        if (Roots.Remove(node))
        {
            _bvhNeedsRebuild = true;
            node.SetGraphInternal(null);
            StructureDirty = true;
            _scenePick?.InvalidateStructure();
        }
    }


    public void InvalidateBVH()
    {
        _bvhNeedsRebuild = true;
    }

    private readonly HashSet<GraphNode> _bvhLocalMoved = new();
    private readonly List<NodeComponent> _bvhLocalComps = new();

    // Set when a non-carried renderable moved; the frustum path then does one full refit.
    private bool _bvhMotionPending;

    /// <summary>A carried node's renderables moved; its BVH leaf is refit on the next <see cref="FlushBvhLocalMotion"/>.</summary>
    internal void NoteBvhLocalMoved(GraphNode node) => _bvhLocalMoved.Add(node);

    internal void NoteBvhMotion() => _bvhMotionPending = true;

    /// <summary>
    /// Refit the BVH leaves of carried nodes that moved since the last flush. Only their own
    /// AABBs and ancestor bounds are touched. Skipped when a full rebuild is already pending.
    /// </summary>
    public void FlushBvhLocalMotion()
    {
        if (_bvhLocalMoved.Count == 0)
            return;

        _bvhLocalComps.Clear();
        foreach (GraphNode node in _bvhLocalMoved)
        {
            foreach (NodeComponent comp in node.Components)
            {
                if (comp is StaticMeshComponent || comp is SkeletalMeshComponent || comp is WaterComponent)
                    _bvhLocalComps.Add(comp);
            }
        }
        _bvhLocalMoved.Clear();

        if (_bvhNeedsRebuild || BVH.Root == null || _bvhLocalComps.Count == 0)
            return;

        RefreshRenderableWorldAABBsUnlocked(_bvhLocalComps, onlyMoved: false);
        for (int i = 0; i < _bvhLocalComps.Count; i++)
            BVH.RefitComponent(_bvhLocalComps[i]);
    }

    /// <summary>
    /// Drop ScenePick GPU mesh buffers after roots are cleared/replaced so pick BLAS
    /// from the previous scene does not linger until the next AddRoot.
    /// </summary>
    public void InvalidatePickStructure()
    {
        _scenePick?.InvalidateStructure();
    }

    /// <summary>Call once at the start of each simulation tick before <see cref="Update"/>.</summary>
    public void BeginSimulationFrame()
    {
        _animationMatricesFresh = false;
    }

    /// <summary>
    /// Editor gizmo / property transform edits must not keep a stale
    /// <see cref="_animationMatricesFresh"/> latch â€” that leaves WorldMatrix at the
    /// previous scale and picking only hits the unscaled core of the mesh.
    /// </summary>
    public void InvalidateTransformCache()
    {
        _animationMatricesFresh = false;
    }

    /// <summary>
    /// Warm ScenePickSystem mesh GPU caches for all scene roots.
    /// </summary>
    public void PreloadGpuPickMeshes()
    {
        PickingMode = PickingType.GPU;
        var pick = EnsureScenePick();
        foreach (var root in Roots)
            pick.PreloadNode(root);
        pick.InvalidateStructure();
    }

    /// <summary>
    /// Rebuild world matrices for all roots (full parent chain) so pick AABBs match
    /// the drawn pose. Always refreshes — sparse scenes can leave HasMoved false with
    /// a stale Identity WorldMatrix after load/clear-flag races.
    /// </summary>
    public void RefreshPickWorldTransforms()
    {
        long pickT = Vivid3D.Core.FrameTimingLog.Start();
        try { RefreshPickWorldTransformsCore(); }
        finally { Vivid3D.Core.FrameTimingLog.Add("pickRefresh", pickT); }
    }

    private void RefreshPickWorldTransformsCore()
    {
        foreach (var root in Roots)
        {
            if (root == null) continue;
            root.UpdateWorldTransform(Matrix4.Identity);
        }
        _scenePick?.InvalidateInstanceList();
    }

    private bool AnyRootHasMoved()
    {
        for (int i = 0; i < Roots.Count; i++)
        {
            GraphNode? root = Roots[i];
            if (root != null && (root.HasMoved || root.BVHDirty))
                return true;
        }
        return false;
    }

    private ScenePickSystem EnsureScenePick()
    {
        if (_scenePick == null)
        {
            _scenePick = new ScenePickSystem();
            _scenePick.Bind(this);
        }
        return _scenePick;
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
        RayCastQuery q = query ?? RayCastQuery.Default;
        HashSet<GraphNode>? ignoreSet = ToIgnoreSet(ignoreNodes);

        if (onlyGizmos)
            return FinalizeHit(RayCastGizmoMeshes(start, end, ignoreSet, ignoreSubtrees), start, end);

        if (q.RefreshAnimation)
        {
            UpdateAnimationMatrices();
        }

        if (q.RebuildAcceleration || StructureDirty)
        {
            RefreshPickWorldTransforms();
        }
        else if (AnyRootHasMoved())
        {
            // Keep WorldMatrix current for movers without full rebuild.
            RefreshPickWorldTransforms();
        }

        if (q.RefreshSkeletalPickCache)
            VulkanRTManager.Current?.RefreshSkeletalPickCacheForPick();

        RayCastHit hit = EnsureScenePick().RayCast(
            start, end, ignoreSet, ignoreSubtrees,
            q.IncludeSkeletalMeshes, q.IncludeStaticMeshes, q.ForceVulkanMeshPick);

        return FinalizeHit(hit, start, end);
    }

    private RayCastHit RayCastGizmoMeshes(
        Vector3 start,
        Vector3 end,
        HashSet<GraphNode>? ignoreNodes,
        bool ignoreSubtrees)
    {
        RayCastHit best = RayCastHit.Miss;
        best.Distance = float.MaxValue;
        var pick = EnsureScenePick();

        void Consider(GraphNode node)
        {
            if (ignoreNodes != null && IsIgnoredNode(node, ignoreNodes, ignoreSubtrees))
                return;
            foreach (var comp in node.Components)
            {
                if (!comp.IsVisible || !comp.IsEnabled) continue;
                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh == null || node.Name is "Gizmo_Forward") continue;
                Matrix4 world = node.WorldMatrix;
                RayCastHit hit = pick.PickSpecificMesh(mesh, world, start, end);
                if (!hit.Hit || hit.Distance >= best.Distance) continue;
                best = hit;
                best.HitNode = node;
                best.HitComponent = comp;
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    Consider(gn);
            }
        }

        foreach (var root in GizmoRoots)
            Consider(root);
        return best.Hit ? best : RayCastHit.Miss;
    }

    private static bool IsIgnoredNode(GraphNode node, HashSet<GraphNode> ignore, bool ignoreSubtrees)
    {
        if (ignore.Contains(node)) return true;
        if (!ignoreSubtrees) return false;
        for (GraphNode? p = node.Parent as GraphNode; p != null; p = p.Parent as GraphNode)
        {
            if (ignore.Contains(p)) return true;
        }
        return false;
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
            RefreshSkeletalPickCache = refreshSkeletalPickCache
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
        if (query.RebuildAcceleration || StructureDirty)
            RefreshPickWorldTransforms();

        RayCastHit[] hits = EnsureScenePick().RayCastBatch(
            starts, ends, ignoreSet, ignoreSubtrees,
            query.IncludeSkeletalMeshes, query.IncludeStaticMeshes, query.ForceVulkanMeshPick);
        for (int i = 0; i < hits.Length; i++)
            hits[i] = FinalizeHit(hits[i], starts[i], ends[i]);
        return hits;
    }

    /// <summary>Batched ScenePickSystem casts. Returns false only if lengths mismatch.</summary>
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
        hits = RayCastBatch(starts, ends, ignoreNodes, ignoreSubtrees, RayCastQuery.NavBake);
        return true;
    }

    // NOTE: Legacy OpenCL scene pick removed — Vulkan compute batch (scene_pick_batch.comp)
    // is the multi-ray path. MapAccelerator still uses OpenCL for 2D tile maps only.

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
            // Structure rebuild only when dirty — never EnsureStaticPickBounds every frame.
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

        int skeletal = 0, statik = 0;
        foreach (var c in candidates)
        {
            if (c is SkeletalMeshComponent) skeletal++;
            else if (c is StaticMeshComponent) statik++;
        }

        MeshPickDebug.Line(
            $"CollectPickCandidates: allStatic={collectAllStaticMeshes} injectIx={injectInteractableMeshes} " +
            $"BVH={bvhCount} skeletalInjected={skeletalInjected} ixInjected={interactableInjected} " +
            $"total={candidates.Count} (skeletal={skeletal} static={statik}) ignore={ignoreNodes?.Count ?? 0}");
        foreach (var c in candidates)
        {
            string owner = c.Owner?.Name ?? "?";
            string type = c is SkeletalMeshComponent ? "Skeletal"
                : c is StaticMeshComponent ? "Static" : c.GetType().Name;
            bool aabbHit = GameMaths.RayAABBIntersect(start, dir, c.WorldAABB, out float tAabb);
            MeshPickDebug.Line(
                $"  candidate [{type}] owner='{owner}' aabbHit={aabbHit} tAabb={tAabb:F3} " +
                $"aabbMin=({c.WorldAABB.Min.X:F2},{c.WorldAABB.Min.Y:F2},{c.WorldAABB.Min.Z:F2}) " +
                $"aabbMax=({c.WorldAABB.Max.X:F2},{c.WorldAABB.Max.Y:F2},{c.WorldAABB.Max.Z:F2})");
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
        if (node.IsActive && node.Interaction)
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
    /// Unprojects a screen-space pixel into a world-space ray segment (near â†’ far plane).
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

        float fovDeg = camera.FieldOfView;
        float near = camera.NearPlane;
        float far = camera.FarPlane;
        // Degenerate lens (or not-yet-ready play camera) → singular proj / view*proj.
        if (!(fovDeg > 0.01f && fovDeg < 179.0f) || !(near > 1e-6f) || !(far > near + 1e-4f))
            return false;

        // NDC from the same viewport the SDR blit uses. Aspect must match that
        // rectangle — camera.AspectRatio can be a frame behind after a resize.
        float x = (2.0f * (screenPosition.X + 0.5f)) / viewportSize.X - 1.0f;
        float y = 1.0f - (2.0f * (screenPosition.Y + 0.5f)) / viewportSize.Y;

        Matrix4 view;
        try
        {
            view = camera.GetViewMatrix();
        }
        catch (InvalidOperationException)
        {
            // Owner.WorldMatrix singular (zero scale / not updated yet on play enter).
            return false;
        }

        float aspect = Math.Max(viewportSize.X / viewportSize.Y, 1e-4f);
        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView(
            MathHelper.DegreesToRadians(fovDeg),
            aspect,
            near,
            far);
        Matrix4 vp = view * proj;
        if (MathF.Abs(vp.Determinant) < 1e-8f)
            return false;

        Matrix4 invVP;
        try
        {
            invVP = Matrix4.Invert(vp);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        Vector4 nearWorld = new Vector4(x, y, -1.0f, 1.0f) * invVP;
        Vector4 farWorld = new Vector4(x, y, 1.0f, 1.0f) * invVP;
        if (MathF.Abs(nearWorld.W) < 1e-8f || MathF.Abs(farWorld.W) < 1e-8f)
            return false;

        rayOrigin = nearWorld.Xyz / nearWorld.W;
        rayEnd = farWorld.Xyz / farWorld.W;
        if (!IsFinite(rayOrigin) || !IsFinite(rayEnd))
            return false;
        return true;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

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

        if (!TryScreenToWorldRay(camera, new Vector2(mouseX, mouseY), viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
            return RayCastHit.Miss;

        return RayCast(rayStart, rayEnd, onlyGizmos, ignoreNodes, ignoreSubtrees, RayCastQuery.EditorPick);
    }

        private static void PrepareClimbPhysicsRecursive(GraphNode node)
        {
            if (node is FPSController fps)
                fps.PreparePhysicsStep();

            foreach (var child in node.GraphChildren)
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
                foreach (var child in node.GraphChildren)
                    UpdatePhysicsTransformsRecursive(child);
                return;
            }

            // Ladder climb owns the node pose. The kinematic body stays at the
            // mount point, and copying it back would snap the jump to that spot.
            bool climbOwnsPose = node is FPSController climbing && climbing.IsClimbing;
            if (!climbOwnsPose && GraphNode.IsEffectivelyPhysicsEnabled(node) && node.PhysicsType != PhysicsType.None && node.PhysicsBodyID.HasValue && !node.IsStatic && node.PhysicsType != PhysicsType.TriMesh && node.PhysicsType != PhysicsType.Terrain)
            {
                if (!BodyInterface.IsNull)
                {
                    var worldPos = PhysicsJolt.GetBodyPosition(BodyInterface, node.PhysicsBodyID.Value);
                    var rot = BodyInterface.GetRotation(node.PhysicsBodyID.Value);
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
                        // leave LocalPosition / LocalRotation alone â€” do not refresh the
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
                        if (node is FPSController fpsParented)
                        {
                            node.UpdateWorldTransform(parentWorld);
                            fpsParented.AfterPhysicsSync();
                        }
                    }
                    else
                    {
                        if ((node.LocalPosition - worldPos).LengthSquared > PhysicsPoseEpsilonSq)
                            node.LocalPosition = worldPos;
                        if (copyRotation && RotationMeaningfullyChanged(node.LocalRotation, worldRotM))
                            node.LocalRotation = worldRotM;

                        if (node is FPSController fpsRoot)
                        {
                            node.UpdateWorldTransform(Matrix4.Identity);
                            fpsRoot.AfterPhysicsSync();
                        }
                    }
                }
            }

            foreach (var child in node.GraphChildren)
            {
                UpdatePhysicsTransformsRecursive(child);
            }
        }

        public void Update(float dt)
        {
            if (State == GraphState.Paused)
                return;

            if (State == GraphState.Playing && PhysicsSimulationEnabled
                && PhysicsSystem != null && BodyInterface != null && _jobSystem != null)
            {
                // Clamp + substep so a hitch after SetScene/Play (Game Preview loads mid-frame)
                // cannot tunnel dynamic capsules through TriMesh floors with a single huge step.
                const float maxFrameDt = 1f / 20f;
                const float stepDt = 1f / 60f;
                float clamped = MathF.Min(MathF.Max(dt, 0f), maxFrameDt);
                int collisionSteps = Math.Clamp((int)MathF.Ceiling(clamped / stepDt), 1, 8);
                CopyRootsSnapshot();
                for (int ri = 0; ri < _rootsSnapshot.Count; ri++)
                    PrepareClimbPhysicsRecursive(_rootsSnapshot[ri]);
                CapturePreStepVelocities();
                PreStepVehicles(clamped);
                var physSw = Stopwatch.StartNew();
                PhysicsSystem.Update(clamped, collisionSteps, _jobSystem);
                physSw.Stop();
                LastPhysicsStepMs = (float)physSw.Elapsed.TotalMilliseconds;
                if (Profiler.CaptureActive)
                    Profiler.AddCustomSample("CPU: Physics", LastPhysicsStepMs);

                lock (_collisionQueueLock)
                {
                    _pendingContactsScratch.Clear();
                    for (int ci = 0; ci < _collisionQueue.Count; ci++)
                        _pendingContactsScratch.Add(_collisionQueue[ci]);
                    _collisionQueue.Clear();
                    _collisionPairsQueuedThisFrame.Clear();
                }

                // Sync dynamic nodes before callbacks so collision handlers observe the
                // resolved body pose rather than the position where Play began.
                CopyRootsSnapshot();
                for (int ri = 0; ri < _rootsSnapshot.Count; ri++)
                    UpdatePhysicsTransformsRecursive(_rootsSnapshot[ri]);
                PostStepVehicles();

                FrameDefer.Run(FramePhase.AfterPhysics);

                for (int ci = 0; ci < _pendingContactsScratch.Count; ci++)
                {
                    var (id1, id2, contact) = _pendingContactsScratch[ci];
                    if (_bodyToNode.TryGetValue(id1, out var node1) &&
                        _bodyToNode.TryGetValue(id2, out var node2))
                    {
                        var resolvedContact = ResolveContactPoint(node1, node2, in contact);
                        node1.OnCollisionEntered(node2, in resolvedContact);
                        node2.OnCollisionEntered(node1, in resolvedContact);
                    }
                }
                _pendingContactsScratch.Clear();
            }
            else
            {
                LastPhysicsStepMs = 0f;
            }

            // Job phases when EngineSettings.MultiThreadedGraphUpdate is on.
            // Physics above uses Jolt's own JobSystemThreadPool — do not nest our workers inside it.
            if (EngineSettings.GraphJobsEnabled)
                _ = EngineJobSystem.WorkerCount;
            Profiler.BeginSampleIfCapturing("CPU: GraphNode.Update");
            CopyRootsSnapshot();
            _frameDt = dt;
            SceneGraphParallel.For(_rootsSnapshot.Count, _updateRootAt);
            Profiler.EndSampleIfCapturing("CPU: GraphNode.Update");

            // Parents (starship, missiles, …) often call base.Update() first — children
            // tick at the old pose — then move. Refresh world matrices so attachments
            // (Particle FX, lights, audio) match the parent that was just drawn to ECS.
            // Skip static roots (HasMoved bubbles from any descendant MarkTransformDirty).
            Profiler.BeginSampleIfCapturing("CPU: UpdateWorldTransform");
            CopyRootsSnapshot();
            _frameDt = dt;
            SceneGraphParallel.For(_rootsSnapshot.Count, _refreshMovedRootAt);
            Profiler.EndSampleIfCapturing("CPU: UpdateWorldTransform");

            // Tick NodeInteractions / NodeLogic while playing — independent of GraphNode.Update so
            // UpdateEnabled / child exceptions cannot skip FanInteraction / user logics etc.
            if (State == GraphState.Playing)
            {
                Profiler.BeginSampleIfCapturing("CPU: NodeInteractions");
                CopyRootsSnapshot();
                _frameDt = dt;
                SceneGraphParallel.For(_rootsSnapshot.Count, _tickInteractionsAt);
                Profiler.EndSampleIfCapturing("CPU: NodeInteractions");

                Profiler.BeginSampleIfCapturing("CPU: NodeLogics");
                CopyRootsSnapshot();
                SceneGraphParallel.For(_rootsSnapshot.Count, _tickLogicsAt);
                Profiler.EndSampleIfCapturing("CPU: NodeLogics");

                // Interactions (crate lid tween, fans, …) only write Local/Euler.
                // Refresh world matrices for movers, then push scripted poses into Jolt.
                CopyRootsSnapshot();
                SceneGraphParallel.For(_rootsSnapshot.Count, _refreshInteractionMovedAt);
                // Jolt BodyInterface is not multi-writer safe — keep transform push serial.
                if (!BodyInterface.IsNull)
                {
                    CopyRootsSnapshot();
                    for (int i = 0; i < _rootsSnapshot.Count; i++)
                        SyncMovedPhysicsBodiesRecursive(_rootsSnapshot[i]);
                }
            }

            if (ReferenceEquals(CurrentScene.Graph, this))
                CurrentScene.Tick(dt);

            // Logic graph execution
            if (State == GraphState.Playing)
            {
                _logicContext.DeltaTime = dt;
                _logicContext.ClearCache();

                foreach (var graph in _logicGraphs)
                {
                    var logicNodes = graph.Nodes;
                    for (int li = 0; li < logicNodes.Count; li++)
                    {
                        if (logicNodes[li] is OnTickNode tick)
                            LogicNode.ExecuteStream(tick, _logicContext);
                    }
                }

                for (int i = GameTimeObjects.Count - 1; i >= 0; i--)
                {
                    if (i < GameTimeObjects.Count)
                        GameTimeObjects[i].Update(dt);
                }

                GlobalEventHost.Update(dt);
            }

            // Listener AFTER cinematics (EventRunner) so distance matches the camera you see this frame.
            if (ReferenceEquals(CurrentScene.Graph, this))
                Vivid3D.Audio.GameAudio.SyncListenerForFrame(dt);

            FrameDefer.Run(FramePhase.AfterGraphUpdate);
        }

        private static void TickInteractionsRecursive(GraphNode node, float dt)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;

            node.TickInteractions(dt);
            List<GameObject> children = node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode child)
                    TickInteractionsRecursive(child, dt);
            }
        }

        private static void TickLogicsRecursive(GraphNode node, float dt)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;

            node.TickLogics(dt);
            List<GameObject> children = node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode child)
                    TickLogicsRecursive(child, dt);
            }
        }

        private void UpdateRootAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root != null)
                root.Update(_frameDt);
        }

        private void RefreshMovedRootAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root == null)
                return;
            if (root.HasMoved)
                root.UpdateWorldTransform(Matrix4.Identity);
            else if (root.Moving)
                root.TickMotionStateRecursive();
        }

        private void TickInteractionsAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root != null)
                TickInteractionsRecursive(root, _frameDt);
        }

        private void TickLogicsAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root != null)
                TickLogicsRecursive(root, _frameDt);
        }

        private void RefreshInteractionMovedAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root != null && root.HasMoved)
                root.UpdateWorldTransform(Matrix4.Identity);
        }

        private void RefreshAnimRootAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root == null)
                return;
            if (root.HasMoved || root.BVHDirty)
                root.UpdateWorldTransform(Matrix4.Identity);
            else if (root.Moving)
                root.TickMotionStateRecursive();
        }

        private void RefreshFrustumRootAt(int i)
        {
            GraphNode? root = _rootsSnapshot[i];
            if (root != null && root.HasMoved)
                root.UpdateWorldTransform(Matrix4.Identity);
        }

        private void ClearMovedAt(int i) => _rootsSnapshot[i].ClearMovedFlag();

        private void BakeRefreshAt(int ri)
            => RefreshRenderableEcsEntity(_bakeRenderables![ri], _bakeEcs!, _bakeStructureDirty);

        private void UpdateBonesAt(int i)
        {
            if (_boneComps![i] is SkeletalMeshComponent skeletalMesh)
                skeletalMesh.UpdateBoneMatrices();
        }

        /// <summary>
        /// After scripted / interaction pose changes, push WorldMatrix into Jolt so
        /// ScenePick (Jolt backend) and collisions match the rendered mesh.
        /// Includes TriMesh (crate lids etc. are often mesh colliders / always-static
        /// in Jolt) — SetPositionAndRotation updates the broadphase for raycasts.
        /// Skips Terrain heightfields, nodes that did not move this frame, and
        /// physics-driven dynamics (already authored by Jolt this frame — re-pushing
        /// with Activate keeps them awake and causes settle jitter / dancing).
        /// </summary>
        private void SyncMovedPhysicsBodiesRecursive(GraphNode node)
        {
            if (node.PhysicsBodyID.HasValue
                && GraphNode.IsEffectivelyPhysicsEnabled(node)
                && node.PhysicsType != PhysicsType.None
                && node.PhysicsType != PhysicsType.Terrain
                && node.HasMoved)
            {
                bool physicsDrivenDynamic = !node.IsStatic
                    && node.PhysicsType != PhysicsType.TriMesh;
                if (!physicsDrivenDynamic)
                    SyncPhysicsBodyTransform(node);
            }

            List<GameObject> children = node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode child)
                    SyncMovedPhysicsBodiesRecursive(child);
            }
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

            try { _scenePick?.Dispose(); } catch { }
            _scenePick = null;
        }

        public void Render(Matrix4 view, Matrix4 proj)
        {
            if (ProjectInfo.Mode == EngineMode.Editor)
            {
                // Editor must render through GameRenderer (SceneView) â€” not this legacy forward path.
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
            if (_animationMatricesInProgress)
                return;

            long tAnim = SkeletalSkinningProfiler.Begin();

            // Bone/BVH refresh when BeginSimulationFrame cleared the latch — independent of
            // world walks. World matrices only when a root (or gizmo) actually moved.
            bool boneRefresh = !_animationMatricesFresh;
            bool worldRefresh = false;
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

            // Selection/gizmo moves only dirty GizmoRoots — scene Roots stay still. Without this,
            // CaptureGizmoDraws snapshots the previous WorldMatrix (gizmo one click behind outline).
            bool gizmoOnlyRefresh = false;
            if (!worldRefresh)
            {
                for (int i = 0; i < GizmoRoots.Count; i++)
                {
                    GraphNode? gizmoRoot = GizmoRoots[i];
                    if (gizmoRoot != null && gizmoRoot.HasMoved)
                    {
                        gizmoOnlyRefresh = true;
                        break;
                    }
                }
                if (!gizmoOnlyRefresh && !boneRefresh)
                {
                    SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.AnimMatricesTotal, tAnim);
                    return;
                }
            }

            _animationMatricesInProgress = true;
            try
            {
                bool motionDirty = false;
                if (worldRefresh)
                {
                    // 1. World matrices: only dirty roots (HasMoved bubbles from descendants).
                    CopyRootsSnapshot();
                    SceneGraphParallel.For(_rootsSnapshot.Count, _refreshAnimRootAt);
                    for (int ri = 0; ri < _rootsSnapshot.Count; ri++)
                    {
                        GraphNode? root = _rootsSnapshot[ri];
                        if (root == null)
                            continue;
                        // HasMoved without BVHDirty is a node that has no renderable
                        // (the FPS capsule). Refitting every static mesh AABB for that
                        // walk is what dropped play from ~230 to ~120.
                        if (root.BVHDirty)
                        {
                            motionDirty = true;
                            _bvhNeedsRebuild = true;
                        }
                    }
                }

                foreach (var root in GizmoRoots)
                {
                    if (root != null && (root.HasMoved || gizmoOnlyRefresh))
                        root.UpdateWorldTransform(Matrix4.Identity);
                }

                if (gizmoOnlyRefresh && !boneRefresh && !worldRefresh)
                {
                    _animationMatricesFresh = true;
                    return;
                }

                // Bone/BVH when the simulation frame latch was cleared (or structure motion).
                if (boneRefresh || motionDirty)
                {
                    if (_bvhNeedsRebuild || motionDirty)
                    {
                        long tBvh = SkeletalSkinningProfiler.Begin();
                        if (StructureDirty || BVH.Root == null || SnapshotAllRenderables().Count == 0)
                            RebuildBVH();
                        else
                            RefitBVHAfterMotion();
                        SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.AnimMatricesBvhRefit, tBvh);
                        SkeletalSkinningProfiler.NoteBvhRefit();
                    }

                    if (boneRefresh)
                    {
                        var boneComps = SnapshotAllRenderables();
                        bool anySkeletal = false;
                        for (int i = 0; i < boneComps.Count; i++)
                        {
                            if (boneComps[i] is SkeletalMeshComponent)
                            {
                                anySkeletal = true;
                                break;
                            }
                        }
                        if (anySkeletal)
                        {
                            long tBones = SkeletalSkinningProfiler.Begin();
                            _boneComps = boneComps;
                            CpuParallel.ForGraphOrRender(boneComps.Count, _updateBonesAt);
                            SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.AnimMatricesBones, tBones);
                        }
                    }
                }

                _animationMatricesFresh = true;
            }
            finally
            {
                _animationMatricesInProgress = false;
                FrameDefer.Run(FramePhase.AfterAnimationMatrices);
                SkeletalSkinningProfiler.End(SkeletalSkinningProfiler.Bucket.AnimMatricesTotal, tAnim);
            }
        }

        public int LastVisibleCount { get; private set; }
        public int LastTotalCount { get; private set; }

        /// <summary>
        /// Nodes visible to <paramref name="frustum"/>: mesh/water owners via the scene BVH,
        /// plus lights, cameras, sounds, transforms, particles, and collision volumes by pose/bounds.
        /// Rebuilds the BVH first. Does not write <see cref="NodeComponent.IsVisible"/>.
        /// </summary>
        public void CollectFrustumVisibleNodes(Frustum frustum, HashSet<GraphNode> into)
        {
            if (frustum == null || into == null)
                return;

            CopyRootsSnapshot();
            SceneGraphParallel.For(_rootsSnapshot.Count, _refreshFrustumRootAt);

            if (StructureDirty || BVH.Root == null || _bvhNeedsRebuild)
                RebuildBVH();
            else
            {
                FlushBvhLocalMotion();
                if (_bvhMotionPending)
                {
                    _bvhMotionPending = false;
                    RefitBVHAfterMotion();
                }
            }

            BVH.TraverseFrustum(frustum, comp =>
            {
                GraphNode? owner = comp.Owner;
                if (owner == null || ShouldSkipVisScanNode(owner))
                    return;
                into.Add(owner);
            });

            const float iconRadius = 0.35f;
            foreach (var root in Roots)
            {
                if (root == null) continue;
                CollectNonMeshVisScanNodes(root, frustum, iconRadius, into);
            }
        }

        private static bool ShouldSkipVisScanNode(GraphNode node)
        {
            if (node.IsEditorTransient)
                return true;
            string name = node.Name ?? "";
            return name is "Editor Camera"
                or "Translation Gizmo"
                or "Rotation Gizmo"
                or "NavMesh_Debug"
                or "Decal Preview";
        }

        private static void CollectNonMeshVisScanNodes(
            GraphNode node,
            Frustum frustum,
            float iconRadius,
            HashSet<GraphNode> into)
        {
            if (!ShouldSkipVisScanNode(node) && IsVisScanIconEntity(node) && !into.Contains(node))
            {
                if (node is CollisionBoxNode box)
                {
                    Vector3 he = box.GetWorldHalfExtents();
                    Vector3 c = box.WorldPosition;
                    if (frustum.Intersects(new Vivid3D.Core.BoundingBox(c - he, c + he)))
                        into.Add(node);
                }
                else if (frustum.ContainsSphere(node.WorldPosition, iconRadius))
                {
                    into.Add(node);
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                    CollectNonMeshVisScanNodes(childNode, frustum, iconRadius, into);
            }
        }

        private static bool IsVisScanIconEntity(GraphNode node)
        {
            if (node is SoundNode or TransformNode or ParticleFXNode or CollisionBoxNode)
                return true;
            if (node.GetComponent<GameLight3D>() != null)
                return true;
            if (node.GetComponent<CameraComponent>() != null)
                return true;
            return false;
        }

        public void UpdateCulling(Frustum frustum)
        {
            var sw = Stopwatch.StartNew();
            
            // 1. Ensure BVH is up to date
            if (_bvhNeedsRebuild)
            {
                RebuildBVH();
            }
            else
            {
                FlushBvhLocalMotion();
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

            LastTotalCount = renderables.Count;
            LastVisibleCount = visibleCount;
            sw.Stop();

            // Hot-path Console.WriteLine every 60 frames hitching play (~1 Hz at 60 view FPS)
            // while translating — left as diagnostics-only.
            if (EngineDiagnostics.EnableConsoleProfiling && Renderer.FrameCount % 60 == 0)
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
                _bvhMotionPending = false;
                _bvhLocalMoved.Clear();
            }
        }

        private void RefitBVHAfterMotion()
        {
            RefreshRenderableWorldAABBs();
            BVH.RefitBounds();
            _bvhNeedsRebuild = false;
        }

        private void CopyRootsSnapshot()
        {
            _rootsSnapshot.Clear();
            int n = Roots.Count;
            if (_rootsSnapshot.Capacity < n) _rootsSnapshot.Capacity = n;
            for (int i = 0; i < n; i++)
                _rootsSnapshot.Add(Roots[i]);
        }

        /// <summary>
        /// Copies <see cref="AllRenderables"/> into a reused buffer (no per-call array alloc).
        /// </summary>
        private List<NodeComponent> SnapshotAllRenderables()
        {
            lock (_allRenderablesLock)
            {
                _renderablesSnapshot.Clear();
                int n = AllRenderables.Count;
                if (_renderablesSnapshot.Capacity < n) _renderablesSnapshot.Capacity = n;
                for (int i = 0; i < n; i++)
                    _renderablesSnapshot.Add(AllRenderables[i]);
                return _renderablesSnapshot;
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
                    // Same helper as ECS / GPU cull — bind LocalAABB alone can sit on the feet.
                    comp.WorldAABB = MeshPickUtility.ComputeApproxWorldBoundsFromBones(skeletal, mesh);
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

        /// <summary>True when any visible renderable owner is Full-RT or RasterizerRT.</summary>
        public bool HasRaytracedOrRasterizerRtNodes()
        {
            lock (_allRenderablesLock)
            {
                for (int i = 0; i < AllRenderables.Count; i++)
                {
                    var c = AllRenderables[i];
                    if (c?.Owner is not GraphNode gn || !GraphNode.IsEffectivelyVisible(gn))
                        continue;
                    if (gn.RenderKind == RenderKind.Raytraced || gn.RenderKind == RenderKind.RasterizerRT)
                        return true;
                }
            }
            return false;
        }

        public void BakeToECS(ECSRegistry ecs)
        {
            BakeToECSCore(ecs);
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

            // Traverse all renderables in the graph and bake/update them.
            // CreateEntity is not thread-safe → ensure entities on this thread, then fan out refreshes.
            // Live entity ids as a flag array (ids are small and bounded), reused across frames.
            var liveFlags = _liveRenderableFlagsScratch;
            if (liveFlags.Length < ECSRegistry.MaxEntities)
                liveFlags = _liveRenderableFlagsScratch = new bool[ECSRegistry.MaxEntities];
            else
                Array.Clear(liveFlags, 0, liveFlags.Length);
            Profiler.BeginSampleIfCapturing("Bake: snapshot");
            var renderables = SnapshotAllRenderables();
            int renderableCount = renderables.Count;
            bool structureDirty = StructureDirty;
            Profiler.EndSampleIfCapturing("Bake: snapshot");

            // Entity setup, the live set and the sweep only change when the renderable set, the enabled flags, the
            // visibility or the structure changed. When none of that moved since the last bake, they are skipped.
            bool liveSetUnchanged = !structureDirty
                && ReferenceEquals(_bakeKeyEcs, ecs)
                && _bakeKeyChildVersion == LightStructureVersion
                && _bakeKeyVisibilitySerial == EffectiveVisibilitySerial
                && _bakeKeyRootCount == Roots.Count
                && _bakeKeyRenderableCount == renderableCount;

            Profiler.BeginSampleIfCapturing("Bake: ensure entities");
            if (!liveSetUnchanged)
            {
                for (int ri = 0; ri < renderableCount; ri++)
                    EnsureRenderableEcsEntity(renderables[ri], ecs, structureDirty);
            }
            Profiler.EndSampleIfCapturing("Bake: ensure entities");

            // Bake refresh is render-prep: honor either MT Graph or MT Render.
            _bakeRenderables = renderables;
            _bakeEcs = ecs;
            _bakeStructureDirty = structureDirty;
            Profiler.BeginSampleIfCapturing("Bake: refresh");
            CpuParallel.ForGraphOrRender(renderableCount, _bakeRefreshAt);
            Profiler.EndSampleIfCapturing("Bake: refresh");

            if (!liveSetUnchanged)
            {
                Profiler.BeginSampleIfCapturing("Bake: live set");
                for (int ri = 0; ri < renderableCount; ri++)
                {
                    NodeComponent component = renderables[ri];
                    if (!component.IsEnabled
                        || component.Owner == null
                        || !GraphNode.IsEffectivelyVisible(component.Owner))
                        continue;
                    if (component.EntityID >= 0 && component.EntityID < liveFlags.Length)
                        liveFlags[component.EntityID] = true;
                }
                Profiler.EndSampleIfCapturing("Bake: live set");

                // Drop ECS renderables that left AllRenderables (deactivated/hidden subtrees).
                Profiler.BeginSampleIfCapturing("Bake: sweep");
                for (int i = 0; i < ecs.EntityCount; i++)
                {
                    if (!ecs.EntityActive[i]) continue;
                    if ((ecs.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                    if (liveFlags[i]) continue;

                    ecs.EntityActive[i] = false;
                    ecs.ComponentMask[i] = (byte)(ecs.ComponentMask[i] & ~ECSRegistry.MaskRenderable);
                }
                Profiler.EndSampleIfCapturing("Bake: sweep");

                _bakeKeyEcs = ecs;
                _bakeKeyChildVersion = LightStructureVersion;
                _bakeKeyVisibilitySerial = EffectiveVisibilitySerial;
                _bakeKeyRootCount = Roots.Count;
                _bakeKeyRenderableCount = renderableCount;
            }

            // Traverse lights (CreateEntity — keep serial)
            Profiler.BeginSampleIfCapturing("Bake: lights");
            // Lights come from the registry. A light under a hidden node is removed from the ECS, as the full walk did.
            RefreshLightRegistry();
            for (int li = 0; li < _lightRegistry.Count; li++)
            {
                var lightComp = _lightRegistry[li];
                var owner = lightComp.Owner;
                if (owner == null)
                    continue;
                if (!GraphNode.IsEffectivelyVisible(owner))
                    RemoveNodeLightFromEcs(lightComp, ecs);
                else
                    ApplyLightToEcs(lightComp, owner, ecs);
            }

            // Scene ambient belongs to the directional light and only exists while that light is live (enabled,
            // active, visible). If the scene's directional light(s) are all disabled/hidden there is NO ambient at all.
            // A scene with no directional light keeps ambient on (the scene's IBL setting decides).
            {
                GameLight3D? liveSun = null, anySun = null;
                for (int li = 0; li < _lightRegistry.Count; li++)
                {
                    var l = _lightRegistry[li];
                    if (l.Owner == null || l.Type != Light3DType.Directional)
                        continue;
                    if (l.IsEnabled && l.IsActive && GraphNode.IsEffectivelyVisible(l.Owner)) { liveSun = l; break; }
                    anySun ??= l;
                }
                if (liveSun != null)
                {
                    ecs.AmbientEnabled = liveSun.AmbientEnabled;
                    ecs.AmbientColor255 = liveSun.AmbientColor;
                }
                else if (anySun != null)
                {
                    // The scene's directional light(s) are all disabled/hidden: no ambient of any kind.
                    ecs.AmbientEnabled = false;
                    ecs.AmbientColor255 = Vector3.Zero;
                }
                else
                {
                    // No directional light in the scene at all: leave ambient to the scene's own settings (IBL etc.).
                    ecs.AmbientEnabled = true;
                    ecs.AmbientColor255 = Vector3.Zero;
                }
            }
            Profiler.EndSampleIfCapturing("Bake: lights");

            Profiler.BeginSampleIfCapturing("Bake: clear moved");
            CopyRootsSnapshot();
            SceneGraphParallel.For(_rootsSnapshot.Count, _clearMovedAt);
            Profiler.EndSampleIfCapturing("Bake: clear moved");

            StructureDirty = false;
        }

        /// <summary>
        /// Soft-hide renderables (pooled projectiles) without <see cref="StructureDirty"/> /
        /// <c>ecs.Clear()</c>. Toggles <see cref="NodeComponent.IsEnabled"/> only.
        /// </summary>
        public static void SoftDeactivateRenderableEntity(NodeComponent component, ECSRegistry ecs)
        {
            int id = component.EntityID;
            if (id < 0 || id >= ecs.EntityCount)
                return;
            if (!ecs.EntityActive[id])
                return;
            ecs.EntityActive[id] = false;
            ecs.ComponentMask[id] = (byte)(ecs.ComponentMask[id] & ~ECSRegistry.MaskRenderable);
        }

        /// <summary>Main-thread only: allocate ECS entity slots (CreateEntity is not thread-safe).</summary>
        private static void EnsureRenderableEcsEntity(NodeComponent component, ECSRegistry ecs, bool structureDirty)
        {
            if (component.Owner == null || !component.IsEnabled
                || !GraphNode.IsEffectivelyVisible(component.Owner))
            {
                SoftDeactivateRenderableEntity(component, ecs);
                return;
            }

            if (component is StaticMeshComponent smc)
            {
                if (component.EntityID != -1 && ecs.EntityActive[component.EntityID]
                    && (ecs.ComponentMask[component.EntityID] & ECSRegistry.MaskRenderable) != 0)
                    return;

                // Re-arm a parked projectile slot instead of CreateEntity (hold-fire churn).
                if (component.EntityID >= 0 && component.EntityID < ecs.EntityCount
                    && smc.Mesh != null && smc.Material != null)
                {
                    int id = component.EntityID;
                    ecs.EntityActive[id] = true;
                    ecs.AddTransform(id, smc.Owner.WorldMatrix);
                    ecs.AddRenderable(id, smc.Mesh, smc.Material);
                    FillStaticMeshRenderable(ref ecs.Renderables[id], smc, structureDirty);
                    return;
                }

                component.EntityID = ecs.CreateEntity();
                ecs.AddTransform(component.EntityID, smc.Owner.WorldMatrix);
                ecs.AddRenderable(component.EntityID, smc.Mesh!, smc.Material!);
                if (smc.CastShadows && smc.Owner.CastShadows)
                    NotifyShadowPoseChanged(smc.Owner.MovementType);
                FillStaticMeshRenderable(ref ecs.Renderables[component.EntityID], smc, structureDirty);
                return;
            }

            if (component is SkeletalMeshComponent sk)
            {
                if (component.EntityID != -1 && ecs.EntityActive[component.EntityID]
                    && (ecs.ComponentMask[component.EntityID] & ECSRegistry.MaskRenderable) != 0)
                    return;

                GraphNode skRoot = MeshPickUtility.GetPickRoot(sk);
                Matrix4 skWorld = skRoot.WorldMatrix;

                if (component.EntityID >= 0 && component.EntityID < ecs.EntityCount
                    && sk.Mesh != null && sk.Material != null)
                {
                    int id = component.EntityID;
                    ecs.EntityActive[id] = true;
                    ecs.AddTransform(id, skWorld);
                    ecs.AddRenderable(id, sk.Mesh, sk.Material);
                    FillSkeletalMeshRenderable(ref ecs.Renderables[id], sk, skRoot);
                    return;
                }

                component.EntityID = ecs.CreateEntity();
                ecs.AddTransform(component.EntityID, skWorld);
                ecs.AddRenderable(component.EntityID, sk.Mesh!, sk.Material!);
                if (skRoot.CastShadows)
                    NotifyShadowPoseChanged(skRoot.MovementType);
                FillSkeletalMeshRenderable(ref ecs.Renderables[component.EntityID], sk, skRoot);
            }
        }

        private static void FillStaticMeshRenderable(ref ERenderable r, StaticMeshComponent smc, bool structureDirty)
        {
            r.RaytracedMaterial = smc.RaytracedMaterial;
            r.RenderKind = smc.Owner.RenderKind;
            r.UseODO = smc.Owner.UseODO;
            r.EnvironmentMapping = smc.Owner.EnvironmentMapping;
            r.IsSkeletal = false;
            r.IsMoving = smc.Owner.Moving;
            // Carried nodes move every frame, so they belong in the dynamic GPU BVH forest.
                r.IsStatic = (smc.Owner.IsStatic || smc.Owner.PhysicsType == PhysicsType.Terrain) && !smc.Owner.BvhLocalMotion;
            r.MovementType = ResolveMovementType(smc.Owner);
            r.CastShadows = smc.CastShadows && smc.Owner.CastShadows;
            r.ExcludeFromBloom = !smc.Owner.RenderInBloom;
            r.GpuInstanceGridCount = Math.Max(1, smc.GpuInstanceGridCount);
            r.GpuInstanceSpacing = smc.GpuInstanceSpacing > 1e-4f ? smc.GpuInstanceSpacing : 2.5f;
            if (smc.Mesh != null && (smc.Owner.HasMoved || structureDirty))
            {
                r.WorldAABB = r.GpuInstanceGridCount > 1
                    ? GpuInstanceGrid.ExpandWorldAabb(smc.Mesh.LocalAABB, smc.Owner.WorldMatrix, r.GpuInstanceGridCount, r.GpuInstanceSpacing)
                    : smc.Mesh.LocalAABB.Transform(smc.Owner.WorldMatrix);
            }
        }

        private static void FillSkeletalMeshRenderable(ref ERenderable r, SkeletalMeshComponent sk, GraphNode skRoot)
        {
            r.RaytracedMaterial = sk.RaytracedMaterial;
            r.RenderKind = skRoot.RenderKind;
            r.UseODO = skRoot.UseODO;
            r.EnvironmentMapping = skRoot.EnvironmentMapping;
            r.IsSkeletal = true;
            r.IsMoving = skRoot.Moving;
            r.IsStatic = skRoot.IsStatic || skRoot.PhysicsType == PhysicsType.Terrain;
            // Prefer owning GameNode (CharGuard1) — runtime mesh roots default Static and are not saved.
            r.MovementType = ResolveMovementType(skRoot);
            r.BoneOffset = sk.BoneOffset;
            r.SkeletalComp = sk;
            r.CastShadows = skRoot.CastShadows;
            r.ExcludeFromBloom = !skRoot.RenderInBloom;
            if (sk.Mesh != null)
            {
                r.WorldAABB = MeshPickUtility.ComputeApproxWorldBoundsFromBones(sk, sk.Mesh);
                sk.WorldAABB = r.WorldAABB;
            }
        }

        /// <summary>Thread-safe for distinct EntityIDs: refresh transform / material / AABB.</summary>
        private static void RefreshRenderableEcsEntity(NodeComponent component, ECSRegistry ecs, bool structureDirty)
        {
            if (component.Owner == null || !component.IsEnabled
                || !GraphNode.IsEffectivelyVisible(component.Owner))
            {
                SoftDeactivateRenderableEntity(component, ecs);
                return;
            }
            if (component.EntityID < 0 || !ecs.EntityActive[component.EntityID])
                return;

            if (component is StaticMeshComponent smc)
            {
                ref var r = ref ecs.Renderables[component.EntityID];
                // Moving settle can change without HasMoved — always keep the flag current.
                r.IsMoving = smc.Owner.Moving;
                r.MovementType = ResolveMovementType(smc.Owner);
                // RenderKind / materials / flags must sync every bake. Property edits only set
                // Graph.IsDirty (not StructureDirty / HasMoved); skipping them left Raytraced
                // stuck as Rasterizer in ECS so HasAnyRTNodes stayed false and hybrid never ran.
                r.Material = smc.Material;
                r.RaytracedMaterial = smc.RaytracedMaterial;
                r.Mesh = smc.Mesh;
                r.RenderKind = smc.Owner.RenderKind;
                r.UseODO = smc.Owner.UseODO;
                r.EnvironmentMapping = smc.Owner.EnvironmentMapping;
                r.IsSkeletal = false;
                // Carried nodes move every frame, so they belong in the dynamic GPU BVH forest.
                r.IsStatic = (smc.Owner.IsStatic || smc.Owner.PhysicsType == PhysicsType.Terrain) && !smc.Owner.BvhLocalMotion;
                r.SkeletalComp = null;
                r.CastShadows = smc.CastShadows && smc.Owner.CastShadows;
                r.ExcludeFromBloom = !smc.Owner.RenderInBloom;
                r.GpuInstanceGridCount = Math.Max(1, smc.GpuInstanceGridCount);
                r.GpuInstanceSpacing = smc.GpuInstanceSpacing > 1e-4f ? smc.GpuInstanceSpacing : 2.5f;

                if (!smc.Owner.HasMoved && !structureDirty)
                    return;

                // StructureDirty must refresh WorldMatrix too — TLAS used a stale transform
                // while WorldAABB was updated from Owner, so Full-RT missed beside the city.
                if (smc.Owner.HasMoved || structureDirty)
                {
                    ref var transform = ref ecs.Transforms[component.EntityID];
                    if (smc.Owner.HasMoved)
                        transform.PrevMatrix = transform.WorldMatrix;
                    transform.WorldMatrix = smc.Owner.WorldMatrix;
                    transform.IsDirty = true;
                    if (r.CastShadows && smc.Owner.HasMoved)
                        NotifyShadowPoseChanged(smc.Owner.MovementType);
                }
                if (smc.Mesh != null && (smc.Owner.HasMoved || structureDirty))
                {
                    r.WorldAABB = r.GpuInstanceGridCount > 1
                        ? GpuInstanceGrid.ExpandWorldAabb(smc.Mesh.LocalAABB, smc.Owner.WorldMatrix, r.GpuInstanceGridCount, r.GpuInstanceSpacing)
                        : smc.Mesh.LocalAABB.Transform(smc.Owner.WorldMatrix);
                }
                return;
            }

            if (component is SkeletalMeshComponent sk)
            {
                // Skeletal AABBs depend on bone poses (may animate without root HasMoved).
                GraphNode skRoot = MeshPickUtility.GetPickRoot(sk);
                Matrix4 skWorld = skRoot.WorldMatrix;
                ref var transform = ref ecs.Transforms[component.EntityID];
                if (transform.WorldMatrix != skWorld)
                {
                    // Exact matrix compare catches bake float noise every frame. Shadow serials
                    // only bump on meaningful root motion (~2 cm / ~2°) so Dynamic chars do not
                    // wipe CSM/spot caches or force VSM dynamic pages while idle-animating.
                    bool shadowMoved = ShadowRootPoseMeaningfullyChanged(transform.WorldMatrix, skWorld);
                    transform.PrevMatrix = transform.WorldMatrix;
                    transform.WorldMatrix = skWorld;
                    transform.IsDirty = true;
                    if (skRoot.CastShadows && shadowMoved)
                        NotifyShadowPoseChanged(skRoot.MovementType);
                }
                ref var r = ref ecs.Renderables[component.EntityID];
                r.Material = sk.Material;
                r.RaytracedMaterial = sk.RaytracedMaterial;
                r.Mesh = sk.Mesh;
                r.RenderKind = skRoot.RenderKind;
                r.UseODO = skRoot.UseODO;
                r.EnvironmentMapping = skRoot.EnvironmentMapping;
                r.IsSkeletal = true;
                r.IsMoving = skRoot.Moving;
                r.IsStatic = skRoot.IsStatic || skRoot.PhysicsType == PhysicsType.Terrain;
                r.MovementType = ResolveMovementType(skRoot);
                r.BoneOffset = sk.BoneOffset;
                r.SkeletalComp = sk;
                r.CastShadows = skRoot.CastShadows;
                r.ExcludeFromBloom = !skRoot.RenderInBloom;
                if (sk.Mesh != null)
                {
                    r.WorldAABB = MeshPickUtility.ComputeApproxWorldBoundsFromBones(sk, sk.Mesh);
                    sk.WorldAABB = r.WorldAABB;
                }
            }
        }

        /// <summary>
        /// MovementType for ECS: prefer an owning <see cref="GameNode"/> so CharGuard1 Dynamic
        /// applies even when the skeletal mesh leaf still defaults to Static.
        /// </summary>
        private static MovementType ResolveMovementType(GraphNode node)
        {
            for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
            {
                if (n is GameNode)
                    return n.MovementType;
            }
            return node.MovementType;
        }

        /// <summary>~2 cm translation or ~2° rotation — matches raster traditional-map invalidation.</summary>
        private static bool ShadowRootPoseMeaningfullyChanged(Matrix4 prev, Matrix4 world)
        {
            Vector3 t0 = prev.ExtractTranslation();
            Vector3 t1 = world.ExtractTranslation();
            if ((t1 - t0).LengthSquared > 0.02f * 0.02f)
                return true;

            var q0 = prev.ExtractRotation();
            var q1 = world.ExtractRotation();
            float dot = MathF.Abs(q0.X * q1.X + q0.Y * q1.Y + q0.Z * q1.Z + q0.W * q1.W);
            return dot < 0.9995f;
        }

        // Key of the last entity-setup/live-set pass (see BakeToECSCore).
        private ECSRegistry? _bakeKeyEcs;
        private int _bakeKeyChildVersion = -1;
        private int _bakeKeyVisibilitySerial = -1;
        private int _bakeKeyRootCount = -1;
        private int _bakeKeyRenderableCount = -1;

        // Lights known to this graph (every GameLight3D under the roots, hidden or not). Rebuilt only when the light
        // structure changes, so a bake does not walk the whole graph to find the lights.
        private readonly List<GameLight3D> _lightRegistry = new();
        private int _lightRegistryVersion = -1;
        private int _lightRegistryRootCount = -1;

        /// <summary>Marks the light registry stale. Called whenever nodes or components are added or removed.</summary>
        internal void BumpLightStructure() => LightStructureVersion++;

        /// <summary>Incremented on any node or component structure change under this graph.</summary>
        internal int LightStructureVersion { get; private set; }

        private void RefreshLightRegistry()
        {
            if (_lightRegistryVersion == LightStructureVersion && _lightRegistryRootCount == Roots.Count)
                return;
            _lightRegistry.Clear();
            for (int i = 0; i < Roots.Count; i++)
                CollectLightsRecursive(Roots[i]);
            _lightRegistryVersion = LightStructureVersion;
            _lightRegistryRootCount = Roots.Count;
        }

        private void CollectLightsRecursive(GraphNode node)
        {
            var light = node.GetComponent<GameLight3D>();
            if (light != null)
                _lightRegistry.Add(light);
            foreach (var child in node.GraphChildren)
                CollectLightsRecursive(child);
        }

        private void ApplyLightToEcs(GameLight3D light, GraphNode node, ECSRegistry ecs)
        {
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
                    // Use the light node's world forward (not light.Direction â†’ Owner?.Forward),
                    // so a missing Owner cannot fall back to -Z and leave decks unlit while walls catch the sun.
                    ecs.Lights[light.EntityID].Direction = node.Forward;
                    ecs.Lights[light.EntityID].InnerAngle = light.InnerAngle;
                    ecs.Lights[light.EntityID].OuterAngle = light.OuterAngle;
                    ecs.Lights[light.EntityID].ShadowResolution = light.ShadowResolution;
                    ecs.Lights[light.EntityID].SoftShadows = light.Smooth;
                    ecs.Lights[light.EntityID].SoftShadowsQuality = light.SoftShadowsQuality;
                    ecs.Lights[light.EntityID].ShadowBias = light.ShadowBias;
                    ecs.Lights[light.EntityID].Mobility = light.Mobility;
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
        }

        private static void PurgeNodeLightsRecursive(GraphNode node, ECSRegistry ecs)
        {
            var light = node.GetComponent<GameLight3D>();
            if (light != null)
                RemoveNodeLightFromEcs(light, ecs);

            foreach (var child in node.GraphChildren)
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
