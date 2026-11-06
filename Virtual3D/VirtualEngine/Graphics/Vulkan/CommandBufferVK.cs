using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using VkCmdBuf = Silk.NET.Vulkan.CommandBuffer;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan command buffer wrapping <see cref="VulkanCommandBuffer"/> with Draw2D recording helpers.
    /// </summary>
    public unsafe sealed class CommandBufferVK : CommandBuffer
    {
        private readonly GraphicsAPIVK _api;
        private readonly VulkanCommandBuffer _cmd;
        private readonly bool _ownsCommandBuffer;
        private bool _recording;
        private bool _inColorPass;
        private bool _disposed;

        public bool IsRecording => _recording;

        private PipelineStateVK? _boundPipeline;
        private GPUBufferVK? _boundVbo;
        private ulong _boundVboOffset = ulong.MaxValue;
        private TextureVK? _boundTexture;

        public override nint NativeHandle => (nint)(long)_cmd.Handle.Handle;

        internal VkCmdBuf VkHandle => _cmd.Handle;
        internal VulkanCommandBuffer Inner => _cmd;

        internal CommandBufferVK(GraphicsAPIVK api, VulkanCommandBuffer cmd, bool ownsCommandBuffer = true)
        {
            _api = api;
            _cmd = cmd;
            _ownsCommandBuffer = ownsCommandBuffer;
        }

        internal CommandBufferVK(GraphicsAPIVK api, VkCmdBuf existing)
            : this(api, new VulkanCommandBuffer(api.Context, existing), ownsCommandBuffer: false)
        {
        }

        public override void Begin()
        {
            ThrowIfDisposed();
            if (_recording)
            {
                try { _cmd.End(); }
                catch { /* force-reset below */ }
                _recording = false;
            }

            // Explicit reset so a prior OneTimeSubmit / aborted record cannot leave the CB
            // in a state where vkBeginCommandBuffer fails every subsequent frame.
            var handle = _cmd.Handle;
            var resetResult = _api.Context.Vk.ResetCommandBuffer(handle, CommandBufferResetFlags.None);
            if (resetResult != Result.Success)
                throw new Exception($"Failed to reset command buffer ({resetResult}).");

            _cmd.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
            _boundPipeline = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
            _boundTexture = null;
            _inColorPass = false;
            _recording = true;
        }

        public override void End()
        {
            ThrowIfDisposed();
            if (!_recording)
                return;
            if (_inColorPass)
                EndColorPass();
            _cmd.End();
            _recording = false;
        }

        public override void BeginColorPass(in ColorTargetInfo target, bool clear, float clearR, float clearG, float clearB, float clearA)
        {
            ThrowIfDisposed();
            if (_inColorPass)
                return;

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = new ImageView((ulong)(long)target.ViewHandle),
                ImageLayout = ImageLayout.ColorAttachmentOptimal,
                LoadOp = clear ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new Silk.NET.Vulkan.ClearValue { Color = new ClearColorValue(clearR, clearG, clearB, clearA) }
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(target.Width, target.Height)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment
            };

            _api.Context.Vk.CmdBeginRendering(_cmd.Handle, &renderingInfo);
            _inColorPass = true;

            // Binding state is invalidated across render pass boundaries on some drivers.
            _boundPipeline = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
            _boundTexture = null;
        }

        public override void EndColorPass()
        {
            ThrowIfDisposed();
            if (!_inColorPass)
                return;
            _api.Context.Vk.CmdEndRendering(_cmd.Handle);
            _inColorPass = false;
        }

        public override void BeginRendering(in RenderPassDesc pass)
        {
            var colorAttachments = pass.Colors ?? Array.Empty<RenderAttachment>();
            if (colorAttachments.Length == 0 && !pass.Depth.HasValue)
                throw new ArgumentException("At least one color or depth attachment is required.", nameof(pass));
            if (_inColorPass) throw new InvalidOperationException("A rendering pass is already active.");
            var colors = stackalloc RenderingAttachmentInfo[colorAttachments.Length];
            for (int i = 0; i < colorAttachments.Length; i++)
            {
                var attachment = colorAttachments[i];
                nint viewHandle = attachment.View?.NativeHandle ?? attachment.ViewHandle;
                if (viewHandle == 0) throw new ArgumentException("Color attachment requires a view.", nameof(pass));
                colors[i] = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = new ImageView((ulong)(long)viewHandle),
                    ImageLayout = VulkanConversions.ToVk(attachment.State),
                    LoadOp = VulkanConversions.ToVk(attachment.Load),
                    StoreOp = VulkanConversions.ToVk(attachment.Store),
                    ClearValue = new Silk.NET.Vulkan.ClearValue { Color = new ClearColorValue(attachment.Clear.R, attachment.Clear.G, attachment.Clear.B, attachment.Clear.A) }
                };
            }
            RenderingAttachmentInfo depth = default;
            if (pass.Depth is { } depthAttachment)
            {
                nint viewHandle = depthAttachment.View?.NativeHandle ?? depthAttachment.ViewHandle;
                if (viewHandle == 0) throw new ArgumentException("Depth attachment requires a view.", nameof(pass));
                depth = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = new ImageView((ulong)(long)viewHandle),
                    ImageLayout = VulkanConversions.ToVk(depthAttachment.State),
                    LoadOp = VulkanConversions.ToVk(depthAttachment.Load),
                    StoreOp = VulkanConversions.ToVk(depthAttachment.Store),
                    ClearValue = new Silk.NET.Vulkan.ClearValue { DepthStencil = new ClearDepthStencilValue(depthAttachment.Clear.Depth, depthAttachment.Clear.Stencil) }
                };
            }
            RenderingFragmentShadingRateAttachmentInfoKHR shadingRate = default;
            bool hasShadingRate = pass.ShadingRateViewHandle != 0;
            if (hasShadingRate)
            {
                shadingRate = new RenderingFragmentShadingRateAttachmentInfoKHR
                {
                    SType = StructureType.RenderingFragmentShadingRateAttachmentInfoKhr,
                    ImageView = new ImageView((ulong)(long)pass.ShadingRateViewHandle),
                    ImageLayout = VulkanConversions.ToVk(pass.ShadingRateState == ResourceState.Undefined
                        ? ResourceState.General
                        : pass.ShadingRateState),
                    ShadingRateAttachmentTexelSize = new Extent2D(
                        Math.Max(1u, pass.ShadingRateTexelWidth),
                        Math.Max(1u, pass.ShadingRateTexelHeight))
                };
            }

            var info = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                PNext = hasShadingRate ? &shadingRate : null,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(pass.Width, pass.Height)),
                LayerCount = Math.Max(1u, pass.LayerCount),
                ColorAttachmentCount = (uint)colorAttachments.Length,
                PColorAttachments = colorAttachments.Length > 0 ? colors : null,
                PDepthAttachment = pass.Depth.HasValue ? &depth : null
            };
            _api.Context.Vk.CmdBeginRendering(_cmd.Handle, &info);
            _inColorPass = true;
            // Dynamic rendering invalidates graphics bind state the same way color passes do.
            _boundPipeline = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
            _boundTexture = null;
        }
        public override void EndRendering() => EndColorPass();
        public override void SetDepthTestEnable(bool enable)
        {
            if (_api.Context.SupportsExtendedDynamicState)
                _api.Context.Vk.CmdSetDepthTestEnable(_cmd.Handle, enable);
            // Otherwise depth-test state is baked into the pipeline.
        }
        public override void SetDepthWriteEnable(bool enable)
        {
            if (_api.Context.SupportsExtendedDynamicState)
                _api.Context.Vk.CmdSetDepthWriteEnable(_cmd.Handle, enable);
            // Otherwise depth-write state is baked into the pipeline.
        }
        public override void SetCullMode(CullMode mode)
        {
            if (_api.Context.SupportsExtendedDynamicState)
                _api.Context.Vk.CmdSetCullMode(_cmd.Handle, VulkanConversions.ToVk(mode));
            // Otherwise cull mode is baked into the pipeline.
        }

        public override void SetViewport(in Viewport viewport)
        {
            ThrowIfDisposed();
            var vp = new Silk.NET.Vulkan.Viewport
            {
                X = viewport.X,
                Y = viewport.Y,
                Width = viewport.Width,
                Height = viewport.Height,
                MinDepth = viewport.MinDepth,
                MaxDepth = viewport.MaxDepth
            };
            _api.Context.Vk.CmdSetViewport(_cmd.Handle, 0, 1, &vp);
        }

        public override void SetScissor(in ScissorRect scissor)
        {
            ThrowIfDisposed();
            var rect = new Rect2D(
                new Offset2D(scissor.X, scissor.Y),
                new Extent2D((uint)Math.Max(0, scissor.Width), (uint)Math.Max(0, scissor.Height)));
            _api.Context.Vk.CmdSetScissor(_cmd.Handle, 0, 1, &rect);
        }

        public override void BindPipeline(PipelineState pipeline)
        {
            ThrowIfDisposed();
            if (pipeline is not PipelineStateVK vkPipe)
                throw new ArgumentException("Pipeline must be PipelineStateVK.", nameof(pipeline));
            if (ReferenceEquals(_boundPipeline, vkPipe))
                return;

            _api.Context.Vk.CmdBindPipeline(_cmd.Handle, Silk.NET.Vulkan.PipelineBindPoint.Graphics, vkPipe.VkPipeline);
            _boundPipeline = vkPipe;
            _boundTexture = null; // descriptor sets are layout-specific
        }

        public override void BindComputePipeline(PipelineState pipeline)
        {
            if (pipeline is not PipelineStateVK vk) throw new ArgumentException("Pipeline must be Vulkan.", nameof(pipeline));
            _api.Context.Vk.CmdBindPipeline(_cmd.Handle, Silk.NET.Vulkan.PipelineBindPoint.Compute, vk.VkPipeline);
            _boundPipeline = vk;
        }

        public override void InvalidateGraphicsBindings()
        {
            _boundPipeline = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
            _boundTexture = null;
        }
        public override void BindDescriptorSet(PipelineBindPoint point, PipelineState layoutOwner, uint setIndex, DescriptorSet set)
        {
            if (layoutOwner is not PipelineStateVK pipeline || set is not DescriptorSetVK descriptor) throw new ArgumentException("Pipeline and descriptor set must be Vulkan.");
            var handle = descriptor.Handle;
            _api.Context.Vk.CmdBindDescriptorSets(_cmd.Handle, point == PipelineBindPoint.Compute ? Silk.NET.Vulkan.PipelineBindPoint.Compute : Silk.NET.Vulkan.PipelineBindPoint.Graphics, pipeline.VkLayout, setIndex, 1, &handle, 0, null);
        }
        public override void BindDescriptorSets(PipelineBindPoint point, PipelineState layoutOwner, uint firstSet, ReadOnlySpan<DescriptorSet> sets)
        {
            if (layoutOwner is not PipelineStateVK pipeline) throw new ArgumentException("Pipeline must be Vulkan.", nameof(layoutOwner));
            if (sets.IsEmpty) return;
            var handles = stackalloc Silk.NET.Vulkan.DescriptorSet[sets.Length];
            for (int i = 0; i < sets.Length; i++)
            {
                if (sets[i] is not DescriptorSetVK descriptor) throw new ArgumentException("Descriptor sets must be Vulkan.", nameof(sets));
                handles[i] = descriptor.Handle;
            }
            _api.Context.Vk.CmdBindDescriptorSets(_cmd.Handle, point == PipelineBindPoint.Compute ? Silk.NET.Vulkan.PipelineBindPoint.Compute : Silk.NET.Vulkan.PipelineBindPoint.Graphics, pipeline.VkLayout, firstSet, (uint)sets.Length, handles, 0, null);
        }

        public override void BindVertexBuffer(GPUBuffer buffer, ulong offset = 0)
        {
            ThrowIfDisposed();
            if (buffer is not GPUBufferVK vkBuf)
                throw new ArgumentException("Buffer must be GPUBufferVK.", nameof(buffer));
            if (ReferenceEquals(_boundVbo, vkBuf) && _boundVboOffset == offset)
                return;

            VkBuffer buf = vkBuf.VkBuffer;
            _api.Context.Vk.CmdBindVertexBuffers(_cmd.Handle, 0, 1, &buf, &offset);
            _boundVbo = vkBuf;
            _boundVboOffset = offset;
        }

        public override void BindVertexBuffer(uint slot, GPUBuffer buffer, ulong offset)
        {
            if (buffer is not GPUBufferVK vk) throw new ArgumentException("Buffer must be Vulkan.", nameof(buffer));
            var handle = vk.VkBuffer; _api.Context.Vk.CmdBindVertexBuffers(_cmd.Handle, slot, 1, &handle, &offset);
        }

        public override void BindIndexBuffer(GPUBuffer buffer, ulong offset = 0)
        {
            ThrowIfDisposed();
            if (buffer is not GPUBufferVK vkBuf)
                throw new ArgumentException("Buffer must be GPUBufferVK.", nameof(buffer));
            _api.Context.Vk.CmdBindIndexBuffer(_cmd.Handle, vkBuf.VkBuffer, offset, Silk.NET.Vulkan.IndexType.Uint32);
        }

        public override void BindIndexBuffer(GPUBuffer buffer, ulong offset, Virtual3D.Graphics.IndexType indexType)
        {
            if (buffer is not GPUBufferVK vk) throw new ArgumentException("Buffer must be Vulkan.", nameof(buffer));
            _api.Context.Vk.CmdBindIndexBuffer(_cmd.Handle, vk.VkBuffer, offset, VulkanConversions.ToVk(indexType));
        }

        public override void BindTexture(Texture texture, uint slot = 0)
        {
            ThrowIfDisposed();
            if (slot != 0)
                throw new NotSupportedException("Draw2D Vulkan path currently binds texture slot 0 only.");
            if (texture is not TextureVK vkTex)
                throw new ArgumentException("Texture must be TextureVK.", nameof(texture));
            if (_boundPipeline == null)
                throw new InvalidOperationException("BindPipeline before BindTdexture.");
            if (_boundPipeline.Bindless)
            {
                // Bindless 2D: the vertices already name this texture's slot in the shared array.
                Silk.NET.Vulkan.DescriptorSet bindlessSet = _api.Bindless.Set;
                _api.Context.Vk.CmdBindDescriptorSets(
                    _cmd.Handle,
                    Silk.NET.Vulkan.PipelineBindPoint.Graphics,
                    _boundPipeline.VkLayout,
                    0,
                    1,
                    &bindlessSet,
                    0,
                    null);
                _boundTexture = vkTex;
                return;
            }
            if (ReferenceEquals(_boundTexture, vkTex))
                return;

            Silk.NET.Vulkan.DescriptorSet set = vkTex.GetOrCreateDescriptorSet();
            _api.Context.Vk.CmdBindDescriptorSets(
                _cmd.Handle,
                Silk.NET.Vulkan.PipelineBindPoint.Graphics,
                _boundPipeline.VkLayout,
                0,
                1,
                &set,
                0,
                null);
            _boundTexture = vkTex;
        }

        public override void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
        {
            ThrowIfDisposed();
            _api.Context.Vk.CmdDraw(_cmd.Handle, vertexCount, instanceCount, firstVertex, firstInstance);
        }

        public override void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0)
        {
            ThrowIfDisposed();
            _api.Context.Vk.CmdDrawIndexed(_cmd.Handle, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
        }

        public override void DrawIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride)
        {
            if (buffer is not GPUBufferVK vk) throw new ArgumentException("Buffer must be Vulkan.", nameof(buffer));
            _api.Context.Vk.CmdDrawIndirect(_cmd.Handle, vk.VkBuffer, offset, drawCount, stride);
        }
        public override void DrawIndexedIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride)
        {
            if (buffer is not GPUBufferVK vk) throw new ArgumentException("Buffer must be Vulkan.", nameof(buffer));
            if (_cmd.Handle.Handle == 0)
                throw new InvalidOperationException("Command buffer handle is null.");
            if (vk.VkBuffer.Handle == 0)
                throw new InvalidOperationException("Indirect buffer handle is null.");
            if (drawCount == 0 || stride < 20)
                return;
            _api.Context.Vk.CmdDrawIndexedIndirect(_cmd.Handle, vk.VkBuffer, offset, drawCount, stride);
        }
        public override void DrawIndexedIndirectCount(GPUBuffer buffer, ulong offset, GPUBuffer countBuffer, ulong countOffset, uint maxDrawCount, uint stride)
        {
            if (buffer is not GPUBufferVK vk || countBuffer is not GPUBufferVK countVk)
                throw new ArgumentException("Buffers must be Vulkan.");
            _api.Context.Vk.CmdDrawIndexedIndirectCount(_cmd.Handle, vk.VkBuffer, offset, countVk.VkBuffer, countOffset, maxDrawCount, stride);
        }
        public override void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ) => _api.Context.Vk.CmdDispatch(_cmd.Handle, groupCountX, groupCountY, groupCountZ);

        public override void PushConstants(uint offsetBytes, uint sizeBytes, void* data)
        {
            ThrowIfDisposed();
            if (_boundPipeline == null)
                throw new InvalidOperationException("BindPipeline before PushConstants.");
            if (data == null || sizeBytes == 0)
                return;

            // Draw2D layouts: Default uses one Vertex|Fragment range [0,80];
            // Blur/RoundedRect split Vertex [0,64] and Fragment [64,...].
            // VUID-vkCmdPushConstants-offset-01796: stageFlags must include every
            // stage from each overlapping layout range.
            uint end = offsetBytes + sizeBytes;
            ShaderStageFlags stages;
            if (offsetBytes < 64 && end > 64)
                stages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
            else if (offsetBytes < 64)
                stages = ShaderStageFlags.VertexBit;
            else
                stages = ShaderStageFlags.FragmentBit;

            _api.Context.Vk.CmdPushConstants(
                _cmd.Handle,
                _boundPipeline.VkLayout,
                stages,
                offsetBytes,
                sizeBytes,
                data);
        }

        public override void PushConstants(ShaderStage stages, uint offsetBytes, uint sizeBytes, void* data)
        {
            if (_boundPipeline == null) throw new InvalidOperationException("Bind a pipeline first.");
            _api.Context.Vk.CmdPushConstants(_cmd.Handle, _boundPipeline.VkLayout, VulkanConversions.ToVk(stages), offsetBytes, sizeBytes, data);
        }
        public override void PushConstants(PipelineState layoutOwner, ShaderStage stages, uint offset, uint size, void* data)
        {
            if (layoutOwner is not PipelineStateVK pipeline) throw new ArgumentException("Pipeline must be Vulkan.", nameof(layoutOwner));
            if (data == null || size == 0) return;
            _api.Context.Vk.CmdPushConstants(_cmd.Handle, pipeline.VkLayout, VulkanConversions.ToVk(stages), offset, size, data);
        }
        public override void PipelineBarrier(ReadOnlySpan<Barrier> barriers)
        {
            foreach (ref readonly var barrier in barriers)
            {
                if (barrier.Texture != null)
                    TransitionTexture(barrier.Texture, barrier.Before, barrier.After, barrier.BaseMipLevel, barrier.MipCount);
                else if (barrier.Buffer is GPUBufferVK buffer)
                {
                    var vkBarrier = new BufferMemoryBarrier
                    {
                        SType = StructureType.BufferMemoryBarrier,
                        SrcAccessMask = (AccessFlags)VulkanConversions.AccessFor(barrier.Before),
                        DstAccessMask = (AccessFlags)VulkanConversions.AccessFor(barrier.After),
                        Buffer = buffer.VkBuffer, Offset = 0, Size = ulong.MaxValue
                    };
                    _api.Context.Vk.CmdPipelineBarrier(_cmd.Handle, (PipelineStageFlags)VulkanConversions.ToVk(barrier.SrcStages),
                        (PipelineStageFlags)VulkanConversions.ToVk(barrier.DstStages), 0, 0, null, 1, &vkBarrier, 0, null);
                }
            }
        }
        public override void TransitionTexture(Texture texture, ResourceState before, ResourceState after, uint baseMip = 0, uint mipCount = 1)
        {
            if (texture is not TextureVK vk) throw new ArgumentException("Texture must be Vulkan.", nameof(texture));
            var range = new ImageSubresourceRange(VulkanConversions.AspectFor(vk.Format), baseMip,
                mipCount == 0 ? vk.MipLevels - baseMip : mipCount, 0, 1);
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = VulkanConversions.ToVk(before),
                NewLayout = VulkanConversions.ToVk(after),
                SrcAccessMask = (AccessFlags)VulkanConversions.AccessFor(before),
                DstAccessMask = (AccessFlags)VulkanConversions.AccessFor(after),
                Image = vk.VkImage,
                SubresourceRange = range
            };
            _api.Context.Vk.CmdPipelineBarrier(_cmd.Handle, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit,
                0, 0, null, 0, null, 1, &barrier);
            vk.Inner.CachedLayout = barrier.NewLayout;
        }
        public override void CopyBuffer(GPUBuffer src, GPUBuffer dst, ulong srcOffset, ulong dstOffset, ulong size)
        {
            if (src is not GPUBufferVK s || dst is not GPUBufferVK d) throw new ArgumentException("Buffers must be Vulkan.");
            var region = new BufferCopy { SrcOffset = srcOffset, DstOffset = dstOffset, Size = size }; _api.Context.Vk.CmdCopyBuffer(_cmd.Handle, s.VkBuffer, d.VkBuffer, 1, &region);
        }
        public override void FillBuffer(GPUBuffer buffer, ulong offset, ulong size, uint data)
        {
            if (buffer is not GPUBufferVK vk) throw new ArgumentException("Buffer must be Vulkan.", nameof(buffer));
            _api.Context.Vk.CmdFillBuffer(_cmd.Handle, vk.VkBuffer, offset, size, data);
        }
        public override void CopyBufferToTexture(GPUBuffer src, Texture dst, uint width, uint height, uint depth = 1, ulong srcOffset = 0, uint mipLevel = 0) => throw new NotSupportedException("Use Texture.UploadRGBA8 for the current texture upload path.");
        public override void CopyTextureRegion(Texture src, ResourceState srcState, Texture dst, ResourceState dstState, int srcX, int srcY, int dstX, int dstY, uint width, uint height)
        {
            if (src is not TextureVK s || dst is not TextureVK d) throw new ArgumentException("Textures must be Vulkan.");
            var region = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(VulkanConversions.AspectFor(s.Format), 0, 0, 1),
                SrcOffset = new Offset3D(srcX, srcY, 0),
                DstSubresource = new ImageSubresourceLayers(VulkanConversions.AspectFor(d.Format), 0, 0, 1),
                DstOffset = new Offset3D(dstX, dstY, 0),
                Extent = new Extent3D(width, height, 1)
            };
            _api.Context.Vk.CmdCopyImage(_cmd.Handle, s.VkImage, VulkanConversions.ToVk(srcState), d.VkImage, VulkanConversions.ToVk(dstState), 1, &region);
        }
        public override void BlitTexture(Texture src, Texture dst, ResourceState srcState, ResourceState dstState) => throw new NotSupportedException("Texture blits are not implemented.");
        public override void ClearColorTexture(TextureView view, in Virtual3D.Graphics.ClearValue clear)
        {
            if (view.Texture is not TextureVK texture) throw new ArgumentException("Texture view must be Vulkan.", nameof(view));
            TransitionTexture(texture, ResourceState.Undefined, ResourceState.TransferDst);
            var value = new ClearColorValue(clear.R, clear.G, clear.B, clear.A);
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, texture.MipLevels, 0, 1);
            _api.Context.Vk.CmdClearColorImage(_cmd.Handle, texture.VkImage, ImageLayout.TransferDstOptimal, &value, 1, &range);
        }
        public override void ClearDepthTexture(TextureView view, float depth)
        {
            if (view.Texture is not TextureVK texture) throw new ArgumentException("Texture view must be Vulkan.", nameof(view));
            TransitionTexture(texture, ResourceState.Undefined, ResourceState.TransferDst);
            var value = new ClearDepthStencilValue(depth, 0);
            var range = new ImageSubresourceRange(VulkanConversions.AspectFor(texture.Format), 0, texture.MipLevels, 0, 1);
            _api.Context.Vk.CmdClearDepthStencilImage(_cmd.Handle, texture.VkImage, ImageLayout.TransferDstOptimal, &value, 1, &range);
        }

        public override void ClearDepthImage(nint imageHandle, ResourceState layout, float depth, uint baseArrayLayer = 0, uint layerCount = 1)
        {
            if (imageHandle == 0) throw new ArgumentException("Image handle is required.", nameof(imageHandle));
            var value = new ClearDepthStencilValue(depth, 0);
            var range = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, baseArrayLayer, Math.Max(1u, layerCount));
            var image = new Image((ulong)(long)imageHandle);
            _api.Context.Vk.CmdClearDepthStencilImage(_cmd.Handle, image, VulkanConversions.ToVk(layout), &value, 1, &range);
        }

        public override void TransitionImage(nint imageHandle, ResourceState before, ResourceState after, bool depthAspect = false, uint baseMip = 0, uint mipCount = 1, uint baseLayer = 0, uint layerCount = 1)
        {
            if (imageHandle == 0) throw new ArgumentException("Image handle is required.", nameof(imageHandle));
            var range = new ImageSubresourceRange(
                depthAspect ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit,
                baseMip,
                Math.Max(1u, mipCount),
                baseLayer,
                Math.Max(1u, layerCount));
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = VulkanConversions.ToVk(before),
                NewLayout = VulkanConversions.ToVk(after),
                SrcAccessMask = (AccessFlags)VulkanConversions.AccessFor(before),
                DstAccessMask = (AccessFlags)VulkanConversions.AccessFor(after),
                Image = new Image((ulong)(long)imageHandle),
                SubresourceRange = range,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored
            };
            _api.Context.Vk.CmdPipelineBarrier(_cmd.Handle, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        public override void MemoryBarrier(PipelineStageMask srcStages, PipelineStageMask dstStages, ResourceState before, ResourceState after)
        {
            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = (AccessFlags)VulkanConversions.AccessFor(before),
                DstAccessMask = (AccessFlags)VulkanConversions.AccessFor(after)
            };
            _api.Context.Vk.CmdPipelineBarrier(_cmd.Handle,
                (PipelineStageFlags)VulkanConversions.ToVk(srcStages),
                (PipelineStageFlags)VulkanConversions.ToVk(dstStages),
                0, 1, &barrier, 0, null, 0, null);
        }

        public override void ClearDepthAttachment(float depth, int x = 0, int y = 0, int width = -1, int height = -1)
        {
            uint w = width < 0 ? _api.FramebufferWidth : (uint)width;
            uint h = height < 0 ? _api.FramebufferHeight : (uint)height;
            var clearAttachment = new ClearAttachment
            {
                AspectMask = ImageAspectFlags.DepthBit,
                ColorAttachment = 0,
                ClearValue = new Silk.NET.Vulkan.ClearValue { DepthStencil = new ClearDepthStencilValue(depth, 0) }
            };
            var clearRect = new ClearRect
            {
                Rect = new Rect2D(new Offset2D(x, y), new Extent2D(w, h)),
                BaseArrayLayer = 0,
                LayerCount = 1
            };
            _api.Context.Vk.CmdClearAttachments(_cmd.Handle, 1, &clearAttachment, 1, &clearRect);
        }

        public override void ResetQueryPool(nint queryPoolHandle, uint firstQuery, uint queryCount)
        {
            if (queryPoolHandle == 0) return;
            _api.Context.Vk.CmdResetQueryPool(_cmd.Handle, new QueryPool((ulong)(long)queryPoolHandle), firstQuery, queryCount);
        }

        public override void WriteTimestamp(PipelineStageMask stage, nint queryPoolHandle, uint query)
        {
            if (queryPoolHandle == 0) return;
            _api.Context.Vk.CmdWriteTimestamp(_cmd.Handle, (PipelineStageFlags)VulkanConversions.ToVk(stage), new QueryPool((ulong)(long)queryPoolHandle), query);
        }

        // Internal Vulkan escape hatches used while legacy 3D pipelines/descriptors are
        // progressively promoted to HAL objects. Recording remains centralized here.
        internal void BeginRenderingRaw(RenderingInfo* info)
        {
            _api.Context.Vk.CmdBeginRendering(_cmd.Handle, info);
            _inColorPass = true;
            _boundPipeline = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
            _boundTexture = null;
        }

        internal void EndRenderingRaw()
        {
            if (!_inColorPass)
                return;
            _api.Context.Vk.CmdEndRendering(_cmd.Handle);
            _inColorPass = false;
        }
        internal void BindPipelineRaw(Silk.NET.Vulkan.PipelineBindPoint point, Pipeline pipeline)
        {
            _api.Context.Vk.CmdBindPipeline(_cmd.Handle, point, pipeline);
            // Unknown (non-HAL) pipeline is now bound — cached default/UI pipeline is stale.
            _boundPipeline = null;
            _boundTexture = null;
            _boundVbo = null;
            _boundVboOffset = ulong.MaxValue;
        }
        internal void BindDescriptorSetsRaw(Silk.NET.Vulkan.PipelineBindPoint point, PipelineLayout layout, uint firstSet, uint setCount, Silk.NET.Vulkan.DescriptorSet* sets, uint dynamicOffsetCount = 0, uint* dynamicOffsets = null) =>
            _api.Context.Vk.CmdBindDescriptorSets(_cmd.Handle, point, layout, firstSet, setCount, sets, dynamicOffsetCount, dynamicOffsets);
        internal void PushConstantsRaw(PipelineLayout layout, ShaderStageFlags stages, uint offset, uint size, void* data) => _api.Context.Vk.CmdPushConstants(_cmd.Handle, layout, stages, offset, size, data);
        internal void SetViewportRaw(uint firstViewport, uint count, Silk.NET.Vulkan.Viewport* viewports) => _api.Context.Vk.CmdSetViewport(_cmd.Handle, firstViewport, count, viewports);
        internal void SetScissorRaw(uint firstScissor, uint count, Rect2D* scissors) => _api.Context.Vk.CmdSetScissor(_cmd.Handle, firstScissor, count, scissors);
        internal void SetDepthTestEnableRaw(bool enable) => SetDepthTestEnable(enable);
        internal void SetDepthWriteEnableRaw(bool enable) => SetDepthWriteEnable(enable);
        internal void SetCullModeRaw(CullModeFlags mode)
        {
            if (_api.Context.SupportsExtendedDynamicState) _api.Context.Vk.CmdSetCullMode(_cmd.Handle, mode);
        }
        internal void BindVertexBuffersRaw(uint firstBinding, uint bindingCount, VkBuffer* buffers, ulong* offsets) => _api.Context.Vk.CmdBindVertexBuffers(_cmd.Handle, firstBinding, bindingCount, buffers, offsets);
        internal void BindIndexBufferRaw(VkBuffer buffer, ulong offset, Silk.NET.Vulkan.IndexType indexType) => _api.Context.Vk.CmdBindIndexBuffer(_cmd.Handle, buffer, offset, indexType);
        internal void DrawRaw(uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance) => _api.Context.Vk.CmdDraw(_cmd.Handle, vertexCount, instanceCount, firstVertex, firstInstance);
        internal void DrawIndexedRaw(uint indexCount, uint instanceCount, uint firstIndex, int vertexOffset, uint firstInstance) => _api.Context.Vk.CmdDrawIndexed(_cmd.Handle, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
        internal void DrawIndexedIndirectRaw(VkBuffer buffer, ulong offset, uint drawCount, uint stride) => _api.Context.Vk.CmdDrawIndexedIndirect(_cmd.Handle, buffer, offset, drawCount, stride);
        internal void DrawIndexedIndirectCountRaw(VkBuffer buffer, ulong offset, VkBuffer countBuffer, ulong countBufferOffset, uint maxDrawCount, uint stride) => _api.Context.Vk.CmdDrawIndexedIndirectCount(_cmd.Handle, buffer, offset, countBuffer, countBufferOffset, maxDrawCount, stride);
        internal void DispatchRaw(uint x, uint y, uint z) => _api.Context.Vk.CmdDispatch(_cmd.Handle, x, y, z);
        internal void FillBufferRaw(VkBuffer buffer, ulong offset, ulong size, uint data) => _api.Context.Vk.CmdFillBuffer(_cmd.Handle, buffer, offset, size, data);
        internal void CopyBufferRaw(VkBuffer src, VkBuffer dst, uint regionCount, BufferCopy* regions) => _api.Context.Vk.CmdCopyBuffer(_cmd.Handle, src, dst, regionCount, regions);
        internal void PipelineBarrierRaw(DependencyFlags dependencyFlags, uint memoryBarrierCount, MemoryBarrier* memoryBarriers, uint bufferBarrierCount, BufferMemoryBarrier* bufferBarriers, uint imageBarrierCount, ImageMemoryBarrier* imageBarriers) =>
            _api.Context.SubmitBarriers(_cmd.Handle, dependencyFlags, memoryBarrierCount, memoryBarriers, bufferBarrierCount, bufferBarriers, imageBarrierCount, imageBarriers);
        internal void ClearDepthStencilImageRaw(Image image, ImageLayout layout, ClearDepthStencilValue* clear, uint rangeCount, ImageSubresourceRange* ranges) => _api.Context.Vk.CmdClearDepthStencilImage(_cmd.Handle, image, layout, clear, rangeCount, ranges);
        internal void ClearAttachmentsRaw(uint attachmentCount, ClearAttachment* attachments, uint rectCount, ClearRect* rects) => _api.Context.Vk.CmdClearAttachments(_cmd.Handle, attachmentCount, attachments, rectCount, rects);
        internal void ResetQueryPoolRaw(QueryPool pool, uint firstQuery, uint queryCount) => _api.Context.Vk.CmdResetQueryPool(_cmd.Handle, pool, firstQuery, queryCount);
        internal void WriteTimestampRaw(PipelineStageFlags stage, QueryPool pool, uint query) => _api.Context.Vk.CmdWriteTimestamp(_cmd.Handle, stage, pool, query);

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_ownsCommandBuffer)
                _cmd.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(CommandBufferVK));
        }
    }
}
