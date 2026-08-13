using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
            Interaction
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
                        .Replace("Virtual3D.", "Virtual3D.", StringComparison.Ordinal)
                        .Replace("using Virtual3D", "using Virtual3D", StringComparison.Ordinal);

                    if (!string.Equals(text, updated, StringComparison.Ordinal))
                    {
                        File.WriteAllText(file, updated, Encoding.UTF8);
                        fixedCount++;
                        Console.WriteLine($"[VSProjectGenerator] Fixed legacy references in {Path.GetRelativePath(projectPath, file)}");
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
                var states = new List<string>();
                var components = new List<string>();
                var nodes = new List<string>();
                var materials = new List<string>();
                var interactions = new List<string>();

                foreach (string file in Directory.GetFiles(projectPath, "*.cs", SearchOption.AllDirectories))
                {
                    if (ShouldSkipFile(file))
                        continue;

                    string relativePath = Path.GetRelativePath(projectPath, file);
                    string content = File.ReadAllText(file);
                    ScriptBucket? bucket = ClassifyScript(relativePath, content);
                    if (bucket == null)
                        continue;

                    switch (bucket.Value)
                    {
                        case ScriptBucket.State: states.Add(relativePath); break;
                        case ScriptBucket.Component: components.Add(relativePath); break;
                        case ScriptBucket.Node: nodes.Add(relativePath); break;
                        case ScriptBucket.Material: materials.Add(relativePath); break;
                        case ScriptBucket.Interaction: interactions.Add(relativePath); break;
                    }
                }

                var csprojSb = new StringBuilder();
                csprojSb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
                csprojSb.AppendLine("  <PropertyGroup>");
                csprojSb.AppendLine("    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>");
                csprojSb.AppendLine("    <ImplicitUsings>enable</ImplicitUsings>");
                csprojSb.AppendLine("    <Nullable>enable</Nullable>");
                csprojSb.AppendLine("    <OutputType>Library</OutputType>");
                csprojSb.AppendLine("    <EnableDefaultItems>false</EnableDefaultItems>");
                csprojSb.AppendLine("  </PropertyGroup>");
                csprojSb.AppendLine();
                csprojSb.AppendLine("  <ItemGroup>");

                foreach (string dllPath in CollectReferenceDlls())
                {
                    string name = Path.GetFileNameWithoutExtension(dllPath);
                    string hintPath = XmlEscape(dllPath);
                    csprojSb.AppendLine($"    <Reference Include=\"{name}\">");
                    csprojSb.AppendLine($"      <HintPath>{hintPath}</HintPath>");
                    csprojSb.AppendLine("      <Private>False</Private>");
                    csprojSb.AppendLine("    </Reference>");
                }

                csprojSb.AppendLine("  </ItemGroup>");
                csprojSb.AppendLine();
                csprojSb.AppendLine("  <ItemGroup>");

                AppendCompileLinks(csprojSb, states, "States");
                AppendCompileLinks(csprojSb, components, "Components");
                AppendCompileLinks(csprojSb, nodes, "Nodes");
                AppendCompileLinks(csprojSb, materials, "Materials");
                AppendCompileLinks(csprojSb, interactions, "Interactions");

                csprojSb.AppendLine("  </ItemGroup>");
                csprojSb.AppendLine("</Project>");

                string csprojPath = Path.Combine(projectPath, $"{projectName}.csproj");
                File.WriteAllText(csprojPath, csprojSb.ToString(), Encoding.UTF8);

                string projectGuid = Guid.NewGuid().ToString("B").ToUpper();
                var slnSb = new StringBuilder();
                slnSb.AppendLine("Microsoft Visual Studio Solution File, Format Version 12.00");
                slnSb.AppendLine("# Visual Studio Version 17");
                slnSb.AppendLine("VisualStudioVersion = 17.0.31903.59");
                slnSb.AppendLine("MinimumVisualStudioVersion = 10.0.40219.1");
                slnSb.AppendLine($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{projectName}\", \"{projectName}.csproj\", \"{projectGuid}\"");
                slnSb.AppendLine("EndProject");
                slnSb.AppendLine("Global");
                slnSb.AppendLine("\tGlobalSection(SolutionConfigurationPlatforms) = preSolution");
                slnSb.AppendLine("\t\tDebug|Any CPU = Debug|Any CPU");
                slnSb.AppendLine("\t\tRelease|Any CPU = Release|Any CPU");
                slnSb.AppendLine("\tEndGlobalSection");
                slnSb.AppendLine("\tGlobalSection(ProjectConfigurationPlatforms) = postSolution");
                slnSb.AppendLine($"\t\t{projectGuid}.Debug|Any CPU.ActiveCfg = Debug|Any CPU");
                slnSb.AppendLine($"\t\t{projectGuid}.Debug|Any CPU.Build.0 = Debug|Any CPU");
                slnSb.AppendLine($"\t\t{projectGuid}.Release|Any CPU.ActiveCfg = Release|Any CPU");
                slnSb.AppendLine($"\t\t{projectGuid}.Release|Any CPU.Build.0 = Release|Any CPU");
                slnSb.AppendLine("\tEndGlobalSection");
                slnSb.AppendLine("EndGlobal");

                string slnPath = Path.Combine(projectPath, $"{projectName}.sln");
                File.WriteAllText(slnPath, slnSb.ToString(), Encoding.UTF8);

                Console.WriteLine($"[VSProjectGenerator] Generated {projectName}.sln / {projectName}.csproj ({states.Count} states, {components.Count} components, {nodes.Count} nodes, {materials.Count} materials)");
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
            string csprojPath = Path.Combine(projectPath, $"{projectName}.csproj");
            if (!File.Exists(csprojPath))
            {
                Console.WriteLine($"[VSProjectGenerator] Build skipped, missing csproj: {csprojPath}");
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"build \"{csprojPath}\" -c Debug --nologo",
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
                    Console.WriteLine($"[VSProjectGenerator] Build succeeded for {projectName}");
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

            if (content.Contains(": HudBase", StringComparison.Ordinal) ||
                content.Contains(":HudBase", StringComparison.Ordinal) ||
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

        private static List<string> CollectReferenceDlls()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var refs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string path)
            {
                if (!File.Exists(path) || !seen.Add(path))
                    return;
                refs.Add(path);
            }

            TryAdd(Path.Combine(baseDir, "Virtual3D.dll"));
            TryAdd(Path.Combine(baseDir, "VirtualEngine.dll"));

            if (Directory.Exists(baseDir))
            {
                foreach (string file in Directory.GetFiles(baseDir, "*.dll"))
                {
                    string filename = Path.GetFileName(file);
                    if (filename.Equals("VirtualEditor.dll", StringComparison.OrdinalIgnoreCase) ||
                        filename.Equals("YEditor.dll", StringComparison.OrdinalIgnoreCase) ||
                        filename.Equals("VirtualRust.dll", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (filename.Contains("Native", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (filename.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                        continue;

                    TryAdd(file);
                }
            }

            refs.Sort((a, b) =>
            {
                string nameA = Path.GetFileName(a);
                string nameB = Path.GetFileName(b);
                if (nameA.Equals("Virtual3D.dll", StringComparison.OrdinalIgnoreCase))
                    return -1;
                if (nameB.Equals("Virtual3D.dll", StringComparison.OrdinalIgnoreCase))
                    return 1;
                return string.Compare(nameA, nameB, StringComparison.OrdinalIgnoreCase);
            });

            return refs;
        }

        private static string XmlEscape(string value) =>
            value.Replace("&", "&amp;", StringComparison.Ordinal)
                 .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
