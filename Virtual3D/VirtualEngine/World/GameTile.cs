using Virtual3D.Draw;
using Virtual3D.Core;
using System.Collections.Generic;
using OpenTK.Mathematics;
using System.IO;
using System.Linq;
using System;
using System.Text.Json.Serialization;
using StbImageSharp;

namespace Virtual3D.World
{
    public class GameTile : GameObject
    {
        [JsonIgnore]
        public Tex2D? Texture { get; set; }
        [JsonIgnore]
        public Tex2D? NormalMap { get; set; }
        [JsonIgnore]
        public Tex2D? DepthMap { get; set; }
        [JsonIgnore]
        public Tex2D? SpecularMap { get; set; }
        [JsonIgnore]
        public Tex2D? EmissiveMap { get; set; }
        public bool HasCollider { get; set; }
        public bool CastsShadows { get; set; }
        public bool ReceivesShadows { get; set; }
        public List<Vector2>? CollisionVertices { get; set; }

        // The physical path to the image file this tile was loaded from.
        // Used to save/load the companion .info file.
        [System.Text.Json.Serialization.JsonIgnore]
        public string? SourcePath { get; set; }

        public GameTile()
        {
            Name = "Tile";
            HasCollider = false;
            CastsShadows = false;
            ReceivesShadows = true; 
            CollisionVertices = null;
        }

        private class TileConfig
        {
            public bool HasCollider { get; set; }
            public bool CastsShadows { get; set; }
            public bool ReceivesShadows { get; set; }
            public List<float[]>? CollisionVertices { get; set; }
            public string? Name { get; set; }
        }

        public override void SaveConfig()
        {
            if (string.IsNullOrEmpty(SourcePath)) return;

            try
            {
                string infoPath = Path.ChangeExtension(SourcePath, ".info");
                var config = new TileConfig
                {
                    HasCollider = this.HasCollider,
                    CastsShadows = this.CastsShadows,
                    ReceivesShadows = this.ReceivesShadows,
                    CollisionVertices = this.CollisionVertices?.Select(v => new float[] { v.X, v.Y }).ToList(),
                    Name = this.Name
                };
                var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                string json = System.Text.Json.JsonSerializer.Serialize(config, options);
                File.WriteAllText(infoPath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save tile info for {Name}: {ex.Message}");
            }
        }

        public void LoadConfig()
        {
            if (string.IsNullOrEmpty(SourcePath)) return;

            try
            {
                string infoPath = Path.ChangeExtension(SourcePath, ".info");
                string? json = ResourceManager.LoadVFileText(infoPath);
                
                if (!string.IsNullOrEmpty(json))
                {
                    var data = System.Text.Json.JsonSerializer.Deserialize<TileConfig>(json);
                    if (data != null)
                    {
                        this.HasCollider = data.HasCollider;
                        this.CastsShadows = data.CastsShadows;
                        this.ReceivesShadows = data.ReceivesShadows;
                        this.CollisionVertices = data.CollisionVertices?.Select(arr => new Vector2(arr[0], arr[1])).ToList();
                        if (!string.IsNullOrEmpty(data.Name)) this.Name = data.Name;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load tile info for {SourcePath}: {ex.Message}");
            }
        }

        public static Tex2D LoadModulatedHeight(string path)
        {
            var loadingTex = Tex2D.CreateLoading();
            System.Threading.Tasks.Task.Run(() => {
                try
                {
                    byte[]? data = ResourceManager.LoadVFileData(path);
                    if (data == null)
                    {
                        loadingTex.SetLoadingData(16, 16, new byte[16 * 16 * 4]);
                        return;
                    }

                    using (MemoryStream ms = new MemoryStream(data))
                    {
                        var image = StbImageSharp.ImageResult.FromStream(ms, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                        for (int i = 0; i < image.Data.Length; i++)
                        {
                            if (i % 4 != 3) // Modulate RGB channels by 50%
                            {
                                image.Data[i] = (byte)(image.Data[i] / 2);
                            }
                        }
                        loadingTex.SetLoadingData(image.Width, image.Height, image.Data);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameTile] Error modulating height map {path}: {ex.Message}");
                    loadingTex.SetLoadingData(16, 16, new byte[16 * 16 * 4]);
                }
            });
            return loadingTex;
        }
    }
}
