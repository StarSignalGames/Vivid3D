using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    private Vector3 _spawn;

    public override void OnInit()
    {
        AddTag("player");
        _spawn = LocalPosition;
    }

    public override void Update(float dt)
    {
        var move = CurrentInput.Move;
        var direction = new Vector3(move.X, 0f, -move.Y);
        MoveAlong(direction, Speed * dt, TransformSpace.World);

        if (CurrentInput.IsActionPressed("Restart"))
            RestartRound();
    }

    public void RestartRound()
    {
        LocalPosition = _spawn;
    }
}
