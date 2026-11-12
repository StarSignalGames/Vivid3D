using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Vivid3D.States;

namespace GamePlayer
{
    /// <summary>Roslyn compile helpers shared by GamePlayer boot.</summary>
    internal static class GamePlayerBootstrap
    {
        private static readonly HashSet<string> LegacyEngineAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "VirtualEngine",
            "Virtual3D",
            "LightFolds"
        };

        public static Assembly? CompileFiles(List<string> files, out string errors)
        {
            errors = "";
            try
            {
                var syntaxTrees = files.Select(file =>
                {
                    string? scriptSource = Vivid3D.Core.ResourceManager.LoadVFileText(file);
                    if (scriptSource == null)
                    {
                        var fullPath = Vivid3D.Core.ResourceManager.GetPath(file);
                        scriptSource = File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
                    }
                    return Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(scriptSource, path: file);
                }).ToArray();

                string assemblyName = $"GameStandalone_{Guid.NewGuid()}";

                var references = new List<Microsoft.CodeAnalysis.MetadataReference>();
                var loadedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                string binDir = AppDomain.CurrentDomain.BaseDirectory;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (assembly.IsDynamic || string.IsNullOrWhiteSpace(assembly.Location))
                            continue;
                        if (ShouldSkipRoslynReference(assembly.Location, binDir))
                            continue;
                        references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(assembly.Location));
                        loadedPaths.Add(assembly.Location);
                    }
                    catch { }
                }

                if (Directory.Exists(binDir))
                {
                    foreach (string dllFile in Directory.GetFiles(binDir, "*.dll"))
                    {
                        try
                        {
                            if (!loadedPaths.Contains(dllFile) && !ShouldSkipRoslynReference(dllFile, binDir))
                            {
                                AssemblyName.GetAssemblyName(dllFile);
                                references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(dllFile));
                                loadedPaths.Add(dllFile);
                            }
                        }
                        catch (BadImageFormatException) { }
                        catch (Exception) { }
                    }
                }

                string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "";
                if (!string.IsNullOrEmpty(runtimeDir) && Directory.Exists(runtimeDir))
                {
                    foreach (string dllFile in Directory.GetFiles(runtimeDir, "*.dll"))
                    {
                        try
                        {
                            if (!loadedPaths.Contains(dllFile))
                            {
                                AssemblyName.GetAssemblyName(dllFile);
                                references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(dllFile));
                                loadedPaths.Add(dllFile);
                            }
                        }
                        catch (BadImageFormatException) { }
                        catch (Exception) { }
                    }
                }

                var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                    assemblyName,
                    syntaxTrees: syntaxTrees,
                    references: references,
                    options: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                        Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

                using (var ms = new MemoryStream())
                {
                    var result = compilation.Emit(ms);
                    if (!result.Success)
                    {
                        var diagErrors = result.Diagnostics.Where(d =>
                            d.IsWarningAsError || d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
                        var sb = new System.Text.StringBuilder();
                        Console.WriteLine("[GamePlayer] Roslyn compile error:");
                        foreach (var diag in diagErrors)
                        {
                            string line = $"{diag.Id}: {diag.GetMessage()} ({diag.Location})";
                            Console.WriteLine($"  {line}");
                            sb.AppendLine(line);
                        }
                        errors = sb.ToString();
                        return null;
                    }

                    ms.Seek(0, SeekOrigin.Begin);
                    return Assembly.Load(ms.ToArray());
                }
            }
            catch (Exception ex)
            {
                errors = ex.ToString();
                Console.WriteLine($"[GamePlayer] Roslyn compilation exception: {ex.Message}");
                return null;
            }
        }

        public static Type? FindStateType(Assembly assembly, string className)
        {
            return assembly.GetTypes().FirstOrDefault(t =>
                (t.Name == className || t.FullName?.EndsWith("." + className) == true) &&
                typeof(State).IsAssignableFrom(t) &&
                !t.IsAbstract);
        }

        private static bool ShouldSkipRoslynReference(string assemblyPath, string binDir)
        {
            try
            {
                string? assemblyName = AssemblyName.GetAssemblyName(assemblyPath).Name;
                if (string.IsNullOrEmpty(assemblyName) || !LegacyEngineAssemblyNames.Contains(assemblyName))
                    return false;

                return File.Exists(Path.Combine(binDir, "VividEngine.dll"));
            }
            catch
            {
                return false;
            }
        }
    }
}
