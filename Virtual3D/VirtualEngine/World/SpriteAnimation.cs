using System.Collections.Generic;
using Virtual3D.Draw;
using Virtual3D.Core;
using System.IO;

namespace Virtual3D.World
{
    public class SpriteAnimation
    {
        public string Name { get; set; } = string.Empty;
        public List<SpriteFrame> Frames { get; } = new List<SpriteFrame>();

        public SpriteAnimation(string name)
        {
            Name = name;
        }

        public void AddFrame(string path)
        {
            var tex = ResourceManager.LoadTexture(path);
            if (tex != null)
            {
                // Search for sibling normal/height maps: _normal and _height
                string normPath = path.Replace("_albedo", "_normal");
                string heightPath = path.Replace("_albedo", "_height");

                Tex2D? normal = null;
                if (normPath != path && ResourceManager.VFileExists(normPath))
                {
                    normal = ResourceManager.LoadTexture(normPath);
                }

                Tex2D? depth = null;
                if (heightPath != path && ResourceManager.VFileExists(heightPath))
                {
                    depth = ResourceManager.LoadTexture(heightPath);
                }
                else
                {
                    // Fallback to capital H if necessary
                    string capHeightPath = path.Replace("_albedo", "_Height");
                    if (capHeightPath != path && ResourceManager.VFileExists(capHeightPath))
                    {
                        depth = ResourceManager.LoadTexture(capHeightPath);
                    }
                }
                string emissivePath = path.Replace("_albedo", "_emissive");
                Tex2D? emissive = null;
                if (emissivePath != path && ResourceManager.VFileExists(emissivePath))
                {
                    emissive = ResourceManager.LoadTexture(emissivePath);
                }
                
                Frames.Add(new SpriteFrame(tex, normal, depth, null, emissive));
            }
        }
    }
}
