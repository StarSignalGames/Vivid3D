using System;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.Scripting;
using Virtual3D.UI;
using Virtual3D.Vulkan;
using VirtualEditor.Graphs;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Shared material-graph New/Load/Save/Compile/Export used by
    /// <see cref="SMaterialEditor"/> and dockable <see cref="IMaterialEditor"/>.
    /// </summary>
    public static class MaterialEditorOps
    {
        public const string PreviewMaterialClassName = "MaterialEditorPreview";

        public static string GetMaterialsDirectory()
        {
            if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                return Path.Combine(ProjectInfo.CurrentProjectPath, "Assets", "Materials");
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Materials");
        }

        public static EditorGraph CreateNewGraph(int type = 0)
        {
            var graph = new EditorGraph();
            MaterialNode output = type switch
            {
                0 => new MaterialOutputSimple { Position = new Vector2(400, 300) },
                1 => new MaterialOutputNode { Position = new Vector2(400, 300) },
                2 => new MaterialOutputPostProcess { Position = new Vector2(400, 300) },
                4 => new MaterialOutputRaytracerSimple { Position = new Vector2(400, 300) },
                _ => new MaterialOutputRaytracer { Position = new Vector2(400, 300) }
            };
            graph.AddNode(output);
            return graph;
        }

        public static string TypeName(int type) => type switch
        {
            0 => "Simple",
            1 => "Full PBR",
            2 => "Post-Process",
            3 => "PBR (Raytracer)",
            4 => "Simple (Raytracer)",
            _ => "Unknown"
        };

        public static string SerializeGraph(EditorGraph graph) => GraphSerializer.Serialize(graph);

        public static EditorGraph DeserializeGraph(string json) => GraphSerializer.Deserialize(json);

        public static void RemoveLegacyPreviewCompileArtifacts(string projectPath)
        {
            string legacyCs = Path.Combine(projectPath, "materials", "testCompile.cs");
            if (File.Exists(legacyCs))
            {
                File.Delete(legacyCs);
                Console.WriteLine($"[MaterialEditor] Removed legacy preview script: {legacyCs}");
            }

            string legacyFrag = Path.Combine(projectPath, "materials", "testCompile.frag");
            if (File.Exists(legacyFrag)) File.Delete(legacyFrag);
            string legacySpv = legacyFrag + ".spv";
            if (File.Exists(legacySpv)) File.Delete(legacySpv);
        }

        /// <summary>Compile graph to a live preview material. Returns true on success.</summary>
        public static bool CompileToPreview(EditorGraph graph, IMaterialPreview? preview, GameUI? ui)
        {
            Console.WriteLine("[MaterialEditor] Compiling material graph...");

            string projectPath = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrEmpty(projectPath)) projectPath = AppDomain.CurrentDomain.BaseDirectory;

            string previewDir = Path.Combine(projectPath, "temp", "material_preview");
            Directory.CreateDirectory(previewDir);
            RemoveLegacyPreviewCompileArtifacts(projectPath);

            if (!MaterialCompiler.Compile(graph, out string vertPath, out string fragPath, out var samplers, out string csharpSource,
                    PreviewMaterialClassName, previewDir, true))
            {
                Console.WriteLine("[MaterialEditor] Graph compilation failed.");
                return false;
            }

            try
            {
                string csPath = Path.Combine(previewDir, PreviewMaterialClassName + ".cs");
                File.WriteAllText(csPath, csharpSource);

                bool isRaytracer = graph.Nodes.OfType<MaterialOutputRaytracer>().Any()
                    || graph.Nodes.OfType<MaterialOutputRaytracerSimple>().Any();

                string spvPath = fragPath + ".spv";
                if (!VulkanShaderCompiler.CompileShader(fragPath, spvPath, out string vkCompileErrors))
                {
                    if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), vkCompileErrors);
                    return false;
                }

                if (isRaytracer)
                {
                    string previewFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_preview.frag");
                    if (File.Exists(previewFragPath)
                        && !VulkanShaderCompiler.CompileShader(previewFragPath, previewFragPath + ".spv", out string previewErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), previewErrors);
                        return false;
                    }
                }

                bool wantsTransparentPath =
                    !isRaytracer
                    && ((graph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.TransparentPath ?? false)
                        || (graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.TransparentPath ?? false));
                bool wantsRefractionPath =
                    !isRaytracer
                    && ((graph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.RefractionPath ?? false)
                        || (graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.RefractionPath ?? false));
                bool wantsCullBackface =
                    (graph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault()?.CullBackface ?? true)
                    && (graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault()?.CullBackface ?? true);

                string? alphaSpvPath = null;
                string? shadowColorSpvPath = null;
                string? refractionSpvPath = null;

                if (wantsTransparentPath)
                {
                    string alphaFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_alpha.frag");
                    string alphaVertPath = Path.Combine(previewDir, PreviewMaterialClassName + "_alpha.vert");
                    alphaSpvPath = alphaFragPath + ".spv";
                    string alphaVertSpvPath = alphaVertPath + ".spv";
                    if (!File.Exists(alphaFragPath) || !File.Exists(alphaVertPath))
                    {
                        if (ui != null)
                            IMessageBox.Show(ui, Loc.T("Shader Compile Error"),
                                $"Transparent Path shaders missing.\nFrag: {alphaFragPath}\nVert: {alphaVertPath}");
                        return false;
                    }
                    if (!VulkanShaderCompiler.CompileShader(alphaVertPath, alphaVertSpvPath, out string alphaVertErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), alphaVertErrors);
                        return false;
                    }
                    if (!VulkanShaderCompiler.CompileShader(alphaFragPath, alphaSpvPath, out string alphaCompileErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), alphaCompileErrors);
                        return false;
                    }

                    string shadowFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_shadow.frag");
                    shadowColorSpvPath = shadowFragPath + ".spv";
                    if (!File.Exists(shadowFragPath))
                    {
                        if (ui != null)
                            IMessageBox.Show(ui, Loc.T("Shader Compile Error"),
                                $"Colored shadow shader missing.\nFrag: {shadowFragPath}");
                        return false;
                    }
                    if (!VulkanShaderCompiler.CompileShader(shadowFragPath, shadowColorSpvPath, out string shadowCompileErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), shadowCompileErrors);
                        return false;
                    }
                }

                if (wantsRefractionPath)
                {
                    string refractFragPath = Path.Combine(previewDir, PreviewMaterialClassName + "_refract.frag");
                    string refractVertPath = Path.Combine(previewDir, PreviewMaterialClassName + "_refract.vert");
                    refractionSpvPath = refractFragPath + ".spv";
                    string refractVertSpvPath = refractVertPath + ".spv";
                    if (!File.Exists(refractFragPath) || !File.Exists(refractVertPath))
                    {
                        if (ui != null)
                            IMessageBox.Show(ui, Loc.T("Shader Compile Error"),
                                Loc.Tf("Refraction Path shaders missing.\nFrag: {0}\nVert: {1}", refractFragPath, refractVertPath));
                        return false;
                    }
                    if (!VulkanShaderCompiler.CompileShader(refractVertPath, refractVertSpvPath, out string refractVertErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), refractVertErrors);
                        return false;
                    }
                    if (!VulkanShaderCompiler.CompileShader(refractFragPath, refractionSpvPath, out string refractCompileErrors))
                    {
                        if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), refractCompileErrors);
                        return false;
                    }
                }

                Type? materialType = ScriptManager.Instance.CompilePreviewSource(csharpSource, PreviewMaterialClassName);
                if (!string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError))
                {
                    if (ui != null) IMessageBox.Show(ui, Loc.T("C# Compilation Failed"), ScriptManager.Instance.LastCompilationError);
                    return false;
                }

                UserMaterial? userMat = null;
                if (materialType != null)
                {
                    try { userMat = Activator.CreateInstance(materialType) as UserMaterial; }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MaterialEditor] Activator.CreateInstance failed: {ex.Message}");
                        userMat = null;
                    }
                }

                if (userMat == null)
                {
                    userMat = isRaytracer ? new UserMaterial(null, spvPath) : new UserMaterial(spvPath);
                    userMat.Name = "CompiledGraphMaterial";
                    userMat.CullBackface = wantsCullBackface;
                    if (wantsTransparentPath && alphaSpvPath != null)
                    {
                        userMat.UsesAlphaBlend = true;
                        userMat.VulkanForwardAlphaSpvPath = alphaSpvPath;
                        if (shadowColorSpvPath != null)
                            userMat.VulkanShadowColorSpvPath = shadowColorSpvPath;
                    }
                    if (wantsRefractionPath && refractionSpvPath != null)
                    {
                        userMat.UsesRefraction = true;
                        userMat.VulkanRefractionSpvPath = refractionSpvPath;
                    }

                    foreach (var sampler in samplers)
                    {
                        var tex = ResourceManager.LoadTexture(sampler.Value);
                        if (tex != null)
                            userMat.Textures[sampler.Key] = tex;
                    }
                }

                ResourceManager.PrepareUserMaterialForVulkan(userMat);
                ResourceManager.EnsureUserMaterialTexturesReady(userMat);

                if (!isRaytracer)
                    VulkanRasterManager.Instance.SetCustomResolveShader(userMat.VulkanResolveSpvPath, userMat);
                else
                    VulkanRasterManager.Instance.SetCustomResolveShader(null, null);

                if (preview?.Preview != null)
                {
                    preview.Preview.ApplyMaterial(userMat);
                    Console.WriteLine($"[MaterialEditor] Compiled material '{userMat.Name}' applied to preview.");
                }
                else if (!isRaytracer)
                {
                    VulkanRasterManager.Instance.EnsureCustomResolvePipelineReady(userMat);
                }

                Console.WriteLine($"[MaterialEditor] Compile complete: {graph.Nodes.Count} nodes, {graph.Links.Count} links.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MaterialEditor] Error creating shader or material: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
                return false;
            }
        }

        public static bool ExportMaterial(EditorGraph graph, IMaterialPreview? preview, GameUI? ui, string path)
        {
            try
            {
                string exportName = Path.GetFileNameWithoutExtension(path);
                string exportDir = Path.GetDirectoryName(path) ?? "";

                if (!MaterialCompiler.Compile(graph, out string vertPath, out string fragPath, out var samplers, out string csharpSource,
                        exportName, exportDir, true))
                {
                    Console.WriteLine("[MaterialEditor] Export failed: Compilation error.");
                    return false;
                }

                string spvPath = fragPath + ".spv";
                if (!VulkanShaderCompiler.CompileShader(fragPath, spvPath, out string vkCompileErrors))
                {
                    if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), vkCompileErrors);
                    return false;
                }

                TryCompileSibling(ui, Path.Combine(exportDir, exportName + "_alpha.vert"));
                TryCompileSibling(ui, Path.Combine(exportDir, exportName + "_alpha.frag"));
                TryCompileSibling(ui, Path.Combine(exportDir, exportName + "_shadow.frag"));
                TryCompileSibling(ui, Path.Combine(exportDir, exportName + "_refract.vert"));
                TryCompileSibling(ui, Path.Combine(exportDir, exportName + "_refract.frag"));

                string csPath = Path.Combine(exportDir, exportName + ".cs");
                File.WriteAllText(csPath, csharpSource);

                if (preview?.Preview != null)
                {
                    string previewPath = Path.Combine(exportDir, exportName + ".preview.dat");
                    preview.Preview.SavePreviewImage(previewPath);
                }

                var exportedMat = ResourceManager.LoadMaterial(ResourceManager.NormalizePath(csPath));
                if (exportedMat != null)
                {
                    ResourceManager.PrepareUserMaterialForVulkan(exportedMat);
                    ResourceManager.EnsureUserMaterialTexturesReady(exportedMat);
                }

                Console.WriteLine($"[MaterialEditor] Export Successful: {csPath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MaterialEditor] Export failed: {ex.Message}");
                return false;
            }
        }

        private static void TryCompileSibling(GameUI? ui, string sourcePath)
        {
            if (!File.Exists(sourcePath)) return;
            if (!VulkanShaderCompiler.CompileShader(sourcePath, sourcePath + ".spv", out string errors))
            {
                if (ui != null) IMessageBox.Show(ui, Loc.T("Shader Compile Error"), errors);
            }
        }
    }
}
