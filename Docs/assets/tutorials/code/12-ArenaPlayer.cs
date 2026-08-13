using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 12 - Physics jump
// No Jump() helper: gate IsGrounded, then AddImpulse on the Jump action edge.

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    public override void OnInit()
    {
        AddTag("player");
    }

    public override void Update(float dt)
    {
        var move = CurrentInput.Move;
        var direction = new Vector3(move.X, 0f, -move.Y);
        if (direction.LengthSquared > 0.001f)
            MoveAlong(direction, Speed * dt, TransformSpace.World);

        if (CurrentInput.IsActionPressed("Jump") &&
            IsGrounded(0.2f))
        {
            AddImpulse(Vector3.UnitY * 6.5f, TransformSpace.World);
        }
    }
}
