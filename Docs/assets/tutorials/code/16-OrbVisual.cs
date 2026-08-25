using Virtual3D.Core;
using Virtual3D.World;

public class OrbVisual : GameNode
{
    public override void OnInit()
    {
        AddTag("orb");

        var orbMaterial = ResourceManager.LoadMaterial("materials/orb.cs");
        if (orbMaterial != null)
            SetMaterial(orbMaterial);
    }
}
