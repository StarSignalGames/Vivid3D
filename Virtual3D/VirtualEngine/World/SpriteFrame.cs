using Virtual3D.Draw;
using Virtual3D.Core;

namespace Virtual3D.World
{
    public class SpriteFrame
    {
        public Tex2D ColorMap { get; set; }
        public Tex2D NormalMap { get; set; }
        public Tex2D DepthMap { get; set; }
        public Tex2D SpecularMap { get; set; }
        public Tex2D EmissiveMap { get; set; }

        public SpriteFrame(Tex2D color, Tex2D? normal = null, Tex2D? depth = null, Tex2D? specular = null, Tex2D? emissive = null)
        {
            ColorMap = color;
            NormalMap = normal ?? GameManager.BlankNormal;
            DepthMap = depth ?? GameManager.BlankDepth;
            SpecularMap = specular ?? GameManager.BlankBlack;
            EmissiveMap = emissive ?? GameManager.BlankBlack;
        }
    }
}
