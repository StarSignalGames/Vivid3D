using System.Diagnostics;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace AppInstaller.States;

/// <summary>Step 5 — installation complete / finish.</summary>
public sealed class SCompleteState : InstallerState
{
    public SCompleteState(InstallerContext context) : base(context) { }

    protected override int StepIndex => 4;
    protected override string HeaderTitle => $"{Ctx.ProductName} Installed";
    protected override string HeaderSubtitle => "Setup has finished installing Virtual3D.";

    protected override bool ShowBackButton => false;
    protected override bool ShowCancelButton => false;
    protected override string PrimaryText => "Finish";

    protected override void BuildBody()
    {
        AddLabel(
            $"{Ctx.ProductName} {Ctx.Version} has been installed on your computer.\n\n" +
            $"Location:\n{Ctx.InstallPath}",
            new Vector2(ContentX, ContentTop),
            new Vector2(ContentWidth, 120f),
            0.80f,
            new Vector4(0.76f, 0.82f, 0.90f, 1f),
            wrap: true);

        var launch = new ICheckbox
        {
            Text = "Launch Virtual3D now",
            IsChecked = Ctx.LaunchAfterInstall,
            Position = new Vector2(ContentX, ContentBottom - 24f),
            Size = new Vector2(ContentWidth, 24f)
        };
        launch.OnValueChanged = v => Ctx.LaunchAfterInstall = v;
        UI.AddControl(launch);
    }

    protected override void OnPrimary()
    {
        if (Ctx.LaunchAfterInstall)
            LaunchManager();

        Window.Close();
    }

    private void LaunchManager()
    {
        string managerExe = ShortcutInstaller.GetManagerExePath(Ctx.InstallPath);
        if (!File.Exists(managerExe))
        {
            Console.WriteLine($"[Installer] Cannot launch — manager exe not found at '{managerExe}'.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = managerExe,
                WorkingDirectory = Path.GetDirectoryName(managerExe)!,
                UseShellExecute = true
            });
            Console.WriteLine($"[Installer] Launched Virtual3D Manager: {managerExe}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Installer] Failed to launch Virtual3D Manager: {ex.Message}");
        }
    }
}
