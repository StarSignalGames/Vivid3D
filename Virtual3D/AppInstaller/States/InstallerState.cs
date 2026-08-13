using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace AppInstaller.States;

/// <summary>
/// Base class for every installer wizard page. Provides the shared window chrome
/// (left branding banner, header, footer navigation) so each concrete step only
/// has to build its own body content.
/// </summary>
public abstract class InstallerState : State
{
    public const int WindowWidth = 860;
    public const int WindowHeight = 600;

    protected const float BannerWidth = 262f;
    protected const float FooterHeight = 82f;
    protected const float Padding = 35f;

    protected static readonly string[] StepNames =
    {
        "Welcome",
        "License",
        "Location",
        "Install",
        "Finish"
    };

    protected float ContentX => BannerWidth + Padding;
    protected float ContentWidth => WindowWidth - BannerWidth - Padding * 2f;
    protected float ContentTop => 135f;
    protected float ContentBottom => WindowHeight - FooterHeight - Padding;

    private Draw2D? _renderer;
    private IButton? _backButton;
    private IButton? _primaryButton;
    private IButton? _cancelButton;

    protected InstallerContext Ctx { get; }

    protected InstallerState(InstallerContext context)
    {
        Ctx = context;
    }

    protected abstract int StepIndex { get; }
    protected abstract string HeaderTitle { get; }
    protected virtual string HeaderSubtitle => string.Empty;

    protected virtual string PrimaryText => "Next";
    protected virtual bool ShowBackButton => true;
    protected virtual bool ShowPrimaryButton => true;
    protected virtual bool ShowCancelButton => true;
    protected virtual bool PrimaryEnabled => true;

    /// <summary>Adds page-specific controls. Position them within the content pane
    /// using <see cref="ContentX"/>, <see cref="ContentTop"/>, <see cref="ContentWidth"/>.</summary>
    protected abstract void BuildBody();

    /// <summary>Creates the next page, or null if there is none.</summary>
    protected virtual InstallerState? CreateNextState() => null;

    protected virtual void OnPrimary()
    {
        var next = CreateNextState();
        if (next != null)
            Window.PushState(next);
    }

    protected virtual void OnBack() => Window.PopState();

    protected virtual void OnCancel() => Window.Close();

    public override void InitState()
    {
        base.InitState();

        _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);
        GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
        GameUI.CurrentTheme ??= new ThemeDark();

        BuildBody();
        BuildFooter();
    }

    private void BuildFooter()
    {
        const float buttonHeight = 32f;
        const float primaryWidth = 108f;
        const float secondaryWidth = 92f;
        const float buttonTextScale = 0.78f;
        const float gap = 10f;

        float buttonY = WindowHeight - FooterHeight + (FooterHeight - buttonHeight) * 0.5f;

        // Right-aligned group, laid out right-to-left: [Back] [Cancel] [Next].
        float rightEdge = WindowWidth - Padding;

        if (ShowPrimaryButton)
        {
            _primaryButton = new IButton
            {
                Text = PrimaryText,
                TextScale = buttonTextScale,
                Size = new Vector2(primaryWidth, buttonHeight),
                Position = new Vector2(rightEdge - primaryWidth, buttonY)
            };
            _primaryButton.OnClick = OnPrimary;
            UI.AddControl(_primaryButton);
            rightEdge -= primaryWidth + gap;
        }

        if (ShowCancelButton)
        {
            _cancelButton = new IButton
            {
                Text = "Cancel",
                TextScale = buttonTextScale,
                Size = new Vector2(secondaryWidth, buttonHeight),
                Position = new Vector2(rightEdge - secondaryWidth, buttonY)
            };
            _cancelButton.OnClick = OnCancel;
            UI.AddControl(_cancelButton);
            rightEdge -= secondaryWidth + gap;
        }

        if (ShowBackButton)
        {
            _backButton = new IButton
            {
                Text = "Back",
                TextScale = buttonTextScale,
                Size = new Vector2(secondaryWidth, buttonHeight),
                Position = new Vector2(rightEdge - secondaryWidth, buttonY)
            };
            _backButton.OnClick = OnBack;
            UI.AddControl(_backButton);
        }
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);

        if (_primaryButton != null)
            _primaryButton.IsEnabled = PrimaryEnabled;
    }

    public override void RenderState(FrameEventArgs args)
    {
        base.RenderState(args);
        if (_renderer == null)
            return;

        _renderer.Begin();
        DrawChrome(_renderer);
        UI.Render(_renderer);
        _renderer.End();
    }

    public override void ResizeState(ResizeEventArgs e)
    {
        base.ResizeState(e);
        GameManager.ScreenSize = new Vector2(e.Width, e.Height);
        _renderer?.Resize(e.Width, e.Height);
    }

    private void DrawChrome(Draw2D renderer)
    {
        Font? font = GameUI.CurrentFont;

        // Right content backdrop.
        renderer.DrawRectVerticalGradient(
            Vector2.Zero,
            new Vector2(WindowWidth, WindowHeight),
            new Vector4(0.09f, 0.10f, 0.13f, 1f),
            new Vector4(0.06f, 0.07f, 0.09f, 1f),
            null);

        DrawBanner(renderer, font);
        DrawHeader(renderer, font);

        // Footer separator line.
        float footerY = WindowHeight - FooterHeight;
        renderer.DrawLine(
            new Vector2(BannerWidth, footerY),
            new Vector2(WindowWidth, footerY),
            new Vector4(1f, 1f, 1f, 0.06f),
            1f);
    }

    private void DrawBanner(Draw2D renderer, Font? font)
    {
        // Base gradient (fallback while the image uploads, and backdrop behind it).
        renderer.DrawRectVerticalGradient(
            Vector2.Zero,
            new Vector2(BannerWidth, WindowHeight),
            new Vector4(0.10f, 0.15f, 0.24f, 1f),
            new Vector4(0.05f, 0.08f, 0.14f, 1f),
            null);

        // The V artwork is the persistent background on every page.
        TryDrawBannerImage(renderer, InstallerResources.WizardTallImage);

        // Readability wash across the whole banner so text/steps stay legible over the art.
        renderer.DrawRectVerticalGradient(
            Vector2.Zero,
            new Vector2(BannerWidth, WindowHeight),
            new Vector4(0.05f, 0.07f, 0.12f, 0.42f),
            new Vector4(0.02f, 0.03f, 0.06f, 0.82f),
            null);

        // Accent edge.
        renderer.DrawRect(
            new Vector2(BannerWidth - 2f, 0f),
            new Vector2(2f, WindowHeight),
            new Vector4(0.26f, 0.62f, 0.94f, 0.95f),
            null);

        if (font == null)
            return;

        Vector4 title = new Vector4(0.97f, 0.98f, 1f, 1f);
        Vector4 accent = new Vector4(0.58f, 0.82f, 1f, 1f);

        // Product identity (top).
        font.DrawString(renderer, Ctx.ProductName, new Vector2(30f, 60f), 1.35f, title);
        font.DrawString(renderer, "Setup Wizard", new Vector2(30f, 92f), 0.82f, accent);

        DrawStepPanel(renderer, font, title);

        font.DrawString(
            renderer,
            $"v{Ctx.Version}",
            new Vector2(30f, WindowHeight - 30f),
            0.68f,
            new Vector4(0.62f, 0.70f, 0.82f, 1f));
    }

    private void DrawStepPanel(Draw2D renderer, Font font, Vector4 title)
    {
        const float rowHeight = 44f;
        const float panelX = 18f;
        const float firstRowY = 168f;

        float panelTop = firstRowY - 14f;
        float panelHeight = StepNames.Length * rowHeight + 20f;
        Vector2 panelPos = new Vector2(panelX, panelTop);
        Vector2 panelSize = new Vector2(BannerWidth - panelX - 16f, panelHeight);

        // Semi-transparent panel behind the step list for strong contrast over the artwork.
        renderer.DrawRoundedRect(panelPos, panelSize, new Vector4(0.05f, 0.07f, 0.12f, 0.72f), 10f);
        renderer.DrawRoundedRectOutline(panelPos, panelSize, new Vector4(0.30f, 0.44f, 0.62f, 0.45f), 10f, 1f);

        float rowY = firstRowY;
        for (int i = 0; i < StepNames.Length; i++)
        {
            bool isCurrent = i == StepIndex;
            bool isDone = i < StepIndex;

            // Highlight bar for the active step.
            if (isCurrent)
            {
                renderer.DrawRoundedRect(
                    new Vector2(panelX + 6f, rowY - 4f),
                    new Vector2(panelSize.X - 12f, rowHeight - 6f),
                    new Vector4(0.20f, 0.42f, 0.70f, 0.55f),
                    6f);
            }

            Vector4 dotColor = isCurrent
                ? new Vector4(0.45f, 0.78f, 1f, 1f)
                : isDone
                    ? new Vector4(0.42f, 0.82f, 0.60f, 1f)
                    : new Vector4(0.45f, 0.52f, 0.64f, 1f);

            renderer.DrawRoundedRect(new Vector2(panelX + 16f, rowY + 4f), new Vector2(8f, 8f), dotColor, 4f);

            Vector4 labelColor = isCurrent
                ? title
                : isDone
                    ? new Vector4(0.72f, 0.88f, 0.78f, 1f)
                    : new Vector4(0.66f, 0.72f, 0.82f, 1f);

            float scale = isCurrent ? 0.82f : 0.76f;
            font.DrawString(renderer, StepNames[i], new Vector2(panelX + 34f, rowY + font.Ascent * scale), scale, labelColor);

            rowY += rowHeight;
        }
    }

    /// <summary>Draws the banner artwork anchored at the top-left (0,0), covering the full banner. Returns false if not ready.</summary>
    private bool TryDrawBannerImage(Draw2D renderer, Tex2D? image)
    {
        if (image == null)
            return false;

        image.EnsureGpuUpload();
        if (image.Width <= 0 || image.Height <= 0)
            return false;

        // Aspect-fill so both dimensions are covered, anchored at (0,0) so the art
        // starts at the top-left and reaches the bottom of the banner.
        float scale = MathF.Max(BannerWidth / image.Width, WindowHeight / image.Height);
        float drawW = image.Width * scale;
        float drawH = image.Height * scale;

        renderer.PushScissor(Vector2.Zero, new Vector2(BannerWidth, WindowHeight));
        renderer.DrawRect(Vector2.Zero, new Vector2(drawW, drawH), Vector4.One, image);
        renderer.PopScissor();
        return true;
    }

    private void DrawHeader(Draw2D renderer, Font? font)
    {
        if (font == null)
            return;

        font.DrawString(
            renderer,
            HeaderTitle,
            new Vector2(ContentX, 68f),
            1.15f,
            new Vector4(0.95f, 0.97f, 0.99f, 1f));

        if (!string.IsNullOrEmpty(HeaderSubtitle))
        {
            font.DrawString(
                renderer,
                HeaderSubtitle,
                new Vector2(ContentX, 100f),
                0.78f,
                new Vector4(0.62f, 0.68f, 0.76f, 1f));
        }

        float lineY = 120f;
        renderer.DrawLine(
            new Vector2(ContentX, lineY),
            new Vector2(WindowWidth - Padding, lineY),
            new Vector4(1f, 1f, 1f, 0.06f),
            1f);
    }

    protected TextLabel AddLabel(string text, Vector2 position, Vector2 size, float scale, Vector4 color, bool wrap = false)
    {
        var label = new TextLabel
        {
            Text = text,
            Position = position,
            Size = size,
            TextScale = scale,
            TextColor = color,
            WordWrap = wrap
        };
        UI.AddControl(label);
        return label;
    }
}
