using System;
using System.ComponentModel;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;

namespace Virtual3D.World
{
    public enum AcesTonePreset
    {
        Natural,
        Vivid,
        CinematicCool,
        GoldenHour,
        DarkAndMoody,
        BleachBypass,
        Custom
    }

    /// <summary>
    /// Hollywood-style ACES tone mapper with per-scene exposure, contrast and saturation.
    /// Choosable post-process only — the renderer does not apply the ACES film curve unless
    /// this PP is enabled. When off, present uses a linear HDR→SDR resolve.
    /// </summary>
    public class AcesTonemapPostProcess : PostProcess
    {
        public override string Name => "ACES Tone Mapping";

        private AcesTonePreset _preset = AcesTonePreset.Natural;
        private float _exposure = 1.0f;
        private float _contrast = 1.0f;
        private float _saturation = 1.0f;
        private bool _applyingPreset;

        [Category("Tone Mapping")]
        [Description("Named look that sets Exposure, Contrast and Saturation.")]
        public AcesTonePreset Preset
        {
            get => _preset;
            set
            {
                _preset = value;
                if (value != AcesTonePreset.Custom)
                    ApplyPresetValues(value);
            }
        }

        [Category("Tone Mapping")]
        [Description("Overall scene brightness multiplier. >1 brightens, <1 darkens.")]
        public float Exposure
        {
            get => _exposure;
            set
            {
                if (Math.Abs(_exposure - value) < 1e-5f) { _exposure = value; return; }
                _exposure = value;
                if (!_applyingPreset)
                    _preset = AcesTonePreset.Custom;
            }
        }

        [Category("Tone Mapping")]
        [Description("Mid-tone contrast curve. 1 = neutral, <1 washes out, >1 punches mid-tones.")]
        public float Contrast
        {
            get => _contrast;
            set
            {
                if (Math.Abs(_contrast - value) < 1e-5f) { _contrast = value; return; }
                _contrast = value;
                if (!_applyingPreset)
                    _preset = AcesTonePreset.Custom;
            }
        }

        [Category("Tone Mapping")]
        [Description("Colour saturation. 1 = neutral, 0 = greyscale, >1 more vivid.")]
        public float Saturation
        {
            get => _saturation;
            set
            {
                if (Math.Abs(_saturation - value) < 1e-5f) { _saturation = value; return; }
                _saturation = value;
                if (!_applyingPreset)
                    _preset = AcesTonePreset.Custom;
            }
        }

        private void ApplyPresetValues(AcesTonePreset preset)
        {
            _applyingPreset = true;
            try
            {
                switch (preset)
                {
                    case AcesTonePreset.Natural:
                        _exposure = 1.0f; _contrast = 1.00f; _saturation = 1.00f; break;
                    case AcesTonePreset.Vivid:
                        _exposure = 1.1f; _contrast = 1.05f; _saturation = 1.30f; break;
                    case AcesTonePreset.CinematicCool:
                        _exposure = 0.9f; _contrast = 1.10f; _saturation = 0.85f; break;
                    case AcesTonePreset.GoldenHour:
                        _exposure = 1.2f; _contrast = 0.95f; _saturation = 1.20f; break;
                    case AcesTonePreset.DarkAndMoody:
                        _exposure = 0.7f; _contrast = 1.20f; _saturation = 0.80f; break;
                    case AcesTonePreset.BleachBypass:
                        _exposure = 0.8f; _contrast = 1.40f; _saturation = 0.50f; break;
                }
            }
            finally
            {
                _applyingPreset = false;
            }
        }

        private Shader? _shader;

        private void EnsureGlShader()
        {
            if (_shader != null) return;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = System.IO.Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string fragPath = System.IO.Path.Combine(baseDir, "Shaders/pp_aces_tonemap.frag");
            _shader = new Shader(vertPath, fragPath);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            EnsureGlShader();
            if (_shader == null) return;

            if (destination != null) renderer.PushRenderTarget(destination);

            renderer.Begin();
            renderer.SetShader(_shader);
            _shader.SetFloat("uExposure",   Exposure);
            _shader.SetFloat("uContrast",   Contrast);
            _shader.SetFloat("uSaturation", Saturation);
            _shader.SetInt("texture0", 0);
            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null) renderer.PopRenderTarget();
        }

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            // HDR ping-pong args are unused — ACES reads the scene HDR target and writes MainSdr.
            if (GameRenderer.Current?.RasterManager is VulkanRasterManager raster)
                raster.RenderToneMapAfterPostProcessing(cmd, Exposure, Contrast, Saturation);
        }

        public override void Dispose()
        {
            _shader?.Dispose();
            _shader = null;
        }
    }
}
