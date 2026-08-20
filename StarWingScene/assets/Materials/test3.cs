using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class test3 : UserMaterial
{

    public test3() : base(@"Assets/Materials/test3.frag.spv")
    {
        Name = "test3";
        UsesAlphaBlend = true;
        VulkanForwardAlphaSpvPath = @"Assets/Materials/test3_alpha.frag.spv";
        VulkanShadowColorSpvPath = @"Assets/Materials/test3_shadow.frag.spv";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_tex2_A8B1B67"] = ResourceManager.LoadTexture(@"tex2.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
