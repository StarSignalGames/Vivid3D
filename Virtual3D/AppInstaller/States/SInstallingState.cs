using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.UI;

namespace AppInstaller.States;

/// <summary>
/// Step 4 — runs the install on a background thread and animates the progress bar.
/// </summary>
public sealed class SInstallingState : InstallerState
{
    private IProgressBar? _progressBar;
    private TextLabel? _captionLabel;
    private InstallRunner? _runner;
    private bool _errorShown;

    public SInstallingState(InstallerContext context) : base(context) { }

    protected override int StepIndex => 3;
    protected override string HeaderTitle => "Installing";
    protected override string HeaderSubtitle => "Please wait while Virtual3D is installed.";

    // No Back / Cancel while installing; Next unlocks once the install completes.
    protected override bool ShowBackButton => false;
    protected override bool ShowCancelButton => false;
    protected override string PrimaryText => "Next";
    protected override bool PrimaryEnabled => _runner?.IsCompleted ?? false;

    protected override void BuildBody()
    {
        AddLabel(
            $"Installing to:\n{Ctx.InstallPath}",
            new Vector2(ContentX, ContentTop),
            new Vector2(ContentWidth, 60f),
            0.78f,
            new Vector4(0.72f, 0.78f, 0.86f, 1f),
            wrap: true);

        // Caption can wrap to a second line for long file paths; give it two lines of
        // height and keep it above the progress bar so wrapped text never overlaps it.
        _captionLabel = new TextLabel
        {
            Text = "Preparing installation...",
            Position = new Vector2(ContentX, ContentTop + 78f),
            Size = new Vector2(ContentWidth, 40f),
            TextScale = 0.74f,
            WordWrap = true,
            TextColor = new Vector4(0.66f, 0.72f, 0.80f, 1f)
        };
        UI.AddControl(_captionLabel);

        _progressBar = new IProgressBar
        {
            Progress = 0f,
            Position = new Vector2(ContentX, ContentTop + 124f),
            Size = new Vector2(ContentWidth, 22f)
        };
        UI.AddControl(_progressBar);
    }

    public override void InitState()
    {
        base.InitState();

        // Kick off the install on a background thread; the UI thread polls progress.
        _runner = new InstallRunner(Ctx);
        _runner.Start();
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);

        if (_runner == null)
            return;

        var (progress, caption) = _runner.Snapshot();
        Ctx.Progress = progress;
        Ctx.ProgressCaption = caption;

        if (_progressBar != null)
            _progressBar.Progress = progress;
        if (_captionLabel != null)
            _captionLabel.Text = caption;

        if (_runner.IsFailed && !_errorShown)
        {
            _errorShown = true;
            IMessageBox.Show(UI, "Installation Failed", _runner.Error ?? "An unknown error occurred.");
        }
    }

    protected override InstallerState? CreateNextState() => new SCompleteState(Ctx);
}
