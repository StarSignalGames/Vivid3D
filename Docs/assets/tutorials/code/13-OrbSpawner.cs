using System.Collections.Generic;
using Virtual3D.World;

// Tutorial 13 - Spawn, destroy, FX
// Pair with 13-Orb.cs. Cache orb-spawn markers once; capture data before Destroy.

public class OrbSpawner : GameNode
{
    private readonly List<GraphNode> _spawnPoints = new();
    private int _nextSpawnIndex;

    public override void OnInit()
    {
        _spawnPoints.Clear();
        _spawnPoints.AddRange(CurrentScene.FindNodesWithTag("orb-spawn"));
        if (_spawnPoints.Count > 0)
            SpawnOne();
    }

    public void SpawnOne()
    {
        if (_spawnPoints.Count == 0)
            return;

        var spawnPoint = _spawnPoints[_nextSpawnIndex % _spawnPoints.Count];
        _nextSpawnIndex++;

        var orb = CurrentScene.Spawn<Orb>(
            spawnPoint.WorldPosition, "RuntimeOrb");

        var collectedAt = orb.WorldPosition;
        CurrentScene.PlayFX("fx/orb-collect.particlefx.json", collectedAt);
        CurrentScene.Destroy(orb);
    }
}
