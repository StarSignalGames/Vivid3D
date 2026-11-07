using Virtual3D.Vulkan;

namespace VulkanTests;

/// <summary>Texture upload, readback and render-target creation.</summary>
public static class TextureTests
{
    /// <summary>A WxH RGBA image where every texel is different, so any row or channel mix-up shows up.</summary>
    public static byte[] Pattern(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i + 0] = (byte)(x * 7 + y * 13);
                px[i + 1] = (byte)(x * 3 + y * 29);
                px[i + 2] = (byte)(x ^ y);
                px[i + 3] = 255;
            }
        }
        return px;
    }

    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "RGBA upload then readback returns identical bytes",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var src = Pattern(64, 64);
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 64, 64, src);
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
                Check.SequenceEqual(src, back, "round-trip pixels differ");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Non-square upload keeps every row in place",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var src = Pattern(5, 3);
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 5, 3, src);
                Check.Equal(5u, tex.Width, "width");
                Check.Equal(3u, tex.Height, "height");
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
                Check.SequenceEqual(src, back, "non-square round-trip differs");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Upload rejects data that does not match the size",
            Run = () =>
            {
                bool threw = false;
                try
                {
                    using var tex = VulkanTestSupport.UploadRgba(HeadlessVulkan.Context, HeadlessVulkan.Transfer, 8, 8, new byte[10]);
                }
                catch (ArgumentException)
                {
                    threw = true;
                }
                Check.That(threw, "short pixel buffer was accepted");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Colour target reports the requested size",
            Run = () =>
            {
                using var target = VulkanTestSupport.CreateColorTarget(HeadlessVulkan.Context, 96, 40);
                Check.Equal(96u, target.Width, "target width");
                Check.Equal(40u, target.Height, "target height");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Colour target readback returns width*height*4 bytes",
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                using var target = VulkanTestSupport.CreateColorTarget(ctx, 33, 17);
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, target);
                Check.Equal(33 * 17 * 4, back.Length, "readback length");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Texture",
            Name = "Upload round-trip saved as a screenshot",
            Visual = true,
            Run = () =>
            {
                var ctx = HeadlessVulkan.Context;
                var src = Pattern(256, 256);
                using var tex = VulkanTestSupport.UploadRgba(ctx, HeadlessVulkan.Transfer, 256, 256, src);
                var back = VulkanReadback.ReadTexels(ctx, HeadlessVulkan.Transfer, tex);
                Check.SequenceEqual(src, back, "round-trip pixels differ");
                ScreenshotSink.SaveRgba("texture_roundtrip_256", back, 256, 256);
            }
        });
    }
}
