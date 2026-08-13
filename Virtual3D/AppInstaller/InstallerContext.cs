using Virtual3D.Core;

namespace AppInstaller;

/// <summary>
/// Shared wizard data carried across every installer <see cref="States.InstallerState"/>.
/// A single instance is created by <see cref="InstallerWindow"/> and threaded through each step.
/// </summary>
public sealed class InstallerContext
{
    public string ProductName { get; } = "Virtual3D";
    public string Version { get; } = "1.0.0";

    public string InstallPath { get; set; } = DefaultInstallPath();

    public bool LicenseAccepted { get; set; }

    public bool CreateDesktopShortcut { get; set; } = true;
    public bool CreateStartMenuShortcut { get; set; } = true;
    public bool LaunchAfterInstall { get; set; } = true;

    public bool InstallEditor { get; set; } = true;
    public bool InstallManager { get; set; } = true;
    public bool InstallSampleProjects { get; set; } = true;

    public float Progress { get; set; }
    public string ProgressCaption { get; set; } = string.Empty;

    private static string DefaultInstallPath()
    {
        if (!string.IsNullOrEmpty(VirtualInstall.InstallPath))
            return VirtualInstall.InstallPath;

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(programFiles, "Virtual3D");
    }
}
