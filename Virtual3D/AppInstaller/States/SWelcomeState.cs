using OpenTK.Mathematics;

namespace AppInstaller.States;

/// <summary>Step 1 — greets the user and introduces the installer.</summary>
public sealed class SWelcomeState : InstallerState
{
    public SWelcomeState(InstallerContext context) : base(context) { }

    protected override int StepIndex => 0;
    protected override string HeaderTitle => $"Welcome to the {Ctx.ProductName} Setup Wizard";
    protected override string HeaderSubtitle => "This wizard will guide you through the installation.";

    protected override bool ShowBackButton => false;

    protected override void BuildBody()
    {
        AddLabel(
            $"This will install {Ctx.ProductName} {Ctx.Version} on your computer, including the " +
            "Editor, Manager, and runtime tools needed to build and run projects.",
            new Vector2(ContentX, ContentTop),
            new Vector2(ContentWidth, 90f),
            0.82f,
            new Vector4(0.78f, 0.83f, 0.90f, 1f),
            wrap: true);

        AddLabel(
            "It is recommended that you close all other applications before continuing.\n\n" +
            "Click Next to continue, or Cancel to exit Setup.",
            new Vector2(ContentX, ContentTop + 96f),
            new Vector2(ContentWidth, 120f),
            0.80f,
            new Vector4(0.66f, 0.72f, 0.80f, 1f),
            wrap: true);
    }

    protected override InstallerState? CreateNextState() => new SLicenseState(Ctx);
}
