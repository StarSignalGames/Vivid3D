using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using OpenTK.Windowing.Desktop;
using Virtual3D.Core;
using AppInstaller.States;
using WindowImage = OpenTK.Windowing.Common.Input.Image;

namespace AppInstaller;

public sealed class InstallerWindow : LightWindow
{
    private readonly InstallerContext _context = new();
    private bool _stateStarted;

    public InstallerWindow(GameWindowSettings gameWindowSettings, NativeWindowSettings nativeWindowSettings)
        : base(gameWindowSettings, nativeWindowSettings)
    {
        BaseTitle = "Virtual3D Installer";
        DisableSplash = true;
        ShowFpsOverlay = false;
        ApplyWindowIcon();
    }

    private void ApplyWindowIcon()
    {
        var icon = InstallerResources.LoadIconImage();
        if (icon == null)
            return;

        // OpenTK expects raw RGBA pixel data for the OS title-bar / taskbar icon.
        Icon = new WindowIcon(new WindowImage(icon.Width, icon.Height, icon.Data));
    }

    protected override void OnLoad()
    {
        try
        {
            Virtual3D.Audio.GameAudio.InitAudio();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Audio] Failed to initialize audio: {ex.Message}");
        }

        base.OnLoad();
    }

    protected override void OnUpdateFrame(FrameEventArgs args)
    {
        if (!_stateStarted)
        {
            _stateStarted = true;
            try
            {
                if (InstallerResources.HasSplashImage)
                    PushState(new SSplashState(_context));
                else
                    PushState(new SWelcomeState(_context));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Installer] Failed to start UI: {ex.Message}\n{ex.StackTrace}");
            }
        }

        base.OnUpdateFrame(args);
    }

    public static InstallerWindow Create()
    {
        var gameWindowSettings = GameWindowSettings.Default;
        var nativeWindowSettings = new NativeWindowSettings
        {
            ClientSize = new Vector2i(InstallerState.WindowWidth, InstallerState.WindowHeight),
            Title = "Virtual3D Installer",
            WindowState = WindowState.Normal,
            WindowBorder = WindowBorder.Fixed,
            StartVisible = true,
            TransparentFramebuffer = false,
            APIVersion = new Version(0, 0),
            API = ContextAPI.NoAPI,
            Flags = ContextFlags.ForwardCompatible,
            NumberOfSamples = 0,
            StencilBits = 8,
        };

        return new InstallerWindow(gameWindowSettings, nativeWindowSettings);
    }
}
