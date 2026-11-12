namespace GuiTests;

/// <summary>
/// Culling of off-screen leaf children (UIControl.CullOffscreenLeafChildren) must not change the picture: the same
/// clipped viewport is rendered with culling on and off, and the pixels must match exactly.
/// </summary>
public static class CullingTests
{
    private static UIControl BuildViewport()
    {
        var viewport = new TextPanel { Size = new Vector2(200, 120), ClipsContent = true };
        for (int i = 0; i < 300; i++)
        {
            viewport.AddChild(new TextLabel
            {
                Text = "Row " + i,
                Size = new Vector2(180, 20),
                Position = new Vector2(4, i * 22f),
            });
        }
        return viewport;
    }

    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "Culling off-screen leaf children leaves the picture unchanged",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(200, 120);
                var viewport = BuildViewport();
                UiTest.PrepareTextures();

                bool before = UIControl.CullOffscreenLeafChildren;
                try
                {
                    UIControl.CullOffscreenLeafChildren = false;
                    var full = UiTest.RenderControl(200, 120, viewport);
                    UIControl.CullOffscreenLeafChildren = true;
                    var culled = UiTest.RenderControl(200, 120, viewport);
                    ScreenshotSink.SaveBgra("cull_viewport", culled, 200, 120);
                    Check.That(full.AsSpan().SequenceEqual(culled), "culling changed the picture");
                    Check.That(UiTest.BrightPixels(culled, 200, 120) > 0, "viewport drew nothing");
                }
                finally
                {
                    UIControl.CullOffscreenLeafChildren = before;
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Render",
            Name = "Clipped viewport with 300 rows: render with culling",
            Run = () =>
            {
                using var host = new HiddenWindowHost(200, 120);
                _ = host;
                var viewport = BuildViewport();
                UiTest.PrepareTextures();
                UiTest.RenderControl(200, 120, viewport);
            }
        });
    }
}
