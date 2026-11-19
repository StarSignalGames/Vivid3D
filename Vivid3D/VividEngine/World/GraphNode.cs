using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using Vivid3D.Audio;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Linq;
using Vivid3D.Graphs;
using Vivid3D.UI;
using JoltPhysicsSharp;
using System.ComponentModel;

namespace Vivid3D.World
{
    public readonly struct CollisionContact
    {
        /// <summary>World-space centre of the contact patch.</summary>
        public Vector3 Point { get; init; }
        public Vector3 Normal { get; init; }

        /// <summary>
        /// Overlap along <see cref="Normal"/>. Negative for speculative contacts (touching
        /// this step but not yet overlapping) — useful to ignore grazing hits.
        /// </summary>
        public float PenetrationDepth { get; init; }

        /// <summary>
        /// Pre-impact closing speed used for FX thresholds, in m/s. For new contacts this uses
        /// the linear velocity captured before the physics step; persisted contacts use current speed.
        /// </summary>
        public float ImpactStrength { get; init; }
    }

    public enum RenderKind
    {
        Rasterizer,
        Raytraced,
        RasterizerRT
    }

    public enum TransformSpace
    {
        World,
        Local
    }

    public enum ProceduralPrimitiveType
    {
        None,
        Cube,
        Sphere,
        Plane,
        Torus,
        Capsule,
        Pyramid,
        /// <summary>Subdivided XZ grid mesh (not a lattice of cubes).</summary>
        Grid
    }

    /// <summary>
    /// Which point-light shadow cube this node is drawn into.
    /// Static is cached until that face's static casters change or the light moves.
    /// Dynamic is redrawn when this node moves or the light moves.
    /// </summary>
    public enum MovementType
    {
        Static,
        Dynamic
    }

    public enum PhysicsType
    {
        Cube,
        Sphere,
        Capsule,
        TriMesh,
        Convex,
        /// <summary>Jolt height-field collider. Built from <see cref="TerrainData"/> on Play (always static).</summary>
        Terrain,
        /// <summary>Wheeled vehicle: the node is the chassis (a convex hull of its non-wheel meshes) and its wheel pivots become a Jolt vehicle on Play. See GraphNode.Vehicle.cs.</summary>
        Vehicle,
        None
    }

    /// <summary>
    /// Collision shape used for Use / RMB interaction targeting (not physics).
    /// </summary>
    public enum InteractionCollisionType
    {
        /// <summary>World-axis AABB of the node's mesh bounds.</summary>
        Cube,
        /// <summary>Triangle mesh pick (default / previous behavior).</summary>
        Tris,
        /// <summary>Convex hull of the node's mesh vertices.</summary>
        Convex
    }

    public partial class GraphNode : GameObject
    {
        private Vector3 _localPosition = Vector3.Zero;
        private Matrix4 _localRotation = Matrix4.Identity;
        private Vector3 _localScale = Vector3.One;
        private Matrix4 _localMatrix = Matrix4.Identity;
        private bool _localMatrixDirty = true;
        private int _renderableCount = 0;

        private Vector3 _eulerRotation = Vector3.Zero;

        private Vector3 ExtractEulerAngles(Matrix4 matrix)
        {
            float pitch = (float)Math.Asin(-Math.Clamp(matrix.M32, -1f, 1f));
            float yaw = 0f;
            float roll = 0f;

            if (Math.Abs(matrix.M32) < 0.99999f)
            {
                yaw = (float)Math.Atan2(matrix.M31, matrix.M33);
                roll = (float)Math.Atan2(matrix.M12, matrix.M22);
            }
            else
            {
                yaw = (float)Math.Atan2(-matrix.M13, matrix.M11);
                roll = 0f;
            }

            return new Vector3(
                MathHelper.RadiansToDegrees(pitch),
                MathHelper.RadiansToDegrees(yaw),
                MathHelper.RadiansToDegrees(roll)
            );
        }

        private RenderKind _renderKind = RenderKind.Rasterizer;
        private bool _useODO;
        private bool _environmentMapping = true;
        private bool _castShadows = true;
        private MovementType _movementType = MovementType.Static;
        private bool _interaction;
        private bool _carryable;
        private bool _pickupable;

        [ShowInEditor]
        [Category("Rendering")]
        public RenderKind RenderKind
        {
            get => _renderKind;
            set
            {
                if (_renderKind != value)
                {
                    _renderKind = value;
                    foreach (var child in GraphChildren)
                    {
                        child.RenderKind = value;
                    }
                    if (Graph != null)
                    {
                        // Do NOT set StructureDirty (full ECS clear + RebuildBVH) and do NOT
                        // InvalidateAllCaches (waits on the in-flight RT task — freezes the UI
                        // when TraceRays/fence is slow). Bake syncs RenderKind; soft pool
                        // rebuild runs on the next render frame without a UI-thread join.
                        Graph.IsDirty = true;
                        GameRenderer.NotifyRenderKindChanged();
                    }
                }
            }
        }

        /// <summary>
        /// When true, this node may use the ODO continuous cluster LOD path (if scene ODO is enabled).
        /// Off by default — imported models and new nodes start without ODO.
        /// </summary>
        [ShowInEditor]
        [Category("Rendering")]
        public bool UseODO
        {
            get => _useODO;
            set
            {
                if (_useODO != value)
                {
                    _useODO = value;
                    foreach (var child in GraphChildren)
                    {
                        child.UseODO = value;
                    }
                    if (Graph != null)
                    {
                        Graph.IsDirty = true;
                        GameRenderer.InvalidateAllCaches();
                    }
                }
            }
        }

        /// <summary>
        /// When true, PBR shading includes split-sum IBL (irradiance + specular env).
        /// On by default — matches Sketchfab-style HDR environment fill lighting.
        /// </summary>
        [ShowInEditor]
        [Category("Rendering")]
        public bool EnvironmentMapping
        {
            get => _environmentMapping;
            set
            {
                if (_environmentMapping != value)
                {
                    _environmentMapping = value;
                    foreach (var child in GraphChildren)
                    {
                        child.EnvironmentMapping = value;
                    }
                    if (Graph != null)
                    {
                        Graph.IsDirty = true;
                        GameRenderer.InvalidateAllCaches();
                    }
                }
            }
        }

        /// <summary>
        /// When false, meshes on this node (deferred PBR or MaterialForward) are skipped by
        /// point / directional / spot shadow casters.
        /// </summary>
        [ShowInEditor]
        [Category("Rendering")]
        [Description("When false, this node's meshes do not cast shadows for point, directional, or spot lights.")]
        public bool CastShadows
        {
            get => _castShadows;
            set
            {
                if (_castShadows != value)
                {
                    _castShadows = value;
                    foreach (var child in GraphChildren)
                        child.CastShadows = value;
                    if (Graph != null)
                    {
                        Graph.IsDirty = true;
                        GameRenderer.InvalidateAllCaches();
                    }
                }
            }
        }

        private bool _renderInBloom = true;

        /// <summary>
        /// When false, this node's emissive output is left out of the emissive bloom pass: it still glows on the surface
        /// but does not bleed light around itself. On by default.
        /// </summary>
        [ShowInEditor]
        [Category("Rendering")]
        [DisplayName("Render In Bloom")]
        [Description("When off, this node's emissive light is not added to the bloom glow (it still shows on the surface). Use it for HUD-like markers and overlays that must stay crisp.")]
        public bool RenderInBloom
        {
            get => _renderInBloom;
            set
            {
                if (_renderInBloom != value)
                {
                    _renderInBloom = value;
                    foreach (var child in GraphChildren)
                        child.RenderInBloom = value;
                    if (Graph != null)
                    {
                        Graph.IsDirty = true;
                        GameRenderer.InvalidateAllCaches();
                    }
                }
            }
        }

        /// <summary>
        /// Sole classifier for the static and dynamic point-light shadow cubes.
        /// </summary>
        [ShowInEditor]
        [Category("Rendering")]
        [DisplayName("Movement Type")]
        [Description("Static is drawn once into the cached point-light cube, and that face is redrawn only when its static casters change or the light moves. Dynamic is drawn into the mover cube when this node moves or the light moves.")]
        public MovementType MovementType
        {
            get => _movementType;
            set => SetMovementType(value, bubbleToGameNode: true);
        }

        /// <summary>
        /// Sets movement type. When <paramref name="bubbleToGameNode"/> is true and this node
        /// lives under a <see cref="GameNode"/> mesh tree, the GameNode is updated too so the
        /// value survives scene save (runtime mesh children are not serialized).
        /// </summary>
        internal void SetMovementType(MovementType value, bool bubbleToGameNode)
        {
            if (_movementType == value)
            {
                // Still push onto children so a GameNode Dynamic applies to a freshly loaded mesh.
                foreach (var child in GraphChildren)
                    child.SetMovementType(value, bubbleToGameNode: false);
                return;
            }

            _movementType = value;
            foreach (var child in GraphChildren)
                child.SetMovementType(value, bubbleToGameNode: false);

            if (bubbleToGameNode)
            {
                for (GraphNode? walk = Parent as GraphNode; walk != null; walk = walk.Parent as GraphNode)
                {
                    if (walk is GameNode gn)
                    {
                        gn.SetMovementType(value, bubbleToGameNode: false);
                        break;
                    }
                }
            }

            if (Graph != null)
            {
                Graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();
            }
        }

        /// <summary>
        /// When true, this node can be targeted by center-screen interaction prompts
        /// (Use key / RMB) and shows a "Use:" label when under the crosshair.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("When enabled, this node participates in Use/interact prompts when under the view center.")]
        public bool Interaction
        {
            get => _interaction;
            set => _interaction = value;
        }

        /// <summary>
        /// Max distance from the active camera to the aim hit point for interaction prompts / RMB Clicked().
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Maximum camera distance (world units) at which this node can be interacted with.")]
        [Range(0.1f, 100.0f)]
        public float InteractionRange { get; set; } = 3.0f;

        /// <summary>
        /// Shape used when aiming Use / RMB at this interactable: cube bounds, triangle mesh, or convex hull.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Collision used for Use/interact aim: Cube (bounds), Tris (mesh), or Convex (hull).")]
        public InteractionCollisionType InteractionCollision { get; set; } = InteractionCollisionType.Tris;

        /// <summary>
        /// When true, Entered / Clicked / DoubleClicked / Used on attached interactions share one fire,
        /// and Left fires at most once after Entered.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Limit Entered/Clicked/DoubleClicked/Used to a single combined fire, and Left to a single fire after Entered.")]
        public bool UseOnce { get; set; }

        /// <summary>
        /// When true, shows the "Use:{name}" prompt while this node is under the crosshair / aim pick.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Show the Use prompt when this interactable is under the crosshair.")]
        public bool DisplayInteraction { get; set; } = true;

        /// <summary>
        /// When true, the player can grab/carry this node (play-mode hover outline when aimed).
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Player can carry this node. In play mode, aiming at it draws a selection outline.")]
        public bool Carryable
        {
            get => _carryable;
            set => _carryable = value;
        }

        /// <summary>
        /// When true, this node is a world pickup (inventory). Play-mode hover outline when aimed.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("World pickup item. In play mode, aiming at it draws a selection outline.")]
        public bool Pickupable
        {
            get => _pickupable;
            set => _pickupable = value;
        }

        /// <summary>True when center-aim should track this node for Use and/or hover outline.</summary>
        public bool IsAimHoverTarget => Interaction || Carryable || Pickupable;

        /// <summary>True when play mode should draw the Deus Ex-style hover outline on this node.</summary>
        public bool WantsPlayHoverOutline => Carryable || Pickupable;

        /// <summary>
        /// Held viewmodel. This node and its children are left out of mesh and physics picks
        /// so the crosshair ray cannot hit them or stop on them. Not saved.
        /// </summary>
        [Browsable(false)]
        public bool OmitFromScenePick { get; set; }

        /// <summary>True when this node or an ancestor is <see cref="OmitFromScenePick"/>.</summary>
        public bool IsOmittedFromScenePick
        {
            get
            {
                for (GraphNode? n = this; n != null; n = n.Parent as GraphNode)
                {
                    if (n.OmitFromScenePick)
                        return true;
                }
                return false;
            }
        }

        /// <summary>Cached local-space convex hull faces for <see cref="InteractionCollisionType.Convex"/> picking.</summary>
        internal Vector3[]? InteractionHullLocalFaces;
        internal int InteractionHullMeshVertexCount = -1;

        [ShowInEditor]
        [Category("Physics")]
        [Description("Collider kind. Terrain uses a Jolt height field built from the heightmap on Play.")]
        public PhysicsType PhysicsType { get; set; } = PhysicsType.None;

        [ShowInEditor]
        [Category("Physics")]
        [DisplayName("Is Static")]
        [Description("Static for physics and lightmaps. Only static meshes receive baked lightmaps; non-static stay real-time lit.")]
        public bool IsStatic { get; set; } = false;

        /// <summary>Capsule radius used when <see cref="PhysicsType"/> is <see cref="PhysicsType.Capsule"/> (meters, times local scale).</summary>
        [ShowInEditor]
        [Category("Physics")]
        [Description("Capsule radius for character / capsule colliders.")]
        public float CapsuleRadius { get; set; } = 0.35f;

        /// <summary>Cylinder height between capsule hemispheres (excludes caps).</summary>
        [ShowInEditor]
        [Category("Physics")]
        [Description("Capsule cylinder height (excluding hemisphere caps).")]
        public float CapsuleCylinderHeight { get; set; } = 1.1f;

        [ShowInEditor]
        [Category("Physics")]
        [DisplayName("Weight")]
        [Description("Kilograms. 0 keeps the mass computed from the shape. The player is 80 kg, so a value near that resists being pushed.")]
        [Range(0.0f, 200.0f)]
        public float Mass { get; set; }

        [ShowInEditor]
        [Category("Physics")]
        [Description("Friction against other surfaces.")]
        [Range(0.0f, 1.0f)]
        public float Friction { get; set; } = 0.2f;

        [ShowInEditor]
        [Category("Physics")]
        [Description("How much energy is retained in a bounce (0 = dead stop, 1 = fully elastic).")]
        [Range(0.0f, 1.0f)]
        public float Restitution { get; set; } = 0.6f;

        [ShowInEditor]
        [AuthoringProperty]
        [Category("Physics")]
        [Description("One-shot particle FX played at the contact point when this body collides. Leave empty to disable. Burst/one-shot templates work best.")]
        public string CollisionFxPath
        {
            get => _collisionFxPath;
            set
            {
                string next = value ?? "";
                if (next.Length == 0 || ParticleFXNode.IsParticleFxPath(next))
                {
                    _collisionFxPath = next;
                    if (next.Length > 0)
                        ParticleFxDocumentSerializer.Precache(next);
                }
                else
                    Console.WriteLine(
                        $"[GraphNode] Rejected non-particle CollisionFxPath '{next}' on '{Name}'.");
            }
        }
        private string _collisionFxPath = "";

        [ShowInEditor]
        [AuthoringProperty]
        [Category("Physics")]
        [DisplayName("Collision Sound")]
        [Description("One-shot 3D sound played at the contact point when this body collides. Drag a .wav or .mp3 from the content browser. Leave empty to disable.")]
        public string CollisionSoundPath
        {
            get => _collisionSoundPath;
            set
            {
                string next = value ?? "";
                if (next.Length == 0 || SoundNode.IsAudioPath(next))
                {
                    _collisionSoundPath = next;
                    if (next.Length > 0)
                        GameSound.PrecacheShared(next);
                }
                else
                {
                    Console.WriteLine(
                        $"[GraphNode] Rejected non-audio CollisionSoundPath '{next}' on '{Name}'.");
                }
            }
        }
        private string _collisionSoundPath = "";

        [ShowInEditor]
        [AuthoringProperty]
        [Category("Physics")]
        [Description("Minimum seconds between collision FX spawns on this node.")]
        [Range(0.0f, 2.0f)]
        public float CollisionFxCooldown { get; set; } = 0.15f;

        [ShowInEditor]
        [AuthoringProperty]
        [Category("Physics")]
        [Description("When enabled, suppress new collision FX until Collision FX Cooldown elapses. When disabled, spawn exactly once for each new contact.")]
        public bool UseCollisionFxCooldown { get; set; } = true;

        [ShowInEditor]
        [AuthoringProperty]
        [Category("Physics")]
        [Description("Minimum impact strength required to spawn collision particle FX, measured as closing speed in metres per second. Does not affect collision sound (sound always plays and is volume/pitch modulated). 0 accepts every FX impact.")]
        [Range(0.0f, 50.0f)]
        public float CollisionFxMinimumImpactStrength { get; set; }

        /// <summary>
        /// Writes one console line per collision FX spawn (contact point, node position, depth).
        /// Set false to silence.
        /// </summary>
        public static bool LogCollisionFxSpawns { get; set; }

        private float _collisionFxCooldownRemaining;

        /// <summary>
        /// When true, the Jolt body may only translate (no simulated rotation).
        /// Used by character controllers that drive yaw manually.
        /// </summary>
        [Browsable(false)]
        public bool FreezePhysicsRotation { get; set; } = false;

        // ---- Runtime physics tuning (not serialized; applied when the Jolt body is created) ----

        /// <summary>Multiplier on world gravity for this body. 0 = weightless (space). Default 1.</summary>
        [Browsable(false)]
        public float PhysicsGravityScale { get; set; } = 1f;

        /// <summary>Linear damping (1/s). Negative = leave the engine default. 0 = no drag (space).</summary>
        [Browsable(false)]
        public float PhysicsLinearDamping { get; set; } = -1f;

        /// <summary>Angular damping (1/s). Negative = leave the engine default. 0 = spins until stopped.</summary>
        [Browsable(false)]
        public float PhysicsAngularDamping { get; set; } = -1f;

        /// <summary>Restrict the body to the XZ plane: translate in X/Z and turn about Y only (top-down space).</summary>
        [Browsable(false)]
        public bool PhysicsPlanarXZ { get; set; } = false;

        /// <summary>
        /// Radius (world units) of a <see cref="PhysicsType.Sphere"/> body. 0 or less = take it from the node's mesh
        /// (the first mesh's local bounds times the node's scale, which misses any scale or rotation on the model's
        /// inner nodes). A game that knows the real radius sets it, so a nested model gets a sphere that fits.
        /// </summary>
        [Browsable(false)]
        public float PhysicsSphereRadius { get; set; } = 0f;

        /// <summary>
        /// World Y the physics body is created at, instead of the node's own Y (null = the node's Y). For a static
        /// body in a top-down game whose play plane is not at the node's height: a planet drawn below the plane still
        /// needs its collision sphere centred ON the plane, or the sphere's cross-section there is smaller than the
        /// visible disc (and vanishes altogether when the sphere does not reach the plane).
        /// </summary>
        [Browsable(false)]
        public float? PhysicsBodyWorldY { get; set; }

        [Browsable(false)]
        public BodyID? PhysicsBodyID { get; set; }

        [Browsable(false)]
        public ushort CollisionLayer { get; set; } = 1;

        private string _folderName = "";

        /// <summary>
        /// Optional editor layer label. Empty = scene-graph root list.
        /// Root nodes that share the same name are grouped under a Layer row in the Scene Graph.
        /// Does not change transform parent/child hierarchy. Serialized as FolderName for compatibility.
        /// </summary>
        [ShowInEditor]
        [Category("General")]
        [DisplayName("Layer")]
        [Description("Scene Graph layer grouping (empty = ungrouped). Does not change hierarchy.")]
        public string FolderName
        {
            get => _folderName;
            set
            {
                string next = value ?? "";
                if (string.Equals(_folderName, next, StringComparison.Ordinal))
                    return;
                _folderName = next;
                Graph?.BumpStructureVersion();
            }
        }

        /// <summary>
        /// When set, scene load recreates the procedural mesh via <see cref="PrefabGen"/>.
        /// </summary>
        [Browsable(false)]
        public ProceduralPrimitiveType ProceduralPrimitive { get; set; } = ProceduralPrimitiveType.None;

        /// <summary>
        /// Optional .cs rasterizer material for <see cref="ProceduralPrimitive"/> nodes.
        /// Saved in the scene next to the primitive type and applied after mesh rebuild on load.
        /// </summary>
        [Browsable(false)]
        public string? ProceduralRasterizerMaterialPath { get; set; }

        private bool _isVisible = true;

        [ShowInEditor]
        [Category("General")]
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                NotifySceneGraphStateChanged(this);
            }
        }

        /// <summary>
        /// Scene-graph active flag. Setting this marks the graph structure dirty so renderables
        /// and ECS entities resync (same as <see cref="NotifySceneGraphStateChanged"/>).
        /// </summary>
        [ShowInEditor]
        [Category("General")]
        [Description("Whether this object is currently active and processing updates/rendering.")]
        public new bool IsActive
        {
            get => base.IsActive;
            set
            {
                if (base.IsActive == value) return;
                base.IsActive = value;
                if (value)
                {
                    // Becoming active is not travel. A fresh baseline keeps the bridge
                    // in the rain height map instead of flickering out for a second.
                    _movingPoseInitialized = false;
                    _movingInitFrame = -1;
                    _movingHoldSeconds = 0f;
                    Moving = false;
                }
                NotifySceneGraphStateChanged(this);
            }
        }

        private int _effVisSerial = int.MinValue;
        private bool _effVisCached;

        /// <summary>
        /// True when <paramref name="node"/> and every GraphNode ancestor are
        /// <see cref="IsActive"/> and <see cref="IsVisible"/>, and no Scene Graph
        /// layer in the node's nest chain has render disabled (parent layer off wins).
        /// Used by render/light/particle paths so hiding a parent silences the whole subtree.
        /// Cached per node until <see cref="GameGraph.EffectiveVisibilitySerial"/> changes.
        /// </summary>
        public static bool IsEffectivelyVisible(GraphNode? node)
        {
            if (node == null)
                return false;

            var graph = node.Graph;
            int serial = graph?.EffectiveVisibilitySerial ?? 0;
            if (node._effVisSerial == serial)
                return node._effVisCached;

            bool value = true;
            GraphNode? n = node;
            while (n != null)
            {
                if (!n.IsActive || !n.IsVisible)
                {
                    value = false;
                    break;
                }
                n = n.Parent as GraphNode;
            }
            if (value && graph != null && !graph.IsNodeLayerVisible(node))
                value = false;

            node._effVisSerial = serial;
            node._effVisCached = value;
            return value;
        }

        /// <summary>
        /// True when the node has physics enabled and no ancestor Scene Graph layer
        /// has physics disabled (off wins up the layer nest).
        /// </summary>
        public static bool IsEffectivelyPhysicsEnabled(GraphNode? node)
        {
            if (node == null || !node.PhysicsEnabled)
                return false;
            var graph = node.Graph;
            return graph == null || graph.IsNodeLayerPhysicsEnabled(node);
        }

        /// <summary>
        /// True when the node has update enabled and no ancestor Scene Graph layer
        /// has update disabled (off wins up the layer nest).
        /// </summary>
        public static bool IsEffectivelyUpdateEnabled(GraphNode? node)
        {
            if (node == null || !node.UpdateEnabled)
                return false;
            var graph = node.Graph;
            return graph == null || graph.IsNodeLayerUpdateEnabled(node);
        }

        /// <summary>
        /// Scene Graph icon state for physics: own flag, every GraphNode ancestor, and layer nest.
        /// Display-only — does not change stored child flags.
        /// </summary>
        public static bool IsDisplayedPhysicsEnabled(GraphNode? node)
        {
            GraphNode? n = node;
            while (n != null)
            {
                if (!n.PhysicsEnabled)
                    return false;
                n = n.Parent as GraphNode;
            }
            if (node == null)
                return false;
            var graph = node.Graph;
            return graph == null || graph.IsNodeLayerPhysicsEnabled(node);
        }

        /// <summary>
        /// Scene Graph icon state for update: own flag, every GraphNode ancestor, and layer nest.
        /// Display-only — does not change stored child flags.
        /// </summary>
        public static bool IsDisplayedUpdateEnabled(GraphNode? node)
        {
            GraphNode? n = node;
            while (n != null)
            {
                if (!n.UpdateEnabled)
                    return false;
                n = n.Parent as GraphNode;
            }
            if (node == null)
                return false;
            var graph = node.Graph;
            return graph == null || graph.IsNodeLayerUpdateEnabled(node);
        }

        /// <summary>
        /// Scene Graph eye icon: same as <see cref="IsEffectivelyVisible"/> (parent nodes + layers).
        /// </summary>
        public static bool IsDisplayedVisible(GraphNode? node) => IsEffectivelyVisible(node);

        /// <summary>
        /// Call after toggling active/visible state so AllRenderables, BVH, and ECS resync.
        /// </summary>
        public static void NotifySceneGraphStateChanged(GraphNode node)
        {
            if (node == null) return;

            // Invalidate effective visibility BEFORE Particle FX sync. Otherwise children
            // still return a stale cached "visible" and GPU emitters stay registered /
            // keep simulating after a parent IsActive / IsVisible turn-off.
            var graph = node.Graph;
            if (graph != null)
            {
                graph.InvalidateEffectiveVisibilityCache();
                graph.StructureDirty = true;
                graph.IsDirty = true;
                graph.InvalidateBVH();
            }

            // Bust per-node caches on this subtree too (covers Graph==null / serial 0 stalls).
            BustEffectiveVisibilityCacheRecursive(node);

            ParticleFXNode.NotifyVisibilityChanged(node);
        }

        /// <summary>
        /// Enable/disable mesh components under <paramref name="node"/> without
        /// <see cref="NotifySceneGraphStateChanged"/> (no StructureDirty / ECS clear).
        /// Use for pooled projectiles / soft hide — BakeToECS respects <see cref="NodeComponent.IsEnabled"/>.
        /// </summary>
        public static void SetSubtreeMeshComponentsEnabled(GraphNode node, bool enabled)
        {
            if (node == null)
                return;
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent or SkeletalMeshComponent or WaterComponent)
                    comp.IsEnabled = enabled;
            }
            foreach (var child in node.GraphChildren)
            {
                if (child is GraphNode gn)
                    SetSubtreeMeshComponentsEnabled(gn, enabled);
            }
        }

        private static void BustEffectiveVisibilityCacheRecursive(GraphNode node)
        {
            node._effVisSerial = int.MinValue;
            foreach (var child in node.GraphChildren)
                BustEffectiveVisibilityCacheRecursive(child);
        }

        [ShowInEditor]
        [Category("Physics")]
        [Description("When false, no physics body is created for this node even if Physics Type is set.")]
        public bool PhysicsEnabled { get; set; } = true;

        /// <summary>When false, <see cref="OnUpdate"/> is skipped. Hidden from the editor — prefer scripts / IsActive.</summary>
        [Browsable(false)]
        public bool UpdateEnabled { get; set; } = true;

        private HashSet<string>? _gameplayTags;

        /// <summary>Gameplay tags for FindNodesWithTag / HasTag queries (e.g. Enemy).</summary>
        public IReadOnlyCollection<string> GameplayTags =>
            (IReadOnlyCollection<string>?)_gameplayTags ?? Array.Empty<string>();

        /// <summary>
        /// Editor/scene alias for <see cref="GameplayTags"/>. Setting replaces the set.
        /// </summary>
        [ShowInEditor]
        [Category("General")]
        [DisplayName("Tags")]
        [Description("String tags identifying this node (Enemy, Interactable, …).")]
        public List<string> Tags
        {
            get => _gameplayTags != null ? new List<string>(_gameplayTags) : new List<string>();
            set
            {
                ClearTags();
                if (value == null)
                    return;
                for (int i = 0; i < value.Count; i++)
                    AddTag(value[i]);
            }
        }

        public void AddTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return;
            _gameplayTags ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _gameplayTags.Add(tag.Trim());
        }

        public void RemoveTag(string tag) => _gameplayTags?.Remove(tag);

        public bool HasTag(string tag) =>
            !string.IsNullOrWhiteSpace(tag) && _gameplayTags != null && _gameplayTags.Contains(tag);

        public void ClearTags() => _gameplayTags?.Clear();

        public virtual void OnCollisionEntered(GraphNode other, in CollisionContact contact)
        {
            if (!PhysicsEnabled)
                return;

            bool wantsFx = !string.IsNullOrWhiteSpace(CollisionFxPath);
            bool wantsSound = !string.IsNullOrWhiteSpace(CollisionSoundPath);
            if (!wantsFx && !wantsSound)
                return;

            if (wantsSound)
            {
                CurrentScene.PlayCollisionSoundAt(CollisionSoundPath, contact.Point, contact.ImpactStrength);
            }

            if (!wantsFx)
                return;

            if (contact.ImpactStrength < MathF.Max(0f, CollisionFxMinimumImpactStrength))
                return;
            if (UseCollisionFxCooldown && _collisionFxCooldownRemaining > 0f)
                return;

            if (LogCollisionFxSpawns)
            {
                Console.WriteLine($"[CollisionFX] {Name} hit {other.Name} — contact {contact.Point} " +
                                  $"(node at {WorldPosition}, strength {contact.ImpactStrength:0.###} m/s, " +
                                  $"depth {contact.PenetrationDepth:0.####}) → {CollisionFxPath}");
            }

            if (CurrentScene.PlayFX(CollisionFxPath, contact.Point) != null && UseCollisionFxCooldown)
                _collisionFxCooldownRemaining = MathF.Max(0f, CollisionFxCooldown);
        }

        [Browsable(false)]
        public bool IsArmatureNode { get; set; } = false;

        [Browsable(false)]
        public Matrix4 OffsetRotationMatrix { get; set; } = Matrix4.Identity;

        [Browsable(false)]
        public bool BVHDirty { get; private set; } = true;

        /// <summary>
        /// Set while this node is carried by the player (held/bagged weapon). Its renderables move every
        /// frame with the camera; when true, a move refits just their BVH leaves instead of marking the
        /// whole scene BVH dirty (which forced a full-graph refit every frame).
        /// </summary>
        [Browsable(false)]
        public bool BvhLocalMotion { get; set; }

        [Browsable(false)]
        public GameGraph? Graph { get; internal set; }

        [ShowInEditor]
        [Category("Transform")]
        public Vector3 LocalPosition { get => _localPosition; set { if (_localPosition != value) { _localPosition = value; MarkTransformDirty(); } } }

        /// <summary>
        /// 3D local position for scripting / Reflection bridges. Hides <see cref="GameObject.Position"/> (Vector2).
        /// </summary>
        [Browsable(false)]
        public new Vector3 Position
        {
            get => LocalPosition;
            set => LocalPosition = value;
        }

        Vector4 _meshTint = Vector4.One;

        /// <summary>Albedo tint applied to child mesh materials (scripting / Resonance).</summary>
        [Browsable(false)]
        public Vector4 Tint
        {
            get => _meshTint;
            set
            {
                _meshTint = value;
                ApplyMeshTint(value);
            }
        }

        void ApplyMeshTint(Vector4 color)
        {
            foreach (var child in Children)
            {
                if (child is not StaticMeshComponent smc || smc.Material == null)
                    continue;
                if (smc.Material is MaterialPBR pbr)
                    pbr.AlbedoColor = color;
                else if (smc.Material is MaterialStandard ms)
                    ms.AlbedoColor = color;
                smc.HasCustomMaterial = true;
            }
        }
        
        [Browsable(false)]
        public Matrix4 LocalRotation 
        { 
            // Armature LocalMatrix is _localRotation * Offset. Animation writes _localRotation
            // (Offset stays identity after import). Serializing Offset alone saved Identity and
            // play-stop left the animated locals in place — gun out of the hand.
            get => IsArmatureNode ? (_localRotation * OffsetRotationMatrix) : _localRotation; 
            set 
            { 
                if (IsArmatureNode)
                {
                    // Keep the product in _localRotation and clear Offset so restore / property
                    // edits match what LocalMatrix and SetLocalRotationFromAnimation use.
                    if (_localRotation != value || OffsetRotationMatrix != Matrix4.Identity)
                    {
                        _localRotation = value;
                        OffsetRotationMatrix = Matrix4.Identity;
                        MarkTransformDirty();
                        _eulerRotation = ExtractEulerAngles(value);
                    }
                }
                else
                {
                    if (_localRotation != value) 
                    { 
                        _localRotation = value; 
                        MarkTransformDirty();
                        _eulerRotation = ExtractEulerAngles(value);
                    }
                }
            } 
        }

        [ShowInEditor]
        [Category("Transform")]
        [Description("Local rotation in Euler angles (degrees).")]
        public Vector3 EulerRotation
        {
            get => _eulerRotation;
            set
            {
                if (_eulerRotation != value)
                {
                    _eulerRotation = value;
                    float pitch = MathHelper.DegreesToRadians(value.X);
                    float yaw = MathHelper.DegreesToRadians(value.Y);
                    float roll = MathHelper.DegreesToRadians(value.Z);
                    Matrix4 newRot = Matrix4.CreateRotationX(pitch) * Matrix4.CreateRotationY(yaw) * Matrix4.CreateRotationZ(roll);
                    if (IsArmatureNode)
                    {
                        _localRotation = newRot;
                        OffsetRotationMatrix = Matrix4.Identity;
                    }
                    else
                    {
                        _localRotation = newRot;
                    }
                    MarkTransformDirty();
                }
            }
        }

        [ShowInEditor]
        [Category("Transform")]
        public Vector3 LocalScale
        {
            get => _localScale;
            set
            {
                Vector3 sanitized = SanitizeScale(value);
                if (_localScale != sanitized)
                {
                    _localScale = sanitized;
                    MarkTransformDirty();
                }
            }
        }

        private void MarkTransformDirty()
        {
            _localMatrixDirty = true;
            HasMoved = true;
            // Bubble so GameGraph.UpdateAnimationMatrices sees motion on Roots.
            // Do not call Graph.InvalidateTransformCache() — that forced a second
            // bone/BVH pass concurrent with overlapped record (0xC0000409).
            for (GraphNode? p = Parent as GraphNode; p != null; p = p.Parent as GraphNode)
                p.HasMoved = true;
        }

        /// <summary>
        /// Near-zero scale (common while typing "0.2" in the properties panel) makes
        /// WorldMatrix singular and crashes skeletal skinning via <c>Inverted()</c>.
        /// </summary>
        private const float MinScaleComponent = 1e-4f;

        private static Vector3 SanitizeScale(Vector3 scale)
        {
            return new Vector3(
                SanitizeScaleComponent(scale.X),
                SanitizeScaleComponent(scale.Y),
                SanitizeScaleComponent(scale.Z));
        }

        private static float SanitizeScaleComponent(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v))
                return 1f;
            if (Math.Abs(v) < MinScaleComponent)
                return v < 0f ? -MinScaleComponent : MinScaleComponent;
            return v;
        }
        
        public void SetLocalRotationFromAnimation(Matrix4 value)
        {
            if (_localRotation != value)
            {
                _localRotation = value;
                _localMatrixDirty = true;
                NoteMoved();
                if (!IsArmatureNode)
                {
                    _eulerRotation = ExtractEulerAngles(value);
                }
            }
        }

        /// <summary>Raw <c>_localRotation</c> without multiplying <see cref="OffsetRotationMatrix"/>.</summary>
        public Matrix4 GetAnimationLocalRotation() => _localRotation;

        private string _logicGraphPath = "";

        /// <summary>Project-relative path to a <c>.lgraph</c> that runs on this node in Play mode.</summary>
        [ShowInEditor]
        [Category("General")]
        [Description("Logic graph (.lgraph) assigned to this node. On Tick / On Begin Play fire while the scene is playing.")]
        public string LogicGraphPath
        {
            get => _logicGraphPath;
            set
            {
                string next = value ?? "";
                if (!string.IsNullOrWhiteSpace(next))
                    next = ResourceManager.NormalizePath(next);
                if (string.Equals(_logicGraphPath, next, StringComparison.OrdinalIgnoreCase))
                    return;
                _logicGraphPath = next;
                LogicGraph = string.IsNullOrWhiteSpace(next)
                    ? null
                    : ResourceManager.LoadLogicGraph(next);
            }
        }

        [Browsable(false)]
        public EditorGraph? LogicGraph { get; set; }
        private LogicContext? _logicContext;

        [Browsable(false)]
        public bool IsPlaying { get; private set; }

        public void Move(Vector3 delta, TransformSpace space = TransformSpace.Local)
        {
            if (space == TransformSpace.Local)
            {
                LocalPosition += Vector3.TransformVector(delta, LocalRotation);
            }
            else
            {
                LocalPosition += delta;
            }
        }

        /// <summary>
        /// Ensure a StaticMeshComponent with a grid mesh (HostBridge / Resonance).
        /// Creates or replaces geometry when segment counts or size require it.
        /// </summary>
        public void EnsureGridMesh(int segmentsX = 16, int segmentsZ = 16, float size = 6f)
        {
            segmentsX = Math.Max(1, segmentsX);
            segmentsZ = Math.Max(1, segmentsZ);
            if (size <= 0f) size = 6f;

            var smc = GetComponent<StaticMeshComponent>();
            if (smc == null)
            {
                smc = AddComponent<StaticMeshComponent>();
                smc.Material = new MaterialPBR();
            }

            int wantVerts = (segmentsX + 1) * (segmentsZ + 1);
            if (smc.Mesh == null ||
                smc.Mesh.Vertices.Length != wantVerts ||
                ProceduralPrimitive != ProceduralPrimitiveType.Grid)
            {
                smc.Mesh = Mesh.CreateGrid(segmentsX, segmentsZ, size, size);
                ProceduralPrimitive = ProceduralPrimitiveType.Grid;
                if (smc.Material == null)
                    smc.Material = new MaterialPBR();
                VulkanRTManager.Current?.GetOrImportMesh(smc.Mesh);
                // Also register in the raster atlas on this (main) thread; the render thread cannot do it.
                VulkanRasterManager.FindForRt(VulkanRTManager.Current)?.PrewarmMeshOnMainThread(smc.Mesh);
            }
        }

        /// <summary>Current StaticMesh vertex positions (HostBridge / Resonance deformation).</summary>
        public Vector3[] GetMeshVertexPositions()
        {
            var mesh = GetComponent<StaticMeshComponent>()?.Mesh;
            if (mesh?.Vertices == null || mesh.Vertices.Length == 0)
                return Array.Empty<Vector3>();
            var a = new Vector3[mesh.Vertices.Length];
            for (int i = 0; i < a.Length; i++)
                a[i] = mesh.Vertices[i].Position;
            return a;
        }

        /// <summary>
        /// Write vertex positions to the StaticMesh and upload the dynamic host-visible VB
        /// (HostBridge / Resonance / any gameplay). Accepts OpenTK Vector3[] or RL List of
        /// Maths Vec3/Vec4 via CsReflectBridge.
        /// </summary>
        static int _positionWrites;

        public void SetMeshVertexPositions(Vector3[] positions)
        {
            var mesh = GetComponent<StaticMeshComponent>()?.Mesh;
            if (mesh == null || positions == null)
                return;

            // Steady state (mesh already uploaded as dynamic): write positions straight into the mapped vertex
            // buffer. The CPU Vertices copy is not updated here; bounds refresh every 60 writes.
            if (mesh.DynamicVertexStream && positions.Length == mesh.Vertices.Length &&
                VulkanRTManager.Current is { } rtFast && rtFast.TryWriteDynamicPositions(mesh, positions))
            {
                if (++_positionWrites % 60 == 0)
                    mesh.SetLocalBoundsFromPositions(positions);
                return;
            }

            if (positions.Length != mesh.Vertices.Length)
            {
                var full = new Vector3[mesh.Vertices.Length];
                for (int i = 0; i < full.Length; i++)
                    full[i] = mesh.Vertices[i].Position;
                int n = Math.Min(positions.Length, full.Length);
                for (int i = 0; i < n; i++)
                    full[i] = positions[i];
                positions = full;
            }

            mesh.ApplyDynamicVertexPositions(positions);
        }

        /// <summary>
        /// Return this node's mesh to the static path: clear the dynamic-stream flag and upload the full
        /// static vertex data once. Call after a deformation stops, so the renderer stops treating the
        /// mesh as deforming every frame.
        /// </summary>
        public void RestoreStaticMeshStream()
        {
            var mesh = GetComponent<StaticMeshComponent>()?.Mesh;
            if (mesh == null || !mesh.DynamicVertexStream)
                return;
            // The GPU holds the latest positions; bring the CPU copy up to date before the static upload.
            VulkanRTManager.Current?.TryReadDynamicPositions(mesh);
            mesh.DynamicVertexStream = false;
            VulkanRTManager.Current?.UpsertImportedMesh(mesh);
        }

        /// <summary>
        /// Write packed xyz(w) bytes (std430 stride, typically 16) to the StaticMesh and
        /// upload the dynamic host-visible VB. Project-wide deformation path for compute
        /// Write buffers, tools, or any packed source — not tied to a specific GClass.
        /// </summary>
        public void SetMeshVertexPositionsPacked(byte[] data, int count, int stride = 16)
        {
            var mesh = GetComponent<StaticMeshComponent>()?.Mesh;
            if (mesh == null || data == null)
                return;
            mesh.ApplyDynamicVertexPositionsPacked(data, count, stride);
        }

        /// <summary>
        /// After <paramref name="compute"/>.<c>Process</c>: apply a named Write buffer (packed)
        /// from that GClass instance to this mesh. Buffer names are defined by the GClass.
        /// </summary>
        public bool SetMeshFromComputeWrite(ResonanceLang.Runtime.RlObject compute, string bufferName)
        {
            if (compute == null || string.IsNullOrEmpty(bufferName))
                return false;
            if (!ResonanceLang.Gpu.RlGpuRuntime.TryGetWriteBuffer(compute, bufferName, out var blob))
                return false;
            SetMeshVertexPositionsPacked(blob.Data, blob.ElementCount, blob.Stride);
            return true;
        }

        /// <summary>
        /// Per GClass instance: when false, that instance's <c>Process</c> keeps Write buffers
        /// packed only (no RL List unpack). Pair with <see cref="SetMeshFromComputeWrite"/>.
        /// </summary>
        public void SetComputeWriteUnpack(ResonanceLang.Runtime.RlObject compute, bool unpackToScriptLists)
        {
            if (compute == null) return;
            ResonanceLang.Gpu.RlGpuRuntime.SetUnpackWrites(compute, unpackToScriptLists);
        }

        [Browsable(false)]
        public Matrix4 LocalMatrix
        {
            get
            {
                if (_localMatrixDirty)
                {
                    Matrix4 rotation = IsArmatureNode 
                        ? (_localRotation * OffsetRotationMatrix) 
                        : _localRotation;
                    _localMatrix = Matrix4.CreateScale(_localScale) * rotation * Matrix4.CreateTranslation(_localPosition);
                    _localMatrixDirty = false;
                }
                return _localMatrix;
            }
        }

        private Matrix4 _worldMatrix = Matrix4.Identity;

        [Browsable(false)]
        public Matrix4 WorldMatrix => _worldMatrix;

        [Browsable(false)]
        public Matrix4 PrevWorldMatrix { get; private set; } = Matrix4.Identity;

        private long _lastSyncFrame = -1;

        [Browsable(false)]
        public bool HasMoved { get; set; } = true;

        /// <summary>
        /// True while this node's world pose is changing, and for one second after it stops.
        /// Rain height / puddles treat <see cref="Moving"/> meshes as absent so a craft does not
        /// stamp a roof or pick up the deck puddles until it has actually settled.
        /// </summary>
        [Category("Transform")]
        [Description("True while this node's world pose is changing, and for one second after it stops.")]
        public bool Moving { get; private set; }

        /// <summary>Seconds of stillness required before <see cref="Moving"/> clears.</summary>
        private const float MovingSettleSeconds = 1f;
        private float _movingHoldSeconds;
        private bool _movingPoseInitialized;
        private long _movingInitFrame = -1;

        /// <summary>
        /// Advance <see cref="Moving"/> settle without recomputing world matrices.
        /// Used when a root has <see cref="HasMoved"/> == false but may still be settling.
        /// </summary>
        public void TickMotionStateRecursive()
        {
            TickMotionFrameState(matrixChangedThisPass: false);
            if (!Moving)
                return;
            for (int i = 0; i < Children.Count; i++)
            {
                if (Children[i] is GraphNode child)
                    child.TickMotionStateRecursive();
            }
        }

        private void TickMotionFrameState(bool matrixChangedThisPass)
        {
            bool newFrame = _lastSyncFrame != Renderer.FrameCount;
            if (newFrame)
            {
                PrevWorldMatrix = _worldMatrix;
                _lastSyncFrame = Renderer.FrameCount;
                float dt = GameManager.DeltaTime;
                if (dt <= 0f || dt > 0.25f)
                    dt = 1f / 60f;
                if (_movingHoldSeconds > 0f)
                    _movingHoldSeconds = Math.Max(0f, _movingHoldSeconds - dt);
            }

            // First sync (and the rest of that frame) only stores a baseline so
            // activation does not look like travel. After that, any world-pose change
            // counts — including a cinematic write later in the same frame.
            bool pastBaseline = _movingPoseInitialized && Renderer.FrameCount != _movingInitFrame;
            if (!_movingPoseInitialized)
            {
                _movingPoseInitialized = true;
                _movingInitFrame = Renderer.FrameCount;
            }
            else if (pastBaseline && (PrevWorldMatrix != _worldMatrix || (!newFrame && matrixChangedThisPass)))
                _movingHoldSeconds = MovingSettleSeconds;

            Moving = _movingHoldSeconds > 0f;
        }

        private GraphNode[]? _childWorldSnap;
        private Matrix4 _childWorldParent;
        private Action<int>? _updateChildWorld;

        private void UpdateChildWorld(int i) => _childWorldSnap![i].UpdateWorldTransform(_childWorldParent);

        public void UpdateWorldTransform(Matrix4 parentMatrix)
        {
            Matrix4 oldMatrix = _worldMatrix;
            _worldMatrix = LocalMatrix * parentMatrix;
            bool matrixChanged = _worldMatrix != oldMatrix;

            if (matrixChanged)
            {
                NoteMoved();
                if (_renderableCount > 0)
                {
                    if (BvhLocalMotion && Graph != null) Graph.NoteBvhLocalMoved(this);
                    else
                    {
                        BVHDirty = true;
                        Graph?.NoteBvhMotion();
                    }
                }
            }

            TickMotionFrameState(matrixChanged);

            // Sibling world-matrix updates are independent once parentMatrix is known.
            Matrix4 parentWorld = _worldMatrix;
            _childWorldParent = parentWorld;
            if (EngineSettings.GraphJobsEnabled
                && Children.Count >= SceneGraphParallel.MinCount
                && !SceneGraphParallel.IsNested)
            {
                GraphNode[]? snap = null;
                int gnCount = 0;
                // A child needs a world update only if this node's world changed or its own
                // subtree moved (HasMoved bubbles up). Unmoved siblings are skipped.
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i] is GraphNode cg && (matrixChanged || cg.HasMoved))
                        gnCount++;
                }
                if (gnCount > 0)
                {
                    snap = System.Buffers.ArrayPool<GraphNode>.Shared.Rent(gnCount);
                    int w = 0;
                    for (int i = 0; i < Children.Count; i++)
                    {
                        if (Children[i] is GraphNode gn && (matrixChanged || gn.HasMoved))
                            snap[w++] = gn;
                    }
                    try
                    {
                        _childWorldSnap = snap;
                        _updateChildWorld ??= UpdateChildWorld;
                        SceneGraphParallel.For(gnCount, _updateChildWorld);
                        for (int i = 0; i < gnCount; i++)
                        {
                            if (snap[i].HasMoved) HasMoved = true;
                            if (snap[i].BVHDirty) BVHDirty = true;
                        }
                    }
                    finally
                    {
                        Array.Clear(snap, 0, gnCount);
                        System.Buffers.ArrayPool<GraphNode>.Shared.Return(snap);
                    }
                }
            }
            else
            {
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i] is GraphNode childNode)
                    {
                        // Unmoved subtree under an unchanged parent: its world matrix is still valid.
                        if (!matrixChanged && !childNode.HasMoved)
                            continue;
                        childNode.UpdateWorldTransform(parentWorld);
                        if (childNode.HasMoved) HasMoved = true;
                        if (childNode.BVHDirty) BVHDirty = true;
                    }
                }
            }

            // Particle FX (and similar) keep a separate GPU emitter pose — sync when this
            // node's world matrix actually changed (parent craft move/rotate, reparent, etc.).
            if (matrixChanged)
                OnWorldMatrixUpdated();
        }

        /// <summary>
        /// Called at the end of <see cref="UpdateWorldTransform"/> when this node's world
        /// matrix changed. Override to keep non-mesh systems (GPU particles, etc.) aligned.
        /// </summary>
        protected virtual void OnWorldMatrixUpdated() { }

        /// <summary>
        /// Marks this node as moved and bubbles the mark to every ancestor. Invariant the bake relies on: a node whose
        /// subtree has a moved node is itself marked, so <see cref="ClearMovedFlag"/> can skip clean subtrees.
        /// </summary>
        public void NoteMoved()
        {
            HasMoved = true;
            for (GraphNode? p = Parent as GraphNode; p != null && !p.HasMoved; p = p.Parent as GraphNode)
                p.HasMoved = true;
        }

        public void ClearMovedFlag()
        {
            // Clean here means no moved or BVH-dirty node below (see NoteMoved), so the subtree has nothing to clear.
            if (!HasMoved && !BVHDirty)
                return;
            HasMoved = false;
            BVHDirty = false;
            SceneGraphParallel.ForGraphChildren(Children, static n => n.ClearMovedFlag());
        }

        private void UpdateRenderableCount(int delta)
        {
            if (delta == 0) return;
            _renderableCount += delta;
            BVHDirty = true; // Structure changed, rebuild BVH
            if (Parent is GraphNode parentNode) parentNode.UpdateRenderableCount(delta);
            
            if (Graph != null)
            {
                Graph.StructureDirty = true;
                Graph.IsDirty = true;
            }
        }

        private bool IsRenderable(NodeComponent comp) => comp is StaticMeshComponent || comp is SkeletalMeshComponent;

        private void DetachChild(GraphNode childNode)
        {
            if (childNode.Parent != this)
                return;

            int childRenderables = childNode._renderableCount;
            childNode.Parent = null;
            Children.Remove(childNode);
            if (childRenderables > 0)
                UpdateRenderableCount(-childRenderables);
        }

        private static void ApplyWorldTransformToLocal(GraphNode node, Vector3 worldPosition, Quaternion worldRotation, Matrix4 parentWorldMatrix)
        {
            Matrix4 newWorld = Matrix4.CreateScale(node.LocalScale)
                * Matrix4.CreateFromQuaternion(worldRotation)
                * Matrix4.CreateTranslation(worldPosition);
            Matrix4 newLocal = newWorld * Matrix4.Invert(parentWorldMatrix);
            node.LocalPosition = newLocal.ExtractTranslation();
            node.LocalRotation = Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
        }

        private void AttachGraphNodeChildPreserveWorld(GraphNode childNode)
        {
            int childRenderables = childNode._renderableCount;

            Matrix4 captureParentWorld = childNode.Parent is GraphNode oldParent
                ? oldParent.WorldMatrix
                : Matrix4.Identity;
            childNode.UpdateWorldTransform(captureParentWorld);
            Vector3 worldPos = childNode.WorldMatrix.ExtractTranslation();
            Quaternion worldRot = childNode.WorldMatrix.ExtractRotation();

            if (childNode.Parent is GraphNode oldParentNode)
                oldParentNode.DetachChild(childNode);
            else if (childNode.Parent != null)
            {
                childNode.Parent.Children.Remove(childNode);
                childNode.Parent = null;
            }

            childNode.Parent = this;
            Children.Add(childNode);

            UpdateWorldTransform(Parent is GraphNode parentNode ? parentNode.WorldMatrix : Matrix4.Identity);
            ApplyWorldTransformToLocal(childNode, worldPos, worldRot, WorldMatrix);
            childNode.UpdateWorldTransform(WorldMatrix);

            if (childRenderables > 0)
                UpdateRenderableCount(childRenderables);

            childNode.UseODO = UseODO;
            childNode.EnvironmentMapping = EnvironmentMapping;
            childNode.CastShadows = CastShadows;
            // Do not copy RenderKind / Interaction — those are per-node and must survive scene load
            // (AddChild would otherwise wipe saved values with the parent's).
            childNode.SetGraphInternal(Graph);
        }

        private void AttachGraphNodeChildPreserveLocal(GraphNode childNode)
        {
            int childRenderables = childNode._renderableCount;

            if (childNode.Parent is GraphNode oldParentNode)
                oldParentNode.DetachChild(childNode);
            else if (childNode.Parent != null)
            {
                childNode.Parent.Children.Remove(childNode);
                childNode.Parent = null;
            }

            childNode.Parent = this;
            Children.Add(childNode);

            UpdateWorldTransform(Parent is GraphNode parentNode ? parentNode.WorldMatrix : Matrix4.Identity);
            childNode.UpdateWorldTransform(WorldMatrix);

            if (childRenderables > 0)
                UpdateRenderableCount(childRenderables);

            childNode.UseODO = UseODO;
            childNode.EnvironmentMapping = EnvironmentMapping;
            childNode.CastShadows = CastShadows;
            // Do not copy RenderKind / Interaction — those are per-node and must survive scene load
            // (AddChild would otherwise wipe saved values with the parent's).
            childNode.SetGraphInternal(Graph);
        }

        public override void AddChild(GameObject child, bool preserveWorldTransform = true)
        {
            // Components are children too, so this covers AddComponent. Lights are found through the registry.
            Graph?.BumpLightStructure();
            if (child is GraphNode childNode)
            {
                // Reparenting an existing scene node — keep world transform.
                if (preserveWorldTransform && childNode.Parent is GraphNode)
                {
                    AttachGraphNodeChildPreserveWorld(childNode);
                    return;
                }

                // Scene load / model import — local transform is already correct.
                AttachGraphNodeChildPreserveLocal(childNode);
                return;
            }

            int childRenderablesDefault = IsRenderableComponent(child) ? 1 : 0;
            base.AddChild(child, preserveWorldTransform);
            if (childRenderablesDefault > 0) UpdateRenderableCount(childRenderablesDefault);
        }

        /// <summary>Editor reparent: preserve world position/rotation (including root nodes).</summary>
        public void AttachChildPreserveWorld(GraphNode childNode) => AttachGraphNodeChildPreserveWorld(childNode);

        internal void SetGraphInternal(GameGraph? graph)
        {
            this.Graph = graph;
            foreach (var child in GraphChildren) child.SetGraphInternal(graph);
        }

        private bool IsRenderableComponent(GameObject obj) => obj is StaticMeshComponent || obj is SkeletalMeshComponent;

        public override void RemoveChild(GameObject child)
        {
            Graph?.BumpLightStructure();
            if (child is GraphNode childNode)
            {
                int childRenderables = childNode._renderableCount;

                if (child.Parent == this)
                {
                    childNode.UpdateWorldTransform(WorldMatrix);
                    Vector3 worldPos = childNode.WorldMatrix.ExtractTranslation();
                    Quaternion worldRot = childNode.WorldMatrix.ExtractRotation();

                    child.Parent = null;
                    Children.Remove(child);

                    childNode.LocalPosition = worldPos;
                    childNode.LocalRotation = Matrix4.CreateFromQuaternion(worldRot);
                    childNode.UpdateWorldTransform(Matrix4.Identity);
                }

                if (childRenderables > 0)
                    UpdateRenderableCount(-childRenderables);

                childNode.SetGraphInternal(null);
                return;
            }

            int childRenderablesDefault = IsRenderableComponent(child) ? 1 : 0;
            base.RemoveChild(child);
            if (childRenderablesDefault > 0) UpdateRenderableCount(-childRenderablesDefault);
        }

        [Browsable(false)]
        public Vector3 WorldPosition => WorldMatrix.ExtractTranslation();

        [Browsable(false)]
        public Matrix4 WorldRotation => Matrix4.CreateFromQuaternion(WorldMatrix.ExtractRotation());

        [Browsable(false)]
        public Vector3 Forward => -WorldMatrix.Row2.Xyz;

        [Browsable(false)]
        public Vector3 Right => WorldMatrix.Row0.Xyz;

        /// <summary>Editor/tools enumeration. Hot paths should use <see cref="GetComponent{T}"/> or indexed Children.</summary>
        public IEnumerable<NodeComponent> Components => EnumerateComponents();

        private IEnumerable<NodeComponent> EnumerateComponents()
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is NodeComponent c)
                    yield return c;
            }
        }

        private readonly List<NodeInteraction> _interactions = new();
        private readonly List<NodeLogic> _logics = new();
        private readonly List<Vivid3D.World.Modifiers.NodeModifier> _modifiers = new();

        /// <summary>
        /// Interaction scripts attached to this node (not scene-graph children).
        /// Works on any <see cref="GraphNode"/>, including imported model meshes and <see cref="GameNode"/>s.
        /// </summary>
        [Browsable(false)]
        public List<NodeInteraction> Interactions => _interactions;

        /// <summary>
        /// End-user <see cref="NodeLogic"/> scripts attached to this node (not scene-graph children).
        /// Drop a <c>MyClass : NodeLogic</c> onto the Scene Graph to add one.
        /// </summary>
        [Browsable(false)]
        public List<NodeLogic> Logics => _logics;

        /// <summary>
        /// Ordered modifier stack (Array, etc.). Not scene-graph children; serialized with the node.
        /// </summary>
        [Browsable(false)]
        public IReadOnlyList<Vivid3D.World.Modifiers.NodeModifier> Modifiers => _modifiers;

        public GraphNode()
        {
            Name = "Node";
            Category = "3D";
        }

        public override bool IsPropertyVisible(string propertyName)
        {
            // Interaction extras only when Interaction is enabled.
            if (!Interaction &&
                (propertyName == nameof(InteractionRange) || propertyName == nameof(InteractionCollision)))
                return false;

            // IsStatic is always shown — lightmapper bakes only static meshes (not just physics).
            // Other physics extras only when a collider is configured.
            if (PhysicsType == PhysicsType.None)
            {
                if (propertyName == nameof(PhysicsEnabled) ||
                    propertyName == nameof(Friction) ||
                    propertyName == nameof(Restitution) ||
                    propertyName == nameof(Mass) ||
                    propertyName == nameof(CapsuleRadius) ||
                    propertyName == nameof(CapsuleCylinderHeight))
                    return false;
            }
            else
            {
                // Capsule dimensions only for capsule colliders.
                if (PhysicsType != PhysicsType.Capsule &&
                    (propertyName == nameof(CapsuleRadius) || propertyName == nameof(CapsuleCylinderHeight)))
                    return false;

                // Terrain colliders are always static — hide the toggle.
                if (PhysicsType == PhysicsType.Terrain && propertyName == nameof(IsStatic))
                    return false;
            }

            // Vehicle tuning only for vehicles.
            if (PhysicsType != PhysicsType.Vehicle && IsVehicleSetting(propertyName))
                return false;

            return base.IsPropertyVisible(propertyName);
        }

        /// <summary>Attach an interaction script to this node (does not create a new scene child).</summary>
        public void AddInteraction(NodeInteraction interaction)
        {
            if (interaction == null) return;
            if (_interactions.Contains(interaction)) return;

            interaction.Node = this;
            _interactions.Add(interaction);
            interaction.OnAttach();
        }

        public T AddInteraction<T>() where T : NodeInteraction, new()
        {
            var interaction = new T();
            AddInteraction(interaction);
            return interaction;
        }

        public void RemoveInteraction(NodeInteraction interaction)
        {
            if (interaction == null) return;
            if (!_interactions.Remove(interaction)) return;

            interaction.OnDetach();
            interaction.Node = null;
        }

        public int IndexOfModifier(Vivid3D.World.Modifiers.NodeModifier modifier)
        {
            if (modifier == null) return -1;
            return _modifiers.IndexOf(modifier);
        }

        public void AddModifier(Vivid3D.World.Modifiers.NodeModifier modifier)
        {
            if (modifier == null) return;
            if (_modifiers.Contains(modifier)) return;

            if (!ReferenceEquals(modifier.Source, this))
                modifier.AttachTo(this);

            _modifiers.Add(modifier);
            if (Graph != null)
            {
                Graph.IsDirty = true;
                Graph.StructureDirty = true;
            }
        }

        /// <summary>
        /// Remove a modifier at <paramref name="index"/> without discarding outputs
        /// (caller already discarded). Rebuilds modifiers from that index onward.
        /// </summary>
        public void RemoveModifierAt(int index, int rebuildFrom)
        {
            if (index < 0 || index >= _modifiers.Count)
                return;

            _modifiers.RemoveAt(index);
            if (Graph != null)
            {
                Graph.IsDirty = true;
                Graph.StructureDirty = true;
            }

            RebuildModifiersFrom(rebuildFrom);
        }

        public bool RemoveModifier(Vivid3D.World.Modifiers.NodeModifier modifier)
        {
            int index = IndexOfModifier(modifier);
            if (index < 0) return false;
            modifier.DiscardOutputs();
            RemoveModifierAt(index, rebuildFrom: index);
            return true;
        }

        /// <summary>Run <see cref="Vivid3D.World.Modifiers.NodeModifier.RebuildPreview"/> from index through end of stack.</summary>
        public void RebuildModifiersFrom(int index)
        {
            if (index < 0) index = 0;
            for (int i = index; i < _modifiers.Count; i++)
                _modifiers[i].RebuildPreview();
        }

        /// <summary>Used by scene load to restore stack without running previews yet.</summary>
        internal void AddModifierInternal(Vivid3D.World.Modifiers.NodeModifier modifier)
        {
            if (modifier == null || _modifiers.Contains(modifier)) return;
            if (!ReferenceEquals(modifier.Source, this))
                modifier.AttachTo(this);
            _modifiers.Add(modifier);
        }

        public T? GetInteraction<T>() where T : NodeInteraction =>
            _interactions.OfType<T>().FirstOrDefault();

        public List<T> GetInteractionList<T>() where T : NodeInteraction =>
            _interactions.OfType<T>().ToList();

        /// <summary>Attach a <see cref="NodeLogic"/> script to this node (does not create a scene child).</summary>
        public void AddLogic(NodeLogic logic)
        {
            if (logic == null) return;
            if (_logics.Contains(logic)) return;

            logic.Node = this;
            _logics.Add(logic);
            logic.DispatchAttach();
            logic.DispatchInit();
        }

        public T AddLogic<T>() where T : NodeLogic, new()
        {
            var logic = new T();
            AddLogic(logic);
            return logic;
        }

        public void RemoveLogic(NodeLogic logic)
        {
            if (logic == null) return;
            if (!_logics.Remove(logic)) return;

            logic.DispatchDetach();
            logic.Node = null;
        }

        public T? GetLogic<T>() where T : NodeLogic =>
            _logics.OfType<T>().FirstOrDefault();

        public List<T> GetLogicList<T>() where T : NodeLogic =>
            _logics.OfType<T>().ToList();

        public T AddComponent<T>() where T : NodeComponent, new()
        {
            var component = new T();
            AddComponent(component);
            return component;
        }

        public void AddComponent(NodeComponent component)
        {
            if (!CanAddComponent(component, out var error))
                throw new InvalidOperationException(error);
            AddChild(component);
            component.OnAttach();
        }

        /// <summary>
        /// Whether <paramref name="component"/> can be attached. Multiple components of the same
        /// kind are allowed (meshes, lights, RL scripts, etc.).
        /// </summary>
        public bool CanAddComponent(NodeComponent component, out string error)
        {
            error = "";
            if (component == null)
            {
                error = "Component is null.";
                return false;
            }
            return true;
        }

        public T? GetComponent<T>() where T : NodeComponent
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is T t)
                    return t;
            }
            return null;
        }

        public IEnumerable<T> GetComponents<T>() where T : NodeComponent
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is T t)
                    yield return t;
            }
        }

        public void RemoveComponent(NodeComponent component)
        {
            if (Children.Contains(component))
            {
                component.OnDetach();
                RemoveChild(component);
            }
        }

        public virtual void Update(float dt)
        {
            // Drained ahead of the visibility gate: a hidden or update-disabled body still
            // receives contacts, and a stuck timer would suppress every later impact FX.
            if (_collisionFxCooldownRemaining > 0f)
                _collisionFxCooldownRemaining = MathF.Max(0f, _collisionFxCooldownRemaining - dt);

            if (!IsEffectivelyVisible(this) || !IsEffectivelyUpdateEnabled(this)) return;

            // Standard node updates
            base.Update(dt);

            // NodeInteraction / NodeLogic ticks run from GameGraph while Playing
            // (not here) so a parent UpdateEnabled=false or child Update exception cannot skip them.

            // Logic graph execution
            if (IsPlaying && LogicGraph != null && _logicContext != null)
            {
                _logicContext.DeltaTime = dt;
                _logicContext.ClearCache();

                var logicNodes = LogicGraph.Nodes;
                for (int li = 0; li < logicNodes.Count; li++)
                {
                    if (logicNodes[li] is OnTickNode tick)
                        LogicNode.ExecuteStream(tick, _logicContext);
                }
            }
        }

        // Throttle hot-path throw spam — every-frame Console I/O collapses play FPS.
        static long _interactionThrowLogTick;
        static string? _interactionThrowLogKey;

        /// <summary>
        /// Ticks active <see cref="NodeInteraction"/>s on this node only (not children).
        /// Called by <see cref="GameGraph"/> while the scene is playing.
        /// </summary>
        internal void TickInteractions(float dt)
        {
            for (int i = 0; i < _interactions.Count; i++)
            {
                var interaction = _interactions[i];
                if (interaction == null || !interaction.IsActive) continue;
                try
                {
                    long interactionT = Vivid3D.Core.FrameTimingLog.Start();
                    interaction.UpdateInteraction(dt);
                    Vivid3D.Core.FrameTimingLog.Add("interaction", interactionT);
                }
                catch (Exception ex)
                {
                    string key = interaction.GetType().Name + ":" + ex.Message;
                    long now = Environment.TickCount64;
                    if (!string.Equals(_interactionThrowLogKey, key, StringComparison.Ordinal)
                        || now - _interactionThrowLogTick >= 1000)
                    {
                        _interactionThrowLogKey = key;
                        _interactionThrowLogTick = now;
                        Console.WriteLine($"[NodeInteraction] UpdateInteraction() threw on {interaction.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Ticks active <see cref="NodeLogic"/>s on this node only (not children).
        /// Called by <see cref="GameGraph"/> while the scene is playing.
        /// </summary>
        internal void TickLogics(float dt)
        {
            for (int i = 0; i < _logics.Count; i++)
            {
                var logic = _logics[i];
                if (logic == null || !logic.IsActive) continue;
                logic.DispatchUpdate(dt);
            }
        }

        /// <summary>Reload from <see cref="LogicGraphPath"/> so Play uses the file on disk.</summary>
        private void EnsureLogicGraphLoaded()
        {
            if (string.IsNullOrWhiteSpace(_logicGraphPath))
                return;
            LogicGraph = ResourceManager.LoadLogicGraph(_logicGraphPath);
            if (LogicGraph == null)
                Console.WriteLine($"[GraphNode] Failed to load logic graph '{_logicGraphPath}' on '{Name}'.");
        }

        public virtual void Play()
        {
            if (IsPlaying) return;
            IsPlaying = true;
            // A timer left over from the previous session would swallow this session's first impact.
            _collisionFxCooldownRemaining = 0f;

            EnsureLogicGraphLoaded();

            if (LogicGraph != null)
            {
                _logicContext = new LogicContext(this);
                _logicContext.DeltaTime = 0.016f;

                // Initialize variables
                foreach (var v in LogicGraph.Variables)
                {
                    if (v.DefaultValue != null)
                    {
                        _logicContext.Variables[v.Name] = v.DefaultValue;
                    }
                }

                // Fire On Begin Play
                var logicNodes = LogicGraph.Nodes;
                for (int li = 0; li < logicNodes.Count; li++)
                {
                    if (logicNodes[li] is OnBeginPlayNode begin)
                        LogicNode.ExecuteStream(begin, _logicContext);
                }
            }

            for (int i = 0; i < _logics.Count; i++)
            {
                var logic = _logics[i];
                if (logic == null || !logic.IsActive) continue;
                logic.DispatchPlay();
            }

            // Recursive play on children
            foreach (var child in GraphChildren)
                child.Play();
        }

        /// <summary>
        /// Stops this subtree for good (the scene is being thrown away): dispatches logic OnStop and clears
        /// the play flag, but skips <see cref="RestoreState"/> and ignores runtime-generated
        /// (<see cref="GameObject.IsEditorTransient"/>) subtrees. Used by <c>GameGraph.ExitScene</c>.
        /// </summary>
        internal void StopForExit()
        {
            if (IsPlaying)
            {
                for (int i = 0; i < _logics.Count; i++)
                {
                    var logic = _logics[i];
                    if (logic == null) continue;
                    logic.DispatchStop();
                }
            }

            IsPlaying = false;
            _logicContext = null;
            _collisionFxCooldownRemaining = 0f;

            var kids = Children;
            for (int i = 0; i < kids.Count; i++)
            {
                if (kids[i] is GraphNode child && !child.IsEditorTransient)
                    child.StopForExit();
            }
        }

        public virtual void Stop()
        {
            if (IsPlaying)
            {
                for (int i = 0; i < _logics.Count; i++)
                {
                    var logic = _logics[i];
                    if (logic == null) continue;
                    logic.DispatchStop();
                }
            }

            IsPlaying = false;
            _logicContext = null;
            _collisionFxCooldownRemaining = 0f;

            // Recursive stop on children
            foreach (var child in GraphChildren)
                child.Stop();
        }

        public void PlayAnimation(string name)
        {
            GetComponent<AnimatorComponent>()?.PlayAnimation(name);
        }

        /// <summary>
        /// First <see cref="SkeletalMeshComponent"/> on this node or anywhere below it, or null.
        /// Use it to reach <c>SetAnimation(name, loop)</c> from a model root.
        /// </summary>
        public SkeletalMeshComponent? GetSkeletalMesh()
        {
            var direct = GetComponent<SkeletalMeshComponent>();
            if (direct != null)
                return direct;
            foreach (var n in ModelImporter.GetAllNodes(this))
            {
                var sk = n.GetComponent<SkeletalMeshComponent>();
                if (sk != null)
                    return sk;
            }
            return null;
        }

        /// <summary>
        /// Recursively sets the material for all mesh components in this node and its children.
        /// </summary>
        public void SetMaterial(Material material)
        {
            if (material is UserMaterial userMat)
                ResourceManager.PrepareUserMaterialForVulkan(userMat);

            foreach (var component in Components)
            {
                if (component is StaticMeshComponent smc)
                {
                    smc.Material = material;
                    if (material is UserMaterial um && !string.IsNullOrEmpty(um.VulkanChitSpvPath)
                        && RenderKind == RenderKind.Raytraced)
                        smc.RaytracedMaterial = material;
                }
                else if (component is SkeletalMeshComponent skmc)
                {
                    skmc.Material = material;
                    if (material is UserMaterial um && !string.IsNullOrEmpty(um.VulkanChitSpvPath)
                        && RenderKind == RenderKind.Raytraced)
                        skmc.RaytracedMaterial = material;
                }
            }

            if (ProceduralPrimitive != ProceduralPrimitiveType.None)
                ProceduralMaterialPersistence.SyncNodePath(this, material);

            foreach (var child in GraphChildren)
            {
                child.SetMaterial(material);
            }
        }

        public virtual void Render()
        {
            if (!IsEffectivelyVisible(this)) return;

            // OnRender / Mesh.Draw are not thread-safe (legacy GL). Child walks stay serial.
            // Vulkan Play uses BakeToECS + the rasterizer instead of this path; that bake
            // and UpdateWorldTransform fan out via SceneGraphParallel.
            foreach (var component in Components)
            {
                if (component.IsEnabled)
                    component.OnRender();
            }

            foreach (var child in GraphChildren)
                child.Render();
        }
    }
}
