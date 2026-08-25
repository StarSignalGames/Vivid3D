using Virtual3D.UI;
using Virtual3D.World;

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
}
