using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Camera-relative StarWing ground rendered by the engine's post-lighting forward pass.
/// The shader supplies the unlit distance gradient and samples scene shadows directly.
/// </summary>
public class InfiniteGround : GameComponent
{
    private const string PlaneNodeName = "__InfiniteGroundPlane";
    private const string PhysicsNodeName = "__InfiniteGroundPhysics";
    private const string ShaderStem = "Shaders/InfiniteGround";
    /// <summary>Physics ground spans XZ [-PhysicsHalfExtent, +PhysicsHalfExtent] with top face at Y=0.</summary>
    private const float PhysicsHalfExtent = 100f;
    /// <summary>Half-height of the static box. Top face at Y=0 ⇒ center at Y=-this. Thick enough to avoid tunneling.</summary>
    private const float PhysicsHalfThickness = 1.0f;

    private GraphNode? _planeNode;
    private GraphNode? _physicsNode;
    private StaticMeshComponent? _meshComponent;
    private MaterialForward? _material;
    private bool _needsMeshRebuild = true;
    private float _lastFarPlane = -1f;
    private float _effectiveSize;

    private bool _autoSize = true;
    private float _size = 4000f;
    private float _groundHeight;
    private Vector4 _groundColor = new(0.20f, 0.52f, 0.24f, 1f);
    private Vector4 _horizonColor = new(0.63f, 0.80f, 0.80f, 1f);
    private float _fadeStartHeights = 1.7f;
    private int _bandCount = 10;
    private float _bandBias = 1.3f;
    private float _brightness = 0.7f;
    private float _shadowStrength = 0.72f;

    [UserProperty]
    public bool AutoSize
    {
        get => _autoSize;
        set
        {
            if (_autoSize == value)
                return;
            _autoSize = value;
            _needsMeshRebuild = true;
        }
    }

    /// <summary>Manual plane width/depth when AutoSize is disabled.</summary>
    [UserProperty]
    public float Size
    {
        get => _size;
        set
        {
            float next = Math.Max(10f, value);
            if (Math.Abs(_size - next) < 0.001f)
                return;
            _size = next;
            _needsMeshRebuild = true;
        }
    }

    /// <summary>
    /// Where the gradient starts, measured in camera heights above the plane. Around 1.7
    /// puts the near ground colour at the bottom edge of the screen; larger values push the
    /// whole gradient further away. Scaling by camera height keeps the bands spread evenly
    /// across the visible ground no matter how high the ship flies.
    /// </summary>
    [UserProperty]
    public float FadeStartHeights
    {
        get => _fadeStartHeights;
        set => _fadeStartHeights = Math.Clamp(value, 0.05f, 100f);
    }

    [UserProperty]
    public float GroundHeight
    {
        get => _groundHeight;
        set => _groundHeight = value;
    }

    [UserProperty]
    public Vector4 GroundColor
    {
        get => _groundColor;
        set => _groundColor = value;
    }

    [UserProperty]
    public Vector4 HorizonColor
    {
        get => _horizonColor;
        set => _horizonColor = value;
    }

    /// <summary>Number of flat colour blocks in the gradient. One or zero gives a smooth fade.</summary>
    [UserProperty]
    public int BandCount
    {
        get => _bandCount;
        set => _bandCount = Math.Clamp(value, 0, 64);
    }

    /// <summary>
    /// Stagger of the blocks. 1 makes every block the same height on screen; above 1 makes the
    /// near blocks taller and the far ones progressively thinner, as on the SNES.
    /// </summary>
    [UserProperty]
    public float BandBias
    {
        get => _bandBias;
        set => _bandBias = Math.Clamp(value, 0.25f, 4f);
    }

    /// <summary>
    /// Scales the emitted colour before tonemapping. The pass writes into scene-linear HDR,
    /// so exposure lifts the authored swatches; below 1 brings the result back down to them.
    /// </summary>
    [UserProperty]
    public float Brightness
    {
        get => _brightness;
        set => _brightness = Math.Clamp(value, 0f, 4f);
    }

    /// <summary>Darkness of received shadows without applying direct scene lighting.</summary>
    [UserProperty]
    public float ShadowStrength
    {
        get => _shadowStrength;
        set => _shadowStrength = Math.Clamp(value, 0f, 1f);
    }

    [UserProperty]
    public bool FollowCamera { get; set; } = true;

    /// <summary>Creates the hidden static ground collider if missing (safe before play).</summary>
    public void EnsurePhysicsReady()
    {
        EnsurePlane();
        EnsurePhysicsPlane();
    }

    public override void OnAttach()
    {
        base.OnAttach();
        EnsurePlane();
        EnsurePhysicsPlane();
        RebuildMesh();
        UpdateFollow();
        UpdateMaterialParameters();
    }

    public override void OnDetach()
    {
        if (_planeNode != null && Owner != null)
            Owner.RemoveChild(_planeNode);
        RemovePhysicsNode();

        _planeNode = null;
        _meshComponent = null;
        _material = null;
        base.OnDetach();
    }

    private void RemovePhysicsNode()
    {
        if (_physicsNode == null)
            return;

        if (_physicsNode.Parent is GraphNode parent)
            parent.RemoveChild(_physicsNode);
        else if (_physicsNode.Graph is { } graph)
            graph.RemoveRoot(_physicsNode);

        _physicsNode = null;
    }

    public override void OnUpdate(float dt)
    {
        base.OnUpdate(dt);
        if (Owner == null)
            return;

        if (_autoSize)
        {
            float farPlane = MathF.Max(50f, GameRenderer.FarPlane);
            if (_lastFarPlane < 0f || MathF.Abs(farPlane - _lastFarPlane) > _lastFarPlane * 0.05f)
                _needsMeshRebuild = true;
        }

        EnsurePlane();
        EnsurePhysicsPlane();
        if (_needsMeshRebuild)
            RebuildMesh();
        if (FollowCamera)
            UpdateFollow();
        PinPhysicsPlaneWorld();
        UpdateMaterialParameters();
    }

    private void EnsurePlane()
    {
        if (Owner == null)
            return;

        var staleChildren = new List<GameObject>();
        foreach (var child in Owner.Children)
        {
            if (child is GraphNode node
                && node.Name == PlaneNodeName
                && !ReferenceEquals(node, _planeNode))
                staleChildren.Add(child);
        }
        foreach (var child in staleChildren)
            Owner.RemoveChild(child);

        if (_planeNode == null)
        {
            _planeNode = new GraphNode { Name = PlaneNodeName };
            Owner.AddChild(_planeNode, false);
        }

        _meshComponent ??= _planeNode.GetComponent<StaticMeshComponent>();
        if (_meshComponent == null)
        {
            _meshComponent = new StaticMeshComponent();
            _planeNode.AddComponent(_meshComponent);
        }

        if (_material == null)
        {
            _material = new MaterialForward(ShaderStem)
            {
                Name = "InfiniteGround",
                // Must write depth: skybox runs after the forward pass with depth test on.
                // TestOnly leaves cleared depth (1.0), so the cubemap overwrites the plane.
                DepthMode = ForwardDepthMode.TestAndWrite,
                BlendMode = ForwardBlendMode.Opaque,
                DoubleSided = true,
                ReceiveShadows = true
            };
            _meshComponent.Material = _material;
            _meshComponent.CastShadows = false;
        }
        else
        {
            _material.DepthMode = ForwardDepthMode.TestAndWrite;
            _material.BlendMode = ForwardBlendMode.Opaque;
            if (_meshComponent.Material != _material)
                _meshComponent.Material = _material;
        }
    }

    /// <summary>
    /// Static box collider covering XZ [-100,100] with its top face at world Y=0.
    /// Installed as a graph root so InfiniteGroundNode's editor offset cannot move the floor body.
    /// </summary>
    private void EnsurePhysicsPlane()
    {
        if (Owner == null)
            return;

        // Drop stale copies under the owner (older builds parented the collider here).
        var stale = new List<GameObject>();
        foreach (var child in Owner.Children)
        {
            if (child is GraphNode node && node.Name == PhysicsNodeName && !ReferenceEquals(node, _physicsNode))
                stale.Add(child);
        }
        foreach (var child in stale)
            Owner.RemoveChild(child);

        if (_physicsNode == null)
        {
            // Reuse an existing root from a previous play if present.
            GameGraph? existingGraph = Owner.Graph;
            if (existingGraph != null)
            {
                foreach (var root in existingGraph.Roots)
                {
                    if (root.Name == PhysicsNodeName)
                    {
                        _physicsNode = root;
                        break;
                    }
                }
            }
        }

        if (_physicsNode == null)
        {
            _physicsNode = new GraphNode { Name = PhysicsNodeName };

            float h = PhysicsHalfExtent;
            float t = PhysicsHalfThickness;
            // Box centered on local origin: XZ [-100,100], Y [-t, +t].
            // Placed at world Y=-t so the top face sits exactly on Y=0.
            var vertices = new[]
            {
                new Vertex(new Vector3(-h, -t, -h), Vector3.UnitY, new Vector2(0f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, -t, -h), Vector3.UnitY, new Vector2(1f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h,  t, -h), Vector3.UnitY, new Vector2(0f, 1f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  t, -h), Vector3.UnitY, new Vector2(1f, 1f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, -t,  h), Vector3.UnitY, new Vector2(0f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, -t,  h), Vector3.UnitY, new Vector2(1f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h,  t,  h), Vector3.UnitY, new Vector2(0f, 1f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  t,  h), Vector3.UnitY, new Vector2(1f, 1f), Vector3.UnitX, Vector4.One)
            };
            uint[] indices =
            {
                2, 3, 7, 2, 7, 6,
                0, 4, 5, 0, 5, 1,
                0, 1, 3, 0, 3, 2,
                4, 6, 7, 4, 7, 5,
                0, 2, 6, 0, 6, 4,
                1, 5, 7, 1, 7, 3
            };

            _physicsNode.AddComponent(new StaticMeshComponent
            {
                Mesh = new Mesh(vertices, indices),
                Material = new MaterialPBR { Name = "InfiniteGroundPhysicsHidden" },
                IsVisible = false,
                CastShadows = false
            });

            _physicsNode.PhysicsType = PhysicsType.Cube;
            _physicsNode.IsStatic = true;
            _physicsNode.PhysicsEnabled = true;
            _physicsNode.Friction = 0.85f;
            _physicsNode.Restitution = 0f;
            _physicsNode.IsVisible = false;
            _physicsNode.CollisionLayer = Layers.NonMoving;
        }

        // Prefer a graph root so world pose is independent of InfiniteGroundNode placement.
        GameGraph? graph = Owner.Graph ?? _physicsNode.Graph;
        if (graph != null)
        {
            if (_physicsNode.Parent is GraphNode parentNode)
                parentNode.RemoveChild(_physicsNode);
            if (!graph.Roots.Contains(_physicsNode))
                graph.AddRoot(_physicsNode);
            graph.StructureDirty = true;
            graph.IsDirty = true;
            graph.InvalidateBVH();
        }
        else if (_physicsNode.Parent != Owner)
        {
            Owner.AddChild(_physicsNode, false);
        }

        PinPhysicsPlaneWorld();
    }

    private void PinPhysicsPlaneWorld()
    {
        if (_physicsNode == null)
            return;

        // World top face at Y=0: center the box at Y = -half thickness.
        Vector3 worldCenter = new(0f, -PhysicsHalfThickness, 0f);

        if (_physicsNode.Parent is GraphNode parent)
        {
            Matrix4 parentWorld = parent.WorldMatrix;
            Vector3 local = Math.Abs(parentWorld.Determinant) > 1e-6f
                ? Vector3.TransformPosition(worldCenter, Matrix4.Invert(parentWorld))
                : worldCenter - parent.WorldPosition;

            if ((local - _physicsNode.LocalPosition).LengthSquared > 1e-8f)
                _physicsNode.LocalPosition = local;
            _physicsNode.LocalRotation = Matrix4.Identity;
            _physicsNode.LocalScale = Vector3.One;
            _physicsNode.UpdateWorldTransform(parentWorld);
        }
        else
        {
            _physicsNode.LocalPosition = worldCenter;
            _physicsNode.LocalRotation = Matrix4.Identity;
            _physicsNode.LocalScale = Vector3.One;
            _physicsNode.UpdateWorldTransform(Matrix4.Identity);
        }

        // Keep / create the Jolt body at the pinned world pose (static bodies do not auto-follow nodes).
        GameGraph? graph = _physicsNode.Graph ?? Owner?.Graph;
        if (graph == null || graph.State != GraphState.Playing)
            return;

        if (!_physicsNode.PhysicsBodyID.HasValue)
            graph.TryEnsurePhysicsBody(_physicsNode);
        else
            graph.SyncPhysicsBodyTransform(_physicsNode);
    }

    private void RebuildMesh()
    {
        _needsMeshRebuild = false;
        if (_meshComponent == null)
            return;

        if (_autoSize)
        {
            _lastFarPlane = MathF.Max(50f, GameRenderer.FarPlane);
            _effectiveSize = _lastFarPlane * 2.5f;
        }
        else
        {
            _effectiveSize = _size;
        }

        float half = _effectiveSize * 0.5f;
        var vertices = new[]
        {
            new Vertex(new Vector3(-half, 0f, -half), Vector3.UnitY, new Vector2(0f, 0f), Vector3.UnitX, Vector4.One),
            new Vertex(new Vector3( half, 0f, -half), Vector3.UnitY, new Vector2(1f, 0f), Vector3.UnitX, Vector4.One),
            new Vertex(new Vector3(-half, 0f,  half), Vector3.UnitY, new Vector2(0f, 1f), Vector3.UnitX, Vector4.One),
            new Vertex(new Vector3( half, 0f,  half), Vector3.UnitY, new Vector2(1f, 1f), Vector3.UnitX, Vector4.One)
        };
        _meshComponent.Mesh = new Mesh(vertices, new uint[] { 0, 2, 1, 1, 2, 3 });

        if (Owner?.Graph is { } graph)
        {
            graph.StructureDirty = true;
            graph.IsDirty = true;
            graph.InvalidateBVH();
        }
    }

    private void UpdateMaterialParameters()
    {
        if (_material == null)
            return;

        _material.Parameter0 = _groundColor;
        _material.Parameter1 = _horizonColor;
        _material.Parameter2 = new Vector4(
            _fadeStartHeights,
            _bandCount,
            _bandBias,
            _shadowStrength);
        _material.Parameter3 = new Vector4(_brightness, 0f, 0f, 0f);
    }

    private void UpdateFollow()
    {
        if (_planeNode == null || Owner == null)
            return;

        Vector3 camera = GameRenderer.CameraPosition;
        // Quantize XZ so the huge follow-plane isn't rewritten every frame while walking.
        // Continuous crawl changes GPU world-pos interpolation and makes contact shadows judder.
        const float snap = 8f;
        float qx = MathF.Floor(camera.X / snap + 0.5f) * snap;
        float qz = MathF.Floor(camera.Z / snap + 0.5f) * snap;
        Vector3 worldTarget = new(qx, _groundHeight, qz);
        Matrix4 parent = Owner.WorldMatrix;
        Vector3 localTarget = Math.Abs(parent.Determinant) > 1e-6f
            ? Vector3.TransformPosition(worldTarget, Matrix4.Invert(parent))
            : worldTarget;

        if ((localTarget - _planeNode.LocalPosition).LengthSquared > 1e-6f)
            _planeNode.LocalPosition = localTarget;
    }
}
