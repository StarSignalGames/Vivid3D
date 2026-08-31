using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class ref1mat : UserMaterial
{

    public ref1mat() : base(@"game/ref1mat.frag.spv")
    {
        Name = "ref1mat";
        UsesAlphaBlend = true;
        VulkanForwardAlphaSpvPath = @"game/ref1mat_alpha.frag.spv";
        VulkanShadowColorSpvPath = @"game/ref1mat_shadow.frag.spv";
        UsesRefraction = true;
        VulkanRefractionSpvPath = @"game/ref1mat_refract.frag.spv";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_SmoothRockFloor_normal_859456A"] = ResourceManager.LoadTexture(@"Terrain/SmoothRockFloor_normal.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
