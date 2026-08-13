using Virtual3D.World;

// Tutorial 04 - Play versus Stop
// Runtime movement is discarded on Stop; authored Properties remain.

public class PlayLifecycleDemo : GameNode
{
    public override void OnInit()
    {
        AddTag("runtime-active");
    }

    public override void Update(float dt)
    {
        // GameNode.Right is the world-space +X basis of this node.
        MoveAlong(Right, 2f * dt, TransformSpace.World);
    }
}
