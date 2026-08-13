using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ComponentModel;
using Virtual3D.Core;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using Virtual3D.UI;
using nkast.Aether.Physics2D.Dynamics;

namespace Virtual3D.World
{
    public class GameSprite : GameScriptObject
    {
        [Category("Physics")]
        [Description("The shape or type of physics collider.")]
        public PhysicsKind PhysicsMode { get; set; } = PhysicsKind.Rect;

        [Browsable(false)]
        public float? CustomPhysicsWidth { get; set; }
        [Browsable(false)]
        public float? CustomPhysicsHeight { get; set; }
        [Browsable(false)]
        public bool UseCustomPhysicsSize { get; set; } = false;

        [Category("Physics")]
        [Description("Dynamic (gravity/collision), Static (immobile), or Kinematic.")]
        public BodyType BodyType { get; set; } = BodyType.Dynamic;

        [Category("Physics")]
        [Description("Friction against other surfaces.")]
        [Range(0.0f, 1.0f)]
        public float Friction { get; set; } = 0.2f;

        [Category("Physics")]
        [Description("How much energy is retained in a bounce.")]
        [Range(0.0f, 1.0f)]
        public float Restitution { get; set; } = 0.0f;

        [Category("Physics")]
        [Description("Linear movement dampening.")]
        [Range(0.0f, 10.0f)]
        public float LinearDamping { get; set; } = 0.0f;

        [Category("Physics")]
        [Description("Rotational movement dampening.")]
        [Range(0.0f, 10.0f)]
        public float AngularDamping { get; set; } = 0.1f;

        [Category("Physics")]
        [Description("If enabled, collisions are detected but not resolved.")]
        public bool IsSensor { get; set; } = false;
        
        private SpriteStateEnum _state = SpriteStateEnum.Idle;
        public SpriteStateEnum State
        {
            get => _state;
            set
            {
                if (_state != value || CurrentStateLogic == null)
                {
                    Console.WriteLine($"[GameSprite] State changing from {_state} to {value} (LogicIsNull: {CurrentStateLogic == null})");
                    _state = value;
                    UpdateStateLogic();
                }
            }
        }

        [Browsable(false)]
        public SpriteState? CurrentStateLogic { get; private set; }

        public GameSprite()
        {
            // Set initial state
            _state = SpriteStateEnum.Idle;
            // Note: We don't call UpdateStateLogic here because the animations list 
            // might not be loaded yet. We'll ensure it's synced in the first Update.
        }

        public virtual void LoadAnimations()
        {
            if (Animations.Count == 0 && !string.IsNullOrEmpty(BaseSpritePath))
            {
                var anim = new SpriteAnimation("Idle");
                anim.AddFrame(BaseSpritePath);
                Animations.Add(anim);
                PlayAnim("Idle");
            }
        }

        private void UpdateStateLogic()
        {
            CurrentStateLogic?.Exit();
            
            switch (_state)
            {
                case SpriteStateEnum.Walk:
                    CurrentStateLogic = new WalkState(this);
                    break;
                case SpriteStateEnum.Idle:
                    CurrentStateLogic = new IdleState(this);
                    break;
                case SpriteStateEnum.Run:
                    CurrentStateLogic = new RunState(this);
                    break;
                case SpriteStateEnum.Aim:
                    CurrentStateLogic = new AimState(this);
                    break;
                default:
                    CurrentStateLogic = new SpriteState(this, _state);
                    break;
            }
            
            CurrentStateLogic.Enter();
        }

        public void SetWalk(Vector2 target, float speed = 1.0f)
        {
            State = SpriteStateEnum.Walk;
            if (CurrentStateLogic is WalkState walkState)
            {
                walkState.SetTarget(target, speed);
            }
        }

        public void SetRun(Vector2 target, float speed = 2.0f)
        {
            State = SpriteStateEnum.Run;
            if (CurrentStateLogic is RunState runState)
            {
                runState.SetTarget(target, speed);
            }
        }

        public void SetAim(Vector2 targetPos)
        {
            State = SpriteStateEnum.Aim;
        }

        public string CurrentWeapon { get; set; } = "Pistol";

        public void DefinePhysicsRect(float width, float height)
        {
            CustomPhysicsWidth = width;
            CustomPhysicsHeight = height;
            UseCustomPhysicsSize = true;
        }

        public void SetPhysics(PhysicsKind kind)
        {
            PhysicsMode = kind;
            // Note: Actual body creation happens in GameMap.InitPhysics() 
            // or when specifically requested if the world is already active.
        }

        public void AddVelocity(Vector2 velocity, GameSpace space = GameSpace.World)
        {
            if (PhysicsBody != null)
            {
                if (space == GameSpace.Local)
                {
                    // Rotate the local velocity vector by the sprite's rotation
                    float rad = MathHelper.DegreesToRadians(WorldRotation);
                    velocity = GameMaths.RotateVec2(velocity, rad);
                }
                PhysicsBody.LinearVelocity += velocity.ToAether();
            }
        }

        public void AddTorque(float torque, GameSpace space = GameSpace.World)
        {
            if (PhysicsBody != null)
            {
                PhysicsBody.ApplyTorque(torque);
            }
        }

        public void AddStrafe(float amount)
        {
            AddVelocity(new Vector2(amount, 0), GameSpace.Local);
        }

        public void AddForward(float amount)
        {
            AddVelocity(new Vector2(0, amount), GameSpace.Local);
        }

        public Vector2 TransformVector(Vector2 vec, GameSpace space)
        {
            float rad = MathHelper.DegreesToRadians(WorldRotation);
            if (space == GameSpace.Local)
            {
                // Local to World: Rotate by +Rotation
                return GameMaths.RotateVec2(vec, rad);
            }
            else
            {
                // World to Local: Rotate by -Rotation
                return GameMaths.RotateVec2(vec, -rad);
            }
        }

        public void AddAngularVelocity(float deltaVelocity)
        {
            if (PhysicsBody != null)
            {
                PhysicsBody.AngularVelocity += deltaVelocity;
            }
        }

        public void SetAngularVelocity(float velocity)
        {
            if (PhysicsBody != null)
            {
                PhysicsBody.AngularVelocity = velocity;
            }
        }

        public void ApplyAngularImpulse(float impulse)
        {
            if (PhysicsBody != null)
            {
                PhysicsBody.ApplyAngularImpulse(impulse);
            }
        }

        public void SetFixedRotation(bool fixedRotation)
        {
            if (PhysicsBody != null)
            {
                PhysicsBody.FixedRotation = fixedRotation;
            }
        }

        public void SetFriction(float friction)
        {
            Friction = friction;
            if (PhysicsBody != null)
            {
                foreach (var fixture in PhysicsBody.FixtureList)
                {
                    fixture.Friction = friction;
                }
            }
        }

        public void SetRestitution(float restitution)
        {
            Restitution = restitution;
            if (PhysicsBody != null)
            {
                foreach (var fixture in PhysicsBody.FixtureList)
                {
                    fixture.Restitution = restitution;
                }
            }
        }

        public void SetLinearDamping(float damping)
        {
            LinearDamping = damping;
            if (PhysicsBody != null)
            {
                PhysicsBody.LinearDamping = damping;
            }
        }

        public void SetAngularDamping(float damping)
        {
            AngularDamping = damping;
            if (PhysicsBody != null)
            {
                PhysicsBody.AngularDamping = damping;
            }
        }

        public void LookAt(Vector2 targetWorldPos, float rotationOffset = 0, LookType lookType = LookType.Direct)
        {
            Vector2 delta = targetWorldPos - WorldPosition;
            if (delta.LengthSquared > 0.001f)
            {
                float targetRad = (float)Math.Atan2(delta.Y, delta.X) + MathHelper.DegreesToRadians(rotationOffset);

                if (lookType == LookType.Direct)
                {
                    WorldRotation = MathHelper.RadiansToDegrees(targetRad);
                    if (PhysicsBody != null)
                    {
                        PhysicsBody.Rotation = targetRad;
                    }
                }
                else if (lookType == LookType.Physics && PhysicsBody != null)
                {
                    // Basic PD-style controller for rotation
                    float currentRad = PhysicsBody.Rotation;
                    float diff = targetRad - currentRad;

                    // Wrap to [-PI, PI]
                    while (diff > MathHelper.Pi) diff -= MathHelper.TwoPi;
                    while (diff < -MathHelper.Pi) diff += MathHelper.TwoPi;

                    float torque = diff * 112044.0f; // Scale by some strength factor
                    torque -= PhysicsBody.AngularVelocity * 2.0f; // Add dampening based on current velocity

                    // Make it time-consistent (compensate for variable FPS)
                    PhysicsBody.ApplyAngularImpulse(torque * GameManager.DeltaTime * 460.0f);
                }
            }
        }

        [Category("Visuals")]
        [Description("Seconds between animation frames.")]
        [Range(0.01f, 1.0f)]
        public float AnimationSpeed { get; set; } = 0.1f; // Seconds per frame

        [Category("Visuals")]
        [Description("If enabled, changing RenderWidth or RenderHeight will automatically update the other to maintain aspect ratio.")]
        public bool KeepAspectRatio { get; set; } = false;

        private float _renderWidth = 128.0f;
        [Category("Visuals")]
        [Description("The width of the sprite in world units.")]
        [Range(1.0f, 1024.0f)]
        public float RenderWidth 
        { 
            get => _renderWidth; 
            set 
            {
                _renderWidth = value;
                if (KeepAspectRatio)
                {
                    float ratio = GetTextureAspectRatio();
                    if (ratio > 0) _renderHeight = _renderWidth / ratio;
                }
            }
        }

        private float _renderHeight = 128.0f;
        [Category("Visuals")]
        [Description("The height of the sprite in world units.")]
        [Range(1.0f, 1024.0f)]
        public float RenderHeight 
        { 
            get => _renderHeight; 
            set 
            {
                _renderHeight = value;
                if (KeepAspectRatio)
                {
                    float ratio = GetTextureAspectRatio();
                    if (ratio > 0) _renderWidth = _renderHeight * ratio;
                }
            }
        }

        private float GetTextureAspectRatio()
        {
            var frame = GetCurrentFrame();
            if (frame?.ColorMap != null && frame.ColorMap.Width > 0 && frame.ColorMap.Height > 0)
            {
                return (float)frame.ColorMap.Width / frame.ColorMap.Height;
            }
            return _renderHeight > 0 ? _renderWidth / _renderHeight : 1.0f;
        }

        [Category("Visuals")]
        [Description("The tint color and opacity (alpha) of the sprite.")]
        public Vector4 Color { get; set; } = Vector4.One;

        [Category("Visuals")]
        [Description("If enabled, this sprite will cast shadows.")]
        public bool CastsShadows { get; set; } = true;

        [Category("Visuals")]
        [Description("If enabled, shadows will be rendered on this sprite.")]
        public bool ReceivesShadows { get; set; } = true;

        [Category("Visuals")]
        [Description("The folder containing the animation frame PNGs.")]
        public string AnimationPath { get; set; } = "";

        [Category("Visuals")]
        [Description("The source image if this is a single-frame sprite.")]
        public string BaseSpritePath { get; set; } = "";
        
        public List<SpriteAnimation> Animations { get; } = new List<SpriteAnimation>();
        
        [Browsable(false)]
        public SpriteAnimation? CurrentAnimation { get; private set; }
        
        [Browsable(false)]
        public int CurrentFrameIndex { get; private set; }
        
        [Browsable(false)]
        public float FrameTimer { get; private set; }

        public void LoadAnimation(string folderPath)
        {
            AnimationPath = folderPath;
            string fullPath = ResourceManager.GetPath(folderPath);
            string animName = Path.GetFileName(folderPath.TrimEnd('/', '\\'));
            var anim = new SpriteAnimation(animName);

            Console.WriteLine($"[GameSprite] Loading animation '{animName}' from '{folderPath}'...");

            // 1. Try physical disk
            if (Directory.Exists(fullPath))
            {
                var files = Directory.GetFiles(fullPath)
                    .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || 
                                f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || 
                                f.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f)
                    .ToList();

                foreach (var file in files)
                {
                    string relFile = Path.Combine(folderPath, Path.GetFileName(file)).Replace('\\', '/');
                    anim.AddFrame(relFile);
                }
                Console.WriteLine($"[GameSprite] Found {anim.Frames.Count} frames on disk.");
            }
            
            // 2. Try VFS (Iterate index for files in this "folder")
            if (ResourceManager.IsVFSLoaded)
            {
                var vfsFiles = ResourceManager.GetVfsFiles(folderPath)
                    .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || 
                                f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || 
                                f.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f)
                    .ToList();

                foreach (var file in vfsFiles)
                {
                    // Check if already added from disk (to avoid duplicates)
                    if (!anim.Frames.Any(f => f.ColorMap != null && f.ColorMap.Handle != 0)) 
                    {
                        // Actually SpriteAnimation.AddFrame will handle it if we trust ResourceManager.LoadTexture
                    }
                    anim.AddFrame(file);
                }
                if (vfsFiles.Count > 0)
                {
                    Console.WriteLine($"[GameSprite] Found {vfsFiles.Count} frames in VFS.");
                }
            }

            if (anim.Frames.Count > 0)
            {
                Animations.Add(anim);
                if (CurrentAnimation == null) PlayAnim(animName);
            }
            else
            {
                Console.WriteLine($"[GameSprite] Warning: No frames found for animation '{animName}' at '{folderPath}'");
            }
        }

        public void PlayAnim(string animName)
        {
            var anim = Animations.FirstOrDefault(a => a.Name.Equals(animName, StringComparison.OrdinalIgnoreCase));
            if (anim != null)
            {
                if (anim != CurrentAnimation)
                {
                    Console.WriteLine($"[GameSprite] Playing animation: {anim.Name}");
                    CurrentAnimation = anim;
                    CurrentFrameIndex = 0;
                    FrameTimer = 0;
                }
            }
            else
            {
                Console.WriteLine($"[GameSprite] Warning: Animation '{animName}' not found!");
            }
        }

        public override void Update(float dt)
        {
            // Ensure state logic is initialized if it wasn't yet (e.g. after loading)
            if (CurrentStateLogic == null)
            {
                UpdateStateLogic();
            }

            CurrentStateLogic?.Update(dt);
            UpdateAnimation(dt);

            // GameScriptObject.Update calls OnUpdate(dt) then GameObject.Update(dt)
            base.Update(dt);
        }

        private void UpdateAnimation(float dt)
        {
            if (CurrentAnimation == null || CurrentAnimation.Frames.Count == 0) return;

            FrameTimer += dt;
            if (FrameTimer >= AnimationSpeed)
            {
                FrameTimer -= AnimationSpeed;
                CurrentFrameIndex = (CurrentFrameIndex + 1) % CurrentAnimation.Frames.Count;
            }
        }

        public SpriteFrame? GetCurrentFrame()
        {
            if (CurrentAnimation == null || CurrentAnimation.Frames.Count == 0) return null;
            if (CurrentFrameIndex < 0 || CurrentFrameIndex >= CurrentAnimation.Frames.Count) return null;
            return CurrentAnimation.Frames[CurrentFrameIndex];
        }

        public override void RenderEditor(Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)
        {
            if (isSelected)
            {
                var frame = GetCurrentFrame();
                if (frame != null)
                {
                    float relX = (WorldPosition.X - camera.Position.X) * camera.Scale;
                    float relY = (WorldPosition.Y - camera.Position.Y) * camera.Scale;
                    float rot = MathHelper.DegreesToRadians(WorldRotation);
                    
                    float sw = RenderWidth * WorldScale * camera.Scale;
                    float sh = RenderHeight * WorldScale * camera.Scale;

                    Vector2 p = viewCenter + GameMaths.RotateVec2(new Vector2(relX, relY), camera.Rotation);
                    Vector2 halfSize = new Vector2(sw * 0.5f, sh * 0.5f);
                    float totalRot = camera.Rotation + rot;
                    
                    Vector2 c1 = p + GameMaths.RotateVec2(new Vector2(-halfSize.X, -halfSize.Y), totalRot);
                    Vector2 c2 = p + GameMaths.RotateVec2(new Vector2(-halfSize.X,  halfSize.Y), totalRot);
                    Vector2 c3 = p + GameMaths.RotateVec2(new Vector2( halfSize.X,  halfSize.Y), totalRot);
                    Vector2 c4 = p + GameMaths.RotateVec2(new Vector2( halfSize.X, -halfSize.Y), totalRot);

                    renderer.DrawQuadOutline(c1, c2, c3, c4, new Vector4(1, 1, 0, 1), 2.0f);
                }
            }
        }
    }
}
