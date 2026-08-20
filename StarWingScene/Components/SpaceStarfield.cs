using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Camera-relative infinite star field. Stars stay hashed in a wrapping lattice so they
/// do not crawl, remain dots while the camera is still, and stretch into multi-color
/// warp trails when the camera moves.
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

    private Vector3 _prevCameraPos;
    private bool _hasPrevCamera;

    private float _cellSize = 360f;
    private int _cellRadius = 4;
    private int _starsPerCell = 12;

    private float _nearCellSize = 48f;
    private int _nearCellRadius = 3;
    private int _nearStarsPerCell = 0;

    private float _starSize = 0.08f;
    private float _nearStarSize = 0.08f;
    private float _maxStarSize = 8f;
    private float _angularSize = 0.0028f;
    private float _brightness = 1.8f;
    private Vector4 _starColor = new(0.92f, 0.95f, 1f, 1f);
    private int _seed = 1337;
    private float _fadeStart = 0.94f;
    /// <summary>Screen-space streak length multiplier at full throttle (1 ≈ ~25% of view width).</summary>
    private float _streakScale = 1f;
    private float _streakThreshold = 0.08f;
    private float _minAheadDistance = 720f;
    private float _lastDt = 1f / 60f;
    private float _smoothedSpeed01;
    private Vector3 _smoothedCamMove;
    private float _smoothedDt = 1f / 60f;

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
            int next = Math.Clamp(value, 1, 6);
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

    [UserProperty]
    public float StarSize
    {
        get => _starSize;
        set => _starSize = Math.Clamp(value, 0.01f, 4f);
    }

    [UserProperty]
    public float NearStarSize
    {
        get => _nearStarSize;
        set => _nearStarSize = Math.Clamp(value, 0.01f, 4f);
    }

    /// <summary>Hard cap on billboard half-extent so stars stay dots, not blocks.</summary>
    [UserProperty]
    public float MaxStarSize
    {
        get => _maxStarSize;
        set => _maxStarSize = Math.Clamp(value, 0.5f, 40f);
    }

    /// <summary>Clip-space half-size for distant dots (~0.0005–0.0015).</summary>
    [UserProperty]
    public float AngularSize
    {
        get => _angularSize;
        set => _angularSize = Math.Clamp(value, 0.0008f, 0.012f);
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

    /// <summary>Only the last slice of the wrap bubble fades (keep high so in-view stars persist).</summary>
    [UserProperty]
    public float FadeStart
    {
        get => _fadeStart;
        set => _fadeStart = Math.Clamp(value, 0.75f, 0.99f);
    }

    /// <summary>Cinematic shutter for warp trails, in seconds at scale 1 (length is velocity × shutter).</summary>
    [UserProperty]
    public float StreakScale
    {
        get => _streakScale;
        set => _streakScale = Math.Clamp(value, 0.25f, 4f);
    }

    /// <summary>Speed fraction of max ship speed before dots become streaks.</summary>
    [UserProperty]
    public float StreakThreshold
    {
        get => _streakThreshold;
        set => _streakThreshold = Math.Clamp(value, 0.005f, 0.5f);
    }

    /// <summary>Stars in front of the camera closer than this are not spawned (wrap-ins stay far).</summary>
    [UserProperty]
    public float MinAheadDistance
    {
        get => _minAheadDistance;
        set
        {
            float next = Math.Clamp(value, 80f, 5000f);
            if (Math.Abs(_minAheadDistance - next) < 0.01f) return;
            _minAheadDistance = next;
            _needsRebuild = true;
        }
    }

    [UserProperty]
    public bool FollowCamera { get; set; } = true;

    public override void OnAttach()
    {
        base.OnAttach();
        _hasPrevCamera = false;
        _smoothedSpeed01 = 0f;
        _smoothedCamMove = Vector3.Zero;
        _smoothedDt = 1f / 60f;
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

        _lastDt = Math.Clamp(dt, 1f / 240f, 0.1f);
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
            _planeNode = new GraphNode { Name = PlaneNodeName, RenderKind = RenderKind.Rasterizer };
            Owner.AddChild(_planeNode, false);
        }
        else
        {
            _planeNode.RenderKind = RenderKind.Rasterizer;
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
                DepthMode = ForwardDepthMode.TestOnly,
                BlendMode = ForwardBlendMode.Opaque,
                DoubleSided = true,
                ReceiveShadows = false
            };
            _meshComponent.Material = _material;
            _meshComponent.CastShadows = false;
        }
        else
        {
            _material.DepthMode = ForwardDepthMode.TestOnly;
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

        Vector3 camPos = GameRenderer.CameraPosition;
        Vector3 camForward = GetCameraForward();
        float minAhead = MathF.Max(_minAheadDistance, (_cellRadius + 0.5f) * _cellSize * 0.55f);

        AppendLayer(
            vertices, indices, origin,
            _cellX, _cellY, _cellZ,
            _cellSize, _cellRadius, _starsPerCell, _seed,
            camPos, camForward, minAhead);

        if (_nearStarsPerCell > 0)
        {
            AppendLayer(
                vertices, indices, origin,
                _nearCellX, _nearCellY, _nearCellZ,
                _nearCellSize, _nearCellRadius, _nearStarsPerCell, _seed ^ unchecked((int)0xC0FFEE),
                camPos, camForward, minAhead);
        }

        var mesh = new Mesh(vertices.ToArray(), indices.ToArray()) { ExcludeFromShadows = true };
        _meshComponent.Mesh = mesh;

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
        Vector3 camPos,
        Vector3 camForward,
        float minAhead)
    {
        Vector2 c0 = new(-1f, -1f);
        Vector2 c1 = new(1f, -1f);
        Vector2 c2 = new(1f, 1f);
        Vector2 c3 = new(-1f, 1f);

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
                uint h4 = Hash(cx, cy, cz, s, seed ^ unchecked((int)0x9E3779B9));

                Vector3 world = cellMin + new Vector3(
                    Hash01(h0) * cellSize,
                    Hash01(h1) * cellSize,
                    Hash01(h2) * cellSize);

                Vector3 toStar = world - camPos;
                float dist = toStar.Length;
                if (dist > 1e-4f && Vector3.Dot(toStar / dist, camForward) > 0.12f && dist < minAhead)
                    continue;

                Vector3 local = world - meshOrigin;

                float bri = 0.35f + 0.65f * Hash01(h3);
                float spectral = Hash01(h4);
                // Hot blue-white / cool yellow-white variation (still stars stay mostly white).
                Vector3 tint = spectral < 0.55f
                    ? new Vector3(0.78f + 0.12f * spectral, 0.88f, 1f)
                    : spectral < 0.82f
                        ? new Vector3(1f, 0.96f, 0.88f)
                        : new Vector3(1f, 0.82f, 0.62f);

                Vector4 color = new(
                    MathHelper.Clamp(_starColor.X * tint.X, 0f, 1f),
                    MathHelper.Clamp(_starColor.Y * tint.Y, 0f, 1f),
                    MathHelper.Clamp(_starColor.Z * tint.Z, 0f, 1f),
                    MathHelper.Clamp(bri, 0f, 1f));

                uint baseV = (uint)vertices.Count;
                vertices.Add(new Vertex(local, Vector3.UnitY, c0, Vector3.UnitX, color));
                vertices.Add(new Vertex(local, Vector3.UnitY, c1, Vector3.UnitX, color));
                vertices.Add(new Vertex(local, Vector3.UnitY, c2, Vector3.UnitX, color));
                vertices.Add(new Vertex(local, Vector3.UnitY, c3, Vector3.UnitX, color));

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

        Vector3 cam = GameRenderer.CameraPosition;
        float bubbleRadius = (_cellRadius + 0.5f) * _cellSize;
        float maxShipSpeed = ResolveMaxShipSpeed();
        Vector3 frameMove = Vector3.Zero;
        if (_hasPrevCamera)
            frameMove = cam - _prevCameraPos;
        frameMove = PreferShipTravel(frameMove);
        float speed = frameMove.Length / _lastDt;
        float speed01 = Math.Clamp(speed / Math.Max(maxShipSpeed, 1f), 0f, 1.25f);
        float follow = 1f - MathF.Exp(-_lastDt / 0.2f);
        _smoothedSpeed01 += (speed01 - _smoothedSpeed01) * follow;
        _smoothedCamMove += (frameMove - _smoothedCamMove) * follow;
        float dtFollow = 1f - MathF.Exp(-_lastDt / 0.08f);
        _smoothedDt += (_lastDt - _smoothedDt) * dtFollow;
        _smoothedDt = Math.Clamp(_smoothedDt, 1f / 1000f, 0.08f);
        // ~1/8s shutter at scale 1: trail length = screen velocity × shutter (FPS-independent).
        float shutter = 0.125f * _streakScale;

        _material.Parameter0 = new Vector4(_starColor.X, _starColor.Y, _starColor.Z, _brightness);
        _material.Parameter1 = new Vector4(
            _starSize,
            bubbleRadius * _fadeStart,
            bubbleRadius,
            _angularSize);
        _material.Parameter2 = new Vector4(shutter, _maxStarSize, _smoothedSpeed01, _streakThreshold);
        _material.Parameter3 = new Vector4(_smoothedDt, 0f, 0f, _hasPrevCamera ? 1f : 0f);

        _prevCameraPos = cam;
        _hasPrevCamera = true;
    }

    private static float ResolveMaxShipSpeed()
    {
        float thrust = 18f;
        try
        {
            var ship = CurrentScene.FindNode<StarshipNode>();
            if (ship != null && ship.ThrustSpeed > 0.01f)
                thrust = ship.ThrustSpeed;
        }
        catch
        {
            // Editor preview may not have a live scene graph.
        }
        return StarshipNode.MaxAcceleration * thrust;
    }

    private Vector3 PreferShipTravel(Vector3 cameraMove)
    {
        try
        {
            var ship = CurrentScene.FindNode<StarshipNode>();
            if (ship == null || StarshipNode.Acceleration <= 0.01f || ship.ThrustSpeed <= 0.01f)
                return cameraMove;
            Vector3 nose = Vector3.TransformVector(StarshipNode.NoseLocal, ship.WorldMatrix);
            if (nose.LengthSquared < 1e-8f)
                return cameraMove;
            nose.Normalize();
            Vector3 shipMove = nose * (StarshipNode.Acceleration * ship.ThrustSpeed * _lastDt);
            if (shipMove.LengthSquared >= cameraMove.LengthSquared * 0.25f)
                return shipMove;
        }
        catch
        {
        }
        return cameraMove;
    }

    private static Vector3 GetCameraForward()
    {
        Matrix4 view = GameRenderer.ViewMatrix;
        if (Math.Abs(view.Determinant) < 1e-8f)
            return Vector3.UnitZ;
        Vector3 forward = -view.Inverted().Column2.Xyz;
        return forward.LengthSquared > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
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
