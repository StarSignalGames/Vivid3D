using Virtual3D.Testing;

namespace GuiTests;

/// <summary>
/// Shared GUI test helpers: a font, widget rendering into an offscreen canvas, and a short name for the
/// screenshot folder. Widgets are rendered through their public Render(Draw2D, Font) entry point.
/// </summary>
public static class UiTest
{
    private static Font? _font;
    private static object? _fontDevice;

    /// <summary>
    /// The engine UI font (copied from the Draw2D test assets). Every test starts its own engine device
    /// (HiddenWindowHost), and a font's atlas lives on the device that created it, so the font is rebuilt
    /// whenever the device changes.
    /// </summary>
    public static Font Font
    {
        get
        {
            object? device = Virtual3D.Vulkan.VulkanEngine.Context;
            if (_font == null || !ReferenceEquals(_fontDevice, device))
            {
                _font = new Font(Path.Combine(AppContext.BaseDirectory, "Assets", "Inter-Regular.ttf"), 16f);
                _fontDevice = device;
            }
            return _font;
        }
    }

    /// <summary>
    /// Uploads the font atlas to the GPU. Textures upload lazily, and an upload cannot start while a frame is being
    /// recorded, so this must run before any render. Without it, text draws nothing (see bugfixes).
    /// </summary>
    public static void PrepareTextures()
    {
        PrimeFont(Font);
        // Controls draw with the theme's font (IToggleSwitch etc.), which has its own atlas that must also be uploaded.
        PrimeFont(Virtual3D.UI.GameUI.CurrentTheme?.Font);
        PrimeFont(Virtual3D.UI.GameUI.CurrentFont);
        PrepareIconTextures();
    }

    private const string PrintableAscii = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";

    /// <summary>
    /// A font atlas that grows during recording is re-created without an uploaded texture, and that upload is refused
    /// inside the harness's one-time command. Rasterize the printable ASCII range first (outside recording), then upload.
    /// </summary>
    private static void PrimeFont(Font? font)
    {
        if (font == null)
            return;
        font.MeasureString(PrintableAscii, 1f);
        font.AtlasTexture?.PrepareVulkanTexture();
    }

    private static bool _iconsPrepared;

    /// <summary>
    /// Uploads the static icon textures of the UI classes (WindowIcons, ProceduralIcons*). They upload on first draw;
    /// in the game that happens between frames, but a harness draw is recorded inside a one-time command, where
    /// the upload is refused. Once only: the icons stay on the GPU afterwards.
    /// </summary>
    private static void PrepareIconTextures()
    {
        if (_iconsPrepared)
            return;
        _iconsPrepared = true;
        foreach (var type in typeof(Virtual3D.UI.UIControl).Assembly.GetTypes())
        {
            if (!type.IsAbstract && !type.IsSealed || !type.IsClass)
                continue;
            if (!type.Name.Contains("Icon", StringComparison.Ordinal))
                continue;
            foreach (var prop in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (!typeof(Tex2D).IsAssignableFrom(prop.PropertyType))
                    continue;
                try
                {
                    (prop.GetValue(null) as Tex2D)?.PrepareVulkanTexture();
                }
                catch (Exception)
                {
                    // An icon that cannot be built is left as it is; the widget that draws it reports its own failure.
                }
            }
        }
    }

    /// <summary>Renders one control (at its own position and size) into a new canvas and returns BGRA pixels.</summary>
    public static byte[] RenderControl(int width, int height, UIControl control, Vector4? background = null)
    {
        PrepareTextures();
        return OffscreenCanvas.Render(width, height, c => control.Render(c, Font), background ?? new Vector4(0f, 0f, 0f, 1f));
    }

    /// <summary>Number of pixels whose brightness is above the threshold.</summary>
    public static int BrightPixels(byte[] img, int width, int height, int threshold = 60)
    {
        int n = 0;
        for (int i = 0; i < img.Length; i += 4)
            if (img[i] + img[i + 1] + img[i + 2] > threshold * 3)
                n++;
        return n;
    }

    /// <summary>True when two images differ anywhere.</summary>
    public static bool Differs(byte[] a, byte[] b) => !a.AsSpan().SequenceEqual(b);
}

