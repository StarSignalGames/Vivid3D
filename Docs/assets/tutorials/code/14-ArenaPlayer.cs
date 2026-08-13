using System;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 14 - Scheduling and cooldowns
// SpawnNextOrb is a stub: wire it to your arena / OrbSpawner logic.

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    private float _dashCooldown;

    public override void OnInit()
    {
        AddTag("player");
    }

    public override void Update(float dt)
    {
        var move = CurrentInput.Move;
        var direction = new Vector3(move.X, 0f, -move.Y);
        if (direction.LengthSquared > 0.001f)
        {
            MoveAlong(direction, Speed * dt, TransformSpace.World);
            SmoothLookAt(WorldPosition + direction, 8f * dt);
        }

        _dashCooldown = MathF.Max(0f, _dashCooldown - dt);
        if (CurrentInput.IsActionPressed("Dash") &&
            _dashCooldown == 0f)
        {
            MoveAlong(Forward, 2.5f, TransformSpace.World);
            _dashCooldown = 0.75f;
        }

        // Schedule once at an event boundary (e.g. after collecting an orb), not every frame:
        // InvokeAfter(1.0f, () => SpawnNextOrb());
    }

    public void OnOrbCollected()
    {
        InvokeAfter(1.0f, () => SpawnNextOrb());
    }

    private void SpawnNextOrb()
    {
        // Stub: spawn via CurrentScene.Spawn<Orb>(...) at a tagged orb-spawn marker.
    }
}
