using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

/// <summary>
/// Scene-placed library of procedural meshes. Drop into a scene (e.g. mission1); OnInit
/// builds shared assets and exposes them via public statics for spawners (StarshipNode, etc.).
/// </summary>
public class MeshProcedurals : GameNode
{
    private const int LaserBoltAssetVersion = 5;
    private const string LaserBoltShaderStem = "Shaders/LaserBolt";
    // rgb tint + linear brightness (keep w modest so tonemap preserves red).
    private static readonly Vector4 LaserBoltColor = new(1.0f, 0.08f, 0.03f, 4.5f);
    private static readonly Vector3 LaserBoltLightColor = new(1.0f, 0.15f, 0.06f);
    private const float LaserBoltLightIntensity = 48f;
    private const float LaserBoltLightRange = 3.5f; // 25% of prior 14

    /// <summary>Live library node in the current scene (if any).</summary>
    public static MeshProcedurals? Instance { get; private set; }

    /// <summary>Shared laser-bolt mesh (elongated along +Z).</summary>
    public static Mesh? LaserBoltMesh { get; private set; }

    /// <summary>Shared forward material for laser bolts (same post-deferred path as stars).</summary>
    public static MaterialForward? LaserBoltMaterial { get; private set; }

    private static int _laserBoltBuiltVersion;

    public MeshProcedurals()
    {
        Name = "MeshProcedurals";
    }

    public override void OnInit()
    {
        base.OnInit();
        Instance = this;
        EnsureLaserBoltAssets();

        // Library marker only — keep invisible so it never steals the shared mesh visually.
        IsVisible = false;
        LocalScale = Vector3.One;
    }

    public override void Stop()
    {
        if (ReferenceEquals(Instance, this))
            Instance = null;
        base.Stop();
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Instance, this))
            Instance = null;
        base.OnDestroy();
    }

    /// <summary>Build shared laser mesh/material if missing (safe to call from spawners).</summary>
    public static void EnsureLaserBoltAssets()
    {
        if (_laserBoltBuiltVersion == LaserBoltAssetVersion
            && LaserBoltMesh != null
            && LaserBoltMaterial != null)
        {
            LaserBoltMaterial.Parameter0 = LaserBoltColor;
            return;
        }

        // +20% over prior thin bolts; length along +Z (nose).
        LaserBoltMesh = BuildLaserBoltMesh(length: 1.44f, radius: 0.0336f, segments: 10);
        LaserBoltMesh.ExcludeFromShadows = true;

        // Opaque like SpaceStarfield — additive + huge HDR was tonemap-crushing to gray/white.
        LaserBoltMaterial = new MaterialForward(LaserBoltShaderStem)
        {
            Name = "LaserBolt",
            DepthMode = ForwardDepthMode.TestAndWrite,
            BlendMode = ForwardBlendMode.Opaque,
            DoubleSided = true,
            ReceiveShadows = false,
            Parameter0 = LaserBoltColor
        };

        _laserBoltBuiltVersion = LaserBoltAssetVersion;
    }

    /// <summary>
    /// Spawn a flying bolt at <paramref name="worldOrigin"/> traveling toward
    /// <paramref name="worldAim"/> (visual only — no damage yet).
    /// </summary>
    public static LaserBoltNode? SpawnLaserBolt(
        Vector3 worldOrigin,
        Vector3 worldAim,
        float speed = 110.5f,
        GraphNode? owner = null)
    {
        EnsureLaserBoltAssets();
        if (CurrentScene.Graph == null || LaserBoltMesh == null || LaserBoltMaterial == null)
            return null;

        Vector3 dir = worldAim - worldOrigin;
        if (dir.LengthSquared < 1e-8f)
            dir = Vector3.UnitZ;
        else
            dir.Normalize();

        var bolt = new LaserBoltNode();
        bolt.Owner = owner;
        bolt.LocalPosition = worldOrigin;
        OrientPlusZToward(bolt, dir, Vector3.UnitY);
        AttachLaserBoltVisual(bolt);
        bolt.Launch(dir, speed);

        // Bake world matrix before ECS sees the node (AddRoot alone does not update transforms).
        bolt.UpdateWorldTransform(Matrix4.Identity);

        CurrentScene.Graph.AddRoot(bolt);
        if (CurrentScene.Graph.State == GraphState.Playing
            || CurrentScene.Graph.State == GraphState.Paused)
            bolt.Play();

        return bolt;
    }

    /// <summary>Put the shared laser mesh on <paramref name="host"/> (component on the node itself).</summary>
    public static void AttachLaserBoltVisual(GraphNode host)
    {
        EnsureLaserBoltAssets();
        if (LaserBoltMesh == null || LaserBoltMaterial == null)
            return;

        // Drop prior procedural child wrappers / components from older revisions.
        for (int i = host.Children.Count - 1; i >= 0; i--)
        {
            if (host.Children[i] is GraphNode child && child.Name == "LaserBoltMesh")
                host.RemoveChild(child);
            else if (host.Children[i] is StaticMeshComponent oldSmc)
                host.RemoveComponent(oldSmc);
        }

        var smc = new StaticMeshComponent
        {
            Mesh = LaserBoltMesh,
            Material = LaserBoltMaterial,
            CastShadows = false
        };
        host.AddComponent(smc);
        host.EnvironmentMapping = false;
        host.CastShadows = false;
        AttachLaserBoltLight(host);
    }

    private static void AttachLaserBoltLight(GraphNode host)
    {
        var light = host.GetComponent<GameLight3D>();
        if (light == null)
        {
            light = new GameLight3D
            {
                Type = Light3DType.Point,
                HasSpecular = true,
                EnableVolumetric = false
            };
            host.AddComponent(light);
        }

        light.Color = LaserBoltLightColor;
        light.Intensity = LaserBoltLightIntensity;
        light.Range = LaserBoltLightRange;
        light.CastShadows = false;
    }

    /// <summary>Elongated cylinder with pointed nose, length along +Z, origin near the tail.</summary>
    public static Mesh BuildLaserBoltMesh(float length, float radius, int segments)
    {
        segments = Math.Clamp(segments, 4, 32);
        length = Math.Max(length, 0.1f);
        radius = Math.Max(radius, 0.005f);

        float bodyLen = length * 0.78f;
        float tipLen = length - bodyLen;
        float z0 = 0f;
        float z1 = bodyLen;
        float zTip = length;

        var verts = new List<Vertex>(segments * 6 + 2);
        var indices = new List<uint>(segments * 15);

        void Ring(float z, float r, Vector3 normalHint)
        {
            for (int i = 0; i < segments; i++)
            {
                float a = (MathF.PI * 2f * i) / segments;
                float c = MathF.Cos(a);
                float s = MathF.Sin(a);
                Vector3 n = new Vector3(c, s, 0f);
                if (normalHint.LengthSquared > 1e-6f)
                    n = Vector3.Normalize(n + normalHint * 0.35f);
                verts.Add(new Vertex(
                    new Vector3(c * r, s * r, z),
                    n,
                    new Vector2((float)i / segments, z / length),
                    Vector3.UnitZ,
                    Vector4.One));
            }
        }

        int baseTail = verts.Count;
        Ring(z0, radius * 0.65f, -Vector3.UnitZ);
        int baseBody = verts.Count;
        Ring(z0 + bodyLen * 0.1f, radius, Vector3.Zero);
        int baseMid = verts.Count;
        Ring(z1, radius * 0.9f, Vector3.Zero);
        int tipIdx = verts.Count;
        verts.Add(new Vertex(
            new Vector3(0f, 0f, zTip),
            Vector3.UnitZ,
            new Vector2(0.5f, 1f),
            Vector3.UnitX,
            Vector4.One));

        // Outward sides (CCW when viewed from outside) — matches PrefabGen / Back-face cull.
        void StitchOutward(int a, int b)
        {
            for (int i = 0; i < segments; i++)
            {
                uint i0 = (uint)(a + i);
                uint i1 = (uint)(a + (i + 1) % segments);
                uint j0 = (uint)(b + i);
                uint j1 = (uint)(b + (i + 1) % segments);
                indices.Add(i0); indices.Add(j0); indices.Add(i1);
                indices.Add(i1); indices.Add(j0); indices.Add(j1);
            }
        }

        StitchOutward(baseTail, baseBody);
        StitchOutward(baseBody, baseMid);
        for (int i = 0; i < segments; i++)
        {
            uint i0 = (uint)(baseMid + i);
            uint i1 = (uint)(baseMid + (i + 1) % segments);
            indices.Add(i0);
            indices.Add((uint)tipIdx);
            indices.Add(i1);
        }

        int capCenter = verts.Count;
        verts.Add(new Vertex(
            new Vector3(0f, 0f, z0),
            -Vector3.UnitZ,
            new Vector2(0.5f, 0f),
            Vector3.UnitX,
            Vector4.One));
        for (int i = 0; i < segments; i++)
        {
            uint i0 = (uint)(baseTail + i);
            uint i1 = (uint)(baseTail + (i + 1) % segments);
            indices.Add((uint)capCenter);
            indices.Add(i0);
            indices.Add(i1);
        }

        return new Mesh(verts.ToArray(), indices.ToArray());
    }

    /// <summary>Orient so local +Z points along <paramref name="worldDir"/> (ship/nose convention).</summary>
    public static void OrientPlusZToward(GraphNode node, Vector3 worldDir, Vector3 upHint)
    {
        Vector3 z = worldDir.LengthSquared > 1e-8f ? Vector3.Normalize(worldDir) : Vector3.UnitZ;
        Vector3 up = upHint.LengthSquared > 1e-8f ? upHint.Normalized() : Vector3.UnitY;
        Vector3 x = Vector3.Cross(up, z);
        if (x.LengthSquared < 1e-8f)
        {
            up = MathF.Abs(z.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            x = Vector3.Cross(up, z);
        }
        x.Normalize();
        Vector3 y = Vector3.Normalize(Vector3.Cross(z, x));
        node.LocalRotation = new Matrix4(
            new Vector4(x, 0f),
            new Vector4(y, 0f),
            new Vector4(z, 0f),
            Vector4.UnitW);
    }
}

/// <summary>Visual laser projectile. Spawns via <see cref="MeshProcedurals.SpawnLaserBolt"/>.</summary>
public class LaserBoltNode : GameNode
{
    public const float DamageToEnemy = 0.1f;
    public const float DamageToPlayer = 0.1f;

    private Vector3 _velocity;
    private float _life;
    private bool _flying;

    public float Lifetime { get; set; } = 1.6f;

    /// <summary>World-space hit radius against ships.</summary>
    public float HitRadius { get; set; } = 1.6f;

    /// <summary>Firing craft — skipped on hit tests so a bolt cannot strike its own muzzle.</summary>
    public GraphNode? Owner { get; set; }

    public LaserBoltNode()
    {
        Name = "LaserBolt";
        EnvironmentMapping = false;
        CastShadows = false;
    }

    public void Launch(Vector3 worldDirection, float speed)
    {
        Vector3 dir = worldDirection.LengthSquared > 1e-8f
            ? Vector3.Normalize(worldDirection)
            : Vector3.UnitZ;
        _velocity = dir * Math.Max(speed, 1f);
        _life = Lifetime;
        _flying = true;
    }

    public override void OnInit()
    {
        base.OnInit();
        MeshProcedurals.EnsureLaserBoltAssets();
        // Play()/SaveState can run after spawn attach — ensure the mesh is present.
        if (GetComponent<StaticMeshComponent>() == null)
            MeshProcedurals.AttachLaserBoltVisual(this);
        UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        if (!_flying || ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        float step = Math.Max(dt, 0f);
        LocalPosition += _velocity * step;
        UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);

        if (TryHitTarget())
            return;

        _life -= step;
        if (_life <= 0f)
            Despawn();
    }

    private bool TryHitTarget()
    {
        float hitR = Math.Max(HitRadius, 0.1f);
        float hitRSq = hitR * hitR;
        Vector3 origin = WorldPosition;
        bool fromEnemy = Owner is GameEnemy;

        if (fromEnemy)
        {
            if (GameHud.PlayerNode is StarshipNode player
                && !ReferenceEquals(player, Owner)
                && (player.WorldPosition - origin).LengthSquared <= hitRSq)
            {
                player.Hit(DamageToPlayer);
                Despawn();
                return true;
            }
            return false;
        }

        foreach (var enemy in CurrentScene.FindNodes<GameEnemy>())
        {
            if (enemy == null || enemy.IsDead)
                continue;
            if (ReferenceEquals(enemy, Owner))
                continue;
            if ((enemy.WorldPosition - origin).LengthSquared > hitRSq)
                continue;

            enemy.Hit(DamageToEnemy);
            Despawn();
            return true;
        }

        return false;
    }

    private void Despawn()
    {
        _flying = false;
        var graph = Graph;
        CurrentScene.Destroy(this);
        if (graph != null)
            graph.StructureDirty = true;
    }
}
