using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 11 - Raycast aiming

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
        if (!CurrentInput.IsActionPressed("Aim"))
            return;

        var hit = RayCastForward(20f);
        var end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
        DebugDraw.Line(WorldPosition, end);

        if (hit.Hit)
        {
            DebugDraw.Sphere(hit.Position, 0.12f, duration: 0.1f);
            bool aimedAtOrb = hit.HitGameNode?.HasTag("orb") == true;
            if (aimedAtOrb)
            {
                // Accept this aim target for collect / feedback logic.
            }
        }
    }
}
