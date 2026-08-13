using OpenTK.Mathematics;
using Virtual3D.World;

/// <summary>
/// Ready-to-use StarWingScene ground node. Drag this class into a scene and it
/// automatically attaches the InfiniteGround component.
/// </summary>
public class InfiniteGroundNode : GameNode
{
    public InfiniteGroundNode()
    {
        Name = "Infinite Ground";
    }

    /// <summary>
    /// GameGraph.Play snapshots state then builds Jolt bodies — the floor collider must
    /// exist and be world-pinned before that body pass runs.
    /// </summary>
    public override void SaveState()
    {
        PrepareGroundPhysics();
        base.SaveState();
    }

    public override void OnInit()
    {
        base.OnInit();
        PrepareGroundPhysics();
    }

    private void PrepareGroundPhysics()
    {
        if (GetComponent<InfiniteGround>() == null)
            AddComponent(new InfiniteGround());

        UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        GetComponent<InfiniteGround>()!.EnsurePhysicsReady();
        UpdateWorldTransform(Parent is GraphNode p2 ? p2.WorldMatrix : Matrix4.Identity);
    }
}
