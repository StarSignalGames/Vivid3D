using System;
using Virtual3D.Core;

namespace Virtual3D.Manager
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Booting Virtual3D Manager...");
            VirtualInstall.Initialize();
            ProjectInfo.Mode = EngineMode.Editor;
            
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            try
            {
                Virtual3D.IO.ContentSystem.CheckAndBuildEngineContent(exeDir);
                Virtual3D.Core.ResourceManager.InitEngineVFS(exeDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Program] Failed to check/build engine VFS: {ex.Message}");
            }
            
            using (var window = ManagerWindow.Create())
            {
                window.Run();
            }
        }
    }
}
