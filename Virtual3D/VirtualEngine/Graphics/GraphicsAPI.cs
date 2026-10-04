using System;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Abstract graphics driver: lifecycle, presentation, resource factories, and submit.
    /// Concrete backends: <see cref="Vulkan.GraphicsAPIVK"/>, <see cref="DX12.GraphicsAPIDX12"/>.
    /// </summary>
    public abstract unsafe class GraphicsAPI : IDisposable
    {
        public abstract GraphicsBackend Backend { get; }

        /// <summary>Logical device / ID3D12Device* as a raw pointer for FFI.</summary>
        public abstract nint DeviceHandle { get; }

        /// <summary>Instance / DXGI factory handle when applicable; zero for DX12 device-only paths.</summary>
        public abstract nint InstanceHandle { get; }

        public abstract uint FramebufferWidth { get; }
        public abstract uint FramebufferHeight { get; }
        public abstract uint MaxFramesInFlight { get; }
        public abstract uint CurrentFrameIndex { get; }

        public abstract GraphicsDeviceCaps Caps { get; }
        public abstract bool HasAsyncCompute { get; }
        public abstract FrameTimeline FrameSync { get; }

        /// <summary>
        /// Current swapchain / backbuffer color target for Draw2D (valid between BeginFrame and EndFrame).
        /// </summary>
        public abstract ColorTargetInfo CurrentColorTarget { get; }

        /// <summary>
        /// Peek the swapchain color target for an already-acquired image
        /// (e.g. when LightWindow owns acquire/present).
        /// </summary>
        public abstract ColorTargetInfo GetSwapchainColorTarget(uint imageIndex);

        public abstract void Initialize(NativeWindowHandle window, in SwapchainDesc swapchain);

        public virtual void AttachExisting()
            => throw new NotSupportedException($"{Backend} does not support AttachExisting.");

        public abstract void ResizeSwapchain(uint width, uint height);
        public abstract bool BeginFrame();

        /// <summary>Simple Draw2D submit (no timeline waits).</summary>
        public abstract void Submit(CommandBuffer commandBuffer);

        /// <summary>Full submit with queue selection, fence, and timeline waits/signals.</summary>
        public abstract void Submit(in SubmitInfo info);

        public abstract void EndFrame();
        public abstract void WaitIdle();
        public abstract void WaitFence(Fence fence, ulong timeoutNs = ulong.MaxValue);
        /// <summary>Non-blocking fence poll. Returns true when the fence is signaled.</summary>
        public abstract bool IsFenceSignaled(Fence fence);
        public abstract void ResetFence(Fence fence);
        public abstract void WaitTimeline(TimelineSemaphore semaphore, ulong value);

        /// <summary>One-shot transfer / init commands (blocks until complete via full device idle).</summary>
        public abstract void ExecuteImmediate(QueueKind queue, Action<CommandBuffer> record);

        /// <summary>
        /// Record + submit on the compute (or given) queue and wait only on that submission's
        /// CPU fence — does <b>not</b> call <see cref="WaitIdle"/>. Use for same-frame GPU pick.
        /// </summary>
        public abstract void ExecuteComputeAndWait(Action<CommandBuffer> record, QueueKind queue = QueueKind.Compute);

        // --- Draw2D convenience factories ---

        public abstract CommandBuffer CreateCommandBuffer();
        public abstract GPUBuffer CreateBuffer(ulong sizeBytes, GPUBufferUsage usage, GPUMemoryUsage memory);
        public abstract Texture CreateTexture2D(uint width, uint height);
        public abstract PipelineState Create2DPipeline(PipelineKind2D kind);

        /// <summary>
        /// Create a Draw2D pipeline with an explicit rasterization sample count (Vulkan MSAA GUI path).
        /// Default implementation ignores <paramref name="sampleCount"/> and returns the 1× pipeline.
        /// </summary>
        public virtual PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount)
            => Create2DPipeline(kind);

        /// <summary>
        /// Create a Draw2D pipeline. When <paramref name="premultipliedAlpha"/> is true, blend is
        /// One / OneMinusSrcAlpha (correct for compositing an already-blended offscreen GUI).
        /// </summary>
        public virtual PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount, bool premultipliedAlpha)
            => Create2DPipeline(kind, sampleCount, premultipliedAlpha, opaqueReplace: false);

        /// <summary>
        /// Create a Draw2D pipeline. <paramref name="opaqueReplace"/> uses One/Zero (ignore dest) so
        /// RGB from a backdrop copy is preserved even when swapchain alpha is 0.
        /// </summary>
        public virtual PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount, bool premultipliedAlpha, bool opaqueReplace)
            => Create2DPipeline(kind, sampleCount);

        // --- 3D factories ---

        public abstract GPUBuffer CreateBuffer(in BufferDesc desc);
        public abstract Texture CreateTexture(in TextureDesc desc);
        public abstract TextureView CreateTextureView(Texture texture, in TextureViewDesc desc);
        public abstract Sampler CreateSampler(in SamplerDesc desc);
        public abstract Fence CreateFence(in FenceDesc desc);
        public abstract TimelineSemaphore CreateTimelineSemaphore();
        public abstract CommandPool CreateCommandPool(QueueKind queue, bool resettable = true);

        public abstract ShaderModule CreateShaderModule(ReadOnlySpan<byte> bytecode);
        public abstract DescriptorSetLayout CreateDescriptorSetLayout(ReadOnlySpan<DescriptorBinding> bindings);
        public virtual DescriptorSetLayout CreateDescriptorSetLayout(in DescriptorSetLayoutDesc desc)
            => CreateDescriptorSetLayout(desc.Bindings ?? Array.Empty<DescriptorBinding>());
        public abstract DescriptorPool CreateDescriptorPool(in DescriptorPoolDesc desc);
        public abstract void UpdateDescriptorSet(DescriptorSet set, ReadOnlySpan<DescriptorWrite> writes);

        public abstract PipelineState CreateGraphicsPipeline(in GraphicsPipelineDesc desc);
        public abstract PipelineState CreateComputePipeline(in ComputePipelineDesc desc);

        public abstract void Dispose();
    }
}
