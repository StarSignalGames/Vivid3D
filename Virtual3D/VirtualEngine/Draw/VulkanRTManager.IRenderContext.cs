using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics;
using Virtual3D.Graphics.Vulkan;
using GraphicsHal = Virtual3D.Graphics.Graphics;
using HalCommandBuffer = Virtual3D.Graphics.CommandBuffer;
using HalFence = Virtual3D.Graphics.Fence;
using HalSampler = Virtual3D.Graphics.Sampler;
using HalGPUBuffer = Virtual3D.Graphics.GPUBuffer;
using HalDescriptorSet = Virtual3D.Graphics.DescriptorSet;
using HalDescriptorSetLayout = Virtual3D.Graphics.DescriptorSetLayout;
using HalTimelineSemaphore = Virtual3D.Graphics.TimelineSemaphore;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRTManager : IRenderContext
    {
        private DeferredGBufferVK? _deferredGBuffer;
        private HalSampler? _halLinearSampler;
        private HalSampler? _halNearestSampler;
        private HalSampler? _halHiZSampler;
        private HalGPUBuffer? _halLightBuffer;
        private HalDescriptorSet? _halTextureTableSet;
        private HalDescriptorSetLayout? _halTextureTableLayout;
        private HalTimelineSemaphore? _halFrameTimeline;
        private readonly HalFence?[] _halPostProcessFences = new HalFence?[2];
        private ulong _wrappedLightBufferHandle;

        GraphicsAPI IRenderContext.Graphics =>
            Graphics ?? GraphicsHal.API
            ?? throw new InvalidOperationException("Graphics HAL is not attached.");

        public IDeferredGBuffer GBuffer
        {
            get
            {
                EnsureDeferredGBufferSynced();
                return _deferredGBuffer!;
            }
        }

        HalSampler IRenderContext.LinearSampler
        {
            get
            {
                EnsureHalSamplers();
                return _halLinearSampler!;
            }
        }

        HalSampler IRenderContext.NearestSampler
        {
            get
            {
                EnsureHalSamplers();
                return _halNearestSampler!;
            }
        }

        HalSampler IRenderContext.HiZSampler
        {
            get
            {
                EnsureHalSamplers();
                return _halHiZSampler!;
            }
        }

        HalGPUBuffer? IRenderContext.LightBuffer
        {
            get
            {
                RefreshHalLightBuffer();
                return _halLightBuffer;
            }
        }

        HalDescriptorSet? IRenderContext.TextureTableSet
        {
            get
            {
                EnsureHalTextureTable();
                return _halTextureTableSet;
            }
        }

        HalDescriptorSetLayout? IRenderContext.TextureTableLayout
        {
            get
            {
                EnsureHalTextureTable();
                return _halTextureTableLayout;
            }
        }

        Matrix4 IRenderContext.PrevViewProj
        {
            get => PrevViewProj;
            set => PrevViewProj = value;
        }

        Matrix4 IRenderContext.PrevView
        {
            get => PrevView;
            set => PrevView = value;
        }

        Vector3 IRenderContext.PrevCamPos
        {
            get => PrevCamPos;
            set => PrevCamPos = value;
        }

        Vector3 IRenderContext.CurrentCamPos => CurrentCamPos;

        HalFence? IRenderContext.GetPostProcessFence(int frameIndex)
        {
            if ((uint)frameIndex >= 2u) return null;
            var silk = _postProcessFences[frameIndex];
            if (silk.Handle == 0) return null;
            if (_halPostProcessFences[frameIndex] is FenceVK existing && existing.Handle.Handle == silk.Handle)
                return existing;
            if (Graphics is not GraphicsAPIVK api) return null;
            _halPostProcessFences[frameIndex]?.Dispose();
            _halPostProcessFences[frameIndex] = api.WrapFence(silk);
            return _halPostProcessFences[frameIndex];
        }

        HalTimelineSemaphore IRenderContext.FrameTimelineSemaphore
        {
            get
            {
                if (_halFrameTimeline != null) return _halFrameTimeline;
                if (Graphics is not GraphicsAPIVK api)
                    throw new InvalidOperationException("Graphics HAL is not attached.");
                _halFrameTimeline = api.WrapSemaphore(TimelineSemaphore);
                return _halFrameTimeline;
            }
        }

        ulong IRenderContext.GetRenderFinishedTimelineValue(int frameIndex)
            => RenderFinishedTimelineValue(frameIndex);

        void IRenderContext.ExecuteImmediate(Action<HalCommandBuffer> record)
        {
            if (Graphics is not GraphicsAPIVK api)
                throw new InvalidOperationException("Graphics HAL is not attached.");
            ExecuteOneTimeCommands(cmd =>
            {
                var wrapped = new CommandBufferVK(api, cmd);
                record(wrapped);
            });
        }

        void IRenderContext.Resize(uint width, uint height)
            => Resize((int)width, (int)height);

        internal void EnsureDeferredGBufferSynced()
        {
            if (Graphics is not GraphicsAPIVK api) return;
            if (_deferredGBuffer == null)
                _deferredGBuffer = new DeferredGBufferVK(api);
            if (_deferredGBuffer.Epoch != RenderTargetEpoch || _deferredGBuffer.Width == 0)
                _deferredGBuffer.SyncFrom(this);
        }

        private void EnsureHalSamplers()
        {
            if (_halLinearSampler != null) return;
            if (Graphics is not GraphicsAPIVK api) return;
            _halLinearSampler = SamplerVK.WrapExisting(api.Context, Sampler);
            _halNearestSampler = SamplerVK.WrapExisting(api.Context, NearestSampler);
            _halHiZSampler = SamplerVK.WrapExisting(api.Context, HiZSampler);
        }

        private void EnsureHalTextureTable()
        {
            if (Graphics is not GraphicsAPIVK api) return;
            if (_halTextureTableLayout == null && TextureDescriptorSetLayout.Handle != 0)
                _halTextureTableLayout = DescriptorSetLayoutVK.WrapExisting(api.Context, TextureDescriptorSetLayout);
            if (_halTextureTableSet == null && TextureDescriptorSet.Handle != 0)
                _halTextureTableSet = DescriptorSetVK.WrapExisting(TextureDescriptorSet);
        }

        private void RefreshHalLightBuffer()
        {
            if (Graphics is not GraphicsAPIVK api || LightBuffer == null) return;
            ulong handle = LightBuffer.Buffer.Handle;
            if (_halLightBuffer != null && _wrappedLightBufferHandle == handle) return;
            _halLightBuffer?.Dispose();
            _halLightBuffer = GPUBufferVK.WrapExisting(api, LightBuffer, GPUBufferUsage.Uniform, GPUMemoryUsage.HostVisible,
                GPUBufferUsageFlags.Storage | GPUBufferUsageFlags.ShaderDeviceAddress);
            _wrappedLightBufferHandle = handle;
        }

        internal void DisposeRenderContextHal()
        {
            _deferredGBuffer?.Dispose();
            _deferredGBuffer = null;
            _halLinearSampler?.Dispose();
            _halNearestSampler?.Dispose();
            _halHiZSampler?.Dispose();
            _halLinearSampler = null;
            _halNearestSampler = null;
            _halHiZSampler = null;
            _halLightBuffer?.Dispose();
            _halLightBuffer = null;
            _halTextureTableSet = null;
            _halTextureTableLayout?.Dispose();
            _halTextureTableLayout = null;
            _halFrameTimeline?.Dispose();
            _halFrameTimeline = null;
            for (int i = 0; i < _halPostProcessFences.Length; i++)
            {
                _halPostProcessFences[i]?.Dispose();
                _halPostProcessFences[i] = null;
            }
        }
    }
}
