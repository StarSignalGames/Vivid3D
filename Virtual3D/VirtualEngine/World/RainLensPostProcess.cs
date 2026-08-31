using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;

namespace Virtual3D.World
{
    /// <summary>Sparse refractive rain flecks on the lens (MGS2-style).</summary>
    public class RainLensPostProcess : PostProcess
    {
        public override string Name => "Rain Lens Flecks";

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
        }

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            var gpu = RainWeatherGpu.Current
                ?? GameRenderer.Current?.RasterManager?.RainGpu;
            if (gpu == null || !gpu.Ready || !RainWeatherSettings.LensFlecks || RainWeatherSettings.LiveIntensity < 0.02f)
            {
                RainWeatherGpu.CopyColor(rt, cmd, sourceImage, dstImage);
                return;
            }

            rt.TransitionPublicImageLayout(cmd, sourceImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            rt.TransitionPublicImageLayout(cmd, dstImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);

            var cam = camera.Owner;
            float lookUp = 0f;
            if (cam != null)
            {
                var fwd = cam.Forward;
                lookUp = Math.Clamp(fwd.Y * 1.4f, 0f, 1f);
            }

            gpu.RecordLens(cmd, sourceView, dstImage, dstView,
                new OpenTK.Mathematics.Vector2(rt.RenderWidth, rt.RenderHeight), lookUp,
                cam?.WorldPosition ?? OpenTK.Mathematics.Vector3.Zero);
        }
    }
}
