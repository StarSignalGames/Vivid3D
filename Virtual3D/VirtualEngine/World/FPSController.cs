using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using JoltPhysicsSharp;

namespace Virtual3D.World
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
        /// <summary>Cylinder segment height (excluding hemisphere caps). Total height = this + 2 * radius.</summary>
        public const float DefaultCylinderHeight = 1.1f;

        /// <summary>Max upward speed allowed from geometry (stairs / ledges). Higher values feel bouncy.</summary>
        private const float MaxGeometryUpSpeed = 1.25f;
        /// <summary>When grounded, kill bounce harder so couches/floors don't launch the player.</summary>
        private const float MaxGroundedUpSpeed = 0.35f;

        public const string HeadNodeName = "FPS Camera";

        private GraphNode? _headNode;
        private CameraComponent? _camera;
        private float _yaw;
        private float _pitch;
        private bool _yawInitialized;
        /// <summary>True after a jump until apex / landing so anti-launch clamp does not cancel it.</summary>
        private bool _jumping;
        /// <summary>Smoothed eye height (lerps between stand and crawl).</summary>
        private float _eyeHeightCurrent = -1f;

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
            if (_eyeHeightCurrent < 0f)
                _eyeHeightCurrent = EyeHeight;
            SyncEyeHeight();
        }

        public override void OnInit()
        {
            base.OnInit();
            EnsureSetup();
            ApplyPhysicsMaterialDefaults();

            if (!_yawInitialized)
            {
                var rot = LocalRotation;
                _yaw = MathF.Atan2(rot.M13, rot.M33);
                _yawInitialized = true;
            }
            _pitch = 0f;
            _jumping = false;
            _eyeHeightCurrent = EyeHeight;
            ApplyLookTransforms();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            // GraphNode.Update returns early when inactive/hidden, but subclass code after
            // base.Update would still run — stay fully inert so deactivated FPS cannot
            // touch cameras, physics yaw, or eye height during cinematic sequences.
            if (!IsActive || !IsEffectivelyVisible(this) || !UpdateEnabled)
                return;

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

            IsCrawling = CurrentInput.IsActionDown("Crouch");
            IsSprinting = !IsCrawling && CurrentInput.IsActionDown("Sprint");

            float targetEye = IsCrawling ? CrawlEyeHeight : EyeHeight;
            float eyeT = 1f - MathF.Exp(-StanceTransitionSpeed * MathF.Max(dt, 0f));
            _eyeHeightCurrent = MathHelper.Lerp(_eyeHeightCurrent, targetEye, eyeT);
            SyncEyeHeight();

            Vector2 look = CurrentInput.Look;
            _yaw -= look.X * LookSensitivity;
            _pitch -= look.Y * LookSensitivity;
            float maxPitch = MathHelper.DegreesToRadians(MaxPitchDegrees);
            _pitch = MathHelper.Clamp(_pitch, -maxPitch, maxPitch);
            _yawInitialized = true;

            ApplyLookTransforms();
            ApplyMovement(dt);
        }

        private void ApplyLookTransforms()
        {
            var yawRot = Matrix4.CreateRotationY(_yaw);
            LocalRotation = yawRot;
            SyncPhysicsYaw(yawRot);

            if (_headNode != null)
                _headNode.LocalRotation = Matrix4.CreateRotationX(_pitch);

            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        private void SyncPhysicsYaw(Matrix4 yawRot)
        {
            if (!PhysicsBodyID.HasValue) return;
            var g = Graph ?? CurrentScene.Graph;
            if (g == null || g.BodyInterface.IsNull) return;

            try
            {
                var q = yawRot.ExtractRotation();
                var jq = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
                g.BodyInterface.SetRotation(PhysicsBodyID.Value, jq, Activation.Activate);
                AngularVelocity = Vector3.Zero;
            }
            catch
            {
                // Binding differences across Jolt versions.
            }
        }

        private float GetTargetMoveSpeed()
        {
            if (IsCrawling)
                return MathF.Max(0.1f, CrawlSpeed);
            if (IsSprinting)
                return MathF.Max(MoveSpeed, RunSpeed);
            return MathF.Max(0.1f, MoveSpeed);
        }

        private void ApplyMovement(float dt)
        {
            float probe = CapsuleHalfHeight + 0.25f;
            bool grounded = IsGrounded(probe);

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
            if (grounded && !_jumping)
            {
                Vector2 move = CurrentInput.Move;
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
            // Air: keep horizontal velocity from takeoff / last grounded frame.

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

        private void EnsureHeadCamera()
        {
            _headNode = FindChildByName(HeadNodeName);
            if (_headNode == null)
            {
                _headNode = new GraphNode { Name = HeadNodeName };
                AddChild(_headNode, preserveWorldTransform: false);
            }

            _camera = _headNode.GetComponent<CameraComponent>();
            if (_camera == null)
                _camera = _headNode.AddComponent<CameraComponent>();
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
            IsActive && IsEffectivelyVisible(this) && UpdateEnabled && !GameCine.IsAnyPlaying;
    }
}
