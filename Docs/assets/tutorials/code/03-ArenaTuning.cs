using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 03 - Properties, tags, attributes
// Drop into scripts/ as ArenaTuning.cs (or keep this filename if your project maps by class).

public class ArenaTuning : GameNode
{
    [ShowInEditor, Range(1f, 20f)]
    public float MoveSpeed { get; set; } = 6f;

    [UserProperty]
    public float ArenaRadius { get; set; } = 10f;

    [HideInEditor]
    public int RuntimeScore { get; private set; }
}
