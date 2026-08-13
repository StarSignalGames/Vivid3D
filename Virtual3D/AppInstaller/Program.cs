using System.Diagnostics;
using Virtual3D.Core;

namespace AppInstaller;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var startup = Stopwatch.StartNew();
        Console.WriteLine("Booting Virtual3D Installer...");

        VirtualInstall.InitializeAsInstaller();
        ProjectInfo.Mode = EngineMode.Editor;
        ProjectInfo.UseShippedEnginePack = true;

        InstallerResources.InitEngineVfs();
        Console.WriteLine($"[Installer] Engine pack ready ({startup.ElapsedMilliseconds} ms)");

        InstallerResources.InitUi();
        Console.WriteLine($"[Installer] UI resources ready ({startup.ElapsedMilliseconds} ms)");

        using var window = InstallerWindow.Create();
        Console.WriteLine($"[Installer] Window created ({startup.ElapsedMilliseconds} ms)");
        window.Run();
    }
}
