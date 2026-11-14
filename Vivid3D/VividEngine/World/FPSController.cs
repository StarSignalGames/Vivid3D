using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Vivid3D.Draw;
using Vivid3D.Input;
using Vivid3D.UI;
using JoltPhysicsSharp;

namespace Vivid3D.World
{
    /// <summary>
    /// First-person player: Jolt capsule body + head camera.
    /// WASD moves on XZ; Shift runs; C / Left Alt crawls; mouse yaw turns the body;
    /// mouse pitch tilts the camera only. Horizontal velocity eases in/out (inertia).
    /// Editor preview is a DebugDraw capsule outline only (no solid mesh).
    /// </summary>
    public class FPSController : GameNode
    {
        public const float DefaultRadius = 0.35f;
        /// <summary>Used when Weight is 0. The capsule's shape mass is about 600 kg, which shoves anything lighter.</summary>
        public const float DefaultMassKg = 80f;
        /// <summary>Cylinder segment height (excluding hemisphere caps). Total height = this + 2 * radius.</summary>
        public const float DefaultCylinderHeight = 1.1f;

        /// <summary>Max upward speed allowed from geometry (stairs / ledges). Higher values feel bouncy.</summary>
        private const float MaxGeometryUpSpeed = 1.25f;
        /// <summary>When grounded, kill bounce harder so couches/floors don't launch the player.</summary>
        private const float MaxGroundedUpSpeed = 0.35f;

        public const string HeadNodeName = "FPS Camera";

        /// <summary>
        /// Child of <see cref="HeadNodeName"/>. A weapon parented here at the origin
        /// sits in view and points at the crosshair. The Blaster mesh, after import,
        /// is a 1m barrel along X (muzzle toward -X) with the grip rising on +Y.
        /// </summary>
        public const string WeaponMountName = "Weapon Mount";

        /// <summary>Camera-local position of <see cref="WeaponMountName"/>. Right, down, and in front of the lens.</summary>
        private static readonly Vector3 WeaponMountLocalPosition = new(0.22f, -0.14f, -0.78f);

        private GraphNode? _headNode;
        private CameraComponent? _camera;
        private FPSArms? _arms;

        /// <summary>First-person arms: <c>Arms.SetMesh(...)</c> picks the model, <c>Arms.SetAnimation(name, loop)</c> animates it.</summary>
        [Browsable(false)]
        public FPSArms Arms => _arms ??= new FPSArms(this);

        /// <summary>Shortcut for <c>Arms.SetMesh(model)</c>.</summary>
        public bool SetMesh(GraphNode armsModel) => Arms.SetMesh(armsModel);

        /// <summary>Shortcut for <c>Arms.SetMesh(modelPath)</c>.</summary>
        public bool SetMesh(string armsModelPath) => Arms.SetMesh(armsModelPath);
        private float _yaw;
        private float _pitch;
        private bool _yawInitialized;
        /// <summary>True after a jump until apex / landing so anti-launch clamp does not cancel it.</summary>
        private bool _jumping;
        /// <summary>Interaction that currently owns the climb lock.</summary>
        private object? _climbOwner;
        /// <summary>World position of the controller root along the ladder. The camera child follows this node.</summary>
        private Vector3 _climbWorldPosition;
        private bool _exitPosePending;
        private Vector3 _exitWorldPosition;
        private Vector3 _exitVelocity;
        /// <summary>Smoothed eye height (lerps between stand and crawl).</summary>
        private float _eyeHeightCurrent = -1f;
        /// <summary>World pose at Play start — held through physics settle so TriMesh depenetration cannot fling the camera.</summary>
        private Vector3 _playSpawnWorldPosition;
        private bool _holdPlaySpawnPose;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Walking speed in meters per second.")]
        [Range(0.5f, 20f)]
        public float MoveSpeed { get; set; } = 6.0f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Sprint speed (Left/Right Shift) in meters per second.")]
        [Range(1f, 30f)]
        public float RunSpeed { get; set; } = 10.0f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Crawl speed (C or Left Alt) in meters per second.")]
        [Range(0.2f, 10f)]
        public float CrawlSpeed { get; set; } = 2.0f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("How quickly horizontal speed reaches the wish velocity while grounded (m/s²).")]
        [Range(5f, 120f)]
        public float Acceleration { get; set; } = 35f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("How quickly horizontal speed bleeds off when WASD is released (m/s²).")]
        [Range(5f, 120f)]
        public float Deceleration { get; set; } = 22f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Initial upward speed when pressing Space to jump.")]
        [Range(1f, 15f)]
        public float JumpSpeed { get; set; } = 5.5f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Mouse look sensitivity.")]
        [Range(0.0005f, 0.02f)]
        public float LookSensitivity { get; set; } = 0.0025f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Standing camera height above the feet (world up).")]
        [Range(0.5f, 2.5f)]
        public float EyeHeight { get; set; } = 1.65f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Crawl camera height above the feet.")]
        [Range(0.2f, 1.5f)]
        public float CrawlEyeHeight { get; set; } = 0.75f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("How fast the camera height eases between stand and crawl.")]
        [Range(1f, 30f)]
        public float StanceTransitionSpeed { get; set; } = 12f;

        [ShowInEditor]
        [Category("FPS")]
        [Description("Maximum look-up/down pitch in degrees.")]
        [Range(30f, 89f)]
        public float MaxPitchDegrees { get; set; } = 89f;

        [Browsable(false)]
        public float CapsuleRadius { get; set; } = DefaultRadius;

        [Browsable(false)]
        public float CapsuleCylinderHeight { get; set; } = DefaultCylinderHeight;

        /// <summary>Half-height of the full capsule (cylinder + caps), used for grounding spawn.</summary>
        [Browsable(false)]
        public float CapsuleHalfHeight => CapsuleCylinderHeight * 0.5f + CapsuleRadius;

        /// <summary>True while crawl input is held (C / Left Alt).</summary>
        [Browsable(false)]
        public bool IsCrawling { get; private set; }

        /// <summary>Horizontal look angle in radians (Y axis). Used by save/load.</summary>
        [Browsable(false)]
        public float LookYaw
        {
            get => _yaw;
            set
            {
                _yaw = value;
                _yawInitialized = true;
                _headNode = FindDirectHead();
                if (_headNode != null)
                    ApplyLookTransforms();
            }
        }

        /// <summary>Vertical look angle in radians (X axis). Used by save/load.</summary>
        [Browsable(false)]
        public float LookPitch
        {
            get => _pitch;
            set
            {
                float maxPitch = MathHelper.DegreesToRadians(MaxPitchDegrees);
                _pitch = MathHelper.Clamp(value, -maxPitch, maxPitch);
                _yawInitialized = true;
                _headNode = FindDirectHead();
                if (_headNode != null)
                    ApplyLookTransforms();
            }
        }

        /// <summary>Apply saved look angles and push them onto body / head transforms.</summary>
        public void SetLookAngles(float yawRadians, float pitchRadians)
        {
            EnsureSetup();
            float maxPitch = MathHelper.DegreesToRadians(MaxPitchDegrees);
            _yaw = yawRadians;
            _pitch = MathHelper.Clamp(pitchRadians, -maxPitch, maxPitch);
            _yawInitialized = true;
            ApplyLookTransforms();
        }

        /// <summary>True while a ladder (or similar) owns movement. Look still applies.</summary>
        [Browsable(false)]
        public bool IsClimbing { get; private set; }

        /// <summary>True when <paramref name="owner"/> is the interaction that started the current climb.</summary>
        public bool IsClimbOwnedBy(object owner)
            => IsClimbing && _climbOwner != null && ReferenceEquals(_climbOwner, NormalizeClimbOwner(owner));

        /// <summary>
        /// Turn the controller root toward a world-space horizontal direction.
        /// The FPS camera remains a child and keeps its local pitch/eye offset.
        /// </summary>
        public void FaceDirection(Vector3 worldDirection)
        {
            Vector3 localDirection = worldDirection;
            if (Parent is GraphNode parent)
                localDirection = Vector3.TransformVector(worldDirection, Matrix4.Invert(parent.WorldMatrix));

            localDirection.Y = 0f;
            if (localDirection.LengthSquared <= 1e-6f)
                return;

            localDirection.Normalize();
            _yaw = MathF.Atan2(localDirection.X, -localDirection.Z);
            _yawInitialized = true;
            ApplyLookTransforms();
        }

        /// <summary>
        /// Lock walk and jump. The controller root (this node) is moved; the camera child keeps its local offset.
        /// </summary>
        public void BeginClimb(object owner)
        {
            _climbOwner = NormalizeClimbOwner(owner);
            IsClimbing = true;
            _exitPosePending = false;
            _jumping = false;
            _climbWorldPosition = WorldPosition;
            ForceDynamicBody();
            LinearVelocity = Vector3.Zero;
            AngularVelocity = Vector3.Zero;
        }

        /// <summary>
        /// Place the controller root at <paramref name="worldPosition"/> in world space.
        /// Child nodes, including the FPS camera, keep their local transforms.
        /// </summary>
        public void SetClimbWorldPose(Vector3 worldPosition)
        {
            _climbWorldPosition = worldPosition;
            SetWorldPosition(worldPosition);
        }

        /// <summary>Leave the climb and stand at <paramref name="worldPosition"/>. Only the owning interaction can release the lock.</summary>
        public void EndClimb(object owner, Vector3 worldPosition)
        {
            if (_climbOwner != null && !ReferenceEquals(_climbOwner, NormalizeClimbOwner(owner)))
                return;
            CommitExitPose(worldPosition, Vector3.Zero, jump: false);
        }

        /// <summary>
        /// RL <c>this</c> may arrive as the script <c>RlObject</c> or its CLR host
        /// (<see cref="NodeInteraction"/>) depending on HostBridge conversion — normalize to host.
        /// </summary>
        private static object NormalizeClimbOwner(object owner)
        {
            if (owner is ResonanceLang.Runtime.RlObject { Host: { } host })
                return host;
            return owner;
        }

        /// <summary>
        /// Leave the climb at <paramref name="worldPosition"/> and jump along <paramref name="facing"/>
        /// (horizontal) plus <see cref="JumpSpeed"/> up.
        /// </summary>
        public void JumpOffClimb(Vector3 facing, Vector3 worldPosition)
        {
            JumpOffClimb(facing, worldPosition, MathF.Max(0.1f, MoveSpeed), JumpSpeed);
        }

        /// <summary>Leave the climb with an explicitly sized forward/upward impulse.</summary>
        public void JumpOffClimb(Vector3 facing, Vector3 worldPosition, float forwardSpeed, float upwardSpeed)
        {
            Vector3 dir = facing;
            dir.Y = 0f;
            if (dir.LengthSquared > 1e-6f)
                dir = Vector3.Normalize(dir);
            else
                dir = Vector3.Zero;

            Vector3 pos = worldPosition;
            if (dir.LengthSquared > 0f)
                pos += dir * (CapsuleRadius + 0.05f);

            Vector3 velocity =
                dir * MathF.Max(0f, forwardSpeed) +
                Vector3.UnitY * MathF.Max(0f, upwardSpeed);
            CommitExitPose(pos, velocity, jump: true);
        }

        /// <summary>
        /// Called before the physics step. While climbing, the body is teleported to the controller
        /// root so the next step cannot pull the parent (and its camera child) back to the mount point.
        /// </summary>
        internal void PreparePhysicsStep()
        {
            if (_exitPosePending)
            {
                _exitPosePending = false;
                IsClimbing = false;
                _climbOwner = null;
                SetWorldPosition(_exitWorldPosition);
                ForceDynamicBody();
                StampBody(_exitVelocity);
                return;
            }

            // Play-enter: pin pose + zero velocity before Jolt steps so floor contacts
            // cannot accumulate a permanent lateral fling (Update runs after physics).
            if (_holdPlaySpawnPose && GameInput.SuppressGameplayInputFrames > 0)
            {
                SetWorldPosition(_playSpawnWorldPosition);
                ForceDynamicBody();
                StampBody(Vector3.Zero);
                return;
            }

            if (_holdPlaySpawnPose && GameInput.SuppressGameplayInputFrames <= 0)
                _holdPlaySpawnPose = false;

            if (!IsClimbing)
                return;

            SetWorldPosition(_climbWorldPosition);
            ForceDynamicBody();
            StampBody(Vector3.Zero);
        }

        /// <summary>
        /// After Jolt writes back pose: re-pin Play spawn while settling so a single
        /// depenetration step cannot leave the camera outside the level.
        /// </summary>
        internal void AfterPhysicsSync()
        {
            if (!_holdPlaySpawnPose || GameInput.SuppressGameplayInputFrames <= 0)
                return;
            SetWorldPosition(_playSpawnWorldPosition);
            StampBody(Vector3.Zero);
        }

        private void CommitExitPose(Vector3 worldPosition, Vector3 velocity, bool jump)
        {
            IsClimbing = false;
            _climbOwner = null;
            _climbWorldPosition = worldPosition;
            _exitWorldPosition = worldPosition;
            _exitVelocity = velocity;
            _exitPosePending = true;
            _jumping = jump;
            SetWorldPosition(worldPosition);
            ForceDynamicBody();
            StampBody(velocity);
        }

        /// <summary>True while sprint input is held and crawl is not.</summary>
        [Browsable(false)]
        public bool IsSprinting { get; private set; }

        public FPSController()
        {
            Name = "FPS Controller";
            PhysicsType = PhysicsType.Capsule;
            IsStatic = false;
            PhysicsEnabled = true;
            CollisionLayer = Layers.Player;
            IsPlayer = true;
            ApplyPhysicsMaterialDefaults();
            FreezePhysicsRotation = true;
        }

        /// <summary>Low-bounce FPS material. Reapplied on play so older scenes don't keep GraphNode defaults (0.6).</summary>
        private void ApplyPhysicsMaterialDefaults()
        {
            Friction = 0.8f;
            Restitution = 0.1f;
        }

        /// <summary>
        /// Ensures head camera exists and strips any legacy solid capsule mesh.
        /// Safe to call after deserialize.
        /// </summary>
        public void EnsureSetup()
        {
            StripLegacyCapsuleMesh();
            EnsureHeadCamera();
            EnsureWeaponMount();
            if (_eyeHeightCurrent < 0f)
                _eyeHeightCurrent = EyeHeight;
            SyncEyeHeight();
        }

        /// <summary>Camera-space node a held weapon is parented to. Created with the controller.</summary>
        public GraphNode? GetWeaponMount()
        {
            EnsureWeaponMount();
            return FindWeaponMount();
        }

        public override void OnInit()
        {
            base.OnInit();
            EnsureSetup();
            ApplyPhysicsMaterialDefaults();

            // Scene JSON persists LookYaw/LookPitch as 0 from property defaults. That used to
            // mark yaw "initialized", then ApplyLookTransforms replaced authored Euler Y with
            // identity — Play started facing the wrong way (warehouse → void) before any input.
            // Always seed from the current local rotation (editor pose / prior SetLookAngles).
            var rot = LocalRotation;
            _yaw = MathF.Atan2(rot.M13, rot.M33);
            _yawInitialized = true;
            _pitch = 0f;
            _jumping = false;
            _eyeHeightCurrent = EyeHeight;
            ApplyLookTransforms();
        }

        public override void Play()
        {
            LinearVelocity = Vector3.Zero;
            AngularVelocity = Vector3.Zero;
            _jumping = false;

            // WorldMatrix can still be Identity after load/clear-flag races (editor view uses
            // EditorCamera, so a stale FPS head at origin goes unnoticed until Play).
            Matrix4 parentWorld = Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity;
            UpdateWorldTransform(parentWorld);

            Vector3 spawn = WorldPosition;
            // Never pin Play to the origin when authored LocalPosition is clearly in-level.
            if (spawn.LengthSquared < 1f && LocalPosition.LengthSquared > 1f && Parent == null)
                spawn = LocalPosition;

            // Lift a hair so the capsule is less likely to start inside the floor TriMesh.
            spawn += new Vector3(0f, 0.05f, 0f);
            SetWorldPosition(spawn);
            _playSpawnWorldPosition = WorldPosition;
            _holdPlaySpawnPose = true;
            StampBody(Vector3.Zero);
            base.Play();
            // Extra settle: physics runs before Update; keep planted while input grace runs.
            GameInput.SuppressGameplayInputFrames = Math.Max(GameInput.SuppressGameplayInputFrames, 12);
        }

        public override void Stop()
        {
            IsClimbing = false;
            _climbOwner = null;
            _exitPosePending = false;
            _holdPlaySpawnPose = false;
            LinearVelocity = Vector3.Zero;
            AngularVelocity = Vector3.Zero;
            base.Stop();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            // GraphNode.Update returns early when inactive/hidden, but subclass code after
            // base.Update would still run — stay fully inert so deactivated FPS cannot
            // touch cameras, physics yaw, or eye height during cinematic sequences.
            if (!IsActive || !IsEffectivelyVisible(this) || !IsEffectivelyUpdateEnabled(this))
                return;

            _arms?.Update(dt);

            // Cinematic owns the view — no setup/look/move (body stays put for restore).
            if (GameCine.IsAnyPlaying)
            {
                LinearVelocity = Vector3.Zero;
                AngularVelocity = Vector3.Zero;
                return;
            }

            EnsureSetup();

            if (!IsPlaying)
            {
                DrawCapsuleOutline();
                return;
            }

            // Play-enter grace: keep physics planted until keyboard poll is trustworthy.
            if (GameInput.SuppressGameplayInputFrames > 0)
            {
                LinearVelocity = new Vector3(0f, LinearVelocity.Y, 0f);
            }

            IsCrawling = CurrentInput.IsActionDown("Crouch");
            IsSprinting = !IsCrawling && CurrentInput.IsActionDown("Sprint");

            float targetEye = IsCrawling ? CrawlEyeHeight : EyeHeight;
            float eyeDelta = targetEye - _eyeHeightCurrent;
            if (MathF.Abs(eyeDelta) > 1e-4f)
            {
                float eyeT = 1f - MathF.Exp(-StanceTransitionSpeed * MathF.Max(dt, 0f));
                _eyeHeightCurrent += eyeDelta * eyeT;
                if (MathF.Abs(targetEye - _eyeHeightCurrent) < 1e-4f)
                    _eyeHeightCurrent = targetEye;
                SyncEyeHeight();
            }

            Vector2 look = CurrentInput.Look;
            bool lookChanged = MathF.Abs(look.X) > 1e-8f || MathF.Abs(look.Y) > 1e-8f;
            if (lookChanged)
            {
                _yaw -= look.X * LookSensitivity;
                _pitch -= look.Y * LookSensitivity;
                float maxPitch = MathHelper.DegreesToRadians(MaxPitchDegrees);
                _pitch = MathHelper.Clamp(_pitch, -maxPitch, maxPitch);
                _yawInitialized = true;
                ApplyLookTransforms();
            }
            else if (!_yawInitialized)
            {
                ApplyLookTransforms();
            }

            ApplyMovement(dt);
        }

        private void ApplyLookTransforms()
        {
            var yawRot = Matrix4.CreateRotationY(_yaw);
            if (LocalRotation != yawRot)
                LocalRotation = yawRot;

            if (_headNode != null)
            {
                var pitchRot = Matrix4.CreateRotationX(_pitch);
                if (_headNode.LocalRotation != pitchRot)
                    _headNode.LocalRotation = pitchRot;
            }

            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            SyncPhysicsYaw(WorldRotation);
        }

        private System.Numerics.Quaternion _syncedPhysicsRotation;
        private bool _hasSyncedPhysicsRotation;
        private int _physicsGroundedFrames;
        private bool _wasPhysicsGroundedRecently;

        /// <summary>Called from the physics contact listener when this capsule rests on a floor.</summary>
        internal void NotifyPhysicsGrounded() => _physicsGroundedFrames = 6;

        /// <summary>True for a couple of frames after a floor contact — used to suppress pose jitter.</summary>
        internal bool HasRecentPhysicsGroundContact => _physicsGroundedFrames > 0;

        private bool IsGroundedForMovement(float probe)
        {
            if (_physicsGroundedFrames > 0)
                return true;

            // Resting on TriMesh: contacts should refresh the latch. Avoid a full-scene mesh
            // BVH cast every frame when barely moving — that alone was ~1.5ms on NYBridge.
            Vector3 v = LinearVelocity;
            float horizSq = v.X * v.X + v.Z * v.Z;
            if (_wasPhysicsGroundedRecently && horizSq < 0.25f * 0.25f && MathF.Abs(v.Y) < 1.5f)
            {
                _physicsGroundedFrames = 2;
                return true;
            }

            bool hit = IsGrounded(probe);
            if (hit)
            {
                // Mesh probe success also latches so we do not cast again next frame.
                _physicsGroundedFrames = 6;
                _wasPhysicsGroundedRecently = true;
            }
            return hit;
        }

        private void SyncPhysicsYaw(Matrix4 worldRotation)
        {
            if (!PhysicsBodyID.HasValue) return;
            var g = Graph ?? CurrentScene.Graph;
            if (g == null || g.BodyInterface.IsNull) return;

            try
            {
                var q = worldRotation.ExtractRotation();
                var jq = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
                if (_hasSyncedPhysicsRotation)
                {
                    float dot = MathF.Abs(
                        _syncedPhysicsRotation.X * jq.X +
                        _syncedPhysicsRotation.Y * jq.Y +
                        _syncedPhysicsRotation.Z * jq.Z +
                        _syncedPhysicsRotation.W * jq.W);
                    if (dot > 0.999999f)
                        return;
                }

                _syncedPhysicsRotation = jq;
                _hasSyncedPhysicsRotation = true;
                g.BodyInterface.SetRotation(PhysicsBodyID.Value, jq, Activation.Activate);
                AngularVelocity = Vector3.Zero;
            }
            catch
            {
                // Binding differences across Jolt versions.
            }
        }

        /// <summary>Walk / run / crawl target speed for this frame. Games may scale (e.g. aim slowdown). Public so Resonance <c>C[FPSController]</c> scripts can override / call base.</summary>
        public virtual float GetTargetMoveSpeed()
        {
            if (IsCrawling)
                return MathF.Max(0.1f, CrawlSpeed);
            if (IsSprinting)
                return MathF.Max(MoveSpeed, RunSpeed);
            return MathF.Max(0.1f, MoveSpeed);
        }

        private void ApplyMovement(float dt)
        {
            if (IsClimbing)
            {
                LinearVelocity = Vector3.Zero;
                return;
            }

            float probe = CapsuleHalfHeight + 0.25f;
            bool grounded = IsGroundedForMovement(probe);
            if (_physicsGroundedFrames > 0)
                _physicsGroundedFrames--;
            if (grounded)
                _wasPhysicsGroundedRecently = true;
            else
                _wasPhysicsGroundedRecently = false;

            Vector3 v = LinearVelocity;
            float y = v.Y;

            if (CurrentInput.IsActionPressed("Jump") && grounded && !_jumping && !IsCrawling)
            {
                y = JumpSpeed;
                _jumping = true;
            }
            else if (_jumping && y <= 0f)
            {
                // Past apex — resume geometry anti-launch for the fall / landing.
                _jumping = false;
            }

            if (!_jumping)
                y = SuppressGeometryLaunch(y, grounded);

            float x = v.X;
            float z = v.Z;
            Vector2 move = CurrentInput.Move;
            bool hasMove = move.LengthSquared > 1e-6f;

            if (grounded && !_jumping)
            {
                Vector3 forward = Forward;
                forward.Y = 0f;
                Vector3 right = Right;
                right.Y = 0f;

                if (forward.LengthSquared > 1e-8f) forward.Normalize();
                else forward = Vector3.Zero;
                if (right.LengthSquared > 1e-8f) right.Normalize();
                else right = Vector3.Zero;

                // GetMovement: W => Y=-1, so -move.Y aligns with Forward.
                Vector3 wish = forward * -move.Y + right * move.X;
                bool hasWish = wish.LengthSquared > 1e-8f;
                if (hasWish)
                    wish.Normalize();

                Vector3 wishVel = hasWish ? wish * GetTargetMoveSpeed() : Vector3.Zero;
                Vector3 current = new Vector3(v.X, 0f, v.Z);
                Vector3 delta = wishVel - current;
                float rate = hasWish ? Acceleration : Deceleration;
                float maxStep = MathF.Max(0f, rate) * MathF.Max(dt, 0f);
                if (delta.LengthSquared > maxStep * maxStep && maxStep > 1e-8f)
                    delta = Vector3.Normalize(delta) * maxStep;

                Vector3 next = current + delta;
                x = next.X;
                z = next.Z;
            }
            else if (!hasMove && !_jumping)
            {
                // Air with no WASD: do NOT keep physics contact impulses. TriMesh
                // depenetration was flinging the capsule sideways forever (Play → void).
                x = 0f;
                z = 0f;
            }
            // Air + keys / jump: keep horizontal from takeoff or air-strafe wish.

            LinearVelocity = new Vector3(x, y, z);
        }

        /// <summary>
        /// Dynamic capsules convert stair/ledge hits into huge upward velocity.
        /// Clamp that so walking feels planted; fall speed is left alone.
        /// </summary>
        private float SuppressGeometryLaunch(float verticalSpeed, bool grounded)
        {
            if (verticalSpeed <= 0f)
                return verticalSpeed;

            float maxUp = grounded ? MaxGroundedUpSpeed : MaxGeometryUpSpeed;
            return MathF.Min(verticalSpeed, maxUp);
        }

        private void StampBody(Vector3 linearVelocity)
        {
            var g = Graph ?? CurrentScene.Graph;
            g?.TeleportPhysicsBody(this, linearVelocity);
        }

        /// <summary>A kinematic body keeps the pose from the moment climbing started. Stay dynamic and teleport instead.</summary>
        private void ForceDynamicBody()
        {
            if (!PhysicsBodyID.HasValue)
                return;
            var g = Graph ?? CurrentScene.Graph;
            if (g == null || g.BodyInterface.IsNull)
                return;

            try
            {
                g.BodyInterface.SetMotionType(PhysicsBodyID.Value, MotionType.Dynamic, Activation.Activate);
            }
            catch
            {
                // Binding differences across Jolt versions.
            }
        }

        private void StripLegacyCapsuleMesh()
        {
            // Older builds attached a solid capsule mesh for preview; remove it so only
            // the DebugDraw outline remains in the editor.
            var mesh = GetComponent<StaticMeshComponent>();
            if (mesh == null) return;

            RemoveComponent(mesh);
            if (Graph != null)
                Graph.StructureDirty = true;
        }

        private GraphNode? FindDirectHead()
        {
            foreach (var child in GraphChildren)
            {
                if (string.Equals(child.Name, HeadNodeName, StringComparison.OrdinalIgnoreCase))
                    return child;
            }
            return null;
        }

        /// <summary>
        /// Older loads created a new head while applying LookYaw before children existed,
        /// then saved every copy. Keep the head that actually holds the weapon mount.
        /// </summary>
        private void PruneDuplicateHeads()
        {
            var heads = new List<GraphNode>();
            foreach (var child in GraphChildren)
            {
                if (string.Equals(child.Name, HeadNodeName, StringComparison.OrdinalIgnoreCase))
                    heads.Add(child);
            }
            if (heads.Count <= 1)
                return;

            GraphNode keep = heads[0];
            int best = -1;
            for (int i = 0; i < heads.Count; i++)
            {
                int score = ScoreHead(heads[i]);
                if (score >= best)
                {
                    best = score;
                    keep = heads[i];
                }
            }

            for (int i = 0; i < heads.Count; i++)
            {
                if (!ReferenceEquals(heads[i], keep))
                    RemoveChild(heads[i]);
            }

            if (Graph != null)
            {
                Graph.StructureDirty = true;
                Graph.IsDirty = true;
            }
        }

        private static int ScoreHead(GraphNode head)
        {
            int score = head.GetComponent<CameraComponent>() != null ? 1 : 0;
            foreach (var child in head.GraphChildren)
            {
                if (!string.Equals(child.Name, WeaponMountName, StringComparison.OrdinalIgnoreCase))
                    continue;
                score += 10;
                foreach (var _ in child.GraphChildren)
                {
                    score += 100;
                    break;
                }
            }
            return score;
        }

        private void EnsureHeadCamera()
        {
            PruneDuplicateHeads();
            _headNode = FindDirectHead();
            if (_headNode == null)
            {
                _headNode = new GraphNode { Name = HeadNodeName };
                AddChild(_headNode, preserveWorldTransform: false);
            }

            _camera = _headNode.GetComponent<CameraComponent>();
            if (_camera == null)
                _camera = _headNode.AddComponent<CameraComponent>();
        }

        private void EnsureWeaponMount()
        {
            if (_headNode == null || FindWeaponMount() != null)
                return;

            var mount = new GraphNode
            {
                Name = WeaponMountName,
                LocalPosition = WeaponMountLocalPosition,
                LocalRotation = CreateWeaponMountRotation()
            };
            _headNode.AddChild(mount, preserveWorldTransform: false);
        }

        private GraphNode? FindWeaponMount()
        {
            if (_headNode == null)
                return null;

            foreach (var child in _headNode.Children)
            {
                if (child is GraphNode node && node.Name == WeaponMountName)
                    return node;
            }

            return null;
        }

        /// <summary>
        /// Turns a child whose muzzle is local -X and whose grip is local +Y
        /// so the muzzle meets the view axis and the grip hangs down.
        /// </summary>
        private static Matrix4 CreateWeaponMountRotation()
        {
            Vector3 aimPoint = new(0f, 0f, -8f);
            Vector3 muzzle = aimPoint - WeaponMountLocalPosition;
            if (muzzle.LengthSquared < 1e-8f)
                muzzle = -Vector3.UnitZ;
            else
                muzzle.Normalize();

            // Local +X is the stock end, so it points back along the muzzle.
            Vector3 imageX = -muzzle;
            Vector3 gripDown = -Vector3.UnitY;
            Vector3 imageY = gripDown - imageX * Vector3.Dot(gripDown, imageX);
            if (imageY.LengthSquared < 1e-8f)
                imageY = Vector3.UnitY;
            else
                imageY.Normalize();

            Vector3 imageZ = Vector3.Cross(imageX, imageY);
            imageZ.Normalize();

            Matrix4 rotation = Matrix4.Identity;
            rotation.Row0 = new Vector4(imageX, 0f);
            rotation.Row1 = new Vector4(imageY, 0f);
            rotation.Row2 = new Vector4(imageZ, 0f);
            return rotation;
        }

        private void SyncEyeHeight()
        {
            if (_headNode == null) return;
            float eye = _eyeHeightCurrent > 0f ? _eyeHeightCurrent : EyeHeight;
            float localY = eye - CapsuleHalfHeight;
            if (MathF.Abs(_headNode.LocalPosition.Y - localY) > 1e-4f)
                _headNode.LocalPosition = new Vector3(0f, localY, 0f);
        }

        private void DrawCapsuleOutline()
        {
            float radius = CapsuleRadius * MathF.Max(LocalScale.X, LocalScale.Z);
            float cylHalf = CapsuleCylinderHeight * 0.5f * LocalScale.Y;
            var color = new Vector4(0.2f, 0.9f, 1f, 1f);
            DebugDraw.Capsule(WorldPosition, WorldMatrix.ExtractRotation(), radius, cylHalf, color);
        }

        /// <summary>First active <see cref="FPSController"/> under the current scene graph.</summary>
        static FPSController? _findPlayerCache;
        static GameGraph? _findPlayerCacheGraph;

        public static FPSController? FindPlayer(GameGraph? graph = null)
        {
            graph ??= CurrentScene.Graph;
            if (graph == null)
                return null;
            // HUD/radar call this every frame — do not DFS NYBridge repeatedly.
            if (ReferenceEquals(_findPlayerCacheGraph, graph)
                && _findPlayerCache != null
                && _findPlayerCache.IsActive
                && ReferenceEquals(_findPlayerCache.Graph, graph))
                return _findPlayerCache;

            FPSController? found = null;
            foreach (GraphNode root in graph.Roots)
            {
                found = FindPlayerRecursive(root);
                if (found != null)
                    break;
            }
            _findPlayerCache = found;
            _findPlayerCacheGraph = graph;
            return found;
        }

        /// <summary>Clear cached FindPlayer (scene load / play stop).</summary>
        public static void InvalidateFindPlayerCache()
        {
            _findPlayerCache = null;
            _findPlayerCacheGraph = null;
        }

        private static FPSController? FindPlayerRecursive(GraphNode node)
        {
            if (node is FPSController fps && fps.IsActive)
                return fps;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    FPSController? found = FindPlayerRecursive(gn);
                    if (found != null)
                        return found;
                }
            }
            return null;
        }

        /// <summary>Active play camera on this controller, if any.</summary>
        public CameraComponent? GetCamera() => _camera ?? FindComponent<CameraComponent>();

        /// <summary>True when <paramref name="cam"/> belongs to an <see cref="FPSController"/> in the owner chain.</summary>
        public static bool IsOwnedByFpsController(CameraComponent? cam)
        {
            for (GraphNode? n = cam?.Owner; n != null; n = n.Parent as GraphNode)
            {
                if (n is FPSController)
                    return true;
            }
            return false;
        }

        /// <summary>True when this controller should drive gameplay (active, visible, not mid-cine).</summary>
        public bool CanDriveGameplay =>
            IsActive && IsEffectivelyVisible(this) && IsEffectivelyUpdateEnabled(this) && !GameCine.IsAnyPlaying;

        /// <summary>0 = hip, 1 = full ADS. Game projects override (NP / RL FPS).</summary>
        public virtual float WeaponAimBlend => 0f;

        /// <summary>Instant hip restore after an ADS holster finishes.</summary>
        public virtual void SnapAimToHip() { }
    }
}
