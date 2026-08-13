using System;
using System.ComponentModel;
using Virtual3D.Draw;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public class OutlinePostProcess : PostProcess
    {
        public override string Name => "Outline";

        [Category("Outline")]
        [Description("The color of the outline.")]
        public Vector4 Color { get; set; } = new Vector4(0, 1, 0, 1);

        [Category("Outline")]
        [Description("Width of the outline in screen pixels.")]
        [Range(0.0f, 20.0f)]
        public float Width { get; set; } = 2.0f;

        [Category("Outline")]
        [Description("If enabled, outlines all sprites in the scene instead of just the selection.")]
        public bool FullScene { get; set; } = false;

        private Shader? _maskShader;
        private Shader? _outlineShader;
        private RenderTarget2D? _maskTarget;

        public OutlinePostProcess()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string maskFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_outline_mask.frag");
            string outlineFragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_outline.frag");

            _maskShader = new Shader(vertPath, maskFragPath);
            _outlineShader = new Shader(vertPath, outlineFragPath);
        }

        public override void Resize(int width, int height)
        {
            _maskTarget?.Dispose();
            _maskTarget = new RenderTarget2D(width, height);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_maskTarget == null || _maskShader == null || _outlineShader == null || maskRequest == null)
            {
                // Fallback: Copy source to destination
                renderer.DrawFBOToFBO(source, destination);
                return;
            }

            // 1. Render the Mask
            renderer.PushRenderTarget(_maskTarget);
            OpenTK.Graphics.OpenGL4.GL.ClearColor(0, 0, 0, 0);
            OpenTK.Graphics.OpenGL4.GL.Clear(OpenTK.Graphics.OpenGL4.ClearBufferMask.ColorBufferBit);

            renderer.Begin();
            renderer.SetShader(_maskShader);
            
            // Invoke the callback to draw sprites into this target
            maskRequest(renderer, FullScene ? "Sprites_Full" : "Sprites_Selected");
            
            renderer.End();
            renderer.PopRenderTarget();

            // 2. Apply Outline Shader
            if (destination != null) renderer.PushRenderTarget(destination);
            renderer.Begin();
            renderer.SetShader(_outlineShader);
            
            _outlineShader.SetVector4("uOutlineColor", Color);
            _outlineShader.SetFloat("uWidth", Width);

            // Bind Mask to texture unit 1
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _maskTarget.Handle);
            _outlineShader.SetInt("texture0", 0);
            _outlineShader.SetInt("texture1", 1);

            renderer.DrawFBOToScreen(source);
            renderer.End();
            if (destination != null) renderer.PopRenderTarget();
            
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override void Dispose()
        {
            _maskShader?.Dispose();
            _outlineShader?.Dispose();
            _maskTarget?.Dispose();
        }
    }
}
