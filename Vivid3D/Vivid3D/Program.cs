using Vivid3D.Core;
using VirtualEditor.Utils;
using VirtualEditor.Docs;
using VirtualEditor.Mcp;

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
                Vivid3D.IO.ContentSystem.CheckAndBuildEngineContent(exeDir);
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

            // AI bridge: always on (opt out with --no-mcp). Vivid3D.exe <project> [--mcp-port=8765] [--mcp-token=...]
            McpServer? mcp = null;
            var mcpOptions = McpOptions.Parse(args);
            if (mcpOptions != null)
            {
                try { mcp = McpServer.Start(mcpOptions); }
                catch (Exception ex) { Console.WriteLine($"[Mcp] Failed to start: {ex.Message}"); }
            }

            try
            {
                using (var window = Virtual3DEditorWindow.Create())
                {
                    window.Run();
                }
            }
            finally
            {
                mcp?.Dispose();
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
