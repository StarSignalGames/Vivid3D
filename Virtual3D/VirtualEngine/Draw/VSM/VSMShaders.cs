using System.IO;

namespace Virtual3D.Draw.VSM
{
    /// <summary>Compiles the clipmap compute, page depth, and lighting evaluation shaders.</summary>
    public static class VSMShaders
    {
        public const string Allocate = "vsm_page_allocate.comp";
        public const string Cull = "vsm_cull_indirect.comp";
        public const string Finalize = "vsm_page_finalize.comp";
        public const string DepthVert = "vsm_page_depth.vert";
        public const string DepthFrag = "vsm_page_depth.frag";
        public const string Evaluate = "vsm_directional_eval.glsl";
        public const string Mark = "vsm_page_mark.comp";

        public static void CompileAll()
        {
            Compile(Allocate);
            Compile(Cull);
            Compile(Finalize);
            Compile(DepthVert);
            Compile(DepthFrag);
            Compile(Mark);
        }

        private static void Compile(string fileName)
        {
            string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, fileName);
            string spv = src + ".spv";
            if (File.Exists(spv) && File.GetLastWriteTimeUtc(spv) >= File.GetLastWriteTimeUtc(src))
                return;
            if (!VulkanShaderCompiler.CompileShader(src, spv, out string error))
                throw new System.InvalidOperationException(fileName + ": " + error);
        }
    }
}
