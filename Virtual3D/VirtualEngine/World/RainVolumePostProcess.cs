using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>Distance rain haze. Ground impacts are wetness + raindrop refraction in the puddle pass.</summary>
    public class RainVolumePostProcess : PostProcess
    {
        public override string Name => "Rain Volume";

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
        }

        public override void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            var gpu = RainWeatherGpu.Current
                ?? GameRenderer.Current?.RasterManager?.RainGpu;
            if (gpu == null || !gpu.Ready || !RainWeatherSettings.WantsVolumeHaze)
            {
                RainWeatherGpu.CopyColor(rt, cmd, sourceImage, dstImage);
                return;
            }

            rt.TransitionPublicImageLayout(cmd, sourceImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);
            rt.TransitionPublicImageLayout(cmd, dstImage, Format.R16G16B16A16Sfloat, ImageLayout.General, ImageLayout.General);

            // Matrices are overridden inside RecordVolume from SetPuddleFrame (depth-matched).
            var view = camera.GetViewMatrix();
            var proj = camera.GetProjectionMatrix();
            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1);
            var invViewProj = Matrix4.Invert(view * (proj * zRemap));
            var camPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            Vector3 wind = RainWeatherSettings.Wind;
            Vector3 rainDir = new Vector3(wind.X, -RainWeatherSettings.LiveFallSpeed, wind.Z);
            ImageView depthView = gpu.VolumeDepthViewForCurrentSlot();
            if (depthView.Handle == 0)
                depthView = rt.MainDepthView;
            gpu.RecordVolume(
                cmd,
                sourceView,
                depthView,
                dstImage,
                dstView,
                invViewProj,
                new Vector2(rt.RenderWidth, rt.RenderHeight),
                camPos,
                rainDir,
                ResolveLightDir(),
                cameraSheltered: false);
        }

        private static Vector3 ResolveLightDir()
        {
            var graph = CurrentScene.Graph;
            if (graph != null)
            {
                foreach (var root in graph.Roots)
                {
                    Vector3 found = default;
                    if (WalkLight(root, ref found))
                        return found;
                }
            }
            return new Vector3(0.22f, 0.88f, 0.35f);
        }

        private static bool WalkLight(GraphNode node, ref Vector3 dir)
        {
            var light = node.GetComponent<GameLight3D>();
            if (light != null && light.Type == Light3DType.Directional)
            {
                Vector3 d = light.Direction;
                if (d.LengthSquared > 1e-8f)
                {
                    dir = d.Normalized();
                    return true;
                }
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn && WalkLight(gn, ref dir))
                    return true;
            }
            return false;
        }
    }
}
