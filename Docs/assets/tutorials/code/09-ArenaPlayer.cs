using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 09 - Hierarchy: Get versus Find
// Cache stable hierarchy lookups in OnInit.

public class ArenaPlayer : GameNode
{
    [ShowInEditor, Range(1f, 12f)]
    public float Speed { get; set; } = 6f;

    private GameNode? _visualRoot;
    private StaticMeshComponent? _visual;

    public override void OnInit()
    {
        AddTag("player");
        _visualRoot = GetChild<GameNode>();
        _visual = FindComponent<StaticMeshComponent>();
    }

    public override void Update(float dt)
    {
        // Movement / facing continue in other lessons.
        // Prefer _visualRoot / _visual here instead of searching every frame.
    }
}
