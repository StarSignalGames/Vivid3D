using System.Windows.Forms;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace AppInstaller.States;

/// <summary>Step 3 — install location, components and shortcut options.</summary>
public sealed class SChooseLocationState : InstallerState
{
    private TextInput? _pathInput;

    public SChooseLocationState(InstallerContext context) : base(context) { }

    protected override int StepIndex => 2;
    protected override string HeaderTitle => "Choose Install Location";
    protected override string HeaderSubtitle => "Select where to install and what to include.";

    protected override string PrimaryText => "Install";

    protected override void BuildBody()
    {
        float y = ContentTop;

        AddLabel(
            "Install location",
            new Vector2(ContentX, y),
            new Vector2(ContentWidth, 20f),
            0.78f,
            new Vector4(0.80f, 0.85f, 0.92f, 1f));
        y += 24f;

        _pathInput = new TextInput
        {
            Placeholder = "Choose a folder...",
            Text = Ctx.InstallPath,
            TextScale = 0.66f,
            ScrollToEndWhenUnfocused = true,
            Position = new Vector2(ContentX, y),
            Size = new Vector2(ContentWidth - 96f, 30f)
        };
        UI.AddControl(_pathInput);

        var browse = new IButton
        {
            Text = "Browse",
            Position = new Vector2(ContentX + ContentWidth - 88f, y),
            Size = new Vector2(88f, 30f)
        };
        browse.OnClick = BrowseForFolder;
        UI.AddControl(browse);
        y += 48f;

        AddLabel(
            "Components",
            new Vector2(ContentX, y),
            new Vector2(ContentWidth, 20f),
            0.78f,
            new Vector4(0.80f, 0.85f, 0.92f, 1f));
        y += 26f;

        y = AddCheckbox("Virtual3D Editor", Ctx.InstallEditor, v => Ctx.InstallEditor = v, y);
        y = AddCheckbox("Virtual3D Manager", Ctx.InstallManager, v => Ctx.InstallManager = v, y);
        y = AddCheckbox("Sample Projects", Ctx.InstallSampleProjects, v => Ctx.InstallSampleProjects = v, y);
        y += 12f;

        AddLabel(
            "Shortcuts",
            new Vector2(ContentX, y),
            new Vector2(ContentWidth, 20f),
            0.78f,
            new Vector4(0.80f, 0.85f, 0.92f, 1f));
        y += 26f;

        y = AddCheckbox("Create desktop shortcut", Ctx.CreateDesktopShortcut, v => Ctx.CreateDesktopShortcut = v, y);
        AddCheckbox("Create Start Menu shortcut", Ctx.CreateStartMenuShortcut, v => Ctx.CreateStartMenuShortcut = v, y);
    }

    private float AddCheckbox(string text, bool initial, Action<bool> onChanged, float y)
    {
        var checkbox = new ICheckbox
        {
            Text = text,
            IsChecked = initial,
            TextScale = 0.66f,
            Position = new Vector2(ContentX, y),
            Size = new Vector2(ContentWidth, 24f)
        };
        checkbox.OnValueChanged = v => onChanged(v);
        UI.AddControl(checkbox);
        return y + 28f;
    }

    private void BrowseForFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select Virtual3D install folder",
            UseDescriptionForTitle = true,
            SelectedPath = _pathInput?.Text ?? Ctx.InstallPath
        };

        if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            Ctx.InstallPath = dialog.SelectedPath;
            if (_pathInput != null)
                _pathInput.Text = dialog.SelectedPath;
        }
    }

    protected override void OnPrimary()
    {
        if (_pathInput != null)
            Ctx.InstallPath = _pathInput.Text.Trim();

        if (string.IsNullOrWhiteSpace(Ctx.InstallPath))
        {
            IMessageBox.Show(UI, "Virtual3D Installer", "Please choose an install location.");
            return;
        }

        base.OnPrimary();
    }

    protected override InstallerState? CreateNextState() => new SInstallingState(Ctx);
}
