using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Homing missile. Spawned from a hidden <see cref="StarshipNode.MissileTemplate"/> clone.
/// Slow motor spool + inertial velocity, and steering via simulated torque on the nose
/// (no instant snaps toward the lock).
/// </summary>
public class MissileNode : GameNode
{
    public const float DamageToEnemy = 0.8f;
    public const float DamageToPlayer = 0.8f;

    private Vector3 _velocity;
    private Vector3 _nose;
    private Vector3 _cruiseDir;
    private Vector3 _angVel;
    private float _life;
    private bool _flying;

    public MissileNode()
    {
        Name = "Missile";
        CastShadows = true;
    }

    /// <summary>Craft that launched this missile (skipped on hit tests).</summary>
    [Browsable(false)]
    public GraphNode? Owner { get; set; }

    /// <summary>Node to home toward (e.g. locked space mine). Null = hold launch aim.</summary>
    [ShowInEditor]
    [Category("Missile")]
    [Description("Target this missile homes toward.")]
    public GraphNode? TargetNode { get; set; }

    [ShowInEditor]
    [Category("Missile")]
    [Description("Maximum cruise speed in world units per second.")]
    public float Speed { get; set; } = 95f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Extra speed along the nose at ignition (on top of inherited ship velocity). Keep near zero.")]
    public float LaunchSpeed { get; set; } = 0f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Forward motor acceleration along the nose (units/sec²). Low = slow spool-up.")]
    public float Acceleration { get; set; } = 2.25f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Max nose turn rate from torque (degrees per second).")]
    public float TurnRate { get; set; } = 75f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Angular acceleration from steering torque (degrees per second²).")]
    public float Torque { get; set; } = 90f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Angular velocity damping (1/sec). Higher = less overshoot.")]
    public float AngularDamping { get; set; } = 2.2f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("How fast sideways (inertia) velocity bleeds off while thrusting (1/sec).")]
    public float LateralDamping { get; set; } = 1.4f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("Seconds before the missile gives up and despawns.")]
    public float Lifetime { get; set; } = 24f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("World-space hit radius against the target.")]
    public float HitRadius { get; set; } = 2.8f;

    [ShowInEditor]
    [Category("Missile")]
    [Description("One-shot explosion FX played at the missile position when it hits or times out.")]
    public string ExplosionFXPath { get; set; } = "assets/explosion.particlefx.json";

    /// <summary>
    /// Arm pursuit. <paramref name="initialDirection"/> is the rail/nose facing at spawn
    /// (always ship-forward when locked — chase happens over time via torque).
    /// </summary>
    public void Launch(GraphNode? target, Vector3 initialDirection, Vector3 inheritVelocity = default)
    {
        TargetNode = target;
        Vector3 dir = initialDirection.LengthSquared > 1e-8f
            ? Vector3.Normalize(initialDirection)
            : Vector3.UnitZ;

        _nose = dir;
        _cruiseDir = dir;
        _angVel = Vector3.Zero;
        float kick = Math.Max(0f, LaunchSpeed);
        _velocity = inheritVelocity + dir * kick;
        _life = Math.Max(Lifetime, 0.1f);
        _flying = true;

        MeshProcedurals.OrientPlusZToward(this, _nose, Vector3.UnitY);
        BeginChildParticleFx();

        if (PhysicsEnabled && PhysicsType != PhysicsType.None && Graph != null)
        {
            Graph.TryEnsurePhysicsBody(this);
            LinearVelocity = _velocity;
        }
    }

    public override void OnInit()
    {
        base.OnInit();
        if (GetComponent<StaticMeshComponent>() == null && string.IsNullOrEmpty(StaticMeshPath))
        {
            bool hasMeshChild = false;
            foreach (var child in Children)
            {
                if (child is GraphNode gn && gn.GetComponent<StaticMeshComponent>() != null)
                {
                    hasMeshChild = true;
                    break;
                }
            }
            if (!hasMeshChild)
                SetStaticMesh("3d/missile.fbx");
        }
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        if (!_flying || ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        float step = Math.Max(dt, 0f);
        float maxSpeed = Math.Max(Speed, 1f);
        float accel = Math.Max(Acceleration, 0f);
        float latDamp = Math.Max(LateralDamping, 0f);

        Vector3 seekDir = _cruiseDir;
        if (TryHitTarget())
            return;

        if (TargetNode != null)
        {
            Vector3 toTarget = TargetNode.WorldPosition - WorldPosition;
            float distSq = toTarget.LengthSquared;
            if (distSq > 1e-8f)
                seekDir = Vector3.Normalize(toTarget);
        }

        if (_nose.LengthSquared < 1e-8f)
            _nose = seekDir;
        else
            _nose = Vector3.Normalize(_nose);

        ApplySteeringTorque(seekDir, step);

        // Thrust along nose — velocity keeps inertia; lateral bleed fights hard cuts.
        _velocity += _nose * (accel * step);

        float along = Vector3.Dot(_velocity, _nose);
        Vector3 fwd = _nose * along;
        Vector3 lateral = _velocity - fwd;
        float latKeep = MathF.Exp(-latDamp * step);
        _velocity = fwd + lateral * latKeep;

        float spd = _velocity.Length;
        if (spd > maxSpeed)
            _velocity *= maxSpeed / spd;

        // Show torque on the body — face the nose, not an instant velocity snap.
        MeshProcedurals.OrientPlusZToward(this, _nose, Vector3.UnitY);

        if (PhysicsBodyID.HasValue)
        {
            LinearVelocity = _velocity;
            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }
        else
        {
            LocalPosition += _velocity * step;
            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        _life -= step;
        if (_life <= 0f)
            Despawn();
    }

    /// <summary>
    /// Accelerate angular velocity toward the seek direction (torque), then integrate nose.
    /// </summary>
    private void ApplySteeringTorque(Vector3 seekDir, float dt)
    {
        seekDir = Vector3.Normalize(seekDir);
        float dot = Math.Clamp(Vector3.Dot(_nose, seekDir), -1f, 1f);
        float err = MathF.Acos(dot);

        float maxOmega = MathHelper.DegreesToRadians(Math.Max(TurnRate, 1f));
        float maxAlpha = MathHelper.DegreesToRadians(Math.Max(Torque, 1f));
        float angDamp = Math.Max(AngularDamping, 0f);

        Vector3 axis = Vector3.Cross(_nose, seekDir);
        if (axis.LengthSquared > 1e-10f && err > 1e-4f)
        {
            axis.Normalize();
            // Desired spin closes the heading error, capped by TurnRate.
            float desiredOmega = Math.Min(err * 2.5f, maxOmega);
            float currentOmega = Vector3.Dot(_angVel, axis);
            float omegaErr = desiredOmega - currentOmega;
            float alpha = Math.Clamp(omegaErr * 6f, -maxAlpha, maxAlpha);
            _angVel += axis * (alpha * dt);
        }

        _angVel *= MathF.Exp(-angDamp * dt);

        float w = _angVel.Length;
        if (w > 1e-6f)
        {
            Vector3 spinAxis = _angVel / w;
            _nose = Vector3.Normalize(
                Vector3.Transform(_nose, Quaternion.FromAxisAngle(spinAxis, w * dt)));
        }
    }

    private void BeginChildParticleFx()
    {
        var particles = GameRenderer.Current?.RasterManager?.ParticleSystem;
        void Walk(GraphNode n)
        {
            if (n is ParticleFXNode pfx)
            {
                pfx.BindParticleSystem(particles);
                pfx.Begin();
            }
            foreach (var child in n.Children)
            {
                if (child is GraphNode gn)
                    Walk(gn);
            }
        }
        Walk(this);
    }

    /// <summary>
    /// Damage the intended side (player missiles → <see cref="GameEnemy"/>,
    /// enemy missiles → player), then explode.
    /// </summary>
    private bool TryHitTarget()
    {
        float hitR = Math.Max(HitRadius, 0.1f);
        float hitRSq = hitR * hitR;
        Vector3 origin = WorldPosition;
        bool fromEnemy = Owner is GameEnemy;

        if (fromEnemy)
        {
            if (TargetNode is StarshipNode lockedPlayer
                && !ReferenceEquals(lockedPlayer, Owner)
                && (lockedPlayer.WorldPosition - origin).LengthSquared <= hitRSq)
            {
                lockedPlayer.Hit(DamageToPlayer);
                Despawn();
                return true;
            }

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

        if (TargetNode is GameEnemy locked && !locked.IsDead && !ReferenceEquals(locked, Owner))
        {
            if ((locked.WorldPosition - origin).LengthSquared <= hitRSq)
            {
                locked.Hit(DamageToEnemy);
                Despawn();
                return true;
            }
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
        Vector3 explodeAt = WorldPosition;
        string fxPath = ExplosionFXPath;
        var graph = Graph;

        // Stop nozzle/smoke child FX before removing the missile from the scene graph.
        // Destroy() also shuts down nested ParticleFXNode emitters; explosion is spawned
        // separately at world root via PlayFX (never parented under the missile).
        CurrentScene.Destroy(this);
        if (graph != null)
            graph.StructureDirty = true;

        if (!string.IsNullOrWhiteSpace(fxPath))
            CurrentScene.PlayFX(fxPath, explodeAt, autoBegin: true);
    }
}
