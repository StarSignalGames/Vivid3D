using System;
using Virtual3D.Core;
using Virtual3D.World;

public class LoadCrystal : GameNode
{
    public override void OnInit()
    {
        var crystal = ResourceManager.LoadV3d(
            "assets/tutorials/models/crystal.v3d");
        if (crystal == null)
            throw new InvalidOperationException("Missing crystal.v3d");

        if (crystal.PrimaryNode != null)
            AddChild(crystal.PrimaryNode);
    }
}
