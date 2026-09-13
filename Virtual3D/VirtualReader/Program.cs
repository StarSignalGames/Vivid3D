using System;
using Virtual3D.Core;

namespace VirtualReader
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Booting VirtualReader...");
            ProjectInfo.Mode = EngineMode.Editor;

            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            try
            {
                Virtual3D.IO.ContentSystem.CheckAndBuildEngineContent(exeDir);
                ResourceManager.InitEngineVFS(exeDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Program] Failed to check/build engine VFS: {ex.Message}");
            }

            using var window = ReaderWindow.Create();
            window.Run();
        }
    }
}
