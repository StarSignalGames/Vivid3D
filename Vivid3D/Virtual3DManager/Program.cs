using System;
using Vivid3D.Core;

namespace Vivid3D.Manager
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Booting Vivid3D Manager...");
            VirtualInstall.Initialize();
            ProjectInfo.Mode = EngineMode.Editor;
            
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            try
            {
                Vivid3D.IO.ContentSystem.CheckAndBuildEngineContent(exeDir);
                Vivid3D.Core.ResourceManager.InitEngineVFS(exeDir);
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
