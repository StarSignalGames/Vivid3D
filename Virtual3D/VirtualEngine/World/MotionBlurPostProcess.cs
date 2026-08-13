using System;
using System.ComponentModel;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class MotionBlurPostProcess : PostProcess
    {
        public override string Name => "Motion Blur";

        [Category("Motion Blur")]
        [Description("The shutter angle determines the amount of blur. 0.5 is equivalent to 180 degrees.")]
        public float ShutterAngle { get; set; } = 0.5f;

        [Category("Motion Blur")]
        [Description("Number of samples for the blur filter. Higher values are smoother but slower.")]
        public int SampleCount { get; set; } = 12;

        [Category("Motion Blur")]
        [Description("Increases the perceived sensitivity of the motion blur.")]
        public float Strength { get; set; } = 1.0f;

        public enum MotionBlurDebugMode
        {
            Off = 0,
            Velocity = 1,
            NeighborMax = 2
        }

        [Category("Motion Blur")]
        [Description("Debug visualization mode.")]
        public MotionBlurDebugMode DebugMode { get; set; } = MotionBlurDebugMode.Off;

        private Shader? _tileMaxShader;
        private Shader? _neighborMaxShader;
        private Shader? _reconstructShader;

        private RenderTarget2D? _tileMaxTarget;
        private RenderTarget2D? _neighborMaxTarget;

        private string? GetShaderPath(string filename)
        {
            // Try output directory (BaseDirectory)
            string localPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Shaders", filename);
            if (System.IO.File.Exists(localPath)) return localPath;

            // Try fallback to source directory
            string? dir = AppDomain.CurrentDomain.BaseDirectory;
            while (dir != null)
            {
                string sourcePath = System.IO.Path.Combine(dir, "Virtual3D", "Shaders", filename);
                if (System.IO.File.Exists(sourcePath)) return sourcePath;
                
                sourcePath = System.IO.Path.Combine(dir, "Shaders", filename);
                if (System.IO.File.Exists(sourcePath)) return sourcePath;

                var parent = System.IO.Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }

            return null;
        }

        public MotionBlurPostProcess()
        {
            Enabled = true;
            LoadShaders();
        }

        private void LoadShaders()
        {
            try
            {
                string? ppVert = GetShaderPath("pp_vert.vert");
                string? tileMax = GetShaderPath("motion_blur_tile_max.frag");
                string? neighborMax = GetShaderPath("motion_blur_neighbor_max.frag");
                string? reconstruct = GetShaderPath("motion_blur_reconstruct.frag");

                if (ppVert == null || tileMax == null || neighborMax == null || reconstruct == null)
                {
                    string missing = "";
                    if (ppVert == null) missing += "pp_vert.vert ";
                    if (tileMax == null) missing += "motion_blur_tile_max.frag ";
                    if (neighborMax == null) missing += "motion_blur_neighbor_max.frag ";
                    if (reconstruct == null) missing += "motion_blur_reconstruct.frag ";
                    throw new System.IO.FileNotFoundException($"Could not find motion blur shaders in output or source: {missing}");
                }

                _tileMaxShader = new Shader(ppVert, tileMax);
                _neighborMaxShader = new Shader(ppVert, neighborMax);
                _reconstructShader = new Shader(ppVert, reconstruct);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MotionBlur] CRITICAL ERROR: {ex.Message}");
                // In Debug we want to know immediately.
                #if DEBUG
                throw;
                #endif
            }
        }

        public override void Resize(int width, int height)
        {
            DisposeTargets();
            
            // Tile size is 16x16
            int tw = (width + 15) / 16;
            int th = (height + 15) / 16;

            _tileMaxTarget = new RenderTarget2D(tw, th, PixelInternalFormat.Rg16f);
            _neighborMaxTarget = new RenderTarget2D(tw, th, PixelInternalFormat.Rg16f);
        }

        private void DisposeTargets()
        {
            _tileMaxTarget?.Dispose();
            _neighborMaxTarget?.Dispose();
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_tileMaxShader == null || _neighborMaxShader == null || _reconstructShader == null) return;
            if (_tileMaxTarget == null) Resize(source.Width, source.Height);

            // 1. TileMax Pass: VELOCITY -> TILEMAX
            _tileMaxShader.SetInt("uVelocityMap", 0); 
            _tileMaxShader.SetVector2i("uSourceSize", new Vector2i(source.Width, source.Height));
            DirectDraw.Blit(_tileMaxTarget, _tileMaxShader, 
                (0, source.Handles[3])
            );

            // 2. NeighborMax Pass: TILEMAX -> NEIGHBORMAX
            _neighborMaxShader.SetInt("uTileMaxMap", 0);
            DirectDraw.Blit(_neighborMaxTarget, _neighborMaxShader, 
                (0, _tileMaxTarget.Handle)
            );

            // 3. Reconstruction Pass: Multiple Inputs -> Destination
            _reconstructShader.SetInt("uColorMap", 0);
            _reconstructShader.SetInt("uDepthMap", 1);
            _reconstructShader.SetInt("uVelocityMap", 2);
            _reconstructShader.SetInt("uNeighborMaxMap", 3);
            _reconstructShader.SetFloat("uShutterAngle", ShutterAngle);
            _reconstructShader.SetFloat("uStrength", Strength);
            _reconstructShader.SetInt("uSampleCount", SampleCount);
            _reconstructShader.SetVector2("uTexelSize", new Vector2(1.0f / source.Width, 1.0f / source.Height));
            _reconstructShader.SetFloat("uNear", Renderer.NearPlane);
            _reconstructShader.SetFloat("uFar", Renderer.FarPlane);
            _reconstructShader.SetInt("uDebugMode", (int)DebugMode);

            DirectDraw.Blit(destination, _reconstructShader, 
                (0, source.Handle), 
                (1, source.DepthHandle), 
                (2, source.Handles[3]), 
                (3, _neighborMaxTarget!.Handle)
            );
        }

        public override void Dispose()
        {
            base.Dispose();
            DisposeTargets();
            _tileMaxShader?.Dispose();
            _neighborMaxShader?.Dispose();
            _reconstructShader?.Dispose();
        }
    }
}
