using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 08 - Transforms and LookAt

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
        {
            MoveAlong(direction, Speed * dt, TransformSpace.World);
            SmoothLookAt(WorldPosition + direction, 8f * dt);
        }
    }
}
