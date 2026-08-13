using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 06 - Minimal GameNode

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
        // Frame behavior arrives in the next lessons.
    }
}
