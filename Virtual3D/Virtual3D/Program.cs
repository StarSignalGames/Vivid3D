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
            RuntimeGc.EnableSustainedLowLatency();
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
                    ApplyStartupProjectPath(docsCapture.ProjectPath, "DocsCapture");
                }
            }

            // Always honor a positional project folder from Manager / shortcuts.
            // Do not gate on CurrentProjectPath — it has a non-empty YProject default,
            // so "only if empty" never applied CLI paths.
            if (!EditorGlobals.ProjectPathFromCommandLine)
            {
                foreach (string a in args)
                {
                    if (a.StartsWith("--", StringComparison.Ordinal)) continue;
                    try
                    {
                        string path = Path.GetFullPath(a);
                        if (Directory.Exists(path))
                        {
                            ApplyStartupProjectPath(path, "Program");
                            break;
                        }

                        Console.WriteLine($"[Program] Ignoring non-directory arg: {path}");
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
            EngineDiagnostics.SetConsoleProfiling(false);
            EngineDiagnostics.SetFileLogs(false);

            // Relative assets like game/particle.png resolve against process CWD.
            try { Directory.SetCurrentDirectory(exeDir); }
            catch { /* ignore */ }

            using (var window = Virtual3DEditorWindow.Create())
            {
                window.Run();
            }
        }

        private static void ApplyStartupProjectPath(string path, string source)
        {
            string full = Path.GetFullPath(path);
            ProjectInfo.CurrentProjectPath = full;
            EditorGlobals.ProjectPathFromCommandLine = true;
            Console.WriteLine($"[{source}] Project path: {full}");
        }
    }
}
