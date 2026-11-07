using System;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan GraphicsAPI backed by <see cref="VulkanEngine"/> / <see cref="VulkanRTContext"/>.
    /// </summary>
    public unsafe sealed class GraphicsAPIVK : GraphicsAPI
    {
        private VulkanCommandPool? _commandPool;
        private VulkanDescriptorSetLayout? _descriptorSetLayout;
        private VulkanDescriptorPool? _descriptorPool;
        private FrameTimelineVK? _frameTimeline;
        private uint _width;
        private uint _height;
        private uint _imageIndex;
        private bool _ownsEngine;
        private bool _initialized;
        private bool _disposed;
        private bool _frameActive;

        public override GraphicsBackend Backend => GraphicsBackend.Vulkan;

        public override nint DeviceHandle
        {
            get
            {
                EnsureInitialized();
                return (nint)(long)Context.Device.Handle;
            }
        }

        public override nint InstanceHandle
        {
            get
            {
                EnsureInitialized();
                return (nint)(long)Context.Instance.Handle;
            }
        }

        public override uint FramebufferWidth => _width;
        public override uint FramebufferHeight => _height;
        public override uint MaxFramesInFlight => _initialized ? (uint)Swapchain.MaxFramesInFlight : 3u;
        public override uint CurrentFrameIndex => _initialized ? (uint)Swapchain.CurrentFrame : 0u;
        public override GraphicsDeviceCaps Caps => new GraphicsDeviceCaps
        {
            AsyncCompute = HasAsyncCompute, TimelineSemaphores = true,
            ExtendedDynamicState = Context.SupportsExtendedDynamicState,
            MeshShaders = Context.SupportsMeshShaders
        };
        public override bool HasAsyncCompute => Context.ComputeQueue.Handle != 0;
        public override FrameTimeline FrameSync { get { EnsureInitialized(); return _frameTimeline!; } }

        public override ColorTargetInfo CurrentColorTarget
        {
            get
            {
                EnsureInitialized();
                if (!_frameActive)
                    throw new InvalidOperationException("CurrentColorTarget is only valid between BeginFrame and EndFrame.");

                return GetSwapchainColorTarget(_imageIndex);
            }
        }

        public override ColorTargetInfo GetSwapchainColorTarget(uint imageIndex)
        {
            EnsureInitialized();
            if (imageIndex >= (uint)Swapchain.ImageViews.Length)
                throw new ArgumentOutOfRangeException(nameof(imageIndex));

            return new ColorTargetInfo
            {
                ViewHandle = (nint)(long)Swapchain.ImageViews[imageIndex].Handle,
                Width = Swapchain.Extent.Width,
                Height = Swapchain.Extent.Height
            };
        }

        /// <summary>
        /// Non-owning HAL texture for the acquired swapchain image (Draw2D backdrop capture).
        /// Caller must not dispose the returned texture's underlying image.
        /// </summary>
        internal Texture WrapSwapchainTexture(uint imageIndex, ResourceState currentState = ResourceState.ColorAttachment)
        {
            EnsureInitialized();
            if (imageIndex >= (uint)Swapchain.Images.Length)
                throw new ArgumentOutOfRangeException(nameof(imageIndex));

            var wrap = new VulkanTexture(
                Context,
                Swapchain.Extent.Width,
                Swapchain.Extent.Height,
                Swapchain.Images[imageIndex],
                Swapchain.ImageViews[imageIndex],
                default,
                Swapchain.ImageFormat);
            wrap.CachedLayout = VulkanConversions.ToVk(currentState);
            wrap.PreferredLayout = ImageLayout.ColorAttachmentOptimal;
            return TextureVK.WrapExisting(this, wrap);
        }

        internal TimelineSemaphore WrapSemaphore(Silk.NET.Vulkan.Semaphore semaphore)
            => new TimelineSemaphoreVK(Context, semaphore, ownsHandle: false);

        internal Fence WrapFence(Silk.NET.Vulkan.Fence fence)
            => new FenceVK(Context, fence, ownsHandle: false);

        internal VulkanRTContext Context => VulkanEngine.Context;
        internal VulkanTransfer Transfer => VulkanEngine.Transfer;
        internal VulkanSwapchain Swapchain => VulkanEngine.Swapchain;
        internal VulkanDescriptorSetLayout DescriptorSetLayout => _descriptorSetLayout!;
        internal VulkanDescriptorPool DescriptorPool => _descriptorPool!;
        internal uint CurrentImageIndex => _imageIndex;
        public static GraphicsAPIVK? TryGet(GraphicsAPI api) => api as GraphicsAPIVK;

        public override void Initialize(NativeWindowHandle window, in SwapchainDesc swapchain)
        {
            ThrowIfDisposed();
            if (_initialized)
                throw new InvalidOperationException("GraphicsAPIVK is already initialized.");

            _width = Math.Max(1u, swapchain.Width);
            _height = Math.Max(1u, swapchain.Height);

            if (VulkanEngine.Context == null)
            {
                throw new InvalidOperationException(
                    "VulkanEngine must be initialized from the owning OpenTK Window* before attaching GraphicsAPIVK.");
            }
            else
            {
                _ownsEngine = false;
                _width = Math.Max(1u, Swapchain.Extent.Width);
                _height = Math.Max(1u, Swapchain.Extent.Height);
            }

            CreateSharedResources();
            _initialized = true;
        }

        public override void AttachExisting()
        {
            ThrowIfDisposed();
            if (_initialized)
                throw new InvalidOperationException("GraphicsAPIVK is already initialized.");
            if (VulkanEngine.Context == null || VulkanEngine.Swapchain == null)
                throw new InvalidOperationException("VulkanEngine is not initialized. Call VulkanEngine.Initialize first, or use Graphics.Initialize.");

            _ownsEngine = false;
            _width = Math.Max(1u, Swapchain.Extent.Width);
            _height = Math.Max(1u, Swapchain.Extent.Height);
            CreateSharedResources();
            _initialized = true;
        }

        public override void ResizeSwapchain(uint width, uint height)
        {
            EnsureInitialized();
            WaitIdle();
            _width = Math.Max(1u, width);
            _height = Math.Max(1u, height);
            Swapchain.Recreate(_width, _height);
            _width = Swapchain.Extent.Width;
            _height = Swapchain.Extent.Height;
        }

        public override bool BeginFrame()
        {
            EnsureInitialized();
            if (_frameActive)
                throw new InvalidOperationException("BeginFrame called while a frame is already active.");

            Swapchain.Pace();
            var (imageIndex, result) = Swapchain.AcquireNextImage();
            if (result == Result.ErrorOutOfDateKhr || result == Result.ErrorSurfaceLostKhr)
                return false;
            if (result != Result.Success && result != Result.SuboptimalKhr)
                return false;

            _imageIndex = imageIndex;
            VulkanEngine.TransitionSwapchainImage(
                _imageIndex,
                ImageLayout.Undefined,
                ImageLayout.ColorAttachmentOptimal,
                async: false,
                clearColor: new OpenTK.Mathematics.Vector4(0.04f, 0.04f, 0.04f, 1f));

            _width = Swapchain.Extent.Width;
            _height = Swapchain.Extent.Height;
            _frameActive = true;
            return true;
        }

        public override void Submit(CommandBuffer commandBuffer)
        {
            EnsureInitialized();
            if (commandBuffer is not CommandBufferVK vkCmd)
                throw new ArgumentException("CommandBuffer must be CommandBufferVK.", nameof(commandBuffer));

            Context.SafeSubmit(vkCmd.VkHandle);
        }

        public override void Submit(in SubmitInfo info)
        {
            EnsureInitialized();
            if (info.CommandBuffer is not CommandBufferVK cmd) throw new ArgumentException("CommandBuffer must be CommandBufferVK.", nameof(info));
            Span<SemaphoreSubmitInfo> waits = stackalloc SemaphoreSubmitInfo[info.Waits?.Length ?? 0];
            Span<SemaphoreSubmitInfo> signals = stackalloc SemaphoreSubmitInfo[info.Signals?.Length ?? 0];
            for (int i = 0; i < waits.Length; i++)
            {
                if (info.Waits![i].Timeline is not TimelineSemaphoreVK timeline) throw new ArgumentException("Timeline must be Vulkan.");
                waits[i] = new SemaphoreSubmitInfo { SType = StructureType.SemaphoreSubmitInfo, Semaphore = timeline.Handle, Value = info.Waits[i].Value, StageMask = VulkanConversions.ToVk(info.Waits[i].WaitStages) };
            }
            for (int i = 0; i < signals.Length; i++)
            {
                if (info.Signals![i].Timeline is not TimelineSemaphoreVK timeline) throw new ArgumentException("Timeline must be Vulkan.");
                signals[i] = new SemaphoreSubmitInfo { SType = StructureType.SemaphoreSubmitInfo, Semaphore = timeline.Handle, Value = info.Signals[i].Value, StageMask = PipelineStageFlags2.AllCommandsBit };
            }
            var fence = info.CpuFence is FenceVK vkFence ? vkFence.Handle : default;
            if (info.Queue == QueueKind.Compute) Context.SafeSubmitCompute(cmd.VkHandle, fence, waits, signals);
            else Context.SafeSubmit(cmd.VkHandle, fence, waits, signals);
        }

        public override void EndFrame()
        {
            EnsureInitialized();
            if (!_frameActive)
                throw new InvalidOperationException("EndFrame called without BeginFrame.");

            var layoutResult = VulkanEngine.TransitionSwapchainImage(
                _imageIndex,
                ImageLayout.ColorAttachmentOptimal,
                ImageLayout.PresentSrcKhr,
                async: false);
            // Timed-out PresentSrc poisons Acquire semaphores if we Present+advance — recreate.
            if (layoutResult != Virtual3D.Vulkan.OneTimeCommandResult.Succeeded)
            {
                _frameActive = false;
                if (layoutResult == Virtual3D.Vulkan.OneTimeCommandResult.SubmittedTimedOut)
                {
                    try { Swapchain.Recreate(Swapchain.Extent.Width, Swapchain.Extent.Height); }
                    catch (Exception ex) { Console.WriteLine($"[GraphicsAPIVK] Swapchain recreate: {ex.Message}"); }
                }
                return;
            }

            // This path submits no render-finished signal, so presenting must not wait on it (VUID-03268).
            var presentResult = Swapchain.Present(_imageIndex, waitOnRenderFinished: false);
            _frameActive = false;

            if (presentResult == Result.ErrorOutOfDateKhr || presentResult == Result.SuboptimalKhr)
            {
                // Caller may ResizeSwapchain + retry next frame.
            }
            else if (presentResult != Result.Success)
            {
                throw new InvalidOperationException($"Swapchain present failed: {presentResult}");
            }
        }

        public override void WaitIdle()
        {
            EnsureInitialized();
            Context.SafeWaitIdle();
        }

        public override void WaitFence(Fence fence, ulong timeoutNs = ulong.MaxValue)
        {
            if (fence is not FenceVK vkFence) throw new ArgumentException("Fence must be Vulkan.", nameof(fence));
            var handle = vkFence.Handle;
            Context.Vk.WaitForFences(Context.Device, 1, &handle, true, timeoutNs);
        }

        public override bool IsFenceSignaled(Fence fence)
        {
            if (fence is not FenceVK vkFence) throw new ArgumentException("Fence must be Vulkan.", nameof(fence));
            var status = Context.Vk.GetFenceStatus(Context.Device, vkFence.Handle);
            return status == Result.Success;
        }

        public override void ResetFence(Fence fence)
        {
            if (fence is not FenceVK vkFence) throw new ArgumentException("Fence must be Vulkan.", nameof(fence));
            var handle = vkFence.Handle; Context.Vk.ResetFences(Context.Device, 1, &handle);
        }
        public override void WaitTimeline(TimelineSemaphore semaphore, ulong value)
        {
            if (semaphore is not TimelineSemaphoreVK vkSemaphore) throw new ArgumentException("Semaphore must be Vulkan.", nameof(semaphore));
            var handle = vkSemaphore.Handle;
            var wait = new SemaphoreWaitInfo { SType = StructureType.SemaphoreWaitInfo, SemaphoreCount = 1, PSemaphores = &handle, PValues = &value };
            Context.Vk.WaitSemaphores(Context.Device, &wait, ulong.MaxValue);
        }
        public override void ExecuteImmediate(QueueKind queue, Action<CommandBuffer> record)
        {
            using var pool = CreateCommandPool(queue);
            using var command = pool.AllocatePrimary();
            command.Begin(); record(command); command.End();
            Submit(new SubmitInfo { CommandBuffer = command, Queue = queue }); WaitIdle();
        }

        public override void ExecuteComputeAndWait(Action<CommandBuffer> record, QueueKind queue = QueueKind.Compute)
        {
            EnsureInitialized();
            using var pool = CreateCommandPool(queue);
            using var command = pool.AllocatePrimary();
            using var fence = CreateFence(new FenceDesc { Signaled = false });
            command.Begin();
            record(command);
            command.End();
            Submit(new SubmitInfo
            {
                CommandBuffer = command,
                Queue = queue,
                CpuFence = fence
            });
            WaitFence(fence);
        }

        public override CommandBuffer CreateCommandBuffer()
        {
            EnsureInitialized();
            var vkCmd = new VulkanCommandBuffer(Context, _commandPool!, CommandBufferLevel.Primary);
            return new CommandBufferVK(this, vkCmd);
        }

        /// <summary>Adapts a caller-owned legacy command buffer without disposing it.</summary>
        internal CommandBuffer WrapExistingCommandBuffer(VulkanCommandBuffer commandBuffer)
        {
            EnsureInitialized();
            return new CommandBufferVK(this, commandBuffer, ownsCommandBuffer: false);
        }

        public override GPUBuffer CreateBuffer(ulong sizeBytes, GPUBufferUsage usage, GPUMemoryUsage memory)
        {
            EnsureInitialized();
            if (sizeBytes == 0)
                throw new ArgumentOutOfRangeException(nameof(sizeBytes));

            BufferUsageFlags vkUsage = usage switch
            {
                GPUBufferUsage.Vertex => BufferUsageFlags.VertexBufferBit,
                GPUBufferUsage.Index => BufferUsageFlags.IndexBufferBit,
                GPUBufferUsage.Uniform => BufferUsageFlags.UniformBufferBit,
                GPUBufferUsage.Staging => BufferUsageFlags.TransferSrcBit,
                _ => BufferUsageFlags.VertexBufferBit
            };

            MemoryPropertyFlags memProps = memory == GPUMemoryUsage.HostVisible
                ? MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
                : MemoryPropertyFlags.DeviceLocalBit;

            if (memory == GPUMemoryUsage.DeviceLocal)
                vkUsage |= BufferUsageFlags.TransferDstBit;

            var buffer = new VulkanBuffer(Context.Vk, Context.Device, Context.PhysicalDevice, sizeBytes, vkUsage, memProps);
            return new GPUBufferVK(buffer, usage, memory);
        }

        public override Texture CreateTexture2D(uint width, uint height)
        {
            EnsureInitialized();
            return new TextureVK(this, width, height);
        }

        public override GPUBuffer CreateBuffer(in BufferDesc desc)
        {
            if (desc.SizeBytes == 0) throw new ArgumentOutOfRangeException(nameof(desc));
            var usage = VulkanConversions.ToVk(desc.Usage);
            if (usage == 0) usage = BufferUsageFlags.TransferSrcBit;
            var props = desc.Memory == GPUMemoryUsage.HostVisible ? MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit : MemoryPropertyFlags.DeviceLocalBit;
            return new GPUBufferVK(
                new VulkanBuffer(Context.Vk, Context.Device, Context.PhysicalDevice, desc.SizeBytes, usage, props, desc.DebugName),
                GPUBufferUsage.Vertex, desc.Memory, desc.Usage);
        }

        private BindlessTableVK? _bindless;

        /// <summary>Shared bindless texture array for 2D draws (created on first use).</summary>
        public BindlessTableVK Bindless
        {
            get
            {
                EnsureInitialized();
                return _bindless ??= new BindlessTableVK(Context);
            }
        }

        public override PipelineState Create2DPipeline(PipelineKind2D kind)
            => Create2DPipeline(kind, sampleCount: 1);

        public override PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount)
            => Create2DPipeline(kind, sampleCount, premultipliedAlpha: false);

        public override PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount, bool premultipliedAlpha)
            => Create2DPipeline(kind, sampleCount, premultipliedAlpha, opaqueReplace: false);

        public override PipelineState Create2DPipeline(PipelineKind2D kind, int sampleCount, bool premultipliedAlpha, bool opaqueReplace)
        {
            EnsureInitialized();

                        bool bindless = kind == PipelineKind2D.Default;
            byte[] vertCode = VulkanShaderCompiler.LoadShaderBytes(bindless ? "ui_bindless.vert.spv" : "default.vert.spv");
            byte[] fragCode = kind switch
            {
                PipelineKind2D.Blur => VulkanShaderCompiler.LoadShaderBytes("blur_chromatic.frag.spv"),
                PipelineKind2D.RoundedRect => VulkanShaderCompiler.LoadShaderBytes("rounded_rect.frag.spv"),
                PipelineKind2D.Glitch => VulkanShaderCompiler.LoadShaderBytes("glitch.frag.spv"),
                _ => VulkanShaderCompiler.LoadShaderBytes(bindless ? "ui_bindless.frag.spv" : "default.frag.spv")
            };

            var layouts = bindless ? new[] { Bindless.Layout } : new[] { DescriptorSetLayout.Handle };
            Format format = Swapchain.ImageFormat;
            int samples = sampleCount <= 1 ? 1 : GameRenderer.ClampMsaaSampleCount(sampleCount);
            var sampleFlags = VulkanConversions.ToVkSampleCount(samples);
            Silk.NET.Vulkan.BlendFactor srcBlend;
            Silk.NET.Vulkan.BlendFactor dstBlend;
            bool enableBlending = true;
            if (opaqueReplace)
            {
                // One/Zero — write shader RGB regardless of source/dest alpha (swapchain a often 0).
                srcBlend = Silk.NET.Vulkan.BlendFactor.One;
                dstBlend = Silk.NET.Vulkan.BlendFactor.Zero;
            }
            else if (premultipliedAlpha)
            {
                srcBlend = Silk.NET.Vulkan.BlendFactor.One;
                dstBlend = Silk.NET.Vulkan.BlendFactor.OneMinusSrcAlpha;
            }
            else
            {
                srcBlend = Silk.NET.Vulkan.BlendFactor.SrcAlpha;
                dstBlend = Silk.NET.Vulkan.BlendFactor.OneMinusSrcAlpha;
            }

            PushConstantRange[]? push = kind switch
            {
                PipelineKind2D.Blur => new[]
                {
                    new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit, Offset = 0, Size = 64 },
                    new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 64, Size = 48 }
                },
                PipelineKind2D.Glitch => new[]
                {
                    new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit, Offset = 0, Size = 64 },
                    new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 64, Size = 32 }
                },
                PipelineKind2D.RoundedRect => new[]
                {
                    new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit, Offset = 0, Size = 64 },
                    new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 64, Size = 40 }
                },
                // Default: projection (vert) + HDR UI encode params (frag) in one push block
                _ => new[]
                {
                    new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = 80 }
                }
            };

            var pipeline = new VulkanPipeline(
                Context,
                vertCode,
                fragCode,
                layouts,
                format,
                enableBlending,
                srcBlend,
                dstBlend,
                Silk.NET.Vulkan.BlendOp.Add,
                push,
                sampleFlags,
                wideVertex2D: true);
            pipeline.Bindless = bindless;

            return new PipelineStateVK(pipeline, kind);
        }

        public override Texture CreateTexture(in TextureDesc desc) => new TextureVK(this, desc);
        public override TextureView CreateTextureView(Texture texture, in TextureViewDesc desc)
            => texture is TextureVK vk ? new TextureViewVK(this, vk, desc) : throw new ArgumentException("Texture must be Vulkan.", nameof(texture));
        public override Sampler CreateSampler(in SamplerDesc desc) => new SamplerVK(Context, desc);
        public override Fence CreateFence(in FenceDesc desc) => new FenceVK(Context, desc);
        public override TimelineSemaphore CreateTimelineSemaphore() => new TimelineSemaphoreVK(Context);
        public override CommandPool CreateCommandPool(QueueKind queue, bool resettable = true) => new CommandPoolVK(this, queue, resettable);
        public override ShaderModule CreateShaderModule(ReadOnlySpan<byte> bytecode) => new ShaderModuleVK(Context, bytecode);
        public override DescriptorSetLayout CreateDescriptorSetLayout(ReadOnlySpan<DescriptorBinding> bindings) => new DescriptorSetLayoutVK(Context, bindings);
        public override DescriptorSetLayout CreateDescriptorSetLayout(in DescriptorSetLayoutDesc desc)
            => new DescriptorSetLayoutVK(Context, desc.Bindings ?? Array.Empty<DescriptorBinding>(), desc.UpdateAfterBind);
        public override DescriptorPool CreateDescriptorPool(in DescriptorPoolDesc desc) => new DescriptorPoolVK(Context, desc);
        public override void UpdateDescriptorSet(DescriptorSet set, ReadOnlySpan<DescriptorWrite> writes) => DescriptorSetWriter.Update(Context, set, writes);
        public override PipelineState CreateGraphicsPipeline(in GraphicsPipelineDesc desc)
        {
            EnsureInitialized();
            bool meshPath = desc.MS is ShaderModuleVK;
            if (!meshPath && desc.VS is not ShaderModuleVK)
                throw new ArgumentException("Graphics pipelines require a Vulkan vertex or mesh shader.", nameof(desc));
            if (desc.FS is not ShaderModuleVK fs)
                throw new ArgumentException("Graphics pipelines require a Vulkan fragment shader.", nameof(desc));

            var layout = CreatePipelineLayout(desc.SetLayouts, desc.PushConstants);
            var entry = (byte*)SilkMarshal.StringToPtr("main");
            try
            {
                int stageCount = 0;
                var stages = stackalloc PipelineShaderStageCreateInfo[3];
                if (meshPath)
                {
                    if (desc.TS is ShaderModuleVK ts)
                        stages[stageCount++] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.TaskBitExt, Module = ts.Handle, PName = entry };
                    stages[stageCount++] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.MeshBitExt, Module = ((ShaderModuleVK)desc.MS!).Handle, PName = entry };
                }
                else
                {
                    stages[stageCount++] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = ((ShaderModuleVK)desc.VS!).Handle, PName = entry };
                }
                stages[stageCount++] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fs.Handle, PName = entry };

                var bindings = meshPath ? Array.Empty<VertexBindingDesc>() : (desc.VertexLayout.Bindings ?? Array.Empty<VertexBindingDesc>());
                var attributes = meshPath ? Array.Empty<VertexAttributeDesc>() : (desc.VertexLayout.Attributes ?? Array.Empty<VertexAttributeDesc>());
                var vkBindings = new VertexInputBindingDescription[bindings.Length];
                var vkAttributes = new VertexInputAttributeDescription[attributes.Length];
                for (int i = 0; i < bindings.Length; i++)
                    vkBindings[i] = new VertexInputBindingDescription { Binding = bindings[i].Binding, Stride = bindings[i].Stride, InputRate = bindings[i].PerInstance ? VertexInputRate.Instance : VertexInputRate.Vertex };
                for (int i = 0; i < attributes.Length; i++)
                    vkAttributes[i] = new VertexInputAttributeDescription { Location = attributes[i].Location, Binding = attributes[i].Binding, Format = VulkanConversions.ToVk(attributes[i].Format), Offset = attributes[i].Offset };

                var formats = (desc.ColorFormats ?? Array.Empty<GPUFormat>()).Select(VulkanConversions.ToVk).ToArray();
                var blendAttachments = new PipelineColorBlendAttachmentState[Math.Max(1, formats.Length)];
                for (int i = 0; i < blendAttachments.Length; i++)
                {
                    var b = desc.ColorBlends != null && i < desc.ColorBlends.Length ? desc.ColorBlends[i] : desc.Blend;
                    // Default blend factors when Enable but factors unset (zeroed struct): treat as Alpha.
                    var srcC = b.SrcColor;
                    var dstC = b.DstColor;
                    var srcA = b.SrcAlpha;
                    var dstA = b.DstAlpha;
                    if (b.Enable && srcC == default && dstC == default && !b.WriteR && !b.WriteG && !b.WriteB && !b.WriteA)
                    {
                        // Uninitialized BlendState with Enable=true — fall through; write masks default false.
                    }
                    if (b.Enable && srcC == BlendFactor.Zero && dstC == BlendFactor.Zero && srcA == BlendFactor.Zero && dstA == BlendFactor.Zero
                        && (b.WriteR || b.WriteG || b.WriteB || b.WriteA))
                    {
                        // Opaque-style enable with zero factors: use Alpha defaults for Alpha preset compatibility.
                        // Prefer explicit factors from Opaque/Alpha/Additive statics which set One/SrcAlpha.
                    }
                    var writeMask = (b.WriteR ? ColorComponentFlags.RBit : 0)
                                  | (b.WriteG ? ColorComponentFlags.GBit : 0)
                                  | (b.WriteB ? ColorComponentFlags.BBit : 0)
                                  | (b.WriteA ? ColorComponentFlags.ABit : 0);
                    if (writeMask == 0 && formats.Length > 0)
                        writeMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit;
                    bool blendEnable = b.Enable;
                    // Integer color formats never support COLOR_ATTACHMENT_BLEND (VUID-renderPass-06062).
                    if (i < formats.Length)
                    {
                        var fmt = (desc.ColorFormats ?? Array.Empty<GPUFormat>())[i];
                        if (fmt is GPUFormat.R32G32Uint or GPUFormat.R32Uint or GPUFormat.R8Uint or GPUFormat.R32G32B32A32Sint)
                            blendEnable = false;
                    }
                    blendAttachments[i] = new PipelineColorBlendAttachmentState
                    {
                        BlendEnable = blendEnable,
                        SrcColorBlendFactor = VulkanConversions.ToVk(srcC == default && b.Enable ? BlendFactor.SrcAlpha : srcC),
                        DstColorBlendFactor = VulkanConversions.ToVk(dstC == default && b.Enable ? BlendFactor.OneMinusSrcAlpha : dstC),
                        ColorBlendOp = VulkanConversions.ToVk(b.ColorOp),
                        SrcAlphaBlendFactor = VulkanConversions.ToVk(srcA == default && b.Enable ? BlendFactor.One : srcA),
                        DstAlphaBlendFactor = VulkanConversions.ToVk(dstA == default && b.Enable ? BlendFactor.OneMinusSrcAlpha : dstA),
                        AlphaBlendOp = VulkanConversions.ToVk(b.AlphaOp),
                        ColorWriteMask = writeMask
                    };
                }
                if (formats.Length == 0)
                    blendAttachments = Array.Empty<PipelineColorBlendAttachmentState>();

                var dynamics = new List<DynamicState> { DynamicState.Viewport, DynamicState.Scissor };
                if ((desc.Dynamic & DynamicStateFlags.DepthTest) != 0) dynamics.Add(DynamicState.DepthTestEnableExt);
                if ((desc.Dynamic & DynamicStateFlags.DepthWrite) != 0) dynamics.Add(DynamicState.DepthWriteEnableExt);
                if ((desc.Dynamic & DynamicStateFlags.CullMode) != 0) dynamics.Add(DynamicState.CullModeExt);
                var dynamicsArr = dynamics.ToArray();

                var compare = desc.DepthCompare == default && desc.DepthTest
                    ? CompareOp.LessOrEqual
                    : desc.DepthCompare;

                fixed (VertexInputBindingDescription* pBindings = vkBindings)
                fixed (VertexInputAttributeDescription* pAttributes = vkAttributes)
                fixed (Format* pFormats = formats)
                fixed (PipelineColorBlendAttachmentState* pBlends = blendAttachments)
                fixed (DynamicState* pDynamics = dynamicsArr)
                {
                    var rendering = new PipelineRenderingCreateInfo
                    {
                        SType = StructureType.PipelineRenderingCreateInfo,
                        ColorAttachmentCount = (uint)formats.Length,
                        PColorAttachmentFormats = formats.Length > 0 ? pFormats : null,
                        DepthAttachmentFormat = desc.HasDepth ? VulkanConversions.ToVk(desc.DepthFormat) : Format.Undefined
                    };
                    var vertex = new PipelineVertexInputStateCreateInfo
                    {
                        SType = StructureType.PipelineVertexInputStateCreateInfo,
                        VertexBindingDescriptionCount = (uint)vkBindings.Length,
                        PVertexBindingDescriptions = vkBindings.Length > 0 ? pBindings : null,
                        VertexAttributeDescriptionCount = (uint)vkAttributes.Length,
                        PVertexAttributeDescriptions = vkAttributes.Length > 0 ? pAttributes : null
                    };
                    var assembly = new PipelineInputAssemblyStateCreateInfo
                    {
                        SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                        Topology = VulkanConversions.ToVk(desc.Topology)
                    };
                    var viewport = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
                    var raster = new PipelineRasterizationStateCreateInfo
                    {
                        SType = StructureType.PipelineRasterizationStateCreateInfo,
                        PolygonMode = VulkanConversions.ToVk(desc.PolygonMode),
                        CullMode = VulkanConversions.ToVk(desc.Cull),
                        FrontFace = VulkanConversions.ToVk(desc.FrontFace),
                        LineWidth = 1,
                        DepthClampEnable = desc.DisableDepthClip && Context.SupportsDepthClamp,
                        DepthBiasEnable = desc.DepthBiasEnable,
                        DepthBiasConstantFactor = desc.DepthBiasConstant,
                        DepthBiasSlopeFactor = desc.DepthBiasSlope,
                        DepthBiasClamp = desc.DepthBiasClamp
                    };
                    // OpenGL GL_DEPTH_CLAMP = clamp + no near/far clip. Vulkan splits them;
                    // both are required so cube-face floor triangles do not cut rectangles.
                    var depthClip = new PipelineRasterizationDepthClipStateCreateInfoEXT
                    {
                        SType = StructureType.PipelineRasterizationDepthClipStateCreateInfoExt,
                        DepthClipEnable = !desc.DisableDepthClip
                    };
                    if (desc.DisableDepthClip && Context.SupportsDepthClipEnable)
                    {
                        depthClip.PNext = null;
                        raster.PNext = &depthClip;
                    }
                    var multisample = new PipelineMultisampleStateCreateInfo
                    {
                        SType = StructureType.PipelineMultisampleStateCreateInfo,
                        RasterizationSamples = VulkanConversions.ToVkSampleCount(desc.SampleCount > 0 ? desc.SampleCount : 1)
                    };
                    var depth = new PipelineDepthStencilStateCreateInfo
                    {
                        SType = StructureType.PipelineDepthStencilStateCreateInfo,
                        DepthTestEnable = desc.DepthTest,
                        DepthWriteEnable = desc.DepthWrite,
                        DepthCompareOp = VulkanConversions.ToVk(compare)
                    };
                    var blend = new PipelineColorBlendStateCreateInfo
                    {
                        SType = StructureType.PipelineColorBlendStateCreateInfo,
                        AttachmentCount = (uint)blendAttachments.Length,
                        PAttachments = blendAttachments.Length > 0 ? pBlends : null
                    };
                    var dynamic = new PipelineDynamicStateCreateInfo
                    {
                        SType = StructureType.PipelineDynamicStateCreateInfo,
                        DynamicStateCount = (uint)dynamicsArr.Length,
                        PDynamicStates = pDynamics
                    };
                    var info = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo,
                        PNext = &rendering,
                        StageCount = (uint)stageCount,
                        PStages = stages,
                        PVertexInputState = meshPath ? null : &vertex,
                        PInputAssemblyState = meshPath ? null : &assembly,
                        PViewportState = &viewport,
                        PRasterizationState = &raster,
                        PMultisampleState = &multisample,
                        PDepthStencilState = desc.HasDepth || desc.DepthTest ? &depth : null,
                        PColorBlendState = &blend,
                        PDynamicState = &dynamic,
                        Layout = layout
                    };
                    if (Context.Vk.CreateGraphicsPipelines(Context.Device, default, 1, &info, null, out var pipeline) != Result.Success)
                        throw new InvalidOperationException("Failed to create Vulkan graphics pipeline.");
                    return new PipelineStateVK(this, pipeline, layout, PipelineBindPoint.Graphics);
                }
            }
            catch { Context.Vk.DestroyPipelineLayout(Context.Device, layout, null); throw; }
            finally { SilkMarshal.Free((nint)entry); }
        }
        public override PipelineState CreateComputePipeline(in ComputePipelineDesc desc)
        {
            EnsureInitialized();
            if (desc.CS is not ShaderModuleVK cs) throw new ArgumentException("Compute pipelines require a Vulkan compute shader.", nameof(desc));
            var layout = CreatePipelineLayout(desc.SetLayouts, desc.PushConstants);
            var entry = (byte*)SilkMarshal.StringToPtr("main");
            try
            {
                var stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = cs.Handle, PName = entry };
                var info = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = layout };
                if (Context.Vk.CreateComputePipelines(Context.Device, default, 1, &info, null, out var pipeline) != Result.Success) throw new InvalidOperationException("Failed to create Vulkan compute pipeline.");
                return new PipelineStateVK(this, pipeline, layout, PipelineBindPoint.Compute);
            }
            catch { Context.Vk.DestroyPipelineLayout(Context.Device, layout, null); throw; }
            finally { SilkMarshal.Free((nint)entry); }
        }

        private PipelineLayout CreatePipelineLayout(DescriptorSetLayout[]? layouts, PushConstantRangeDesc[]? constants)
        {
            var vkLayouts = (layouts ?? Array.Empty<DescriptorSetLayout>()).Select(x => x is DescriptorSetLayoutVK vk ? vk.Handle : throw new ArgumentException("Descriptor layouts must be Vulkan.")).ToArray();
            var ranges = (constants ?? Array.Empty<PushConstantRangeDesc>()).Select(x => new PushConstantRange { StageFlags = VulkanConversions.ToVk(x.Stages), Offset = x.Offset, Size = x.Size }).ToArray();
            fixed (Silk.NET.Vulkan.DescriptorSetLayout* pLayouts = vkLayouts)
            fixed (PushConstantRange* pRanges = ranges)
            {
                var info = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = (uint)vkLayouts.Length, PSetLayouts = pLayouts, PushConstantRangeCount = (uint)ranges.Length, PPushConstantRanges = pRanges };
                if (Context.Vk.CreatePipelineLayout(Context.Device, &info, null, out var layout) != Result.Success) throw new InvalidOperationException("Failed to create Vulkan pipeline layout.");
                return layout;
            }
        }

        public override void Dispose()
        {
            if (_disposed)
                return;

            if (_initialized)
            {
                try { WaitIdle(); } catch { /* best-effort */ }

                _descriptorPool?.Dispose();
                _descriptorSetLayout?.Dispose();
                _commandPool?.Dispose();
                _frameTimeline?.Dispose();
                _descriptorPool = null;
                _descriptorSetLayout = null;
                _commandPool = null;
                _frameTimeline = null;

                if (_ownsEngine)
                    VulkanEngine.Shutdown();

                _initialized = false;
                _frameActive = false;
            }

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void CreateSharedResources()
        {
            _commandPool = new VulkanCommandPool(Context);
            _descriptorSetLayout = new VulkanDescriptorSetLayout(Context);
            _descriptorPool = new VulkanDescriptorPool(Context, 8192);
            // Share the engine's frame timeline so 3D submit chains stay coherent.
            _frameTimeline = Context.FrameSync != null
                ? new FrameTimelineVK(Context, Context.FrameSync)
                : new FrameTimelineVK(Context);
        }

        private void EnsureInitialized()
        {
            ThrowIfDisposed();
            if (!_initialized)
                throw new InvalidOperationException("GraphicsAPIVK is not initialized.");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(GraphicsAPIVK));
        }
    }
}
