using Virtual3D.World;

/// <summary>
/// Space mine hazard. Drag into a scene to place <c>3d/spacemine.fbx</c>.
/// Registers with <see cref="GameHud"/> as a radar trackable.
/// Inherits damage / death FX from <see cref="GameEnemy"/>.
/// </summary>
public class SpaceMineNode : GameEnemy
{
    private const string MineMeshPath = "3d/spacemine.fbx";

    public SpaceMineNode()
    {
        Name = "Space Mine";
        HP = 1.0f;
    }

    public override void OnInit()
    {
        base.OnInit();
        SetStaticMesh(MineMeshPath);
        GameHud.RegisterTrackable(this);
    }

    public override void Stop()
    {
        GameHud.UnregisterTrackable(this);
        base.Stop();
    }

    public override void OnDestroy()
    {
        GameHud.UnregisterTrackable(this);
        base.OnDestroy();
    }
}
