using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 20 - DebugDraw toggle

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    private bool _showDebug;
    private readonly List<GraphNode> _orbSpawns = new();

    public override void OnInit()
    {
        AddTag("player");
        _orbSpawns.Clear();
        _orbSpawns.AddRange(CurrentScene.FindNodesWithTag("orb-spawn"));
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

        if (CurrentInput.IsActionPressed("Debug"))
            _showDebug = !_showDebug;

        if (_showDebug)
        {
            foreach (var point in _orbSpawns)
                DebugDraw.Sphere(point.WorldPosition, 0.2f);

            var hit = RayCastForward(20f);
            var end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
            DebugDraw.Line(WorldPosition, end);
            if (hit.Hit)
                DebugDraw.Line(hit.Position, hit.Position + hit.Normal);
        }
    }
}
