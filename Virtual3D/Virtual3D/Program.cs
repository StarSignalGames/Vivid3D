using Virtual3D.Core;
using VirtualEditor.Utils;
using VirtualEditor.Docs;

namespace VirtualEditor
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine($"Booting {ProductInfo.Title}...");
            VirtualInstall.Initialize();
            ProjectInfo.Mode = EngineMode.Editor;
            PropertyRangeOverrideStore.Load();

            var docsCapture = DocsCaptureOptions.Parse(args);
            if (docsCapture != null)
            {
                DocsCaptureSession.Configure(docsCapture);
                Console.WriteLine($"[DocsCapture] Enabled tool={docsCapture.ToolId} out={docsCapture.OutDir}");
                if (!string.IsNullOrWhiteSpace(docsCapture.ProjectPath))
                {
                    ProjectInfo.CurrentProjectPath = docsCapture.ProjectPath;
                    Console.WriteLine($"[DocsCapture] Project: {docsCapture.ProjectPath}");
                }
            }

            if (string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
            {
                foreach (string a in args)
                {
                    if (a.StartsWith("--", StringComparison.Ordinal)) continue;
                    try
                    {
                        string path = Path.GetFullPath(a);
                        if (Directory.Exists(path))
                        {
                            ProjectInfo.CurrentProjectPath = path;
                            Console.WriteLine($"[Program] Project path: {path}");
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Program] Failed to parse project path: {ex.Message}");
                    }
                }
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

            Profiler.ConfigureLogFiles(
                directoryOverride: null,
                latestFileName: "editor_baseline_latest.log",
                historyFileName: "editor_baseline.log");
            // TEMP DIAGNOSTIC: mirrors the 1Hz profiler baseline into the Console Output panel
            // so we can see exactly where frame time goes when Scene Graph / Content Browser /
            // a loaded scene locks FPS to ~60. Revert to false once the cap is found.
            EngineDiagnostics.SetConsoleProfiling(true);
            EngineDiagnostics.SetFileLogs(false);

            // Relative assets like game/particle.png resolve against process CWD.
            try { Directory.SetCurrentDirectory(exeDir); }
            catch { /* ignore */ }

            using (var window = Virtual3DEditorWindow.Create())
            {
                window.Run();
            }
        }
    }
}
