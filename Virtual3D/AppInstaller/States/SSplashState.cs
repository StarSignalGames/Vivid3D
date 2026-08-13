using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace AppInstaller.States;

/// <summary>
/// Brief startup splash showing the branding image before the wizard begins.
/// </summary>
public sealed class SSplashState : State
{
    private const float DurationSeconds = 1.4f;

    private readonly InstallerContext _context;
    private Draw2D? _renderer;
    private float _elapsed;
    private bool _transitioned;

    public SSplashState(InstallerContext context)
    {
        _context = context;
    }

    public override void InitState()
    {
        base.InitState();
        _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);
        GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
        GameUI.CurrentTheme ??= new ThemeDark();
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);
        _elapsed += (float)args.Time;

        if (!_transitioned && _elapsed >= DurationSeconds)
        {
            _transitioned = true;
            Window.PopState();
            Window.PushState(new SWelcomeState(_context));
        }
    }

    public override void RenderState(FrameEventArgs args)
    {
        base.RenderState(args);
        if (_renderer == null)
            return;

        int w = Window.ClientSize.X;
        int h = Window.ClientSize.Y;

        _renderer.Begin();

        _renderer.DrawRectVerticalGradient(
            Vector2.Zero,
            new Vector2(w, h),
            new Vector4(0.09f, 0.13f, 0.20f, 1f),
            new Vector4(0.05f, 0.07f, 0.11f, 1f),
            null);

        var splash = InstallerResources.SplashImage;
        if (splash != null)
        {
            splash.EnsureGpuUpload();
            if (splash.Width > 0 && splash.Height > 0)
            {
                // Aspect-fit centered.
                float scale = MathF.Min((float)w / splash.Width, (float)h / splash.Height);
                float drawW = splash.Width * scale;
                float drawH = splash.Height * scale;
                _renderer.DrawRect(
                    new Vector2((w - drawW) * 0.5f, (h - drawH) * 0.5f),
                    new Vector2(drawW, drawH),
                    Vector4.One,
                    splash);
            }
        }

        Font? font = GameUI.CurrentFont;
        if (font != null)
        {
            string caption = $"{_context.ProductName} Setup";
            float scale = 0.9f;
            float textW = font.MeasureString(caption, scale).X;
            font.DrawString(
                _renderer,
                caption,
                new Vector2((w - textW) * 0.5f, h - 40f),
                scale,
                new Vector4(0.75f, 0.85f, 0.96f, 1f));
        }

        _renderer.End();
    }

    public override void ResizeState(ResizeEventArgs e)
    {
        base.ResizeState(e);
        GameManager.ScreenSize = new Vector2(e.Width, e.Height);
        _renderer?.Resize(e.Width, e.Height);
    }
}
