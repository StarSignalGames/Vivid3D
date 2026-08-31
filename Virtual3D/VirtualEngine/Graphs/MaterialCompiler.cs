using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Virtual3D.UI;
using Virtual3D.Core;
using Virtual3D.Draw;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    public class MaterialCompiler
    {
        public static bool Compile(EditorGraph graph, out string vertPath, out string fragPath, out Dictionary<string, string> samplers, out string csharpSource, string className = "testCompile", string? outputDir = null, bool inlineShaderLoading = false)
        {
            vertPath = "";
            fragPath = "";
            samplers = new Dictionary<string, string>();
            csharpSource = "";

            try
            {
                // 1. Find the output node
                var outputNode = graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault() as MaterialNode 
                               ?? graph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault() as MaterialNode
                               ?? graph.Nodes.OfType<MaterialOutputPostProcess>().FirstOrDefault() as MaterialNode
                               ?? graph.Nodes.OfType<MaterialOutputRaytracer>().FirstOrDefault() as MaterialNode
                               ?? graph.Nodes.OfType<MaterialOutputRaytracerSimple>().FirstOrDefault() as MaterialNode;

                if (outputNode == null)
                {
                    Console.WriteLine("[MaterialCompiler] Error: No output node found in graph.");
                    return false;
                }

                // 2. Compile the graph to GLSL
                var context = new CompilerContext();
                outputNode.Compile(context);
                string graphCode = context.GetFinalCode();
                samplers = context.Samplers;

                // 3. Load Template based on type (pbr vs unlit)
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string templateName = context.TemplateName;
                string fragTemplatePath;
                bool isRaytracer = IsRaytracerOutput(outputNode);

                if (isRaytracer)
                {
                    templateName = "rt_chit_template";
                    fragTemplatePath = VulkanShaderCompiler.ResolveShaderSourcePath("rt_chit_template.rchit");
                }
                else if (Renderer.IsVulkan)
                {
                    templateName = "vis_resolve_template";
                    fragTemplatePath = VulkanShaderCompiler.ResolveShaderSourcePath("vis_resolve_template.frag");
                }
                else
                {
                    fragTemplatePath = Path.Combine(baseDir, "Shaders", $"{templateName}.frag");
                    if (!File.Exists(fragTemplatePath))
                    {
                        fragTemplatePath = Path.Combine(@"C:\GameProjects\OldShaders", $"{templateName}.frag");
                    }
                    if (!File.Exists(fragTemplatePath))
                    {
                        fragTemplatePath = Path.Combine(@"C:\GameProjects\YGame\Virtual3D\Shaders", $"{templateName}.frag");
                    }
                }

                if (!File.Exists(fragTemplatePath))
                {
                    Console.WriteLine($"[MaterialCompiler] Error: Frag/Chit template not found at {fragTemplatePath}");
                    return false;
                }

                string fragSource;
                if (isRaytracer)
                {
                    fragSource = BuildVulkanRaytracerChit(graph, context);
                }
                else if (Renderer.IsVulkan)
                {
                    fragSource = BuildVulkanResolveFrag(graph, context);
                }
                else
                {
                    fragSource = File.ReadAllText(fragTemplatePath);

                    string samplerDecls = "";
                    string uniformDecls = "";
                    foreach (var sampler in context.Samplers)
                    {
                        samplerDecls += $"uniform sampler2D {sampler.Key};\n";
                    }
                    foreach (var uniform in context.Uniforms)
                    {
                        uniformDecls += uniform + "\n";
                    }

                    foreach (var variable in graph.Variables)
                    {
                        string glslType = GetGLSLType(variable.Type);
                        uniformDecls += $"uniform {glslType} {variable.Name};\n";

                        if (variable.Type == GraphVarType.Tex2D)
                        {
                            samplers[variable.Name] = variable.DefaultValue.ToString() ?? "white";
                        }
                    }

                    string functionDecls = "";
                    foreach (var func in context.Functions)
                    {
                        functionDecls += func + "\n";
                    }

                    fragSource = fragSource.Replace("// [USER_GRAPH_UNIFORMS]", samplerDecls + uniformDecls);
                    fragSource = fragSource.Replace("// [USER_GRAPH_FUNCTIONS]", functionDecls);
                    fragSource = fragSource.Replace("// [USER_GRAPH_CODE]", graphCode);
                }

                // 5. Setup output paths
                string projectMaterialsDir = outputDir ?? Path.Combine(ProjectInfo.CurrentProjectPath, "materials");
                if (!Directory.Exists(projectMaterialsDir)) Directory.CreateDirectory(projectMaterialsDir);
                
                string extension = isRaytracer ? "rchit" : "frag";
                vertPath = isRaytracer ? "" : Path.Combine(projectMaterialsDir, $"{className}.vert");
                fragPath = Path.Combine(projectMaterialsDir, $"{className}.{extension}");

                // 6. Save Fragment/Chit Shader
                File.WriteAllText(fragPath, fragSource);

                string? previewResolveFragPath = null;
                if (isRaytracer && Renderer.IsVulkan && inlineShaderLoading)
                {
                    previewResolveFragPath = Path.Combine(projectMaterialsDir, $"{className}_preview.frag");
                    File.WriteAllText(previewResolveFragPath, BuildVulkanRtPreviewResolveFrag(graph, outputNode));
                    string previewVertPath = Path.Combine(projectMaterialsDir, $"{className}_preview.vert");
                    string previewVertSrc = VulkanShaderCompiler.ResolveShaderSourcePath("pbrbf.vert");
                    if (File.Exists(previewVertSrc))
                        File.Copy(previewVertSrc, previewVertPath, true);
                    Console.WriteLine($"[MaterialCompiler] Generated editor preview resolve shader: {previewResolveFragPath}");
                }

                string? relativeAlphaFrag = null;
                string? relativeShadowColorFrag = null;
                string? relativeRefractFrag = null;
                if (WantsTransparentPath(outputNode) && Renderer.IsVulkan && !isRaytracer)
                {
                    string alphaFragPath = Path.Combine(projectMaterialsDir, $"{className}_alpha.frag");
                    File.WriteAllText(alphaFragPath, BuildVulkanMeshForwardAlphaFrag(graph, context));
                    relativeAlphaFrag = ResourceManager.NormalizePath(alphaFragPath);

                    string alphaVertPath = Path.Combine(projectMaterialsDir, $"{className}_alpha.vert");
                    string alphaVertSrc = VulkanShaderCompiler.ResolveShaderSourcePath("user_mat_forward_alpha.vert");
                    if (File.Exists(alphaVertSrc))
                        File.Copy(alphaVertSrc, alphaVertPath, true);

                    string shadowColorFragPath = Path.Combine(projectMaterialsDir, $"{className}_shadow.frag");
                    File.WriteAllText(shadowColorFragPath, BuildVulkanShadowColorFrag(graph, context));
                    relativeShadowColorFrag = ResourceManager.NormalizePath(shadowColorFragPath);

                    Console.WriteLine($"[MaterialCompiler] Generated mesh forward alpha shaders: {alphaFragPath}");
                    Console.WriteLine($"[MaterialCompiler] Generated colored shadow transmittance shader: {shadowColorFragPath}");
                }

                if (WantsRefractionPath(outputNode) && Renderer.IsVulkan && !isRaytracer)
                {
                    string refractFragPath = Path.Combine(projectMaterialsDir, $"{className}_refract.frag");
                    File.WriteAllText(refractFragPath, BuildVulkanRefractionFrag(graph, context, GetRefractionStrength(outputNode)));
                    relativeRefractFrag = ResourceManager.NormalizePath(refractFragPath);

                    string refractVertPath = Path.Combine(projectMaterialsDir, $"{className}_refract.vert");
                    string refractVertSrc = VulkanShaderCompiler.ResolveShaderSourcePath("user_mat_forward_alpha.vert");
                    if (File.Exists(refractVertSrc))
                        File.Copy(refractVertSrc, refractVertPath, true);

                    Console.WriteLine($"[MaterialCompiler] Generated mesh refraction shaders: {refractFragPath}");
                }

                // 7. Copy Vertex Shader (Rasterizer only)
                if (!isRaytracer)
                {
                    string vertTemplate;
                    string vertTemplatePath;

                    if (Renderer.IsVulkan)
                    {
                        vertTemplate = (outputNode is MaterialOutputPostProcess) ? "fullscreen.vert" : "pbrbf.vert";
                        vertTemplatePath = VulkanShaderCompiler.ResolveShaderSourcePath(vertTemplate);
                    }
                    else
                    {
                        vertTemplate = (outputNode is MaterialOutputPostProcess) ? "pp_vert.vert" : "pbr.vert";
                        vertTemplatePath = Path.Combine(baseDir, "Shaders", vertTemplate);
                        if (!File.Exists(vertTemplatePath))
                        {
                            vertTemplatePath = Path.Combine(@"C:\GameProjects\OldShaders", vertTemplate);
                        }
                        if (!File.Exists(vertTemplatePath))
                        {
                            vertTemplatePath = Path.Combine(@"C:\GameProjects\YGame\Virtual3D\Shaders", vertTemplate);
                        }
                    }
                    
                    if (File.Exists(vertTemplatePath))
                    {
                        File.Copy(vertTemplatePath, vertPath, true);
                    }
                }

                Console.WriteLine($"[MaterialCompiler] Successfully compiled {templateName} graph to {fragPath}");
                
                // 8. Generate C# Source
                string relativeVert = string.IsNullOrEmpty(vertPath) ? "" : ResourceManager.NormalizePath(vertPath);
                string relativeFrag = ResourceManager.NormalizePath(fragPath);
                csharpSource = GenerateCSharp(
                    className,
                    samplers,
                    graph.Variables,
                    outputNode is MaterialOutputPostProcess,
                    inlineShaderLoading,
                    relativeVert,
                    relativeFrag,
                    isRaytracer,
                    relativeAlphaFrag,
                    WantsCullBackface(outputNode),
                    relativeShadowColorFrag,
                    previewResolveFragPath != null ? ResourceManager.NormalizePath(previewResolveFragPath) : null,
                    relativeRefractFrag);

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MaterialCompiler] Compilation failed: {ex.Message}");
                csharpSource = "";
                return false;
            }
        }

        /// <summary>
        /// Writes a preview/temp copy of the Vulkan resolve shader. Prefer <see cref="Compile"/> for export.
        /// </summary>
        public static bool CompileVulkan(EditorGraph graph, string className = "testCompile", string? outputDir = null)
        {
            try
            {
                var outputNode = FindOutputNode(graph);
                if (outputNode == null)
                {
                    Console.WriteLine("[MaterialCompiler] Error: No output node found in graph.");
                    return false;
                }

                var context = new CompilerContext();
                outputNode.Compile(context);
                string fragSource = BuildVulkanResolveFrag(graph, context);

                string projectPath = outputDir ?? ProjectInfo.CurrentProjectPath;
                if (string.IsNullOrEmpty(projectPath)) projectPath = AppDomain.CurrentDomain.BaseDirectory;
                string tempDir = Path.Combine(projectPath, "temp");
                Directory.CreateDirectory(tempDir);

                string destPath = Path.Combine(tempDir, $"vis_resolve_{className}.frag");
                File.WriteAllText(destPath, fragSource);

                Console.WriteLine($"[MaterialCompiler] Successfully generated custom Vulkan vis_resolve shader to {destPath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MaterialCompiler] Vulkan shader compilation failed: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
                return false;
            }
        }

        private static MaterialNode? FindOutputNode(EditorGraph graph)
        {
            return graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault() as MaterialNode
                ?? graph.Nodes.OfType<MaterialOutputSimple>().FirstOrDefault() as MaterialNode
                ?? graph.Nodes.OfType<MaterialOutputPostProcess>().FirstOrDefault() as MaterialNode
                ?? graph.Nodes.OfType<MaterialOutputRaytracer>().FirstOrDefault() as MaterialNode
                ?? graph.Nodes.OfType<MaterialOutputRaytracerSimple>().FirstOrDefault() as MaterialNode;
        }

        private static bool IsRaytracerOutput(MaterialNode? node) =>
            node is MaterialOutputRaytracer or MaterialOutputRaytracerSimple;

        private static string GetVulkanResolveTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("vis_resolve_template.frag");

        private static string GetVulkanMeshForwardAlphaTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("user_mat_forward_alpha_template.frag");

        private static string GetVulkanRefractionTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("user_mat_refraction_template.frag");

        private static string BuildVulkanMeshForwardAlphaFrag(EditorGraph graph, CompilerContext context)
        {
            string fragSource = File.ReadAllText(GetVulkanMeshForwardAlphaTemplatePath());
            return InjectVulkanGraphIntoResolveTemplate(fragSource, graph, context, descriptorSet: 0);
        }

        private static string BuildVulkanRefractionFrag(EditorGraph graph, CompilerContext context, float strength)
        {
            string fragSource = File.ReadAllText(GetVulkanRefractionTemplatePath());
            fragSource = fragSource.Replace("#version 450", "#version 450\n#define V3D_USER_GRAPH 1");
            fragSource = InjectVulkanGraphIntoResolveTemplate(
                fragSource, graph, context, descriptorSet: 0,
                extraEngineSamplers: ["uRefractionScene", "uRefractionDepth"]);
            string strengthLit = strength.ToString("F4", System.Globalization.CultureInfo.InvariantCulture);
            return fragSource.Replace("REFRACTION_STRENGTH", strengthLit);
        }

        private static string GetVulkanShadowColorTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("user_mat_shadow_color_template.frag");

        private static string BuildVulkanShadowColorFrag(EditorGraph graph, CompilerContext context)
        {
            string fragSource = File.ReadAllText(GetVulkanShadowColorTemplatePath());
            return InjectVulkanGraphIntoResolveTemplate(fragSource, graph, context, descriptorSet: 0);
        }

        private static string GetVulkanForwardAlphaTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("vis_forward_alpha_template.frag");

        private static string BuildVulkanForwardAlphaFrag(EditorGraph graph, CompilerContext context)
        {
            string fragSource = File.ReadAllText(GetVulkanForwardAlphaTemplatePath());
            return InjectVulkanGraphIntoResolveTemplate(fragSource, graph, context, descriptorSet: 3);
        }

        private static string InjectVulkanGraphIntoResolveTemplate(
            string fragSource,
            EditorGraph graph,
            CompilerContext context,
            int descriptorSet = 3,
            string[]? extraEngineSamplers = null)
        {
            var allSamplers = new Dictionary<string, string>();
            foreach (var kvp in context.Samplers)
            {
                allSamplers[kvp.Key] = kvp.Value;
            }
            foreach (var variable in graph.Variables)
            {
                if (variable.Type == GraphVarType.Tex2D)
                {
                    allSamplers[variable.Name] = variable.DefaultValue?.ToString() ?? "white";
                }
            }
            if (extraEngineSamplers != null)
            {
                foreach (string name in extraEngineSamplers)
                {
                    if (!string.IsNullOrEmpty(name) && !allSamplers.ContainsKey(name))
                        allSamplers[name] = "";
                }
            }

            string samplerDecls = "";
            int binding = 0;
            foreach (var samplerName in allSamplers.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                samplerDecls += $"layout(set = {descriptorSet}, binding = {binding}) uniform sampler2D {samplerName};\n";
                binding++;
            }

            var customUniformsList = new List<string>();
            foreach (var uniform in context.Uniforms)
            {
                string raw = uniform.Trim();
                if (raw.StartsWith("uniform "))
                {
                    raw = raw.Substring("uniform ".Length).Trim();
                }
                if (raw.EndsWith(";"))
                {
                    raw = raw.Substring(0, raw.Length - 1).Trim();
                }
                if (!string.IsNullOrEmpty(raw))
                {
                    customUniformsList.Add($"    {raw};");
                }
            }
            foreach (var variable in graph.Variables)
            {
                if (variable.Type != GraphVarType.Tex2D)
                {
                    string glslType = GetGLSLType(variable.Type);
                    customUniformsList.Add($"    {glslType} {variable.Name};");
                }
            }

            string uniformDecls = "";
            if (customUniformsList.Count > 0)
            {
                uniformDecls += $"layout(set = {descriptorSet}, binding = {binding}) uniform MaterialParams {{\n";
                foreach (var line in customUniformsList)
                {
                    uniformDecls += line + "\n";
                }
                uniformDecls += "};\n";
            }

            string functionDecls = "";
            foreach (var func in context.Functions)
            {
                functionDecls += func + "\n";
            }

            fragSource = fragSource.Replace("// [USER_GRAPH_UNIFORMS]", samplerDecls + uniformDecls);
            fragSource = fragSource.Replace("// [USER_GRAPH_FUNCTIONS]", functionDecls);
            fragSource = fragSource.Replace("// [USER_GRAPH_CODE]", context.GetFinalCode());
            return fragSource;
        }

        private static string BuildVulkanResolveFrag(EditorGraph graph, CompilerContext context)
        {
            string fragSource = File.ReadAllText(GetVulkanResolveTemplatePath());
            return InjectVulkanGraphIntoResolveTemplate(fragSource, graph, context, descriptorSet: 3);
        }

        /// <summary>
        /// Editor-only resolve shader for raytracer graphs. Recompiles terminal output with
        /// raster builtins (vTBN) instead of RT closest-hit builtins (gl_ObjectToWorldEXT).
        /// </summary>
        private static string BuildVulkanRtPreviewResolveFrag(EditorGraph graph, MaterialNode outputNode)
        {
            var previewContext = new CompilerContext();
            CompileRaytracerOutputForRasterPreview(outputNode, previewContext);
            return BuildVulkanResolveFrag(graph, previewContext);
        }

        private static void CompileRaytracerOutputForRasterPreview(MaterialNode outputNode, CompilerContext context)
        {
            switch (outputNode)
            {
                case MaterialOutputRaytracer rt:
                    CompileRaytracerPbrPreviewTerminal(rt, context);
                    break;
                case MaterialOutputRaytracerSimple rtSimple:
                    CompileRaytracerSimplePreviewTerminal(rtSimple, context);
                    break;
                default:
                    outputNode.Compile(context);
                    break;
            }
        }

        private static void CompileRaytracerPbrPreviewTerminal(MaterialOutputRaytracer rt, CompilerContext context)
        {
            if (context.IsCompiled(rt))
                return;

            context.AddCode("\n    // --- Graph Output Overrides (RT preview resolve) ---");

            if (rt.Inputs[0].Links.Count > 0)
            {
                string albedoVar = context.GetConnectedVariable(rt.Inputs[0]);
                context.AddCode($"    albedo = {albedoVar}.rgb;");
                context.AddCode($"    alpha = {albedoVar}.a;");
            }

            if (rt.Inputs[1].Links.Count > 0) context.AddCode($"    metallic = {context.GetConnectedVariable(rt.Inputs[1])};");
            if (rt.Inputs[2].Links.Count > 0) context.AddCode($"    roughness = {context.GetConnectedVariable(rt.Inputs[2])};");
            if (rt.Inputs[5].Links.Count > 0) context.AddCode($"    ao = {context.GetConnectedVariable(rt.Inputs[5])};");
            if (rt.Inputs[4].Links.Count > 0) context.AddCode($"    emissive = {context.GetConnectedVariable(rt.Inputs[4])};");
            if (rt.Inputs[6].Links.Count > 0) context.AddCode($"    alpha = {context.GetConnectedVariable(rt.Inputs[6])};");

            if (rt.Inputs[3].Links.Count > 0)
            {
                string normVar = context.GetConnectedVariable(rt.Inputs[3]);
                if (rt.FlipNormalY)
                {
                    context.AddCode($"    vec3 _adjNorm = {normVar};");
                    context.AddCode("    _adjNorm.g = 1.0 - _adjNorm.g;");
                    context.AddCode("    N = normalize(vTBN * _adjNorm);");
                }
                else
                {
                    context.AddCode($"    N = normalize(vTBN * {normVar});");
                }
            }

            context.MarkCompiled(rt);
        }

        private static void CompileRaytracerSimplePreviewTerminal(MaterialOutputRaytracerSimple rtSimple, CompilerContext context)
        {
            if (context.IsCompiled(rtSimple))
                return;

            context.AddCode("\n    // --- Graph Output Overrides (RT Simple preview resolve) ---");
            if (rtSimple.Inputs[0].Links.Count > 0)
            {
                string color = context.GetConnectedVariable(rtSimple.Inputs[0]);
                context.AddCode($"    albedo = {color}.rgb;");
                context.AddCode($"    alpha = {color}.a;");
                context.AddCode($"    emissive = {color}.rgb;");
            }
            else
            {
                context.AddCode("    emissive = albedo;");
            }
            context.AddCode("    metallic = -2.0;");

            context.MarkCompiled(rtSimple);
        }

        private static bool WantsTransparentPath(MaterialNode? outputNode) =>
            outputNode is MaterialOutputSimple simple && simple.TransparentPath
            || outputNode is MaterialOutputNode full && full.TransparentPath;

        private static bool WantsRefractionPath(MaterialNode? outputNode) =>
            outputNode is MaterialOutputSimple simple && simple.RefractionPath
            || outputNode is MaterialOutputNode full && full.RefractionPath;

        private static float GetRefractionStrength(MaterialNode? outputNode) =>
            outputNode switch
            {
                MaterialOutputSimple simple => simple.RefractionStrength,
                MaterialOutputNode full => full.RefractionStrength,
                _ => 0.04f
            };

        private static bool WantsCullBackface(MaterialNode? outputNode) =>
            outputNode switch
            {
                MaterialOutputSimple simple => simple.CullBackface,
                MaterialOutputNode full => full.CullBackface,
                MaterialOutputRaytracer rt => rt.CullBackface,
                MaterialOutputRaytracerSimple rtSimple => rtSimple.CullBackface,
                _ => true
            };

        /// <summary>
        /// <summary>
        /// RT chit shaders must bind graph samplers on set 2 (not set 3 used by raster resolve).
        /// </summary>
        public static string MigrateRtChitDescriptorSetToSet2(string source)
        {
            return source
                .Replace("layout(set = 3,", "layout(set = 2,", StringComparison.Ordinal)
                .Replace("layout(set=3,", "layout(set=2,", StringComparison.Ordinal);
        }

        /// Rebuilds a legacy custom .rchit from the current template when it predates rt_push / RtSettings.
        /// Preserves set=2 samplers and the custom graph body. Returns true when upgraded.
        /// </summary>
        public static bool TryUpgradeRtChitForRtSettings(string rchitPath)
        {
            if (!File.Exists(rchitPath))
                return false;

            string source = File.ReadAllText(rchitPath);
            if (source.Contains("#include \"rt_push.glsl\"", StringComparison.Ordinal)
                && source.Contains("rtFinishPayload", StringComparison.Ordinal)
                && source.Contains("rtBuildWorldTBN", StringComparison.Ordinal))
                return false;

            var samplerLines = new List<string>();
            foreach (string rawLine in source.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if ((line.Contains("layout(set = 2", StringComparison.Ordinal) || line.Contains("layout(set = 3", StringComparison.Ordinal))
                    && line.Contains("sampler2D", StringComparison.Ordinal))
                    samplerLines.Add(MigrateRtChitDescriptorSetToSet2(line));
            }

            string? graphCode = ExtractRtChitGraphBody(source);
            if (samplerLines.Count == 0 || string.IsNullOrWhiteSpace(graphCode))
            {
                Console.WriteLine($"[MaterialCompiler] Cannot auto-upgrade RT chit '{rchitPath}' — recompile from the material editor.");
                return false;
            }

            string fragSource = File.ReadAllText(GetVulkanRaytracerTemplatePath());
            string samplerDecls = string.Join("\n", samplerLines) + "\n";
            fragSource = fragSource.Replace("// [USER_GRAPH_UNIFORMS]", samplerDecls);
            fragSource = fragSource.Replace("// [USER_GRAPH_FUNCTIONS]", "");
            graphCode = graphCode.TrimEnd();
            if (!graphCode.StartsWith("vec2 duv_dx", StringComparison.Ordinal))
                graphCode = "vec2 duv_dx = vec2(0.0);\n    vec2 duv_dy = vec2(0.0);\n    " + graphCode;
            fragSource = fragSource.Replace("// [USER_GRAPH_CODE]", graphCode);

            File.WriteAllText(rchitPath, fragSource);
            Console.WriteLine($"[MaterialCompiler] Upgraded RT chit for RtSettings push constants: {rchitPath}");
            return true;
        }

        private static string? ExtractRtChitGraphBody(string source)
        {
            const string marker = "vec2 duv_dx = vec2(0.0);";
            int start = source.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
                return null;

            const string endMarker = "bool unlit = metallic";
            int end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
            if (end < 0)
                return null;

            return source.Substring(start, end - start);
        }

        /// <summary>
        /// Rebuilds a pre-ODO custom resolve .frag from the current template, preserving set=3 samplers
        /// and the custom graph body. Returns true when the file was upgraded.
        /// </summary>
        public static bool TryUpgradeResolveFragForOdo(string fragPath)
        {
            if (!File.Exists(fragPath))
                return false;

            string source = File.ReadAllText(fragPath);
            if (source.Contains("kOdoVisTag", StringComparison.Ordinal))
                return false;

            var samplerLines = new List<string>();
            foreach (string rawLine in source.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (line.Contains("layout(set = 3", StringComparison.Ordinal) && line.Contains("sampler2D", StringComparison.Ordinal))
                    samplerLines.Add(line);
            }

            string? graphCode = ExtractCustomGraphBody(source);
            if (samplerLines.Count == 0 || string.IsNullOrWhiteSpace(graphCode))
            {
                Console.WriteLine($"[MaterialCompiler] Cannot auto-upgrade '{fragPath}' for ODO — re-export from the material editor.");
                return false;
            }

            string fragSource = File.ReadAllText(GetVulkanResolveTemplatePath());
            string samplerDecls = string.Join("\n", samplerLines) + "\n";
            fragSource = fragSource.Replace("// [USER_GRAPH_UNIFORMS]", samplerDecls);
            fragSource = fragSource.Replace("// [USER_GRAPH_FUNCTIONS]", "");
            fragSource = fragSource.Replace("// [USER_GRAPH_CODE]", graphCode.TrimEnd());

            File.WriteAllText(fragPath, fragSource);
            Console.WriteLine($"[MaterialCompiler] Upgraded custom resolve shader for ODO support: {fragPath}");
            return true;
        }

        private static string? ExtractCustomGraphBody(string source)
        {
            const string marker = "if ((mat.flags & 2) != 0)";
            int start = source.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
                return null;

            int braceOpen = source.IndexOf('{', start);
            if (braceOpen < 0)
                return null;

            int depth = 0;
            for (int i = braceOpen; i < source.Length; i++)
            {
                char c = source[i];
                if (c == '{')
                    depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return source.Substring(braceOpen + 1, i - braceOpen - 1);
                    }
                }
            }

            return null;
        }

        public static string GenerateCSharp(string className, Dictionary<string, string> samplers, List<GraphVariable> variables, bool isPostProcess = false, bool inlineShaderLoading = false, string? vertPath = null, string? fragPath = null, bool isRaytracer = false, string? alphaFragPath = null, bool cullBackface = true, string? shadowColorFragPath = null, string? previewResolveFragPath = null, string? refractionFragPath = null)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("using Virtual3D.Draw;");
            sb.AppendLine("using Virtual3D.Core;");
            sb.AppendLine("using Virtual3D.Graphs;");
            sb.AppendLine("using OpenTK.Mathematics;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("");
            sb.AppendLine($"public class {className} : UserMaterial");
            sb.AppendLine("{");
 
            // 1. Properties
            foreach (var variable in variables)
            {
                string csType = GetCSharpType(variable.Type);
                sb.AppendLine("    [GraphVariable]");
                sb.AppendLine($"    public {csType} {variable.Name} {{ get; set; }}");
            }
            sb.AppendLine("");
 
            // 2. Constructor
            if (inlineShaderLoading)
            {
                if (isRaytracer)
                {
                    string spvPath = fragPath != null
                        ? ResourceManager.NormalizePath(fragPath + ".spv")
                        : ResourceManager.NormalizePath($"{className}.rchit.spv");
                    sb.AppendLine($"    public {className}() : base(null, @\"{spvPath}\")");
                }
                else
                {
                    // Vulkan: embed the spv path directly (no GL Shader)
                    string spvPath = fragPath != null
                        ? ResourceManager.NormalizePath(fragPath + ".spv")
                        : ResourceManager.NormalizePath($"{className}.frag.spv");
                    sb.AppendLine($"    public {className}() : base(@\"{spvPath}\")");
                }
            }
            else
            {
                if (isRaytracer)
                {
                    sb.AppendLine($"    public {className}(string vulkanSpvPath, string vulkanChitSpvPath) : base(vulkanSpvPath, vulkanChitSpvPath)");
                }
                else
                {
                    // Vulkan: take the spv path as a string parameter (no GL Shader needed)
                    sb.AppendLine($"    public {className}(string vulkanSpvPath) : base(vulkanSpvPath)");
                }
            }
            sb.AppendLine("    {");
            sb.AppendLine($"        Name = \"{className}\";");
            if (isPostProcess)
            {
                sb.AppendLine("        IsPostProcess = true;");
            }
            if (!string.IsNullOrEmpty(alphaFragPath))
            {
                string alphaSpvPath = ResourceManager.NormalizePath(alphaFragPath + ".spv");
                sb.AppendLine("        UsesAlphaBlend = true;");
                sb.AppendLine($"        VulkanForwardAlphaSpvPath = @\"{alphaSpvPath}\";");
            }
            if (!string.IsNullOrEmpty(shadowColorFragPath))
            {
                string shadowSpvPath = ResourceManager.NormalizePath(shadowColorFragPath + ".spv");
                sb.AppendLine($"        VulkanShadowColorSpvPath = @\"{shadowSpvPath}\";");
            }
            if (!string.IsNullOrEmpty(refractionFragPath))
            {
                string refractionSpvPath = ResourceManager.NormalizePath(refractionFragPath + ".spv");
                sb.AppendLine("        UsesRefraction = true;");
                sb.AppendLine($"        VulkanRefractionSpvPath = @\"{refractionSpvPath}\";");
            }
            sb.AppendLine($"        CullBackface = {(cullBackface ? "true" : "false")};");
            if (isRaytracer && !string.IsNullOrEmpty(previewResolveFragPath))
            {
                string previewSpvPath = ResourceManager.NormalizePath(previewResolveFragPath + ".spv");
                sb.AppendLine($"        VulkanResolveSpvPath = @\"{previewSpvPath}\";");
            }
            
            if (variables.Count > 0)
            {
                sb.AppendLine("        // Initialize defaults from editor");
                foreach (var variable in variables)
                {
                    string valStr = FormatCSharpValue(variable.DefaultValue, variable.Type);
                    sb.AppendLine($"        {variable.Name} = {valStr};");
                    
                    if (variable.Type == GraphVarType.Tex2D)
                    {
                        sb.AppendLine($"        Textures[\"{variable.Name}\"] = {variable.Name};");
                    }
                }
            }
            
            if (samplers.Count > 0)
            {
                bool hasStaticTextures = samplers.Keys.Any(k => !variables.Any(v => v.Name == k));
                if (hasStaticTextures)
                {
                    sb.AppendLine("        // Initialize static textures");
                    foreach (var sampler in samplers)
                    {
                        if (variables.Any(v => v.Name == sampler.Key)) continue;

                        string path = sampler.Value;
                        if (path != "white") path = ResourceManager.NormalizePath(path);
                        string loadStr = path == "white" ? "Tex2D.WhiteTexture" : $"ResourceManager.LoadTexture(@\"{path}\")";
                        sb.AppendLine($"        Textures[\"{sampler.Key}\"] = {loadStr};");
                    }
                }
            }
            
            sb.AppendLine("    }");
            sb.AppendLine("");

            // 3. Apply Override — syncs Textures[] dict only.
            // On the Vulkan path, scalar/vector uniform values are read by VulkanRasterManager
            // via reflection (PackUniformsStd140). No Shader.SetX() calls are needed or safe.
            sb.AppendLine("    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)");
            sb.AppendLine("    {");
            sb.AppendLine("        base.Apply(model, view, projection, prevModel);");
            
            if (variables.Count > 0)
            {
                foreach (var variable in variables)
                {
                    if (variable.Type == GraphVarType.Tex2D)
                    {
                        sb.AppendLine($"        Textures[\"{variable.Name}\"] = {variable.Name};");
                    }
                }
            }
            sb.AppendLine("    }");

            sb.AppendLine("}");
            
            return sb.ToString();
        }

        private static string GetGLSLType(GraphVarType type) => type switch
        {
            GraphVarType.Float => "float",
            GraphVarType.Int   => "int",
            GraphVarType.Vec2  => "vec2",
            GraphVarType.Vec3  => "vec3",
            GraphVarType.Vec4  => "vec4",
            GraphVarType.Matrix => "mat4",
            GraphVarType.Tex2D  => "sampler2D",
            _ => "float"
        };

        private static string GetCSharpType(GraphVarType type) => type switch
        {
            GraphVarType.Float => "float",
            GraphVarType.Int   => "int",
            GraphVarType.Vec2  => "Vector2",
            GraphVarType.Vec3  => "Vector3",
            GraphVarType.Vec4  => "Vector4",
            GraphVarType.Matrix => "Matrix4",
            GraphVarType.Tex2D  => "Tex2D",
            _ => "float"
        };

        private static string GetShaderSetMethod(GraphVarType type) => type switch
        {
            GraphVarType.Float => "SetFloat",
            GraphVarType.Int   => "SetInt",
            GraphVarType.Vec2  => "SetVector2",
            GraphVarType.Vec3  => "SetVector3",
            GraphVarType.Vec4  => "SetVector4",
            GraphVarType.Matrix => "SetMatrix4",
            _ => "SetFloat"
        };

        private static string FormatCSharpValue(object val, GraphVarType type)
        {
            if (val == null) return "default";
            
            return type switch
            {
                GraphVarType.Float => $"{(float)val}f",
                GraphVarType.Int   => $"{(int)val}",
                GraphVarType.Vec2  => $"new Vector2({((Vector2)val).X}f, {((Vector2)val).Y}f)",
                GraphVarType.Vec3  => $"new Vector3({((Vector3)val).X}f, {((Vector3)val).Y}f, {((Vector3)val).Z}f)",
                GraphVarType.Vec4  => $"new Vector4({((Vector4)val).X}f, {((Vector4)val).Y}f, {((Vector4)val).Z}f, {((Vector4)val).W}f)",
                GraphVarType.Matrix => "Matrix4.Identity",
                GraphVarType.Tex2D => val.ToString() == "white" ? "Tex2D.WhiteTexture" : $"ResourceManager.LoadTexture(@\"{ResourceManager.NormalizePath(val.ToString())}\")",
                _ => "0.0f"
            };
        }

        private static string GetVulkanRaytracerTemplatePath()
            => VulkanShaderCompiler.ResolveShaderSourcePath("rt_chit_template.rchit");

        private static string BuildVulkanRaytracerChit(EditorGraph graph, CompilerContext context)
        {
            string fragSource = File.ReadAllText(GetVulkanRaytracerTemplatePath());

            var allSamplers = new Dictionary<string, string>();
            foreach (var kvp in context.Samplers)
            {
                allSamplers[kvp.Key] = kvp.Value;
            }
            foreach (var variable in graph.Variables)
            {
                if (variable.Type == GraphVarType.Tex2D)
                {
                    allSamplers[variable.Name] = variable.DefaultValue?.ToString() ?? "white";
                }
            }

            string samplerDecls = "";
            int binding = 0;
            foreach (var samplerName in allSamplers.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                // RT closest-hit uses set 2 (set 0 = AS/buffers, set 1 = bindless textures[]).
                samplerDecls += $"layout(set = 2, binding = {binding}) uniform sampler2D {samplerName};\n";
                binding++;
            }

            var customUniformsList = new List<string>();
            foreach (var uniform in context.Uniforms)
            {
                string raw = uniform.Trim();
                if (raw.StartsWith("uniform "))
                {
                    raw = raw.Substring("uniform ".Length).Trim();
                }
                if (raw.EndsWith(";"))
                {
                    raw = raw.Substring(0, raw.Length - 1).Trim();
                }
                if (!string.IsNullOrEmpty(raw))
                {
                    customUniformsList.Add($"    {raw};");
                }
            }
            foreach (var variable in graph.Variables)
            {
                if (variable.Type != GraphVarType.Tex2D)
                {
                    string glslType = GetGLSLType(variable.Type);
                    customUniformsList.Add($"    {glslType} {variable.Name};");
                }
            }

            string uniformDecls = "";
            if (customUniformsList.Count > 0)
            {
                uniformDecls += $"layout(set = 2, binding = {binding}) uniform MaterialParams {{\n";
                foreach (var line in customUniformsList)
                {
                    uniformDecls += line + "\n";
                }
                uniformDecls += "};\n";
            }

            string functionDecls = "";
            foreach (var func in context.Functions)
            {
                functionDecls += func + "\n";
            }

            fragSource = fragSource.Replace("// [USER_GRAPH_UNIFORMS]", samplerDecls + uniformDecls);
            fragSource = fragSource.Replace("// [USER_GRAPH_FUNCTIONS]", functionDecls);
            
            // Add dummy derivatives since raytracing hit shaders cannot natively compute derivatives
            string graphCode = "vec2 duv_dx = vec2(0.0);\n    vec2 duv_dy = vec2(0.0);\n    " + context.GetFinalCode();
            fragSource = fragSource.Replace("// [USER_GRAPH_CODE]", graphCode);
            return fragSource;
        }
    }
}
