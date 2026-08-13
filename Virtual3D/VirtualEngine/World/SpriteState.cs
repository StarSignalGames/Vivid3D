using System;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.World
{
    public enum SpriteStateEnum
    {
        Idle,
        Walk,
        Run,
        Aim,
        Shoot,
        Jump
    }

    public class SpriteState
    {
        public GameSprite Sprite { get; }
        public SpriteStateEnum Type { get; }

        public SpriteState(GameSprite sprite, SpriteStateEnum type)
        {
            Sprite = sprite;
            Type = type;
        }

        public virtual void Enter()
        {
            // Play animation matching the state name
            Sprite.PlayAnim(Type.ToString());
        }

        public virtual void Update(float dt)
        {
        }

        public virtual void Exit()
        {
        }
    }

    public class IdleState : SpriteState
    {
        public IdleState(GameSprite sprite) : base(sprite, SpriteStateEnum.Idle) { }
    }

    public class WalkState : SpriteState
    {
        public Vector2 Target { get; private set; }
        public float Speed { get; private set; } = 1.0f;

        public WalkState(GameSprite sprite) : base(sprite, SpriteStateEnum.Walk) { }
        protected WalkState(GameSprite sprite, SpriteStateEnum type) : base(sprite, type) { }

        public void SetTarget(Vector2 target, float speed = 1.0f)
        {
            Target = target;
            Speed = speed;
        }

        public override void Update(float dt)
        {
            base.Update(dt);
            
            if (GameManager.CurrentMap != null)
            {
                var path = GameManager.CurrentMap.FindPath(Sprite.WorldPosition, Target);
                if (path != null && path.Count > 0)
                {
                    // Path smoothing: find the furthest reachable node
                    int shortcutIndex = -1;
                    for (int i = path.Count - 1; i >= 1; i--)
                    {
                        var node = path[i];
                        Vector2 nodeWorldPos = new Vector2(
                            node.X * GameManager.CurrentMap.TileWidth + GameManager.CurrentMap.TileWidth * 0.5f,
                            node.Y * GameManager.CurrentMap.TileHeight + GameManager.CurrentMap.TileHeight * 0.5f
                        );
                        
                        var hit = GameManager.CurrentMap.Raycast(Sprite.WorldPosition, nodeWorldPos, new List<GameSprite> { Sprite });
                        if (hit == null)
                        {
                            // Verify the shortcut doesn't pass too close to a wall
                            if (!GameManager.CurrentMap.IsPathNearWall(Sprite.WorldPosition, nodeWorldPos))
                            {
                                shortcutIndex = i;
                                break;
                            }
                        }
                    }


                    Vector2 nextTargetPos;
                    if (shortcutIndex != -1)
                    {
                        var targetNode = path[shortcutIndex];
                        nextTargetPos = new Vector2(
                            targetNode.X * GameManager.CurrentMap.TileWidth + GameManager.CurrentMap.TileWidth * 0.5f,
                            targetNode.Y * GameManager.CurrentMap.TileHeight + GameManager.CurrentMap.TileHeight * 0.5f
                        );
                    }
                    else if (path.Count > 1)
                    {
                        var targetNode = path[1];
                        nextTargetPos = new Vector2(
                            targetNode.X * GameManager.CurrentMap.TileWidth + GameManager.CurrentMap.TileWidth * 0.5f,
                            targetNode.Y * GameManager.CurrentMap.TileHeight + GameManager.CurrentMap.TileHeight * 0.5f
                        );
                    }
                    else
                    {
                        nextTargetPos = Target;
                    }

                    Vector2 deltaTarget = nextTargetPos - Sprite.WorldPosition;
                    if (deltaTarget.LengthSquared > 1.0f)
                    {
                        // Calculate target angle (with -90 deg offset to match LookAt)
                        float targetRad = (float)Math.Atan2(deltaTarget.Y, deltaTarget.X) + MathHelper.DegreesToRadians(-90);
                        float currentRad = MathHelper.DegreesToRadians(Sprite.WorldRotation);
                        
                        // Normalized difference [-PI, PI]
                        float diff = targetRad - currentRad;
                        while (diff > MathHelper.Pi) diff -= MathHelper.TwoPi;
                        while (diff < -MathHelper.Pi) diff += MathHelper.TwoPi;

                        // Only move if facing the target within 30 degrees
                        if (Math.Abs(diff) < MathHelper.DegreesToRadians(30))
                        {
                            // Make movement time-consistent (compensate for variable FPS)
                            Sprite.AddVelocity(deltaTarget.Normalized() * Speed * dt * 410.0f, Virtual3D.Core.GameSpace.World);
                            Sprite.PlayAnim(Type.ToString());
                        }
                        else
                        {
                            Sprite.PlayAnim("Idle");
                        }
                        
                        Sprite.LookAt(nextTargetPos, -90, LookType.Physics);
                    }

                    // Check if we reached the target
                    Vector2 deltaFinal = Target - Sprite.WorldPosition;
                    if (deltaFinal.Length < 32.0f)
                    {
                        Sprite.State = SpriteStateEnum.Idle;
                    }
                }
                else
                {
                    // No path found or reached target
                    Sprite.State = SpriteStateEnum.Idle;
                }
            }
        }
    }

    public class RunState : WalkState
    {
        public RunState(GameSprite sprite) : base(sprite, SpriteStateEnum.Run) { }
    }

    public class AimState : SpriteState
    {
        private float _initialTargetDeg;
        private bool _isReady = false;

        public AimState(GameSprite sprite) : base(sprite, SpriteStateEnum.Aim) { }

        public override void Enter()
        {
            if (GameManager.CurrentMap != null)
            {
                var mouseWorld = GameManager.CurrentMap.MouseToWorld();
                Vector2 delta = mouseWorld - Sprite.WorldPosition;
                if (delta.LengthSquared > 0.001f)
                {
                    float targetRad = (float)Math.Atan2(delta.Y, delta.X) + MathHelper.DegreesToRadians(-90);
                    _initialTargetDeg = MathHelper.RadiansToDegrees(targetRad);
                }
                else
                {
                    _initialTargetDeg = Sprite.WorldRotation;
                }
            }
            else
            {
                _initialTargetDeg = Sprite.WorldRotation;
            }
            
            _isReady = false;
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (GameManager.CurrentMap != null)
            {
                var mouseWorld = GameManager.CurrentMap.MouseToWorld();
                Vector2 delta = mouseWorld - Sprite.WorldPosition;

                if (delta.LengthSquared > 0.001f)
                {
                    float currentMouseRad = (float)Math.Atan2(delta.Y, delta.X) + MathHelper.DegreesToRadians(-90);
                    float currentMouseDeg = MathHelper.RadiansToDegrees(currentMouseRad);

                    if (!_isReady)
                    {
                        // Check if we are facing the initial target within 25 degrees
                        float diffToInitial = _initialTargetDeg - Sprite.WorldRotation;
                        while (diffToInitial > 180) diffToInitial -= 360;
                        while (diffToInitial < -180) diffToInitial += 360;

                        if (Math.Abs(diffToInitial) <= 25.0f)
                        {
                            _isReady = true;
                            Sprite.PlayAnim(Sprite.CurrentWeapon + "Aim");
                        }
                        else
                        {
                            Sprite.PlayAnim("Idle");
                        }

                        // Rotate towards initial target
                        float lookRad = MathHelper.DegreesToRadians(_initialTargetDeg + 90);
                        Vector2 lookTarget = Sprite.WorldPosition + new Vector2((float)Math.Cos(lookRad), (float)Math.Sin(lookRad)) * 100.0f;
                        Sprite.LookAt(lookTarget, -90, LookType.Physics);
                    }
                    else
                    {
                        // Ready to aim, allow constrained rotation +/- 25 from initial target
                        float diffFromInitial = currentMouseDeg - _initialTargetDeg;
                        while (diffFromInitial > 180) diffFromInitial -= 360;
                        while (diffFromInitial < -180) diffFromInitial += 360;

                        diffFromInitial = MathHelper.Clamp(diffFromInitial, -25, 25);
                        float finalTargetDeg = _initialTargetDeg + diffFromInitial;

                        Sprite.PlayAnim(Sprite.CurrentWeapon + "Aim");

                        // Pivot towards clamped direction
                        float lookRad = MathHelper.DegreesToRadians(finalTargetDeg + 90);
                        Vector2 lookTarget = Sprite.WorldPosition + new Vector2((float)Math.Cos(lookRad), (float)Math.Sin(lookRad)) * 100.0f;
                        Sprite.LookAt(lookTarget, -90, LookType.Physics);
                    }
                }
            }
        }
    }
}
