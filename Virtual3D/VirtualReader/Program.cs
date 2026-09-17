using System;
using System.IO;
using Virtual3D.Core;
using Virtual3D.Documents;

namespace VirtualReader
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Booting VirtualReader...");
            ProjectInfo.Mode = EngineMode.Editor;
            VirtualInstall.Initialize();

            StartupOptions.DocumentPath = TryParseDocumentPath(args);
            if (!string.IsNullOrWhiteSpace(StartupOptions.DocumentPath))
                Console.WriteLine($"[Program] Opening document: {StartupOptions.DocumentPath}");

            // So Explorer double-click works for this user (HKCU; no elevation).
            if (OperatingSystem.IsWindows())
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                    exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VirtualReader.exe");
                MxFileAssociation.EnsureRegistered(exe);
            }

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

        private static string? TryParseDocumentPath(string[] args)
        {
            if (args == null || args.Length == 0)
                return null;

            foreach (string raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                if (raw.StartsWith("--", StringComparison.Ordinal))
                    continue;

                try
                {
                    string path = Path.GetFullPath(raw.Trim().Trim('"'));
                    if (!File.Exists(path))
                    {
                        Console.WriteLine($"[Program] Ignoring missing path arg: {path}");
                        continue;
                    }

                    if (!path.EndsWith(MX.FileExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"[Program] Ignoring non-{MX.FileExtension} arg: {path}");
                        continue;
                    }

                    return path;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Program] Failed to parse document path '{raw}': {ex.Message}");
                }
            }

            return null;
        }
    }
}
