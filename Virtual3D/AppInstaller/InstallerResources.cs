using System.Reflection;
using StbImageSharp;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace AppInstaller;

/// <summary>
/// Loads installer-only assets embedded inside the single-file EXE assembly.
/// </summary>
internal static class InstallerResources
{
    private const string IndexResource = "AppInstaller.engine.index";
    private const string ContentResource = "AppInstaller.engine.content";
    private const string FontResource = "AppInstaller.menufont.ttf";
    private const string IconResource = "AppInstaller.v3dicon.png";
    private const string PayloadZipResource = "AppInstaller.payload.Virtual3DAppInstaller.zip";

    private static Tex2D? _splashImage;
    private static Tex2D? _wizardTallImage;
    private static Tex2D? _wizardSmallImage;
    private static bool _splashChecked;
    private static bool _wizardTallChecked;
    private static bool _wizardSmallChecked;

    /// <summary>Startup splash image, or null when not embedded.</summary>
    public static Tex2D? SplashImage =>
        GetOptionalTexture("AppInstaller.splash.png", ref _splashImage, ref _splashChecked);

    /// <summary>Tall banner image for Welcome / Finish pages, or null when not embedded.</summary>
    public static Tex2D? WizardTallImage =>
        GetOptionalTexture("AppInstaller.wizard1.png", ref _wizardTallImage, ref _wizardTallChecked);

    /// <summary>Small logo for interior page banners, or null when not embedded.</summary>
    public static Tex2D? WizardSmallImage =>
        GetOptionalTexture("AppInstaller.wizard2.png", ref _wizardSmallImage, ref _wizardSmallChecked);

    public static bool HasSplashImage =>
        typeof(InstallerResources).Assembly.GetManifestResourceInfo("AppInstaller.splash.png") != null;

    /// <summary>True when the install payload zip is embedded in the exe.</summary>
    public static bool HasPayloadZip => InstallPayload.IsAvailable;

    /// <summary>Opens the install payload zip stream, or null if not present.</summary>
    public static Stream? OpenPayloadZip() => InstallPayload.Open();

    /// <summary>Legacy embedded payload fallback (dev / old publishes).</summary>
    internal static bool HasEmbeddedPayloadZip =>
        typeof(InstallerResources).Assembly.GetManifestResourceInfo(PayloadZipResource) != null;

    internal static Stream? OpenEmbeddedPayloadZip() =>
        typeof(InstallerResources).Assembly.GetManifestResourceStream(PayloadZipResource);

    private static Tex2D? GetOptionalTexture(string resourceName, ref Tex2D? cache, ref bool checkedFlag)
    {
        if (checkedFlag)
            return cache;

        checkedFlag = true;
        Assembly assembly = typeof(InstallerResources).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
            return null;

        cache = new Tex2D(ReadAllBytes(stream));
        return cache;
    }

    /// <summary>Loads the UI font from the embedded resource and installs the dark theme + window icon.</summary>
    public static void InitUi()
    {
        Assembly assembly = typeof(InstallerResources).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(FontResource);
        if (stream == null)
        {
            throw new FileNotFoundException(
                $"Embedded installer font '{FontResource}' not found. Available resources: " +
                string.Join(", ", assembly.GetManifestResourceNames()));
        }

        GameUI.CurrentFont = new Font(ReadAllBytes(stream), 20);
        GameUI.CurrentTheme = new ThemeDark();

        // Use the embedded icon for in-app windows (title bars) and message boxes.
        var iconImage = LoadIconImage();
        if (iconImage != null)
        {
            WindowIcons.SetDefaultIcon(new Tex2D(iconImage.Width, iconImage.Height, iconImage.Data)
            {
                IsGuiPreview = true,
                GenerateMipmaps = true
            });
        }
    }

    /// <summary>Decodes the embedded window icon to raw RGBA, or null when not present.</summary>
    public static ImageResult? LoadIconImage()
    {
        Assembly assembly = typeof(InstallerResources).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(IconResource);
        if (stream == null)
            return null;

        return ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
    }

    /// <summary>Raw (encoded) bytes of the embedded window icon PNG, or null when not present.</summary>
    public static byte[]? LoadIconPngBytes()
    {
        Assembly assembly = typeof(InstallerResources).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(IconResource);
        if (stream == null)
            return null;

        return ReadAllBytes(stream);
    }

    public static void InitEngineVfs()
    {
        if (TryInitEngineVfsFromEmbedded())
            return;

        // Dev F5 fallback: loose data/ folder beside the build output.
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        ResourceManager.InitEngineVFS(exeDir);
        if (ResourceManager.IsEngineVFSLoaded)
        {
            Console.WriteLine($"[Installer] Engine VFS loaded from disk: {Path.Combine(exeDir, "data")}");
            return;
        }

        Assembly assembly = typeof(InstallerResources).Assembly;
        throw new FileNotFoundException(
            "Installer engine pack not found. Expected embedded resources or data/engine.content beside the exe. " +
            $"Embedded resources: {string.Join(", ", assembly.GetManifestResourceNames())}");
    }

    private static bool TryInitEngineVfsFromEmbedded()
    {
        Assembly assembly = typeof(InstallerResources).Assembly;

        using Stream? indexStream = assembly.GetManifestResourceStream(IndexResource);
        using Stream? contentStream = assembly.GetManifestResourceStream(ContentResource);
        if (indexStream == null || contentStream == null)
            return false;

        byte[] indexBytes = ReadAllBytes(indexStream);
        byte[] contentBytes = ReadAllBytes(contentStream);
        ResourceManager.InitEngineVFSFromMemory(indexBytes, contentBytes);
        return ResourceManager.IsEngineVFSLoaded;
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
