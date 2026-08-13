using OpenTK.Mathematics;
using Virtual3D.UI;

namespace AppInstaller.States;

/// <summary>Step 2 — license agreement with an accept toggle gating the Next button.</summary>
public sealed class SLicenseState : InstallerState
{
    private ICheckbox? _acceptCheckbox;

    public SLicenseState(InstallerContext context) : base(context) { }

    protected override int StepIndex => 1;
    protected override string HeaderTitle => "License Agreement";
    protected override string HeaderSubtitle => "Please review the terms before installing.";

    protected override bool PrimaryEnabled => _acceptCheckbox?.IsChecked ?? false;

    protected override void BuildBody()
    {
        float boxHeight = ContentBottom - ContentTop - 56f;

        // License text panel (static text block for the UI pass).
        AddLabel(
            $"{Ctx.ProductName} End User License Agreement\n\n" +
            "This software is provided \"as is\" without warranty of any kind. By installing " +
            "this software you agree to use it at your own risk.\n\n" +
            "You may not redistribute, sublicense, or sell copies of the engine runtime except " +
            "as permitted by the accompanying documentation.\n\n" +
            "All trademarks and assets remain the property of their respective owners.",
            new Vector2(ContentX, ContentTop),
            new Vector2(ContentWidth, boxHeight),
            0.74f,
            new Vector4(0.70f, 0.76f, 0.84f, 1f),
            wrap: true);

        _acceptCheckbox = new ICheckbox
        {
            Text = "I accept the terms of the license agreement",
            IsChecked = Ctx.LicenseAccepted,
            Size = new Vector2(ContentWidth, 24f),
            Position = new Vector2(ContentX, ContentBottom - 24f)
        };
        _acceptCheckbox.OnValueChanged = v => Ctx.LicenseAccepted = v;
        UI.AddControl(_acceptCheckbox);
    }

    protected override InstallerState? CreateNextState() => new SChooseLocationState(Ctx);
}
