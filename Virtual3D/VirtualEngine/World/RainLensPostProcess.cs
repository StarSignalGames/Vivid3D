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
            float facing = 0.5f;
            if (cam != null)
            {
                // 0 looking down, 0.5 horizon, 1 looking up — scales spawn chance.
                facing = Math.Clamp(0.5f * (1f + cam.Forward.Y), 0f, 1f);
            }

            if (facing < 0.02f)
            {
                RainWeatherGpu.CopyColor(rt, cmd, sourceImage, dstImage);
                return;
            }

            gpu.RecordLens(cmd, sourceView, dstImage, dstView,
                new OpenTK.Mathematics.Vector2(rt.RenderWidth, rt.RenderHeight), facing,
                cam?.WorldPosition ?? OpenTK.Mathematics.Vector3.Zero);
        }
    }
}
