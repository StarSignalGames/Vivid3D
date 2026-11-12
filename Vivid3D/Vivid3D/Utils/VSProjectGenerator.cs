using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VirtualEditor.Utils
{
    public static class VSProjectGenerator
    {
        private enum ScriptBucket
        {
            State,
            Component,
            Node,
            Material,
            Interaction,
            EditorWindow
        }

        /// <summary>
        /// Replaces legacy engine namespace/type names in project scripts and serialized assets.
        /// </summary>
        public static int FixProjectScripts(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return 0;

            int fixedCount = 0;
            string[] patterns = ["*.cs", "*.json", "*.ui", "*.blendspace.json"];

            foreach (string pattern in patterns)
            {
                foreach (string file in Directory.GetFiles(projectPath, pattern, SearchOption.AllDirectories))
                {
                    if (ShouldSkipFile(file))
                        continue;

                    string text = File.ReadAllText(file);
                    if (!text.Contains("LightFolds", StringComparison.Ordinal))
                        continue;

                    string updated = text
                        .Replace("Vivid3D.", "Vivid3D.", StringComparison.Ordinal)
                        .Replace("using Vivid3D", "using Vivid3D", StringComparison.Ordinal);

                    if (!string.Equals(text, updated, StringComparison.Ordinal))
                    {
                        File.WriteAllText(file, updated, Encoding.UTF8);
                        fixedCount++;
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VSProjectGenerator] Fixed legacy references in {Path.GetRelativePath(projectPath, file)}");
                    }
                }
            }

            return fixedCount;
        }

        public static void Generate(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return;

            try
            {
                string projectName = GetProjectName(projectPath);
                var gameScripts = new Dictionary<ScriptBucket, List<string>>
                {
                    [ScriptBucket.State] = new List<string>(),
                    [ScriptBucket.Component] = new List<string>(),
                    [ScriptBucket.Node] = new List<string>(),
                    [ScriptBucket.Material] = new List<string>(),
                    [ScriptBucket.Interaction] = new List<string>(),
                };
                var editorWindows = new List<string>();

                foreach (string file in Directory.GetFiles(projectPath, "*.cs", SearchOption.AllDirectories))
                {
                    if (ShouldSkipFile(file))
                        continue;

                    string relativePath = Path.GetRelativePath(projectPath, file);
                    string content = File.ReadAllText(file);
                    ScriptBucket? bucket = ClassifyScript(relativePath, content);
                    if (bucket == null)
                        continue;

                    if (bucket.Value == ScriptBucket.EditorWindow)
                        editorWindows.Add(relativePath);
                    else
                        gameScripts[bucket.Value].Add(relativePath);
                }

                string gameCsprojName = $"{projectName}.Game.csproj";
                string editorCsprojName = $"{projectName}.Editor.csproj";
                string gameCsprojPath = Path.Combine(projectPath, gameCsprojName);
                string editorCsprojPath = Path.Combine(projectPath, editorCsprojName);

                File.WriteAllText(gameCsprojPath, BuildGameCsproj(gameScripts), Encoding.UTF8);
                File.WriteAllText(editorCsprojPath, BuildEditorCsproj(editorWindows, gameCsprojName), Encoding.UTF8);

                // Remove legacy single-project csproj so VS / dotnet don't pick the ambiguous dual-ref project.
                string legacyCsproj = Path.Combine(projectPath, $"{projectName}.csproj");
                if (File.Exists(legacyCsproj))
                {
                    try { File.Delete(legacyCsproj); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[VSProjectGenerator] Could not delete legacy {projectName}.csproj: {ex.Message}");
                    }
                }

                string gameGuid = StableGuid($"{projectName}.Game");
                string editorGuid = StableGuid($"{projectName}.Editor");

                var slnSb = new StringBuilder();
                slnSb.AppendLine("Microsoft Visual Studio Solution File, Format Version 12.00");
                slnSb.AppendLine("# Visual Studio Version 17");
                slnSb.AppendLine("VisualStudioVersion = 17.0.31903.59");
                slnSb.AppendLine("MinimumVisualStudioVersion = 10.0.40219.1");
                slnSb.AppendLine($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{projectName}.Game\", \"{gameCsprojName}\", \"{gameGuid}\"");
                slnSb.AppendLine("EndProject");
                slnSb.AppendLine($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{projectName}.Editor\", \"{editorCsprojName}\", \"{editorGuid}\"");
                slnSb.AppendLine("EndProject");
                slnSb.AppendLine("Global");
                slnSb.AppendLine("\tGlobalSection(SolutionConfigurationPlatforms) = preSolution");
                slnSb.AppendLine("\t\tDebug|Any CPU = Debug|Any CPU");
                slnSb.AppendLine("\t\tRelease|Any CPU = Release|Any CPU");
                slnSb.AppendLine("\tEndGlobalSection");
                slnSb.AppendLine("\tGlobalSection(ProjectConfigurationPlatforms) = postSolution");
                AppendSlnProjectConfigs(slnSb, gameGuid);
                AppendSlnProjectConfigs(slnSb, editorGuid);
                slnSb.AppendLine("\tEndGlobalSection");
                slnSb.AppendLine("EndGlobal");

                string slnPath = Path.Combine(projectPath, $"{projectName}.sln");
                File.WriteAllText(slnPath, slnSb.ToString(), Encoding.UTF8);

                int gameCount =
                    gameScripts[ScriptBucket.State].Count +
                    gameScripts[ScriptBucket.Component].Count +
                    gameScripts[ScriptBucket.Node].Count +
                    gameScripts[ScriptBucket.Material].Count +
                    gameScripts[ScriptBucket.Interaction].Count;

                global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                    $"[VSProjectGenerator] Generated {projectName}.sln with {projectName}.Game ({gameCount} scripts) and {projectName}.Editor ({editorWindows.Count} editor windows)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VSProjectGenerator] Error generating solution/project: {ex.Message}");
            }
        }

        public static bool Build(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return false;

            string projectName = GetProjectName(projectPath);
            string slnPath = Path.Combine(projectPath, $"{projectName}.sln");
            string buildTarget = File.Exists(slnPath)
                ? slnPath
                : Path.Combine(projectPath, $"{projectName}.Game.csproj");

            if (!File.Exists(buildTarget))
            {
                Console.WriteLine($"[VSProjectGenerator] Build skipped, missing solution/project: {buildTarget}");
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"build \"{buildTarget}\" -c Debug --nologo",
                    WorkingDirectory = projectPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    Console.WriteLine("[VSProjectGenerator] Failed to start dotnet build.");
                    return false;
                }

                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (!string.IsNullOrWhiteSpace(stdout))
                    Console.WriteLine(stdout.TrimEnd());
                if (!string.IsNullOrWhiteSpace(stderr))
                    Console.WriteLine(stderr.TrimEnd());

                if (process.ExitCode == 0)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[VSProjectGenerator] Build succeeded for {projectName}");
                    return true;
                }

                Console.WriteLine($"[VSProjectGenerator] Build failed for {projectName} (exit code {process.ExitCode})");
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VSProjectGenerator] Build error: {ex.Message}");
                return false;
            }
        }

        public static void RebuildProject(string projectPath)
        {
            FixProjectScripts(projectPath);
            Generate(projectPath);
            Build(projectPath);
        }

        private static string BuildGameCsproj(Dictionary<ScriptBucket, List<string>> scripts)
        {
            var sb = new StringBuilder();
            AppendCsprojHeader(sb);
            sb.AppendLine("  <ItemGroup>");
            AppendDllReferences(sb, CollectGameReferenceDlls());
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine();
            sb.AppendLine("  <ItemGroup>");
            AppendCompileLinks(sb, scripts[ScriptBucket.State], "States");
            AppendCompileLinks(sb, scripts[ScriptBucket.Component], "Components");
            AppendCompileLinks(sb, scripts[ScriptBucket.Node], "Nodes");
            AppendCompileLinks(sb, scripts[ScriptBucket.Material], "Materials");
            AppendCompileLinks(sb, scripts[ScriptBucket.Interaction], "Interactions");
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine("</Project>");
            return sb.ToString();
        }

        private static string BuildEditorCsproj(List<string> editorWindows, string gameCsprojName)
        {
            var sb = new StringBuilder();
            AppendCsprojHeader(sb);
            sb.AppendLine("  <ItemGroup>");
            AppendDllReferences(sb, CollectEditorReferenceDlls());
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine();
            sb.AppendLine("  <ItemGroup>");
            sb.AppendLine($"    <ProjectReference Include=\"{XmlEscape(gameCsprojName)}\" />");
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine();
            sb.AppendLine("  <ItemGroup>");
            AppendCompileLinks(sb, editorWindows, "EditorWindows");
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine("</Project>");
            return sb.ToString();
        }

        private static void AppendCsprojHeader(StringBuilder sb)
        {
            sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
            sb.AppendLine("  <PropertyGroup>");
            sb.AppendLine("    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>");
            sb.AppendLine("    <ImplicitUsings>enable</ImplicitUsings>");
            sb.AppendLine("    <Nullable>enable</Nullable>");
            sb.AppendLine("    <OutputType>Library</OutputType>");
            sb.AppendLine("    <EnableDefaultItems>false</EnableDefaultItems>");
            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine();
        }

        private static void AppendDllReferences(StringBuilder sb, List<string> dlls)
        {
            foreach (string dllPath in dlls)
            {
                string name = Path.GetFileNameWithoutExtension(dllPath);
                string hintPath = XmlEscape(dllPath);
                sb.AppendLine($"    <Reference Include=\"{name}\">");
                sb.AppendLine($"      <HintPath>{hintPath}</HintPath>");
                sb.AppendLine("      <Private>False</Private>");
                sb.AppendLine("    </Reference>");
            }
        }

        private static void AppendSlnProjectConfigs(StringBuilder slnSb, string projectGuid)
        {
            slnSb.AppendLine($"\t\t{projectGuid}.Debug|Any CPU.ActiveCfg = Debug|Any CPU");
            slnSb.AppendLine($"\t\t{projectGuid}.Debug|Any CPU.Build.0 = Debug|Any CPU");
            slnSb.AppendLine($"\t\t{projectGuid}.Release|Any CPU.ActiveCfg = Release|Any CPU");
            slnSb.AppendLine($"\t\t{projectGuid}.Release|Any CPU.Build.0 = Release|Any CPU");
        }

        private static string GetProjectName(string projectPath) =>
            Path.GetFileName(projectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            is { Length: > 0 } name
                ? name
                : "GameProject";

        private static bool ShouldSkipFile(string fullPath)
        {
            string lower = fullPath.ToLowerInvariant();
            return lower.Contains("\\bin\\") || lower.Contains("/bin/") ||
                   lower.Contains("\\obj\\") || lower.Contains("/obj/") ||
                   lower.Contains("\\.git\\") || lower.Contains("/.git/") ||
                   lower.Contains("\\temp\\") || lower.Contains("/temp/");
        }

        private static ScriptBucket? ClassifyScript(string relativePath, string content)
        {
            string norm = relativePath.Replace('\\', '/');

            // Editor plugins must win over folder-based Node classification (e.g. classes/).
            if (content.Contains(": IEditorWindow", StringComparison.Ordinal) ||
                content.Contains(":IEditorWindow", StringComparison.Ordinal) ||
                norm.StartsWith("Editor/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/Editor/", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("EditorWindows/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/EditorWindows/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.EditorWindow;
            }

            if (content.Contains(": UserMaterial", StringComparison.Ordinal) ||
                content.Contains(":UserMaterial", StringComparison.Ordinal) ||
                norm.Contains("/Materials/", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("Materials/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.Material;
            }

            if (content.Contains(": State", StringComparison.Ordinal) ||
                content.Contains(":State", StringComparison.Ordinal) ||
                content.Contains(": GameState", StringComparison.Ordinal) ||
                content.Contains(":GameState", StringComparison.Ordinal) ||
                norm.StartsWith("States/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/States/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.State;
            }

            if (content.Contains(": GameComponent", StringComparison.Ordinal) ||
                content.Contains(":GameComponent", StringComparison.Ordinal) ||
                content.Contains(": NodeComponent", StringComparison.Ordinal) ||
                content.Contains(":NodeComponent", StringComparison.Ordinal))
            {
                return ScriptBucket.Component;
            }

            if (content.Contains(": NodeInteraction", StringComparison.Ordinal) ||
                content.Contains(":NodeInteraction", StringComparison.Ordinal) ||
                norm.StartsWith("Interactions/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/Interactions/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.Interaction;
            }

            if (content.Contains(": CustomEvent", StringComparison.Ordinal) ||
                content.Contains(":CustomEvent", StringComparison.Ordinal) ||
                norm.StartsWith("Events/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/Events/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.Node;
            }

            if (content.Contains(": HudBase", StringComparison.Ordinal) ||
                content.Contains(":HudBase", StringComparison.Ordinal) ||
                content.Contains(": GameGlobal", StringComparison.Ordinal) ||
                content.Contains(":GameGlobal", StringComparison.Ordinal) ||
                norm.StartsWith("Hud/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/Hud/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.Node;
            }

            if (content.Contains(": GameNode", StringComparison.Ordinal) ||
                content.Contains(":GameNode", StringComparison.Ordinal) ||
                content.Contains(": GraphNode", StringComparison.Ordinal) ||
                content.Contains(":GraphNode", StringComparison.Ordinal) ||
                content.Contains(": GameScriptObject", StringComparison.Ordinal) ||
                content.Contains(":GameScriptObject", StringComparison.Ordinal) ||
                norm.StartsWith("classes/", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains("/classes/", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptBucket.Node;
            }

            return null;
        }

        private static void AppendCompileLinks(StringBuilder sb, List<string> files, string linkFolder)
        {
            foreach (string file in files)
            {
                string filename = Path.GetFileName(file);
                string include = XmlEscape(file);
                sb.AppendLine($"    <Compile Include=\"{include}\" Link=\"{linkFolder}\\{filename}\" />");
            }
        }

        /// <summary>
        /// Game project: engine assembly (VividEngine.dll) + dependencies.
        /// Never reference VirtualEngine.dll / Virtual3D.dll alongside VividEngine.dll (same types → CS0433).
        /// Never reference Vivid3D / VirtualEditor / YEditor (editor-only).
        /// </summary>
        private static List<string> CollectGameReferenceDlls()
        {
            return CollectReferenceDlls(includeEditorAssemblies: false);
        }

        /// <summary>
        /// Editor project: engine + Vivid3D editor assembly (tooling types).
        /// </summary>
        private static List<string> CollectEditorReferenceDlls()
        {
            return CollectReferenceDlls(includeEditorAssemblies: true);
        }

        private static List<string> CollectReferenceDlls(bool includeEditorAssemblies)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var refs = new List<string>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string path)
            {
                if (!File.Exists(path) || !seenPaths.Add(path))
                    return;

                string name = Path.GetFileNameWithoutExtension(path);
                if (!seenNames.Add(name))
                    return;

                refs.Add(path);
            }

            // Prefer the engine assembly name VividEngine.dll (VividEngine.csproj AssemblyName).
            // Skip legacy VirtualEngine.dll / Virtual3D.dll — duplicates of the same types.
            TryAdd(Path.Combine(baseDir, "VividEngine.dll"));

            if (includeEditorAssemblies)
            {
                TryAdd(Path.Combine(baseDir, "Vivid3D.dll"));
                TryAdd(Path.Combine(baseDir, "VirtualEditor.dll"));
                TryAdd(Path.Combine(baseDir, "YEditor.dll"));
            }

            if (Directory.Exists(baseDir))
            {
                foreach (string file in Directory.GetFiles(baseDir, "*.dll"))
                {
                    string filename = Path.GetFileName(file);
                    if (IsExcludedDependency(filename, includeEditorAssemblies))
                        continue;

                    TryAdd(file);
                }
            }

            refs.Sort((a, b) =>
            {
                string nameA = Path.GetFileName(a);
                string nameB = Path.GetFileName(b);
                if (nameA.Equals("VividEngine.dll", StringComparison.OrdinalIgnoreCase))
                    return -1;
                if (nameB.Equals("VividEngine.dll", StringComparison.OrdinalIgnoreCase))
                    return 1;
                if (nameA.Equals("Vivid3D.dll", StringComparison.OrdinalIgnoreCase))
                    return -1;
                if (nameB.Equals("Vivid3D.dll", StringComparison.OrdinalIgnoreCase))
                    return 1;
                return string.Compare(nameA, nameB, StringComparison.OrdinalIgnoreCase);
            });

            return refs;
        }

        private static bool IsExcludedDependency(string filename, bool includeEditorAssemblies)
        {
            if (filename.Equals("VirtualEngine.dll", StringComparison.OrdinalIgnoreCase) ||
                filename.Equals("Virtual3D.dll", StringComparison.OrdinalIgnoreCase))
                return true;

            if (filename.Equals("Vivid3D.dll", StringComparison.OrdinalIgnoreCase) ||
                filename.Equals("VirtualEditor.dll", StringComparison.OrdinalIgnoreCase) ||
                filename.Equals("YEditor.dll", StringComparison.OrdinalIgnoreCase))
                return !includeEditorAssemblies;

            if (filename.Equals("VirtualRust.dll", StringComparison.OrdinalIgnoreCase))
                return true;
            if (filename.Contains("Native", StringComparison.OrdinalIgnoreCase))
                return true;
            if (filename.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static string StableGuid(string seed)
        {
            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes("Vivid3D.VSProject." + seed));
            var guid = new Guid(hash);
            return guid.ToString("B").ToUpperInvariant();
        }

        private static string XmlEscape(string value) =>
            value.Replace("&", "&amp;", StringComparison.Ordinal)
                 .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
