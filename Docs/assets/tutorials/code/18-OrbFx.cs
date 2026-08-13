using OpenTK.Mathematics;
using Virtual3D.World;

// Tutorial 18 - Particle FX

public class OrbFx : GameNode
{
    public void PlayCollectAt(Vector3 collectedAt)
    {
        CurrentScene.PlayFX(
            "fx/orb-collect.particlefx.json",
            collectedAt,
            autoBegin: true);
    }

    public void PlayHazardWarning(GraphNode hazard)
    {
        var warning = CurrentScene.PlayFX(
            "fx/hazard-warning.particlefx.json", hazard.WorldPosition);
        // Keep the ParticleFXNode reference only if you need to move / stop it later.
        _ = warning;
    }
}
