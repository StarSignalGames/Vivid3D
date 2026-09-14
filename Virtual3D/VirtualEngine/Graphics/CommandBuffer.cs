using System;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Abstract GPU command buffer. Implementations wrap VkCommandBuffer / ID3D12GraphicsCommandList.
    /// Methods are allocation-free; prefer stack / span inputs in hot paths.
    /// </summary>
    public abstract unsafe class CommandBuffer : IDisposable
    {
        /// <summary>Raw native handle (VkCommandBuffer / ID3D12GraphicsCommandList*).</summary>
        public abstract nint NativeHandle { get; }

        public abstract void Begin();
        public abstract void End();

        /// <summary>
        /// Begin a single-color dynamic render pass (Draw2D convenience).
        /// </summary>
        public abstract void BeginColorPass(in ColorTargetInfo target, bool clear, float clearR, float clearG, float clearB, float clearA);

        public abstract void EndColorPass();

        /// <summary>Multi-attachment dynamic rendering (3D path).</summary>
        public abstract void BeginRendering(in RenderPassDesc pass);
        public abstract void EndRendering();

        public abstract void SetViewport(in Viewport viewport);
        public abstract void SetScissor(in ScissorRect scissor);
        public abstract void SetDepthTestEnable(bool enable);
        public abstract void SetDepthWriteEnable(bool enable);
        public abstract void SetCullMode(CullMode mode);

        public abstract void BindPipeline(PipelineState pipeline);
        public abstract void BindComputePipeline(PipelineState pipeline);

        public abstract void BindDescriptorSet(PipelineBindPoint point, PipelineState layoutOwner, uint setIndex, DescriptorSet set);
        public abstract void BindDescriptorSets(PipelineBindPoint point, PipelineState layoutOwner, uint firstSet, ReadOnlySpan<DescriptorSet> sets);

        /// <summary>Bind a vertex buffer at binding slot 0.</summary>
        public abstract void BindVertexBuffer(GPUBuffer buffer, ulong offset = 0);

        public abstract void BindVertexBuffer(uint slot, GPUBuffer buffer, ulong offset);

        public abstract void BindIndexBuffer(GPUBuffer buffer, ulong offset = 0);
        public abstract void BindIndexBuffer(GPUBuffer buffer, ulong offset, IndexType indexType);

        /// <summary>Bind a sampled texture for the active 2D pipeline (slot 0).</summary>
        public abstract void BindTexture(Texture texture, uint slot = 0);

        public abstract void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0);
        public abstract void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0);
        public abstract void DrawIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride);
        public abstract void DrawIndexedIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride);
        public abstract void DrawIndexedIndirectCount(GPUBuffer buffer, ulong offset, GPUBuffer countBuffer, ulong countOffset, uint maxDrawCount, uint stride);
        public abstract void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ);

        public abstract void PushConstants(uint offsetBytes, uint sizeBytes, void* data);
        public abstract void PushConstants(ShaderStage stages, uint offsetBytes, uint sizeBytes, void* data);
        public abstract void PushConstants(PipelineState layoutOwner, ShaderStage stages, uint offset, uint size, void* data);

        public abstract void PipelineBarrier(ReadOnlySpan<Barrier> barriers);
        public abstract void TransitionTexture(Texture texture, ResourceState before, ResourceState after, uint baseMip = 0, uint mipCount = 1);
        public abstract void CopyBuffer(GPUBuffer src, GPUBuffer dst, ulong srcOffset, ulong dstOffset, ulong size);
        public abstract void FillBuffer(GPUBuffer buffer, ulong offset, ulong size, uint data);
        public abstract void CopyBufferToTexture(GPUBuffer src, Texture dst, uint width, uint height, uint depth = 1, ulong srcOffset = 0, uint mipLevel = 0);
        public abstract void CopyTextureRegion(Texture src, ResourceState srcState, Texture dst, ResourceState dstState, int srcX, int srcY, int dstX, int dstY, uint width, uint height);

        /// <summary>
        /// Copy one mip/array-slice subresource from <paramref name="src"/> into <paramref name="dst"/>.
        /// Used by cubemap mip generation when whole-resource barriers prevent in-place SRV+UAV.
        /// </summary>
        public virtual void CopyTextureSubresource(Texture src, uint srcMip, uint srcLayer, Texture dst, uint dstMip, uint dstLayer)
            => throw new NotSupportedException($"{GetType().Name} does not support CopyTextureSubresource.");

        public abstract void BlitTexture(Texture src, Texture dst, ResourceState srcState, ResourceState dstState);
        public abstract void ClearColorTexture(TextureView view, in ClearValue clear);
        public abstract void ClearDepthTexture(TextureView view, float depth);

        /// <summary>
        /// Clear a depth/stencil image by native handle (transitional for RT-owned images).
        /// </summary>
        public abstract void ClearDepthImage(nint imageHandle, ResourceState layout, float depth, uint baseArrayLayer = 0, uint layerCount = 1);

        /// <summary>
        /// Transition a native image handle (transitional for RT-owned images not yet wrapped as Texture).
        /// </summary>
        public abstract void TransitionImage(nint imageHandle, ResourceState before, ResourceState after, bool depthAspect = false, uint baseMip = 0, uint mipCount = 1, uint baseLayer = 0, uint layerCount = 1);

        /// <summary>Global memory barrier between pipeline stages.</summary>
        public abstract void MemoryBarrier(PipelineStageMask srcStages, PipelineStageMask dstStages, ResourceState before, ResourceState after);

        /// <summary>Clear the current depth attachment inside an active render pass.</summary>
        public abstract void ClearDepthAttachment(float depth, int x = 0, int y = 0, int width = -1, int height = -1);

        public abstract void ResetQueryPool(nint queryPoolHandle, uint firstQuery, uint queryCount);
        public abstract void WriteTimestamp(PipelineStageMask stage, nint queryPoolHandle, uint query);

        /// <summary>
        /// Drop cached pipeline / VBO / texture binds. Call after recording graphics state
        /// outside this command buffer (e.g. raw Vulkan <c>GameVideo.DrawVideo</c>) so the next
        /// <see cref="BindPipeline"/> actually rebinds instead of no-opping.
        /// </summary>
        public virtual void InvalidateGraphicsBindings() { }

        public abstract void Dispose();
    }
}
