using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 15 - Lights and camera

public class ArenaCamera : GameNode
{
    [ShowInEditor] public GameNode? Target { get; set; }

    public override void Update(float dt)
    {
        if (Target == null) return;
        Follow(Target, new Vector3(0f, 8f, 10f), 7f, dt);
        SmoothLookAt(Target.WorldPosition, 6f * dt);
    }
}
