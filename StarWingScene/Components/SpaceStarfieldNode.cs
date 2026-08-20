using Virtual3D.World;

/// <summary>
/// Droppable scene node that attaches <see cref="SpaceStarfield"/> for an infinite
/// camera-relative star field: distant dots at rest, multi-color warp trails in motion.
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
