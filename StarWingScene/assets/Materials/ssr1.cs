using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class ssr1 : UserMaterial
{

    public ssr1() : base(@"Assets/Materials/ssr1.frag.spv")
    {
        Name = "ssr1";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_MS_basecolor_34B6371F"] = ResourceManager.LoadTexture(@"tex/MS_basecolor.png");
        Textures["u_tex_MS_metallic_47A0A7E"] = ResourceManager.LoadTexture(@"tex/MS_metallic.png");
        Textures["u_tex_MS_roughness_4A578ED6"] = ResourceManager.LoadTexture(@"tex/MS_roughness.png");
        Textures["u_norm_MS_normal_4A16D429"] = ResourceManager.LoadTexture(@"tex/MS_normal.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
