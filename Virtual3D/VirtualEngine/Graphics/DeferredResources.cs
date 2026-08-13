using System;
using OpenTK.Mathematics;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Deferred GBuffer + related post targets exposed as HAL textures/views.
    /// Backend owns allocation; raster binds only these handles.
    /// </summary>
    public interface IDeferredGBuffer : IDisposable
    {
        uint Width { get; }
        uint Height { get; }
        uint HalfWidth { get; }
        uint HalfHeight { get; }
        uint Epoch { get; }

        Texture Color { get; }
        Texture Albedo { get; }
        Texture Normal { get; }
        Texture Velocity { get; }
        Texture LinearDepth { get; }
        Texture Vis { get; }
        Texture Depth { get; }
        Texture Gtao { get; }
        Texture SdrColor { get; }

        Texture HalfAlbedo { get; }
        Texture HalfNormal { get; }
        Texture HalfVelocity { get; }
        Texture HalfLinearDepth { get; }
        Texture HalfResolveColor { get; }
        Texture HalfLit { get; }

        TextureView ColorView { get; }
        TextureView AlbedoView { get; }
        TextureView NormalView { get; }
        TextureView VelocityView { get; }
        TextureView LinearDepthView { get; }
        TextureView VisView { get; }
        TextureView DepthView { get; }
        TextureView GtaoView { get; }
        TextureView SdrColorView { get; }

        TextureView HalfAlbedoView { get; }
        TextureView HalfNormalView { get; }
        TextureView HalfVelocityView { get; }
        TextureView HalfLinearDepthView { get; }
        TextureView HalfResolveColorView { get; }
        TextureView HalfLitView { get; }

        TextureView? GetLinearDepthMipView(uint mip);
        uint LinearDepthMipCount { get; }
    }

    /// <summary>
    /// Backend-neutral frame resources and services consumed by deferred raster.
    /// </summary>
    public interface IRenderContext
    {
        GraphicsAPI Graphics { get; }
        IDeferredGBuffer GBuffer { get; }

        Sampler LinearSampler { get; }
        Sampler NearestSampler { get; }
        Sampler HiZSampler { get; }

        GPUBuffer? LightBuffer { get; }
        DescriptorSet? TextureTableSet { get; }
        DescriptorSetLayout? TextureTableLayout { get; }

        Matrix4 PrevViewProj { get; set; }
        Matrix4 PrevView { get; set; }
        Vector3 PrevCamPos { get; set; }
        Vector3 CurrentCamPos { get; }

        Fence? GetPostProcessFence(int frameIndex);
        TimelineSemaphore FrameTimelineSemaphore { get; }
        ulong GetRenderFinishedTimelineValue(int frameIndex);

        void ExecuteImmediate(Action<CommandBuffer> record);
        void Resize(uint width, uint height);
    }

    /// <summary>
    /// Backend-neutral raster manager surface for <see cref="Virtual3D.Draw.IGameRenderer"/>.
    /// </summary>
    public interface IRasterManager : IDisposable
    {
        bool SceneHasEmissive { get; }
        void InvalidateResolveCaches();
        void PrewarmGlobalMeshes(Virtual3D.ECS.ECSRegistry registry);
        void WaitForGpuIdle();
    }
}
