using System;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 22 - Capstone ArenaPlayer
// Combines move, look, jump, aim ray, and dash cooldown.
// RoundIsPlaying is set by OrbArenaState (see 22-OrbArenaState.cs).

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    public bool RoundIsPlaying { get; set; } = true;

    private float _dashCooldown;
    private Vector3 _spawn;

    public override void OnInit()
    {
        AddTag("player");
        _spawn = LocalPosition;
    }

    public override void Update(float dt)
    {
        if (!RoundIsPlaying)
            return;

        var input = CurrentInput.Move;
        var direction = new Vector3(input.X, 0f, -input.Y);
        if (direction.LengthSquared > 0.001f)
        {
            MoveAlong(direction, Speed * dt, TransformSpace.World);
            SmoothLookAt(WorldPosition + direction, 8f * dt);
        }

        if (CurrentInput.IsActionPressed("Jump") && IsGrounded())
            AddImpulse(Vector3.UnitY * 6.5f, TransformSpace.World);

        _dashCooldown = MathF.Max(0f, _dashCooldown - dt);
        if (CurrentInput.IsActionPressed("Dash") && _dashCooldown == 0f)
        {
            MoveAlong(Forward, 2.5f, TransformSpace.World);
            _dashCooldown = 0.75f;
        }

        if (CurrentInput.IsActionPressed("Aim"))
        {
            var hit = RayCastForward(20f);
            var end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
            DebugDraw.Line(WorldPosition, end);
            if (hit.Hit && hit.HitGameNode?.HasTag("orb") == true)
            {
                // Notify OrbArenaState.Collect when you have a state reference.
            }
        }

        if (CurrentInput.IsActionPressed("Restart"))
            RestartRound();
    }

    public void RestartRound()
    {
        LocalPosition = _spawn;
        _dashCooldown = 0f;
    }

    public void ResetPose()
    {
        LocalPosition = _spawn;
    }
}
