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
    /// WASD moves on XZ; mouse yaw turns the body; mouse pitch tilts the camera only.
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

        [ShowInEditor]
        [Category("FPS")]
        [Description("Walking speed in meters per second.")]
        [Range(0.5f, 20f)]
        public float MoveSpeed { get; set; } = 6.0f;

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
        [Description("Camera height above the feet (world up).")]
        [Range(0.5f, 2.5f)]
        public float EyeHeight { get; set; } = 1.65f;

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
            ApplyLookTransforms();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            EnsureSetup();
            SyncEyeHeight();

            if (!IsPlaying)
            {
                DrawCapsuleOutline();
                return;
            }

            // Cinematic owns the view — freeze FPS look/move so the body stays where it was
            // and restore returns to the same camera/pose the player had when the cine started.
            if (GameCine.IsAnyPlaying)
            {
                LinearVelocity = Vector3.Zero;
                AngularVelocity = Vector3.Zero;
                return;
            }

            Vector2 look = CurrentInput.Look;
            _yaw -= look.X * LookSensitivity;
            _pitch -= look.Y * LookSensitivity;
            float maxPitch = MathHelper.DegreesToRadians(MaxPitchDegrees);
            _pitch = MathHelper.Clamp(_pitch, -maxPitch, maxPitch);
            _yawInitialized = true;

            ApplyLookTransforms();
            ApplyMovement();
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

        private void ApplyMovement()
        {
            float probe = CapsuleHalfHeight + 0.25f;
            bool grounded = IsGrounded(probe);

            Vector3 v = LinearVelocity;
            float y = v.Y;

            if (CurrentInput.IsActionPressed("Jump") && grounded && !_jumping)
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

            float x;
            float z;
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
                if (wish.LengthSquared > 1e-8f)
                    wish.Normalize();

                x = wish.X * MoveSpeed;
                z = wish.Z * MoveSpeed;
            }
            else
            {
                // No air strafe — keep the horizontal velocity from takeoff.
                x = v.X;
                z = v.Z;
            }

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
            float localY = EyeHeight - CapsuleHalfHeight;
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
    }
}
