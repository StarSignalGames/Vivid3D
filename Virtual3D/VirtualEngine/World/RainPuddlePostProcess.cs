using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;

namespace Virtual3D.World
{
    /// <summary>Camera-local auto puddles: world-space noise patches on rain-hit ground, with procedural ripples.</summary>
    public class RainPuddlePostProcess : PostProcess
    {
        public override string Name => "Rain Puddles";

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
        }

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            var gpu = RainWeatherGpu.Current
                ?? GameRenderer.Current?.RasterManager?.RainGpu;
            if (gpu == null || !gpu.Ready || (RainWeatherSettings.LiveIntensity < 0.02f && RainWeatherSettings.Wetness < 0.02f))
            {
                RainWeatherGpu.CopyColor(rt, cmd, sourceImage, dstImage);
                return;
            }

            var view = camera.GetViewMatrix();
            var proj = camera.GetProjectionMatrix();
            var zRemap = new OpenTK.Mathematics.Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1);
            var vulkanProj = proj * zRemap;
            var viewProj = view * vulkanProj;
            var invViewProj = OpenTK.Mathematics.Matrix4.Invert(viewProj);
            var camPos = camera.Owner?.WorldPosition ?? OpenTK.Mathematics.Vector3.Zero;
            bool ssrOn = GameRenderer.EnableCinematicSSR
                || (GameRenderer.PostProcesses != null && GameRenderer.PostProcesses.Exists(p => p is CinematicSSR { Enabled: true }));
            gpu.RecordPuddle(cmd, sourceImage, sourceView, dstImage, dstView, viewProj, invViewProj, camPos,
                rt.MainDepthView,
                new OpenTK.Mathematics.Vector2(rt.RenderWidth, rt.RenderHeight),
                ssrOn);
        }
    }
}
