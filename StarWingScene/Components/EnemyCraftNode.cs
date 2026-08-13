using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Patrol / attack AI for the enemy fighter.
/// Attack runs: lead the player, fire on the pass, overshoot, then break to a flank waypoint.
/// Turns use torque + angular damping; thrust bleeds off while turning.
/// </summary>
public enum EnemyCraftAiMode
{
    GotoPoint,
    AttackPlayer
}

/// <summary>
/// Enemy starfighter. Drag into a scene to place <c>3d/enemycraft1.fbx</c>.
/// Registers with <see cref="GameHud"/> as a radar / lock trackable.
/// Inherits damage / death FX from <see cref="GameEnemy"/>.
/// </summary>
public class EnemyCraftNode : GameEnemy
{
    private const string CraftMeshPath = "3d/enemycraft1.fbx";
    private const string LaserSoundPath = "assets/sounds/laser.mp3";

    /// <summary>Visual nose after the FBX -90° yaw is craft -Z.</summary>
    public static readonly Vector3 NoseLocal = -Vector3.UnitZ;

    private readonly Random _rng = new();
    private Quaternion _orientation = Quaternion.Identity;
    private Vector3 _angVel;
    private bool _orientationCached;
    private bool _aiStarted;
    private EnemyCraftAiMode _mode;
    private Vector3 _waypoint;
    private bool _hasWaypoint;
    private float _modeTimer;
    private bool _sawPlayerAhead;
    private bool _fireLeftNext = true;
    private float _fireCooldown;
    private bool _missileLeftNext = true;
    private float _missileCooldown;
    private GameSound? _laserSoundBuffer;
    private readonly List<Channel> _laserOneShots = new();
    private GraphNode? _craftMesh;
    private Matrix4 _craftMeshBaseRotation = Matrix4.Identity;
    private readonly List<(ParticleFXNode Fx, Vector3 Pos, Matrix4 Rot)> _fxBases = new();
    private bool _visualsCached;

    public EnemyCraftNode()
    {
        Name = "Enemy Craft";
        CastShadows = true;
        HP = 1.0f;
    }

    [ShowInEditor]
    [Category("AI")]
    [Description("Current behavior. Attack is a pass; Goto is a flank waypoint. Re-rolls when the pass or waypoint finishes.")]
    public EnemyCraftAiMode CurrentMode
    {
        get => _mode;
        set => _mode = value;
    }

    [ShowInEditor]
    [Category("AI")]
    [Description("Max seconds on an attack run before forcing a break-off.")]
    public float ModeInterval { get; set; } = 6f;

    [ShowInEditor]
    [Category("AI")]
    [Description("Seconds of player-motion lead when steering an attack run.")]
    public float LeadSeconds { get; set; } = 0.55f;

    [ShowInEditor]
    [Category("AI")]
    [Description("Break off the attack if closer than this (world units).")]
    public float SeparationRadius { get; set; } = 8f;

    [ShowInEditor]
    [Category("AI")]
    [Description("After the player has been ahead, passing behind within this range ends the run.")]
    public float OvershootRadius { get; set; } = 22f;

    [ShowInEditor]
    [Category("AI")]
    [Description("Min offset jitter on a flank waypoint (player-relative).")]
    public Vector3 PatrolOffsetMin { get; set; } = new Vector3(-6f, -4f, -6f);

    [ShowInEditor]
    [Category("AI")]
    [Description("Max offset jitter on a flank waypoint (player-relative).")]
    public Vector3 PatrolOffsetMax { get; set; } = new Vector3(6f, 8f, 6f);

    [ShowInEditor]
    [Category("AI")]
    [Description("How far a flank / break-off waypoint sits from the player.")]
    public float FlankDistance { get; set; } = 16f;

    [ShowInEditor]
    [Category("AI")]
    [Description("Distance at which a Goto Point waypoint counts as reached.")]
    public float ArriveRadius { get; set; } = 5f;

    [ShowInEditor]
    [Category("AI")]
    [Description("Max distance to the player for weapons to fire.")]
    public float AttackRange { get; set; } = 90f;

    [ShowInEditor]
    [Category("AI")]
    [Description("How close the player must be to the nose (degrees) before firing.")]
    public float AttackConeDegrees { get; set; } = 22f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Extra yaw applied to the FBX mesh (and nozzle FX) so the nose matches flight +Z.")]
    public float MeshYawOffset { get; set; } = -90f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Max nose turn rate from torque (degrees per second).")]
    public float TurnRate { get; set; } = 38f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Angular acceleration from steering torque (degrees per second²). Lower = slower to start/stop a turn.")]
    public float Torque { get; set; } = 48f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Angular velocity damping (1/sec). Higher = less overshoot.")]
    public float AngularDamping { get; set; } = 2.6f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("World units per second at Acceleration = 1.")]
    public float ThrustSpeed { get; set; } = 18f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Thrust scale at full turn rate (0–1). Lower = tighter turn radius.")]
    public float TurnThrustMin { get; set; } = 0.32f;

    [ShowInEditor]
    [Category("Flight")]
    [Description("Cruise thrust setting (same scale as the player Acceleration 0–5).")]
    public float Acceleration { get; set; } = 1f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space muzzle for the left laser (craft +Z = nose).")]
    public Vector3 LeftGunLocal { get; set; } = new Vector3(-0.42f, 0.02f, 0.28f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space muzzle for the right laser (craft +Z = nose).")]
    public Vector3 RightGunLocal { get; set; } = new Vector3(0.42f, 0.02f, 0.28f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Hidden MissileNode template. If empty, uses the player's template.")]
    public MissileNode? MissileTemplate { get; set; }

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space spawn for left missiles.")]
    public Vector3 LeftMissileLocal { get; set; } = new Vector3(-0.48f, -0.05f, 0.12f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space spawn for right missiles.")]
    public Vector3 RightMissileLocal { get; set; } = new Vector3(0.48f, -0.05f, 0.12f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Minimum seconds between missile launches.")]
    public float MissileCooldown { get; set; } = 3f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Shots per second while in Attack Player mode.")]
    public float LaserFireRate { get; set; } = 4f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Laser bolt travel speed in world units per second.")]
    public float LaserBoltSpeed { get; set; } = 110.5f;

    [ShowInEditor]
    [Category("Weapons")]
    [Range(0f, 2f)]
    [Description("Volume for each laser fire one-shot.")]
    public float LaserSoundVolume { get; set; } = 1f;

    [ShowInEditor]
    [Category("Weapons")]
    [Range(5f, 500f)]
    [Description("3D falloff distance for laser fire sounds.")]
    public float LaserSoundMaxDistance { get; set; } = 80f;

    public override void OnInit()
    {
        base.OnInit();
        SetStaticMesh(CraftMeshPath);
        CacheOrientationFromTransform();
        CacheVisuals();
        ApplyMeshYawOffset();
        MeshProcedurals.EnsureLaserBoltAssets();
        EnsureLaserSound();
        _aiStarted = false;
        _hasWaypoint = false;
        _fireCooldown = 0f;
        _missileCooldown = 0f;
        _angVel = Vector3.Zero;
        _sawPlayerAhead = false;
        GameHud.RegisterTrackable(this);
    }

    public override void Stop()
    {
        GameHud.UnregisterTrackable(this);
        RestoreVisuals();
        ReleaseLaserOneShots();
        _laserSoundBuffer?.Dispose();
        _laserSoundBuffer = null;
        _aiStarted = false;
        base.Stop();
    }

    public override void OnDestroy()
    {
        GameHud.UnregisterTrackable(this);
        RestoreVisuals();
        ReleaseLaserOneShots();
        _laserSoundBuffer?.Dispose();
        _laserSoundBuffer = null;
        base.OnDestroy();
    }

    public override void Update(float dt)
    {
        base.Update(dt);

        if (IsDead || ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        if (!_orientationCached)
            CacheOrientationFromTransform();

        float step = Math.Max(dt, 0f);
        if (_fireCooldown > 0f)
            _fireCooldown -= step;
        if (_missileCooldown > 0f)
            _missileCooldown -= step;

        if (!_aiStarted)
        {
            PickNewMode();
            _aiStarted = true;
        }

        TickAi(step);
        SweepLaserOneShots();
    }

    private void TickAi(float dt)
    {
        if (_mode == EnemyCraftAiMode.AttackPlayer)
            TickAttackRun(dt);
        else
            TickGotoPoint();

        Vector3? seek = GetSeekPoint();
        if (seek.HasValue)
            SteerToward(seek.Value, dt);

        ApplyThrust(dt);
        UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);

        if (_mode == EnemyCraftAiMode.AttackPlayer)
            TryFireWeapons();
    }

    private void TickGotoPoint()
    {
        bool arrived = _hasWaypoint
            && (WorldPosition - _waypoint).LengthSquared <= ArriveRadius * ArriveRadius;
        if (arrived)
            PickNewMode();
    }

    private void TickAttackRun(float dt)
    {
        if (GameHud.PlayerNode is not StarshipNode player)
        {
            BeginBreakOff();
            return;
        }

        _modeTimer -= dt;
        Vector3 toPlayer = player.WorldPosition - WorldPosition;
        float dist = toPlayer.Length;
        Vector3 nose = Vector3.Transform(NoseLocal, _orientation);
        if (nose.LengthSquared > 1e-8f)
            nose.Normalize();

        float closing = 0f;
        if (dist > 1e-4f)
            closing = Vector3.Dot(nose, toPlayer / dist);

        if (closing > 0.2f)
            _sawPlayerAhead = true;

        float sep = Math.Max(SeparationRadius, 1f);
        float overshoot = Math.Max(OvershootRadius, sep + 1f);

        if (dist < sep)
        {
            BeginBreakOff();
            return;
        }

        if (_sawPlayerAhead && closing < -0.12f && dist < overshoot)
        {
            BeginBreakOff();
            return;
        }

        if (_modeTimer <= 0f)
            BeginBreakOff();
    }

    private void PickNewMode()
    {
        bool canAttack = GameHud.PlayerNode is StarshipNode;
        _mode = canAttack && _rng.Next(2) == 1
            ? EnemyCraftAiMode.AttackPlayer
            : EnemyCraftAiMode.GotoPoint;

        if (_mode == EnemyCraftAiMode.AttackPlayer)
        {
            _hasWaypoint = false;
            _sawPlayerAhead = false;
            _modeTimer = Math.Max(ModeInterval, 0.5f);
        }
        else
        {
            GenerateFlankWaypoint();
        }
    }

    /// <summary>End the attack pass and fly a flank / behind waypoint, then re-roll.</summary>
    private void BeginBreakOff()
    {
        _mode = EnemyCraftAiMode.GotoPoint;
        _sawPlayerAhead = false;
        GenerateFlankWaypoint();
    }

    private void GenerateFlankWaypoint()
    {
        Vector3 origin = WorldPosition;
        Vector3 fwd = Vector3.UnitZ;
        Vector3 right = Vector3.UnitX;
        Vector3 up = Vector3.UnitY;

        if (GameHud.PlayerNode is StarshipNode player)
        {
            origin = player.WorldPosition;
            fwd = player.TransformDirection(StarshipNode.NoseLocal);
            if (fwd.LengthSquared > 1e-8f) fwd.Normalize();
            else fwd = Vector3.UnitZ;
            up = player.TransformDirection(Vector3.UnitY);
            if (up.LengthSquared > 1e-8f) up.Normalize();
            else up = Vector3.UnitY;
            right = Vector3.Cross(up, fwd);
            if (right.LengthSquared > 1e-8f) right.Normalize();
            else right = Vector3.UnitX;
            up = Vector3.Normalize(Vector3.Cross(fwd, right));
        }

        float dist = Math.Max(FlankDistance, 8f);
        dist *= Lerp(0.85f, 1.2f, (float)_rng.NextDouble());

        Vector3 slot = _rng.Next(4) switch
        {
            0 => -right,                          // left
            1 => right,                           // right
            2 => up,                              // above
            _ => -fwd                             // behind
        };

        Vector3 min = Vector3.ComponentMin(PatrolOffsetMin, PatrolOffsetMax);
        Vector3 max = Vector3.ComponentMax(PatrolOffsetMin, PatrolOffsetMax);
        Vector3 jitter = new Vector3(
            Lerp(min.X, max.X, (float)_rng.NextDouble()),
            Lerp(min.Y, max.Y, (float)_rng.NextDouble()),
            Lerp(min.Z, max.Z, (float)_rng.NextDouble()));

        _waypoint = origin + slot * dist + jitter;

        float arrive = Math.Max(ArriveRadius, 0.5f);
        if ((WorldPosition - _waypoint).LengthSquared <= arrive * arrive)
            _waypoint = origin - fwd * (dist + 6f);

        _hasWaypoint = true;
    }

    private Vector3? GetSeekPoint()
    {
        if (_mode == EnemyCraftAiMode.AttackPlayer)
        {
            if (GameHud.PlayerNode is StarshipNode player)
                return GetLeadPoint(player);
            BeginBreakOff();
            return _hasWaypoint ? _waypoint : null;
        }

        return _hasWaypoint ? _waypoint : null;
    }

    private static Vector3 EstimatePlayerVelocity(StarshipNode player)
    {
        Vector3 nose = player.TransformDirection(StarshipNode.NoseLocal);
        if (nose.LengthSquared > 1e-8f)
            nose.Normalize();
        else
            nose = Vector3.UnitZ;
        return nose * (StarshipNode.Acceleration * player.ThrustSpeed);
    }

    private Vector3 GetLeadPoint(StarshipNode player)
    {
        float lead = Math.Max(LeadSeconds, 0f);
        return player.WorldPosition + EstimatePlayerVelocity(player) * lead;
    }

    /// <summary>
    /// Torque the nose toward the target. Angular velocity builds and bleeds off,
    /// so heading does not snap the way a capped yaw/pitch rate does.
    /// </summary>
    private void SteerToward(Vector3 worldTarget, float dt)
    {
        Vector3 toTarget = worldTarget - WorldPosition;
        Vector3 nose = Vector3.Transform(NoseLocal, _orientation);
        if (nose.LengthSquared > 1e-8f)
            nose.Normalize();
        else
            nose = Vector3.UnitZ;

        Vector3 seekDir = toTarget.LengthSquared > 1e-8f
            ? Vector3.Normalize(toTarget)
            : nose;

        ApplySteeringTorque(nose, seekDir, dt);
        ApplyOrientationToNode();
    }

    private void ApplySteeringTorque(Vector3 nose, Vector3 seekDir, float dt)
    {
        seekDir = Vector3.Normalize(seekDir);
        float dot = Math.Clamp(Vector3.Dot(nose, seekDir), -1f, 1f);
        float err = MathF.Acos(dot);

        float maxOmega = MathHelper.DegreesToRadians(Math.Max(TurnRate, 1f));
        float maxAlpha = MathHelper.DegreesToRadians(Math.Max(Torque, 1f));
        float angDamp = Math.Max(AngularDamping, 0f);

        Vector3 axis = Vector3.Cross(nose, seekDir);
        if (axis.LengthSquared > 1e-10f && err > 1e-4f)
        {
            axis.Normalize();
            float desiredOmega = Math.Min(err * 1.6f, maxOmega);
            float currentOmega = Vector3.Dot(_angVel, axis);
            float omegaErr = desiredOmega - currentOmega;
            float alpha = Math.Clamp(omegaErr * 4.5f, -maxAlpha, maxAlpha);
            _angVel += axis * (alpha * dt);
        }

        _angVel *= MathF.Exp(-angDamp * dt);

        float w = _angVel.Length;
        if (w > 1e-6f)
        {
            Vector3 spinAxis = _angVel / w;
            _orientation = Quaternion.Normalize(
                Quaternion.FromAxisAngle(spinAxis, w * dt) * _orientation);
        }
    }

    private void ApplyOrientationToNode()
    {
        Vector3 x = Vector3.Transform(Vector3.UnitX, _orientation);
        Vector3 y = Vector3.Transform(Vector3.UnitY, _orientation);
        Vector3 z = Vector3.Transform(Vector3.UnitZ, _orientation);
        if (x.LengthSquared > 1e-8f) x.Normalize();
        if (y.LengthSquared > 1e-8f) y.Normalize();
        if (z.LengthSquared > 1e-8f) z.Normalize();

        LocalRotation = new Matrix4(
            new Vector4(x, 0f),
            new Vector4(y, 0f),
            new Vector4(z, 0f),
            Vector4.UnitW);
    }

    private void ApplyThrust(float dt)
    {
        float accel = Math.Max(Acceleration, 0f);
        if (accel <= 0f || ThrustSpeed <= 0f || dt <= 0f)
            return;

        Vector3 forward = Vector3.Transform(NoseLocal, _orientation);
        if (forward.LengthSquared > 1e-8f)
            forward.Normalize();

        LocalPosition += forward * (accel * ThrustSpeed * ThrustScaleForTurn() * dt);
    }

    /// <summary>Cut thrust as turn rate rises so the craft does not slide wide of the target.</summary>
    private float ThrustScaleForTurn()
    {
        float maxOmega = MathHelper.DegreesToRadians(Math.Max(TurnRate, 1f));
        float t = maxOmega > 1e-5f
            ? Math.Clamp(_angVel.Length / maxOmega, 0f, 1f)
            : 0f;
        float min = Math.Clamp(TurnThrustMin, 0.05f, 1f);
        return Lerp(1f, min, t);
    }

    private void TryFireWeapons()
    {
        if (GameHud.PlayerNode is not StarshipNode player)
            return;

        TryFireLaser();
        TryFireMissile(player);
    }

    private void TryFireLaser()
    {
        if (_fireCooldown > 0f)
            return;

        float rate = Math.Max(LaserFireRate, 0.5f);
        _fireCooldown = 1f / rate;

        Vector3 nose = Vector3.Transform(NoseLocal, _orientation);
        if (nose.LengthSquared > 1e-8f)
            nose.Normalize();
        else
            nose = Vector3.UnitZ;

        Vector3 muzzleLocal = _fireLeftNext ? LeftGunLocal : RightGunLocal;
        _fireLeftNext = !_fireLeftNext;
        Vector3 muzzleWorld = TransformPosition(muzzleLocal);
        MeshProcedurals.SpawnLaserBolt(muzzleWorld, muzzleWorld + nose * 50f, LaserBoltSpeed, this);
        PlayLaserFireOneShot(muzzleWorld);
    }

    private void TryFireMissile(StarshipNode player)
    {
        if (_missileCooldown > 0f)
            return;
        if (!FireMissileAt(player))
            return;
        _missileCooldown = Math.Max(MissileCooldown, 0.05f);
    }

    private bool FireMissileAt(StarshipNode player)
    {
        MissileNode? template = ResolveMissileTemplate();
        if (template == null || CurrentScene.Graph == null)
            return false;

        template.IsVisible = false;
        template.IsActive = true;

        var clone = SceneSerializer.CloneNode(template) as MissileNode;
        if (clone == null)
        {
            Console.WriteLine("[EnemyCraftNode] MissileTemplate clone failed.");
            return false;
        }

        Vector3 spawnLocal = _missileLeftNext ? LeftMissileLocal : RightMissileLocal;
        _missileLeftNext = !_missileLeftNext;
        Vector3 spawnWorld = TransformPosition(spawnLocal);

        Vector3 nose = Vector3.Transform(NoseLocal, _orientation);
        if (nose.LengthSquared > 1e-8f) nose.Normalize();
        else nose = Vector3.UnitZ;

        Vector3 shipVel = nose * (Math.Max(Acceleration, 0f) * ThrustSpeed);

        clone.Name = "Missile";
        clone.IsVisible = true;
        clone.IsActive = true;
        clone.Owner = this;
        clone.LocalPosition = spawnWorld;
        MeshProcedurals.OrientPlusZToward(clone, nose, Vector3.UnitY);
        clone.UpdateWorldTransform(Matrix4.Identity);

        CurrentScene.Graph.AddRoot(clone);
        if (CurrentScene.Graph.State == GraphState.Playing
            || CurrentScene.Graph.State == GraphState.Paused)
            clone.Play();

        clone.LaunchSpeed = 0f;
        clone.Acceleration = 2.25f;
        clone.Speed = 95f;
        clone.Lifetime = 24f;
        clone.Launch(player, nose, shipVel);
        return true;
    }

    private MissileNode? ResolveMissileTemplate()
    {
        if (MissileTemplate != null)
            return MissileTemplate;

        if (GameHud.PlayerNode is StarshipNode player && player.MissileTemplate != null)
            return player.MissileTemplate;

        foreach (var missile in CurrentScene.FindNodes<MissileNode>())
        {
            if (missile != null && !missile.IsVisible)
                return missile;
        }

        return null;
    }

    private void CacheVisuals()
    {
        RestoreVisuals();
        _craftMesh = null;
        _fxBases.Clear();

        foreach (var child in Children.OfType<GraphNode>())
        {
            if (child is ParticleFXNode fx)
            {
                _fxBases.Add((fx, fx.LocalPosition, fx.LocalRotation));
                continue;
            }

            if (_craftMesh == null && IsMeshRoot(child))
            {
                _craftMesh = child;
                _craftMeshBaseRotation = child.LocalRotation;
            }
        }

        _visualsCached = true;
    }

    private void ApplyMeshYawOffset()
    {
        if (!_visualsCached)
            return;

        Matrix4 yaw = Matrix4.CreateRotationY(MathHelper.DegreesToRadians(MeshYawOffset));
        if (_craftMesh != null)
            _craftMesh.LocalRotation = _craftMeshBaseRotation * yaw;

        foreach (var (fx, pos, rot) in _fxBases)
        {
            fx.LocalPosition = Vector3.TransformPosition(pos, yaw);
            fx.LocalRotation = rot * yaw;
        }
    }

    private void RestoreVisuals()
    {
        if (!_visualsCached)
            return;

        if (_craftMesh != null)
            _craftMesh.LocalRotation = _craftMeshBaseRotation;

        foreach (var (fx, pos, rot) in _fxBases)
        {
            fx.LocalPosition = pos;
            fx.LocalRotation = rot;
        }

        _visualsCached = false;
    }

    private static bool IsMeshRoot(GraphNode node)
    {
        foreach (var n in ModelImporter.GetAllNodes(node))
        {
            if (n.GetComponent<StaticMeshComponent>() != null)
                return true;
            if (n.GetComponent<SkeletalMeshComponent>() != null)
                return true;
        }
        return false;
    }

    private void CacheOrientationFromTransform()
    {
        Vector3 x = LocalRotation.Row0.Xyz;
        Vector3 y = LocalRotation.Row1.Xyz;
        Vector3 z = LocalRotation.Row2.Xyz;
        if (x.LengthSquared > 1e-8f && y.LengthSquared > 1e-8f && z.LengthSquared > 1e-8f)
        {
            x.Normalize();
            y.Normalize();
            z.Normalize();
            Matrix4 basis = new Matrix4(
                new Vector4(x, 0f),
                new Vector4(y, 0f),
                new Vector4(z, 0f),
                Vector4.UnitW);
            _orientation = basis.ExtractRotation();
        }
        else
        {
            _orientation = Quaternion.Identity;
        }

        _orientation = Quaternion.Normalize(_orientation);
        _orientationCached = true;
    }

    private void EnsureLaserSound()
    {
        if (_laserSoundBuffer != null)
            return;

        string path = ResolveProjectAudioPath(LaserSoundPath);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Console.WriteLine($"[EnemyCraftNode] Laser sound not found: {LaserSoundPath}");
            return;
        }

        try
        {
            _laserSoundBuffer = GameSound.FromFile(ResourceManager.NormalizePath(path));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[EnemyCraftNode] Failed to load laser sound '{path}': {ex.Message}");
        }
    }

    private void PlayLaserFireOneShot(Vector3 muzzleWorld)
    {
        EnsureLaserSound();
        if (_laserSoundBuffer == null || !GameAudio.IsInitialized)
            return;

        try
        {
            var ch = new Channel();
            ch.BindBuffer(_laserSoundBuffer.BufferId);
            ch.Volume = LaserSoundVolume;
            ch.Looping = false;
            ch.SetWorldPosition(muzzleWorld, LaserSoundMaxDistance);
            ch.Play();
            _laserOneShots.Add(ch);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[EnemyCraftNode] Laser one-shot failed: {ex.Message}");
        }
    }

    private void SweepLaserOneShots()
    {
        for (int i = _laserOneShots.Count - 1; i >= 0; i--)
        {
            Channel ch = _laserOneShots[i];
            if (ch.IsPlaying)
                continue;
            ch.Dispose();
            _laserOneShots.RemoveAt(i);
        }
    }

    private void ReleaseLaserOneShots()
    {
        for (int i = 0; i < _laserOneShots.Count; i++)
        {
            try { _laserOneShots[i].Dispose(); }
            catch { /* already gone */ }
        }
        _laserOneShots.Clear();
    }

    private static string ResolveProjectAudioPath(string audioPath)
    {
        if (Path.IsPathRooted(audioPath) && File.Exists(audioPath))
            return audioPath;

        if (!string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
        {
            string candidate = Path.Combine(ProjectInfo.CurrentProjectPath, audioPath);
            if (File.Exists(candidate))
                return candidate;
        }

        return audioPath;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
