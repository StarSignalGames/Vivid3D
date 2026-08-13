using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Player starship. Quaternion orientation applied as an explicit basis matrix (matches engine
/// row-vector transforms) so full loops do not flip the chase camera. Camera stays fixed in
/// ship space (above / behind).
/// </summary>
public class StarshipNode : GameNode
{
    private const string CraftMeshPath = "3d/playercraft.fbx";
    private const string LaserSoundPath = "assets/sounds/laser.mp3";
    private const string LockBleepSoundPath = "assets/sounds/bleep.mp3";
    private const float WheelStepThreshold = 2.5f;

    public const float MinAcceleration = 0f;
    public const float MaxAcceleration = 5f;

    /// <summary>Nose direction in ship-local space (matches thrust / radar ahead).</summary>
    public static readonly Vector3 NoseLocal = Vector3.UnitZ;

    /// <summary>Current thrust setting (0–5). Read by the HUD and used for forward speed.</summary>
    public static float Acceleration { get; private set; } = 1f;

    private Quaternion _orientation = Quaternion.Identity;
    private float _rollDegrees;
    private float _visualPitchDegrees;
    private bool _orientationCached;
    private GraphNode? _resolvedCamera;
    private GraphNode? _craftMesh;
    private Matrix4 _craftMeshBaseRotation = Matrix4.Identity;
    private float _wheelAccum;
    private float _nozzleFlareLength;

    /// <summary>
    /// Exponential smooth rate for afterburner Length (1/sec). Frame-rate independent via dt.
    /// </summary>
    private const float NozzleFlareLengthSmooth = 2.8f;

    public StarshipNode()
    {
        Name = "Starship";
    }

    [ShowInEditor]
    [Category("Starship")]
    [Description("Hit points. Reduced by enemy lasers and missiles.")]
    public float HP { get; set; } = 5f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("Yaw turn rate in degrees per second at full left/right aim.")]
    public float YawSpeed { get; set; } = 90f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("Flight pitch turn rate in degrees per second at full up/down aim (same role as YawSpeed).")]
    public float PitchTurnSpeed { get; set; } = 90f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("Maximum bank angle in degrees while steering left/right.")]
    public float MaxRoll { get; set; } = 40f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("How quickly roll eases toward the target bank (degrees per second).")]
    public float RollSpeed { get; set; } = 160f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("Maximum extra mesh pitch lean in degrees while aiming up/down (visual only).")]
    public float MaxPitch { get; set; } = 35f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("How quickly mesh pitch lean eases toward aim / back to level (degrees per second).")]
    public float PitchSpeed { get; set; } = 80f;

    [ShowInEditor]
    [Category("Starship")]
    [Description("World units per second at Acceleration = 1.")]
    public float ThrustSpeed { get; set; } = 18f;

    [ShowInEditor]
    [Category("Camera")]
    [Description("Chase camera node. If empty, uses the first child with a CameraComponent.")]
    public GraphNode? Camera { get; set; }

    [ShowInEditor]
    [Category("Camera")]
    [Description("How far above the ship the camera sits (world units along up).")]
    public float CameraHeight { get; set; } = 1.25f;

    [ShowInEditor]
    [Category("Camera")]
    [Description("How far behind the ship the camera sits (world units along aft).")]
    public float CameraDistance { get; set; } = 4.5f;

    [ShowInEditor]
    [Category("Camera")]
    [Description("Lateral offset from the ship centerline (positive = right).")]
    public float CameraSide { get; set; } = 0f;

    [ShowInEditor]
    [Category("Camera")]
    [Description("How far ahead of the ship the camera looks (world units).")]
    public float CameraLookAhead { get; set; } = 40f;

    [ShowInEditor]
    [Category("Camera")]
    [Description("Height of the look-at point relative to the ship (world units).")]
    public float CameraLookHeight { get; set; } = 0.35f;

    [ShowInEditor]
    [Category("Nozzle Flare")]
    [Description("Particle FX node for nozzle flare 1 (afterburner Length driven by Acceleration).")]
    public ParticleFXNode? NozzleFlare1 { get; set; }

    [ShowInEditor]
    [Category("Nozzle Flare")]
    [Description("Particle FX node for nozzle flare 2 (afterburner Length driven by Acceleration).")]
    public ParticleFXNode? NozzleFlare2 { get; set; }

    [ShowInEditor]
    [Category("Nozzle Flare")]
    [Description("Particle FX node for nozzle flare 3 (afterburner Length driven by Acceleration).")]
    public ParticleFXNode? NozzleFlare3 { get; set; }

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space muzzle for the left laser (ship +Z = nose).")]
    public Vector3 LeftGunLocal { get; set; } = new Vector3(-0.42f, 0.02f, 0.28f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space muzzle for the right laser (ship +Z = nose).")]
    public Vector3 RightGunLocal { get; set; } = new Vector3(0.42f, 0.02f, 0.28f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Hidden MissileNode template (mesh + VFX). Cloned on each launch.")]
    public MissileNode? MissileTemplate { get; set; }

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space spawn for left missiles (under/near wing).")]
    public Vector3 LeftMissileLocal { get; set; } = new Vector3(-0.48f, -0.05f, 0.12f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Local-space spawn for right missiles (under/near wing).")]
    public Vector3 RightMissileLocal { get; set; } = new Vector3(0.48f, -0.05f, 0.12f);

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Minimum seconds between missile launches.")]
    public float MissileCooldown { get; set; } = 2f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Missiles carried at play start.")]
    public int StartingMissiles { get; set; } = 16;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Shots per second while holding primary fire (LMB).")]
    public float LaserFireRate { get; set; } = 8f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("Laser bolt travel speed in world units per second.")]
    public float LaserBoltSpeed { get; set; } = 110.5f;

    [ShowInEditor]
    [Category("Weapons")]
    [Description("How far along the camera→crosshair ray the bolts aim in world space.")]
    public float LaserAimDistance { get; set; } = 350f;

    private bool _fireLeftNext = true;
    private float _fireCooldown;
    private bool _missileLeftNext = true;
    private float _missileCooldown;
    private int _missilesRemaining = 16;

    /// <summary>Missiles left for the active player ship (HUD).</summary>
    public static int MissilesRemaining { get; private set; } = 16;

    private SoundNode? _laserSoundLeft;
    private SoundNode? _laserSoundRight;
    private GameSound? _laserSoundBuffer;
    private readonly List<Channel> _laserOneShots = new();

    private GameSound? _lockBleepSound;
    private Channel? _lockBleepChannel;
    private float _bleepPulseRemain;
    private int _bleepNextIndex;
    private bool _wasAcquiringLock;

    // Nine cinematic chirps from candidate → lock (gaps shrink geometrically).
    private static readonly float[] AcquireBleepAt =
    {
        0.00f,
        0.27f,
        0.47f,
        0.62f,
        0.73f,
        0.81f,
        0.87f,
        0.915f,
        0.95f
    };
    private const float BleepPulseSeconds = 0.10f;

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

    [ShowInEditor]
    [Category("Weapons")]
    [Range(0f, 2f)]
    [Description("Volume for the missile lock bleep loop.")]
    public float LockBleepVolume { get; set; } = 0.85f;

    public override void OnInit()
    {
        base.OnInit();
        SetStaticMesh(CraftMeshPath);
        CacheOrientationFromTransform();
        CacheCraftMesh();
        ResolveCamera();
        MeshProcedurals.EnsureLaserBoltAssets();
        EnsureLaserSounds();
        EnsureLockBleep();
        PrepareMissileTemplate();
        _missilesRemaining = Math.Max(0, StartingMissiles);
        MissilesRemaining = _missilesRemaining;
        Acceleration = 1f;
        _wheelAccum = 0f;
        _nozzleFlareLength = (Acceleration / MaxAcceleration) * 0.55f;
        GameHud.PlayerNode = this;
    }

    /// <summary>Apply damage from enemy weapons. Player does not despawn yet.</summary>
    public void Hit(float damage)
    {
        if (ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        float dmg = Math.Max(0f, damage);
        if (dmg <= 0f)
            return;

        HP = Math.Max(0f, HP - dmg);
    }

    public override void Stop()
    {
        if (ReferenceEquals(GameHud.PlayerNode, this))
            GameHud.PlayerNode = null;
        MissilesRemaining = _missilesRemaining;
        RestoreCraftMeshAttitude();
        ReleaseLaserSounds();
        ReleaseLockBleep();
        base.Stop();
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(GameHud.PlayerNode, this))
            GameHud.PlayerNode = null;
        ReleaseLaserOneShots();
        RestoreCraftMeshAttitude();
        ReleaseLaserSounds();
        ReleaseLockBleep();
        base.OnDestroy();
    }

    public override void Update(float dt)
    {
        base.Update(dt);

        if (ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        if (!_orientationCached)
            CacheOrientationFromTransform();
        if (_craftMesh == null)
            CacheCraftMesh();

        UpdateAccelerationFromWheel();

        float steer = GetSteerInput();
        float pitchInput = GetPitchInput();
        float step = Math.Max(dt, 0f);

        // Rotate around the *current* ship axes in world space (stable through full loops).
        if (MathF.Abs(pitchInput) > 1e-4f)
        {
            float pitchRad = MathHelper.DegreesToRadians(pitchInput * PitchTurnSpeed * step);
            Vector3 right = Vector3.Transform(Vector3.UnitX, _orientation);
            if (right.LengthSquared > 1e-8f)
            {
                right.Normalize();
                _orientation = Quaternion.FromAxisAngle(right, pitchRad) * _orientation;
            }
        }

        if (MathF.Abs(steer) > 1e-4f)
        {
            float yawRad = MathHelper.DegreesToRadians(-steer * YawSpeed * step);
            Vector3 up = Vector3.Transform(Vector3.UnitY, _orientation);
            if (up.LengthSquared > 1e-8f)
            {
                up.Normalize();
                _orientation = Quaternion.FromAxisAngle(up, yawRad) * _orientation;
            }
        }

        _orientation = Quaternion.Normalize(_orientation);
        ApplyOrientationToNode();

        float maxRoll = Math.Clamp(MaxRoll, 0f, 90f);
        float targetRoll = steer * maxRoll;
        _rollDegrees = MoveToward(_rollDegrees, targetRoll, RollSpeed * step);

        float maxVisualPitch = Math.Clamp(MaxPitch, 0f, 89f);
        float targetVisualPitch = pitchInput * maxVisualPitch;
        _visualPitchDegrees = MoveToward(_visualPitchDegrees, targetVisualPitch, PitchSpeed * step);

        ApplyMeshAttitude();
        ApplyThrust(step);
        UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);

        UpdateChaseCamera();
        UpdateNozzleFlares(step);
        UpdatePrimaryWeapons(step);
        UpdateMissileWeapons(step);
        SweepLaserOneShots();
        SyncLaserSoundAnchors();
        UpdateLockBleep(step);
    }

    /// <summary>
    /// Build LocalRotation from transformed basis vectors so it matches
    /// <see cref="Vector3.Transform(Vector3, Quaternion)"/> (engine row-vector space).
    /// </summary>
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


    private void UpdateNozzleFlares(float dt)
    {
        float t = MaxAcceleration > 1e-5f ? Math.Clamp(Acceleration / MaxAcceleration, 0f, 1f) : 0f;
        float target = t * 0.55f;
        float k = 1f - MathF.Exp(-NozzleFlareLengthSmooth * Math.Max(dt, 0f));
        _nozzleFlareLength += (target - _nozzleFlareLength) * k;
        ApplyNozzleFlareLength(NozzleFlare1, _nozzleFlareLength);
        ApplyNozzleFlareLength(NozzleFlare2, _nozzleFlareLength);
        ApplyNozzleFlareLength(NozzleFlare3, _nozzleFlareLength);
    }

    private void UpdatePrimaryWeapons(float dt)
    {
        if (_fireCooldown > 0f)
            _fireCooldown -= Math.Max(dt, 0f);

        bool fireHeld = GameInput.IsActionDown("Fire")
            || GameInput.IsButtonDown((int)MouseButton.Left);
        if (!fireHeld || _fireCooldown > 0f)
            return;

        float rate = Math.Max(LaserFireRate, 0.5f);
        _fireCooldown = 1f / rate;

        if (!TryGetAimPoint(out Vector3 aimPoint))
        {
            // Fallback: aim along the nose if the camera ray fails.
            Vector3 nose = TransformDirection(NoseLocal);
            if (nose.LengthSquared > 1e-8f) nose.Normalize();
            aimPoint = WorldPosition + nose * Math.Max(LaserAimDistance, 10f);
        }

        Vector3 muzzleLocal = _fireLeftNext ? LeftGunLocal : RightGunLocal;
        _fireLeftNext = !_fireLeftNext;

        Vector3 muzzleWorld = TransformPosition(muzzleLocal);
        MeshProcedurals.SpawnLaserBolt(muzzleWorld, aimPoint, LaserBoltSpeed, this);
        PlayLaserFireOneShot(muzzleWorld);
    }

    private void PrepareMissileTemplate()
    {
        if (MissileTemplate == null)
            return;

        // Keep the authored template in the scene but invisible as a spawn prototype.
        MissileTemplate.IsVisible = false;
        MissileTemplate.IsActive = true;
    }

    private void UpdateMissileWeapons(float dt)
    {
        if (_missileCooldown > 0f)
            _missileCooldown -= Math.Max(dt, 0f);

        bool fireMissile = GameInput.IsButtonPressed((int)MouseButton.Right);
        if (!fireMissile || _missileCooldown > 0f || _missilesRemaining <= 0)
            return;

        if (!TryFireMissile())
            return;

        _missilesRemaining--;
        MissilesRemaining = _missilesRemaining;
        _missileCooldown = Math.Max(MissileCooldown, 0.05f);
    }

    private bool TryFireMissile()
    {
        PrepareMissileTemplate();
        if (MissileTemplate == null || CurrentScene.Graph == null)
            return false;

        var clone = SceneSerializer.CloneNode(MissileTemplate) as MissileNode;
        if (clone == null)
        {
            Console.WriteLine("[StarshipNode] MissileTemplate clone failed — is the template a MissileNode?");
            return false;
        }

        Vector3 spawnLocal = _missileLeftNext ? LeftMissileLocal : RightMissileLocal;
        _missileLeftNext = !_missileLeftNext;
        Vector3 spawnWorld = TransformPosition(spawnLocal);

        Vector3 nose = TransformDirection(NoseLocal);
        if (nose.LengthSquared > 1e-8f) nose.Normalize();
        else nose = Vector3.UnitZ;

        GraphNode? target = GameHud.LockedTarget;

        // Always leave the rail facing ship-forward. Unlocked shots may aim at the cursor;
        // locked shots keep nose forward and torque toward the target over time.
        Vector3 launchDir = nose;
        if (target == null && TryGetAimPoint(out Vector3 aimPoint))
        {
            Vector3 toAim = aimPoint - spawnWorld;
            if (toAim.LengthSquared > 1e-8f)
                launchDir = Vector3.Normalize(toAim);
        }

        // Inherit ship cruise so the missile starts almost still on the rail, then motor builds.
        Vector3 shipVel = nose * (StarshipNode.Acceleration * ThrustSpeed);

        clone.Name = "Missile";
        clone.IsVisible = true;
        clone.IsActive = true;
        clone.Owner = this;
        clone.LocalPosition = spawnWorld;
        MeshProcedurals.OrientPlusZToward(clone, launchDir, Vector3.UnitY);
        clone.UpdateWorldTransform(Matrix4.Identity);

        CurrentScene.Graph.AddRoot(clone);
        if (CurrentScene.Graph.State == GraphState.Playing
            || CurrentScene.Graph.State == GraphState.Paused)
            clone.Play();

        // Force slow spool (4× longer to full speed than prior 9 accel).
        clone.LaunchSpeed = 0f;
        clone.Acceleration = 2.25f;
        clone.Speed = 95f;
        clone.Lifetime = 24f;
        clone.Launch(target, launchDir, shipVel);
        return true;
    }

    private void EnsureLaserSounds()
    {
        if (_laserSoundBuffer == null)
        {
            string path = ResolveProjectAudioPath(LaserSoundPath);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    _laserSoundBuffer = GameSound.FromFile(ResourceManager.NormalizePath(path));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[StarshipNode] Failed to load laser sound '{path}': {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"[StarshipNode] Laser sound not found: {LaserSoundPath}");
            }
        }

        _laserSoundLeft ??= CreateLaserSoundAnchor("LaserSoundL", LeftGunLocal);
        _laserSoundRight ??= CreateLaserSoundAnchor("LaserSoundR", RightGunLocal);
        SyncLaserSoundAnchors();
    }

    private SoundNode CreateLaserSoundAnchor(string name, Vector3 localPos)
    {
        var node = new SoundNode
        {
            Name = name,
            AudioPath = LaserSoundPath,
            StartOnPlay = false,
            Looping = false,
            Volume = LaserSoundVolume,
            MaxDistance = LaserSoundMaxDistance,
            LocalPosition = localPos
        };
        AddChild(node);
        return node;
    }

    private void SyncLaserSoundAnchors()
    {
        if (_laserSoundLeft != null)
        {
            _laserSoundLeft.LocalPosition = LeftGunLocal;
            _laserSoundLeft.Volume = LaserSoundVolume;
            _laserSoundLeft.MaxDistance = LaserSoundMaxDistance;
        }
        if (_laserSoundRight != null)
        {
            _laserSoundRight.LocalPosition = RightGunLocal;
            _laserSoundRight.Volume = LaserSoundVolume;
            _laserSoundRight.MaxDistance = LaserSoundMaxDistance;
        }
    }

    /// <summary>
    /// One unique OpenAL channel per shot so rapid fire stacks instead of restarting
    /// the SoundNode's single source.
    /// </summary>
    private void PlayLaserFireOneShot(Vector3 muzzleWorld)
    {
        EnsureLaserSounds();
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
            Console.WriteLine($"[StarshipNode] Laser one-shot failed: {ex.Message}");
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

    private void ReleaseLaserSounds()
    {
        ReleaseLaserOneShots();
        if (_laserSoundLeft != null)
        {
            RemoveChild(_laserSoundLeft);
            _laserSoundLeft = null;
        }
        if (_laserSoundRight != null)
        {
            RemoveChild(_laserSoundRight);
            _laserSoundRight = null;
        }
        _laserSoundBuffer?.Dispose();
        _laserSoundBuffer = null;
    }

    private void EnsureLockBleep()
    {
        if (_lockBleepChannel != null)
            return;
        if (!GameAudio.IsInitialized)
            return;

        string path = ResolveProjectAudioPath(LockBleepSoundPath);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Console.WriteLine($"[StarshipNode] Lock bleep not found: {LockBleepSoundPath}");
            return;
        }

        try
        {
            _lockBleepSound = GameSound.FromFile(ResourceManager.NormalizePath(path));
            _lockBleepChannel = new Channel();
            _lockBleepChannel.BindBuffer(_lockBleepSound.BufferId);
            _lockBleepChannel.Looping = true;
            _lockBleepChannel.Volume = 0f;
            _lockBleepChannel.Play();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[StarshipNode] Failed to start lock bleep: {ex.Message}");
            ReleaseLockBleep();
        }
    }

    /// <summary>
    /// Looped bleep stays muted until acquire. Nine chirps accelerate into the
    /// hard-lock tone (cinematic missile-lock cadence).
    /// </summary>
    private void UpdateLockBleep(float dt)
    {
        EnsureLockBleep();
        if (_lockBleepChannel == null)
            return;

        float vol = Math.Max(0f, LockBleepVolume);
        float step = Math.Max(dt, 0f);

        if (GameHud.HasMissileLock)
        {
            _lockBleepChannel.Volume = vol;
            _bleepPulseRemain = 0f;
            _bleepNextIndex = 0;
            _wasAcquiringLock = false;
            return;
        }

        if (GameHud.IsAcquiringLock)
        {
            float progress = Math.Clamp(GameHud.LockAcquireProgress, 0f, 1f);

            if (!_wasAcquiringLock)
            {
                _bleepNextIndex = 0;
                _wasAcquiringLock = true;
            }

            while (_bleepNextIndex < AcquireBleepAt.Length
                   && progress + 1e-4f >= AcquireBleepAt[_bleepNextIndex])
            {
                _bleepPulseRemain = BleepPulseSeconds;
                _bleepNextIndex++;
            }

            if (_bleepPulseRemain > 0f)
            {
                _bleepPulseRemain -= step;
                _lockBleepChannel.Volume = vol;
            }
            else
            {
                _lockBleepChannel.Volume = 0f;
            }
            return;
        }

        _wasAcquiringLock = false;
        _bleepPulseRemain = 0f;
        _bleepNextIndex = 0;
        _lockBleepChannel.Volume = 0f;
    }

    private void ReleaseLockBleep()
    {
        if (_lockBleepChannel != null)
        {
            try { _lockBleepChannel.Dispose(); }
            catch { /* already gone */ }
            _lockBleepChannel = null;
        }
        _lockBleepSound?.Dispose();
        _lockBleepSound = null;
        _bleepPulseRemain = 0f;
        _bleepNextIndex = 0;
        _wasAcquiringLock = false;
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

    /// <summary>
    /// World point under the HUD crosshair — unproject screen→ray, then march
    /// <see cref="LaserAimDistance"/> along that ray (true 3D aim, not screen-space).
    /// </summary>
    private bool TryGetAimPoint(out Vector3 aimPoint)
    {
        aimPoint = Vector3.Zero;
        Vector2 viewport = GameInput.PlayViewportSize.X >= 1f
            ? GameInput.PlayViewportSize
            : CurrentScene.ViewportSize;
        if (viewport.X < 1f || viewport.Y < 1f)
            return false;

        Vector2 screen = viewport * 0.5f + GameHud.AimOffset;
        if (!CurrentScene.TryScreenToWorldRay(screen, out Vector3 origin, out Vector3 end))
            return false;

        Vector3 dir = end - origin;
        if (dir.LengthSquared < 1e-8f)
            return false;
        dir.Normalize();
        aimPoint = origin + dir * Math.Max(LaserAimDistance, 10f);
        return true;
    }

    private static void ApplyNozzleFlareLength(ParticleFXNode? fxNode, float length)
    {
        if (fxNode == null)
            return;

        foreach (var effect in fxNode.Effects)
        {
            foreach (var emitter in effect.Emitters)
            {
                if (emitter is AfterburnerParticleEmitter ab)
                    ab.Length = Math.Max(0f, length);
            }
        }
    }
    private void ApplyThrust(float dt)
    {
        if (Acceleration <= 0f || ThrustSpeed <= 0f || dt <= 0f)
            return;

        Vector3 forward = Vector3.Transform(NoseLocal, _orientation);
        if (forward.LengthSquared > 1e-8f)
            forward.Normalize();

        LocalPosition += forward * (Acceleration * ThrustSpeed * dt);
    }

    private void UpdateAccelerationFromWheel()
    {
        float wheel = GameInput.MouseScrollDelta.Y;
        if (MathF.Abs(wheel) < 1e-6f)
            return;

        _wheelAccum += wheel;
        while (_wheelAccum >= WheelStepThreshold)
        {
            Acceleration = Math.Clamp(Acceleration + 1f, MinAcceleration, MaxAcceleration);
            _wheelAccum -= WheelStepThreshold;
        }
        while (_wheelAccum <= -WheelStepThreshold)
        {
            Acceleration = Math.Clamp(Acceleration - 1f, MinAcceleration, MaxAcceleration);
            _wheelAccum += WheelStepThreshold;
        }
    }

    private static float GetSteerInput()
    {
        float aim = GameHud.AimNormalized.X;
        if (MathF.Abs(aim) > 1e-4f)
            return Math.Clamp(aim, -1f, 1f);

        return Math.Clamp(GameInput.GetMovement().X, -1f, 1f);
    }

    private static float GetPitchInput()
    {
        float aim = GameHud.AimNormalized.Y;
        if (MathF.Abs(aim) > 1e-4f)
            return Math.Clamp(aim, -1f, 1f);

        return Math.Clamp(GameInput.GetMovement().Y, -1f, 1f);
    }

    private void CacheOrientationFromTransform()
    {
        // Prefer basis from current LocalRotation so we stay consistent with ApplyOrientationToNode.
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
        _visualPitchDegrees = 0f;
        _rollDegrees = 0f;
        _orientationCached = true;
    }

    private void CacheCraftMesh()
    {
        _craftMesh = null;
        foreach (var child in Children.OfType<GraphNode>())
        {
            if (child.GetComponent<CameraComponent>() != null)
                continue;
            if (!IsMeshRoot(child))
                continue;

            _craftMesh = child;
            _craftMeshBaseRotation = child.LocalRotation;
            break;
        }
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

    private void ApplyMeshAttitude()
    {
        if (_craftMesh == null)
            return;

        // Compose onto the authored rest pose. Euler extract→add→rebuild of the FBX
        // matrix can gimbal-flip local -Z, which turns attached afterburners around
        // so Length grows forward into the hull.
        float pitchRad = MathHelper.DegreesToRadians(_visualPitchDegrees);
        float rollRad = MathHelper.DegreesToRadians(_rollDegrees);
        Matrix4 lean = Matrix4.CreateRotationX(pitchRad) * Matrix4.CreateRotationZ(rollRad);
        _craftMesh.LocalRotation = _craftMeshBaseRotation * lean;
    }

    private void RestoreCraftMeshAttitude()
    {
        if (_craftMesh == null)
            return;
        _craftMesh.LocalRotation = _craftMeshBaseRotation;
        _visualPitchDegrees = 0f;
        _rollDegrees = 0f;
    }

    private void ResolveCamera()
    {
        if (Camera != null)
        {
            _resolvedCamera = Camera;
            return;
        }

        _resolvedCamera = null;
        foreach (var child in Children)
        {
            if (child is not GraphNode node)
                continue;
            if (node.GetComponent<CameraComponent>() != null)
            {
                _resolvedCamera = node;
                Camera = node;
                break;
            }
        }
    }

    private void UpdateChaseCamera()
    {
        if (_resolvedCamera == null || (_resolvedCamera != Camera && Camera != null))
            ResolveCamera();

        GraphNode? cam = _resolvedCamera;
        if (cam == null)
            return;

        // Chase offset in ship space (behind = -Z, above = +Y).
        Vector3 localCam = new Vector3(CameraSide, CameraHeight, -Math.Max(0.1f, CameraDistance));
        Vector3 localLook = new Vector3(0f, CameraLookHeight, Math.Max(1f, CameraLookAhead));

        if (cam.Parent == this)
        {
            cam.LocalPosition = localCam;
            AimCameraAt(cam, localLook, Vector3.UnitY);
            return;
        }

        // Camera is a scene root / other parent (mission1) — place in world from ship pose.
        Vector3 worldCam = TransformPosition(localCam);
        Vector3 worldLook = TransformPosition(localLook);
        Vector3 worldUp = TransformDirection(Vector3.UnitY);
        if (worldUp.LengthSquared > 1e-8f)
            worldUp.Normalize();

        if (cam.Parent is GraphNode parent)
        {
            Matrix4 invParent = Matrix4.Invert(parent.WorldMatrix);
            cam.LocalPosition = Vector3.TransformPosition(worldCam, invParent);
            Vector3 lookLocal = Vector3.TransformPosition(worldLook, invParent);
            Vector3 upLocal = Vector3.TransformNormal(worldUp, invParent);
            if (upLocal.LengthSquared > 1e-8f)
                upLocal.Normalize();
            else
                upLocal = Vector3.UnitY;
            AimCameraAt(cam, lookLocal, upLocal);
        }
        else
        {
            cam.LocalPosition = worldCam;
            AimCameraAt(cam, worldLook, worldUp);
        }
    }

    private static void AimCameraAt(GraphNode node, Vector3 target, Vector3 upHint)
    {
        Vector3 forward = target - node.LocalPosition;
        if (forward.LengthSquared < 1e-10f)
            return;
        forward.Normalize();

        Vector3 up = upHint.LengthSquared > 1e-8f ? upHint.Normalized() : Vector3.UnitY;
        Vector3 right = Vector3.Cross(forward, up);
        if (right.LengthSquared < 1e-8f)
            return;

        right.Normalize();
        Vector3 trueUp = Vector3.Normalize(Vector3.Cross(right, forward));

        node.LocalRotation = new Matrix4(
            new Vector4(right, 0f),
            new Vector4(trueUp, 0f),
            new Vector4(-forward, 0f),
            Vector4.UnitW);
    }

    private static float MoveToward(float current, float target, float maxDelta)
    {
        float delta = target - current;
        if (MathF.Abs(delta) <= maxDelta)
            return target;
        return current + MathF.Sign(delta) * maxDelta;
    }
}
