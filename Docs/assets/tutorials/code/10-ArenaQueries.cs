using System;
using Virtual3D.World;

// Tutorial 10 - Tags and queries
// Requires an Orb GameNode type (see 13-Orb.cs) compiled into the same scripts project.

public class ArenaQueries : GameNode
{
    public override void Update(float dt)
    {
        var spawnPoints = CurrentScene.FindNodesWithTag("orb-spawn");
        Console.WriteLine($"orb-spawn count: {spawnPoints.Count}");

        var nearestOrb = CurrentScene.FindNearest<Orb>(WorldPosition, 30f);
        if (nearestOrb != null)
            DebugDraw.Line(WorldPosition, nearestOrb.WorldPosition);
    }
}
