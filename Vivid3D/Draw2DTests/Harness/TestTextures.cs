using Virtual3D.World;

namespace Draw2DTests;

/// <summary>
/// Shared test textures. Tex2D uploads lazily; an upload must happen before a one-time command starts
/// recording, so every test calls <see cref="Prepare"/> before it renders.
/// </summary>
public static class TestTextures
{
    private static readonly Lazy<Tex2D> _white = new(() => TerrainLayer.GetDefaultWhiteTexture());
    private static readonly Lazy<Tex2D> _grid = new(() => TerrainLayer.GenerateDefaultGridAlbedo(256, 32));

    /// <summary>The 16×16 white texture, uploaded to the GPU.</summary>
    public static Tex2D WhiteTex => Prepared(_white.Value);

    /// <summary>A 256×256 grid texture, uploaded to the GPU.</summary>
    public static Tex2D GridTex => Prepared(_grid.Value);

    /// <summary>Uploads both textures. Call inside a running engine, before the frame that uses them.</summary>
    public static void Prepare()
    {
        _ = WhiteTex;
        _ = GridTex;
    }

    private static Tex2D Prepared(Tex2D tex)
    {
        tex.PrepareVulkanTexture();
        return tex;
    }
}
