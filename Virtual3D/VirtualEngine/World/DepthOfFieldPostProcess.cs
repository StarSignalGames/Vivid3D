using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using System.IO;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Vulkan;

namespace Virtual3D.World
{
    public enum DoFDebugMode { None, CoCOnly, BlurredOnly }

    public class DepthOfFieldPostProcess : PostProcess
    {
        private Shader? _cocShader;
        private Shader? _dilateShader;
        private Shader? _blur1DShader;
        private Shader? _bokehShader;
        private Shader? _combineShader;
        private Shader? _downsampleShader;

        private RenderTarget2D? _cocTarget;
        private RenderTarget2D? _dilatedCocTarget;
        private RenderTarget2D? _downsampleTarget;
        private RenderTarget2D? _blurTargetA;
        private RenderTarget2D? _blurTargetB;

        public override string Name => "Depth of Field";

        public float FocusPoint { get; set; } = 12.0f;
        private float _focusRange = 4.0f;
        public float FocusRange 
        { 
            get => _focusRange; 
            set => _focusRange = Math.Max(1e-4f, value); 
        }
        public float BlurAmount { get; set; } = 25.0f;
        public DoFDebugMode DebugMode { get; set; } = DoFDebugMode.None;

        public DepthOfFieldPostProcess()
        {
            Enabled = true;
            LoadShaders();
        }

        // Vulkan path: the engine's camera depth-of-field pass (CameraDepthOfFieldPass) does the work. This effect
        // supplies its own focus settings to that pass for the duration of one apply, then restores the camera.
        private Draw.CameraDepthOfFieldPass? _vkPass;

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView,
            Image dstImage, ImageView dstView, CameraComponent camera)
        {
            if (!Enabled || camera == null)
                return;

            _vkPass ??= new Draw.CameraDepthOfFieldPass();

            bool savedEnabled = camera.EnableDepthOfField;
            float savedIntensity = camera.DoFIntensity;
            float savedDistance = camera.FocusDistance;
            float savedRange = camera.FocusRange;
            float savedBlur = camera.MaxBlurSize;
            try
            {
                camera.EnableDepthOfField = true;
                camera.DoFIntensity = 1f;
                camera.FocusDistance = FocusPoint;
                camera.FocusRange = FocusRange;
                camera.MaxBlurSize = BlurAmount;
                _vkPass.Apply(rt, cmd, sourceImage, sourceView, dstImage, dstView, camera, rt.PostProcessFrameIndex & 1);
            }
            finally
            {
                camera.EnableDepthOfField = savedEnabled;
                camera.DoFIntensity = savedIntensity;
                camera.FocusDistance = savedDistance;
                camera.FocusRange = savedRange;
                camera.MaxBlurSize = savedBlur;
            }
        }


        private void LoadShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ppVert = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            
            // Re-use engine paths similar to other post-processes
            _cocShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_coc.frag"));
            _dilateShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_dilate.frag"));
            _downsampleShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_downsample.frag"));
            _blur1DShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_blur_1d.frag"));
            _bokehShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_bokeh.frag"));
            _combineShader = new Shader(ppVert, System.IO.Path.Combine(baseDir, "Shaders/dof_combine.frag"));
        }

        public override void Resize(int width, int height)
        {
            DisposeTargets();
            
            _cocTarget = new RenderTarget2D(width, height, PixelInternalFormat.Rg16f);
            _dilatedCocTarget = new RenderTarget2D(width, height, PixelInternalFormat.Rg16f);
            
            _downsampleTarget = new RenderTarget2D(width / 2, height / 2, PixelInternalFormat.Rgba16f);
            _blurTargetA = new RenderTarget2D(width / 2, height / 2, PixelInternalFormat.Rgba16f);
            _blurTargetB = new RenderTarget2D(width / 2, height / 2, PixelInternalFormat.Rgba16f);
        }

        private void DisposeTargets()
        {
            _cocTarget?.Dispose();
            _dilatedCocTarget?.Dispose();
            _downsampleTarget?.Dispose();
            _blurTargetA?.Dispose();
            _blurTargetB?.Dispose();
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_cocShader == null || _downsampleTarget == null || destination == null) return;
            if (_cocTarget == null) Resize(source.Width, source.Height);

            // 1. Generate CoC Mask (DIAGNOSTIC RED)
            renderer.PushRenderTarget(_cocTarget!);
            GL.ClearColor(1, 0, 0, 1); // Force Red clear for diagnostic visibility
            GL.Clear(ClearBufferMask.ColorBufferBit);
            
            renderer.Begin();
            renderer.SetShader(_cocShader);
            // Even if shader is forced to red, we still bind to check for errors
            SetUnit(1, Renderer.GBuffer.DepthHandle, _cocShader, "uDepthMap");
            renderer.DrawFBOToScreen(source);
            renderer.End();
            renderer.PopRenderTarget();

            // 2. Dilate CoC Mask
            renderer.PushRenderTarget(_dilatedCocTarget!);
            GL.ClearColor(0, 0, 0, 0); 
            GL.Clear(ClearBufferMask.ColorBufferBit);
            renderer.Begin();
            renderer.SetShader(_dilateShader!);
            _dilateShader!.SetVector2("uTexelSize", new Vector2(1.0f / _cocTarget!.Width, 1.0f / _cocTarget!.Height));
            renderer.DrawFBOToScreen(_cocTarget!);
            renderer.End();
            renderer.PopRenderTarget();

            // 3. Downsample Source Color
            renderer.PushRenderTarget(_downsampleTarget!);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            renderer.Begin();
            renderer.SetShader(_downsampleShader!);
            renderer.DrawFBOToScreen(source);
            renderer.End();
            renderer.PopRenderTarget();

            // 4. Hexagonal Blur (3 Passes)
            performPass(renderer, _downsampleTarget!, _blurTargetA!, new Vector2(1.0f, 0.0f));
            performPass(renderer, _blurTargetA!, _blurTargetB!, new Vector2(0.5f, 0.866f));
            performPass(renderer, _blurTargetB!, _blurTargetA!, new Vector2(-0.5f, 0.866f));

            // 5. Final Composition
            if (DebugMode == DoFDebugMode.CoCOnly) {
                renderer.DrawFBOToFBO(_dilatedCocTarget!, destination);
            } else if (DebugMode == DoFDebugMode.BlurredOnly) {
                renderer.DrawFBOToFBO(_blurTargetA!, destination);
            } else {
                renderer.PushRenderTarget(destination);
                // No clear here, we overwrite.
                renderer.Begin();
                renderer.SetShader(_combineShader!);
                SetUnit(1, _blurTargetA!.Handle, _combineShader!, "uBlurredMap");
                SetUnit(2, _dilatedCocTarget!.Handle, _combineShader!, "uCocMap");
                _combineShader!.SetInt("uBlurredMap", 1);
                _combineShader!.SetInt("uCocMap", 2);
                renderer.DrawFBOToScreen(source);
                renderer.End();
                renderer.PopRenderTarget();
            }
        }

        private void performPass(Draw2D renderer, RenderTarget2D src, RenderTarget2D dst, Vector2 direction)
        {
            renderer.PushRenderTarget(dst);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            renderer.Begin();
            renderer.SetShader(_blur1DShader!);
            
            SetUnit(1, _dilatedCocTarget!.Handle, _blur1DShader!, "uCocMap");
            _blur1DShader!.SetInt("uCocMap", 1);
            _blur1DShader!.SetVector2("uDirection", direction);
            _blur1DShader!.SetFloat("uBlurAmount", BlurAmount);
            _blur1DShader!.SetVector2("uTexelSize", new Vector2(1.0f / src.Width, 1.0f / src.Height));
            
            renderer.DrawFBOToScreen(src);
            renderer.End();
            renderer.PopRenderTarget();
        }

        private void SetUnit(int unit, int handle, Shader shader, string name)
        {
            GL.ActiveTexture(TextureUnit.Texture0 + unit);
            GL.BindTexture(TextureTarget.Texture2D, handle);
            shader.SetInt(name, unit);
        }

        public override void Dispose()
        {
            base.Dispose();
            _vkPass?.Dispose();
            _vkPass = null;
            DisposeTargets();
            _cocShader?.Dispose();
            _dilateShader?.Dispose();
            _downsampleShader?.Dispose();
            _blur1DShader?.Dispose();
            _bokehShader?.Dispose();
            _combineShader?.Dispose();
        }
    }
}
