using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Camera-relative infinite star field for space scenes. Stars are hash-stable inside
/// wrapping cell lattices (near + far) so they never crawl. Screen-space sizing stops
/// distant sub-pixel flicker; a dense near layer provides fly-by stars.
/// </summary>
public class SpaceStarfield : GameComponent
{
    private const string PlaneNodeName = "__SpaceStarfieldPlane";
    private const string ShaderStem = "Shaders/SpaceStarfield";

    private GraphNode? _planeNode;
    private StaticMeshComponent? _meshComponent;
    private MaterialForward? _material;
    private bool _needsRebuild = true;

    private int _cellX = int.MinValue;
    private int _cellY = int.MinValue;
    private int _cellZ = int.MinValue;
    private int _nearCellX = int.MinValue;
    private int _nearCellY = int.MinValue;
    private int _nearCellZ = int.MinValue;

    // Far backdrop lattice
    private float _cellSize = 320f;
    private int _cellRadius = 3;
    private int _starsPerCell = 10;

    // Dense near lattice (fly-bys)
    private float _nearCellSize = 36f;
    private int _nearCellRadius = 3;
    private int _nearStarsPerCell = 6;

    private float _starSize = 0.35f;
    private float _nearStarSize = 0.55f;
    private float _maxStarSize = 1.25f;
    /// <summary>Approx. half-extent in clip space so distant stars stay a few pixels wide.</summary>
    private float _angularSize = 0.0032f;
    private float _brightness = 1.35f;
    private Vector4 _starColor = new(0.92f, 0.95f, 1f, 1f);
    private int _seed = 1337;
    private float _fadeStart = 0.82f;

    [UserProperty]
    public float CellSize
    {
        get => _cellSize;
        set
        {
            float next = Math.Clamp(value, 80f, 5000f);
            if (Math.Abs(_cellSize - next) < 0.01f) return;
            _cellSize = next;
            _needsRebuild = true;
        }
    }

    [UserProperty]
    public int CellRadius
    {
        get => _cellRadius;
        set
        {
            int next = Math.Clamp(value, 1, 5);
            if (_cellRadius == next) return;
            _cellRadius = next;
            _needsRebuild = true;
        }
    }

    [UserProperty]
    public int StarsPerCell
    {
        get => _starsPerCell;
        set
        {
            int next = Math.Clamp(value, 1, 48);
            if (_starsPerCell == next) return;
            _starsPerCell = next;
            _needsRebuild = true;
        }
    }

    /// <summary>Near-field cell size — smaller = more close fly-by stars.</summary>
    [UserProperty]
    public float NearCellSize
    {
        get => _nearCellSize;
        set
        {
            float next = Math.Clamp(value, 8f, 200f);
            if (Math.Abs(_nearCellSize - next) < 0.01f) return;
            _nearCellSize = next;
            _needsRebuild = true;
        }
    }

    [UserProperty]
    public int NearCellRadius
    {
        get => _nearCellRadius;
        set
        {
            int next = Math.Clamp(value, 1, 5);
            if (_nearCellRadius == next) return;
            _nearCellRadius = next;
            _needsRebuild = true;
        }
    }

    [UserProperty]
    public int NearStarsPerCell
    {
        get => _nearStarsPerCell;
        set
        {
            int next = Math.Clamp(value, 0, 32);
            if (_nearStarsPerCell == next) return;
            _nearStarsPerCell = next;
            _needsRebuild = true;
        }
    }

    /// <summary>Minimum world half-extent (far layer uses screen-space size on top of this).</summary>
    [UserProperty]
    public float StarSize
    {
        get => _starSize;
        set => _starSize = Math.Clamp(value, 0.05f, 20f);
    }

    [UserProperty]
    public float NearStarSize
    {
        get => _nearStarSize;
        set => _nearStarSize = Math.Clamp(value, 0.05f, 20f);
    }

    /// <summary>
    /// Hard cap on billboard half-extent (world units). Close stars keep parallax but
    /// never fill the screen.
    /// </summary>
    [UserProperty]
    public float MaxStarSize
    {
        get => _maxStarSize;
        set => _maxStarSize = Math.Clamp(value, 0.1f, 50f);
    }

    /// <summary>
    /// Clip-space half-size floor for distant stars (~0.002–0.005). Prevents sub-pixel flicker.
    /// </summary>
    [UserProperty]
    public float AngularSize
    {
        get => _angularSize;
        set => _angularSize = Math.Clamp(value, 0.0005f, 0.02f);
    }

    [UserProperty]
    public float Brightness
    {
        get => _brightness;
        set => _brightness = Math.Clamp(value, 0.05f, 8f);
    }

    [UserProperty]
    public Vector4 StarColor
    {
        get => _starColor;
        set => _starColor = value;
    }

    [UserProperty]
    public int Seed
    {
        get => _seed;
        set
        {
            if (_seed == value) return;
            _seed = value;
            _needsRebuild = true;
        }
    }

    /// <summary>Brightness fade starts at this fraction of the far bubble radius (keep high to avoid side flicker).</summary>
    [UserProperty]
    public float FadeStart
    {
        get => _fadeStart;
        set => _fadeStart = Math.Clamp(value, 0.5f, 0.98f);
    }

    [UserProperty]
    public bool FollowCamera { get; set; } = true;

    public override void OnAttach()
    {
        base.OnAttach();
        EnsurePlane();
        RebuildMesh();
        UpdateFollow();
        UpdateMaterialParameters();
    }

    public override void OnDetach()
    {
        if (_planeNode != null && Owner != null)
            Owner.RemoveChild(_planeNode);
        _planeNode = null;
        _meshComponent = null;
        _material = null;
        base.OnDetach();
    }

    public override void OnUpdate(float dt)
    {
        base.OnUpdate(dt);
        if (Owner == null)
            return;

        EnsurePlane();

        if (FollowCamera)
        {
            Vector3 cam = GameRenderer.CameraPosition;
            int cx = (int)MathF.Floor(cam.X / _cellSize);
            int cy = (int)MathF.Floor(cam.Y / _cellSize);
            int cz = (int)MathF.Floor(cam.Z / _cellSize);
            int nx = (int)MathF.Floor(cam.X / _nearCellSize);
            int ny = (int)MathF.Floor(cam.Y / _nearCellSize);
            int nz = (int)MathF.Floor(cam.Z / _nearCellSize);

            if (cx != _cellX || cy != _cellY || cz != _cellZ
                || nx != _nearCellX || ny != _nearCellY || nz != _nearCellZ)
            {
                _cellX = cx;
                _cellY = cy;
                _cellZ = cz;
                _nearCellX = nx;
                _nearCellY = ny;
                _nearCellZ = nz;
                _needsRebuild = true;
            }
            UpdateFollow();
        }

        if (_needsRebuild)
            RebuildMesh();

        UpdateMaterialParameters();
    }

    private void EnsurePlane()
    {
        if (Owner == null)
            return;

        var stale = new List<GameObject>();
        foreach (var child in Owner.Children)
        {
            if (child is GraphNode node
                && node.Name == PlaneNodeName
                && !ReferenceEquals(node, _planeNode))
                stale.Add(child);
        }
        foreach (var child in stale)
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
                Name = "SpaceStarfield",
                DepthMode = ForwardDepthMode.TestAndWrite,
                // Opaque + brightness fade (not alpha) avoids translucent depth flicker.
                BlendMode = ForwardBlendMode.Opaque,
                DoubleSided = true,
                ReceiveShadows = false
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
            _meshComponent.CastShadows = false;
        }
    }

    private void UpdateFollow()
    {
        if (_planeNode == null || Owner == null)
            return;

        // Anchor at the far-lattice cell origin — all verts are relative to this.
        Vector3 worldOrigin = new(_cellX * _cellSize, _cellY * _cellSize, _cellZ * _cellSize);
        Matrix4 parent = Owner.WorldMatrix;
        Vector3 localTarget = Math.Abs(parent.Determinant) > 1e-6f
            ? Vector3.TransformPosition(worldOrigin, Matrix4.Invert(parent))
            : worldOrigin;

        if ((localTarget - _planeNode.LocalPosition).LengthSquared > 1e-8f)
            _planeNode.LocalPosition = localTarget;
        _planeNode.LocalRotation = Matrix4.Identity;
        _planeNode.LocalScale = Vector3.One;
    }

    private void RebuildMesh()
    {
        _needsRebuild = false;
        if (_meshComponent == null)
            return;

        Vector3 cam = GameRenderer.CameraPosition;
        if (_cellX == int.MinValue)
        {
            _cellX = (int)MathF.Floor(cam.X / _cellSize);
            _cellY = (int)MathF.Floor(cam.Y / _cellSize);
            _cellZ = (int)MathF.Floor(cam.Z / _cellSize);
            _nearCellX = (int)MathF.Floor(cam.X / _nearCellSize);
            _nearCellY = (int)MathF.Floor(cam.Y / _nearCellSize);
            _nearCellZ = (int)MathF.Floor(cam.Z / _nearCellSize);
        }

        Vector3 origin = new(_cellX * _cellSize, _cellY * _cellSize, _cellZ * _cellSize);

        int farCells = 2 * _cellRadius + 1;
        int nearCells = 2 * _nearCellRadius + 1;
        int starCount = farCells * farCells * farCells * _starsPerCell
                      + nearCells * nearCells * nearCells * _nearStarsPerCell;

        var vertices = new List<Vertex>(starCount * 4);
        var indices = new List<uint>(starCount * 6);

        AppendLayer(
            vertices, indices, origin,
            _cellX, _cellY, _cellZ,
            _cellSize, _cellRadius, _starsPerCell, _seed,
            layerNear: false);

        if (_nearStarsPerCell > 0)
        {
            AppendLayer(
                vertices, indices, origin,
                _nearCellX, _nearCellY, _nearCellZ,
                _nearCellSize, _nearCellRadius, _nearStarsPerCell, _seed ^ unchecked((int)0xC0FFEE),
                layerNear: true);
        }

        _meshComponent.Mesh = new Mesh(vertices.ToArray(), indices.ToArray());

        if (Owner?.Graph is { } graph)
        {
            graph.StructureDirty = true;
            graph.IsDirty = true;
            graph.InvalidateBVH();
        }
    }

    private void AppendLayer(
        List<Vertex> vertices,
        List<uint> indices,
        Vector3 meshOrigin,
        int baseCx, int baseCy, int baseCz,
        float cellSize,
        int radius,
        int starsPerCell,
        int seed,
        bool layerNear)
    {
        Vector2 c0 = new(-1f, -1f);
        Vector2 c1 = new(1f, -1f);
        Vector2 c2 = new(1f, 1f);
        Vector2 c3 = new(-1f, 1f);

        // Far layer: skip stars extremely close to the camera (near layer owns those).
        float minDist = layerNear ? 1.5f : MathF.Max(12f, _nearCellSize * (_nearCellRadius + 0.5f) * 0.85f);
        float maxDist = layerNear
            ? (_nearCellRadius + 0.55f) * cellSize
            : (_cellRadius + 0.55f) * cellSize;

        for (int dz = -radius; dz <= radius; dz++)
        for (int dy = -radius; dy <= radius; dy++)
        for (int dx = -radius; dx <= radius; dx++)
        {
            int cx = baseCx + dx;
            int cy = baseCy + dy;
            int cz = baseCz + dz;
            Vector3 cellMin = new(cx * cellSize, cy * cellSize, cz * cellSize);

            for (int s = 0; s < starsPerCell; s++)
            {
                uint h0 = Hash(cx, cy, cz, s, seed);
                uint h1 = Hash(cx, cy, cz, s, seed ^ unchecked((int)0xA5A5A5A5));
                uint h2 = Hash(cx, cy, cz, s, seed ^ unchecked((int)0x3C6EF372));
                uint h3 = Hash(cx, cy, cz, s, seed ^ unchecked((int)0x1F123BB5));

                Vector3 world = cellMin + new Vector3(
                    Hash01(h0) * cellSize,
                    Hash01(h1) * cellSize,
                    Hash01(h2) * cellSize);

                float distFromCam = (world - GameRenderer.CameraPosition).Length;
                if (distFromCam < minDist || distFromCam > maxDist)
                    continue;

                Vector3 local = world - meshOrigin;

                float bri = 0.5f + 0.5f * Hash01(h3);
                float cool = Hash01(h0 ^ h2);
                // A encodes brightness; B channel low bit via blue channel stores near/far
                // (shader uses color.a for bri; near flagged by packing 1 into unused — use
                // color and let Parameter distinguish: encode near as color.a > 0 with
                // UV sign... Simpler: pack layer in color: near gets a in [0.5,1], and
                // we pass nearStarSize via params. Shader uses aColor.a as bri only;
                // layer size chosen by comparing — actually pass layer flag in UV by
                // using corner.x and encode layer in sign of a unused channel.
                // Use: tint.a = bri; and set normal... Easiest: two size params, and
                // encode layer in vertex color blue slightly — no, use UV.y of center?
                // Corners are ±1. Pack layer into color: for near, bri in [0,1] but
                // we add 0 to a and set Parameter. Shader picks size from
                // aColor.a >= 0 always; encode near as bri' = bri * 0.5 + 0.5 for near
                // and bri * 0.5 for far — then shader: isNear = a > 0.5, bri = isNear ? (a-0.5)*2 : a*2.
                float packedBri = layerNear ? (0.5f + 0.5f * bri) : (0.5f * bri);

                Vector4 tint = new(
                    MathHelper.Clamp(_starColor.X * (0.85f + 0.2f * cool), 0f, 1f),
                    MathHelper.Clamp(_starColor.Y * (0.9f + 0.1f * bri), 0f, 1f),
                    MathHelper.Clamp(_starColor.Z, 0f, 1f),
                    MathHelper.Clamp(packedBri, 0f, 1f));

                uint baseV = (uint)vertices.Count;
                vertices.Add(new Vertex(local, Vector3.UnitY, c0, Vector3.UnitX, tint));
                vertices.Add(new Vertex(local, Vector3.UnitY, c1, Vector3.UnitX, tint));
                vertices.Add(new Vertex(local, Vector3.UnitY, c2, Vector3.UnitX, tint));
                vertices.Add(new Vertex(local, Vector3.UnitY, c3, Vector3.UnitX, tint));

                indices.Add(baseV + 0);
                indices.Add(baseV + 1);
                indices.Add(baseV + 2);
                indices.Add(baseV + 0);
                indices.Add(baseV + 2);
                indices.Add(baseV + 3);
            }
        }
    }

    private void UpdateMaterialParameters()
    {
        if (_material == null)
            return;

        float bubbleRadius = (_cellRadius + 0.5f) * _cellSize;
        _material.Parameter0 = new Vector4(_starColor.X, _starColor.Y, _starColor.Z, _brightness);
        _material.Parameter1 = new Vector4(
            _starSize,
            bubbleRadius * _fadeStart,
            bubbleRadius,
            _angularSize);
        _material.Parameter2 = new Vector4(_nearStarSize, _maxStarSize, 0f, 0f);
        _material.Parameter3 = Vector4.Zero;
    }

    private static uint Hash(int x, int y, int z, int i, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 2147483647 + i * 1013904223 + seed * 2654435761);
            h ^= h >> 13;
            h *= 1274126177u;
            h ^= h >> 16;
            return h;
        }
    }

    private static float Hash01(uint h) => (h & 0xFFFFFFu) / 16777215f;
}
