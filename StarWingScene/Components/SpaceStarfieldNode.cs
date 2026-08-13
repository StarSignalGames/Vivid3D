using Virtual3D.World;

/// <summary>
/// Droppable scene node that attaches <see cref="SpaceStarfield"/> for an infinite
/// camera-relative star field (space / nebula missions).
/// </summary>
public class SpaceStarfieldNode : GameNode
{
    public SpaceStarfieldNode()
    {
        Name = "Space Starfield";
    }

    public override void OnInit()
    {
        base.OnInit();
        if (GetComponent<SpaceStarfield>() == null)
            AddComponent(new SpaceStarfield());
    }
}
