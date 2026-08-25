using Virtual3D.World;

public class PlayLifecycleDemo : GameNode
{
    public override void OnInit()
    {
        AddTag("runtime-active");
    }

    public override void Update(float dt)
    {
        MoveAlong(Right, 2f * dt, TransformSpace.World);
    }
}
