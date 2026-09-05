using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.Core;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;

namespace Virtual3D.Draw
{
    public class FSR3Upscaler : IUpscaler, IDisposable
    {
        private int _width;
        private int _height;
        private int _renderWidth;
        private int _renderHeight;
        private bool _initialized;

        private CommandPool _commandPool;
        private CommandBuffer[] _commandBuffers = new CommandBuffer[2];
        private Fence[] _fences = new Fence[2];
        
        public string Name => "FSR 3.1";

        public FSR3Upscaler() { }

        public FSR3Upscaler(int width, int height)
        {
            this._width = width;
            this._height = height;
        }

        public void Initialize(int width, int height)
        {
            this._width = width;
            this._height = height;
            
            var mgr = VulkanRTManager.Current;
            if (mgr == null)
            {
                Console.WriteLine("[FSR3] Deferred initialization until VulkanRTManager is available.");
                return;
            }

            Initialize(mgr.Context);
        }

        public unsafe void Initialize(VulkanRTContext ctxVk)
        {
            if (_initialized) return;

            var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = ctxVk.QueueFamilyIndex, Flags = CommandPoolCreateFlags.ResetCommandBufferBit };
            ctxVk.Vk.CreateCommandPool(ctxVk.Device, &poolInfo, null, out _commandPool);

            var allocInfoCB = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _commandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 2 };
            fixed (CommandBuffer* pCB = _commandBuffers) ctxVk.Vk.AllocateCommandBuffers(ctxVk.Device, &allocInfoCB, pCB);

            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            ctxVk.Vk.CreateFence(ctxVk.Device, &fenceInfo, null, out _fences[0]);
            ctxVk.Vk.CreateFence(ctxVk.Device, &fenceInfo, null, out _fences[1]);

            IntPtr procAddr = ctxVk.Vk.Context.GetProcAddress("vkGetDeviceProcAddr");

            Console.WriteLine($"[FSR3] Initializing at {_width}x{_height}. ProcAddr: {procAddr}");

            int ret = FSR3Native.FSR_Init(
                (IntPtr)ctxVk.Instance.Handle,
                (IntPtr)ctxVk.Device.Handle, 
                (IntPtr)ctxVk.PhysicalDevice.Handle, 
                procAddr, 
                _width, _height);

            if (ret == 0)
            {
                _initialized = true;
                Console.WriteLine("[FSR3] Native Init Success");
            }
            else
            {
                Console.WriteLine($"[FSR3] Native Init Failed with code: 0x{ret:X}");
            }
        }

        public bool Upscale(RenderTarget2D input, RenderTarget2D velocity, RenderTarget2D depth, RenderTarget2D output, Vector2 jitter)
        {
            Console.WriteLine("[ECS] Pass: FSR3 Upscale");
            unsafe 
            {
                if (!_initialized)
                {
                    var currentMgr = VulkanRTManager.Current;
                    if (currentMgr != null) 
                    {
                        Initialize(currentMgr.Context);
                    }
                    
                    if (!_initialized) return false;
                }

                var mgr = VulkanRTManager.Current;
                if (mgr == null) return false;

                float camNear = GameRenderer.NearPlane;
                float camFar = GameRenderer.FarPlane;
                float camFov = GameRenderer.CurrentFOV * (float)Math.PI / 180.0f;

                float deltaMS = (float)GameManager.DeltaTime * 1000.0f;
                
                var cmd = _commandBuffers[GameRenderer.FrameIndex];
                fixed (Fence* pFence = &_fences[GameRenderer.FrameIndex])
                {
                    Profiler.BeginSample("VK: Wait For FSR3 GPU");
                    mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, pFence, true, ulong.MaxValue);
                    mgr.Context.Vk.ResetFences(mgr.Context.Device, 1, pFence);
                    Profiler.EndSample("VK: Wait For FSR3 GPU");
                }

                var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
                mgr.Context.Vk.BeginCommandBuffer(cmd, &beginInfo);
                Console.WriteLine($"[FSR3] Dispatching upscale. CB: 0x{cmd.Handle:X}, Color: 0x{mgr.MainOutputImage.Handle:X}");

                // 2. Synchronization for FSR3 (Maintain General Layout)
                ImageMemoryBarrier[] barriers = new ImageMemoryBarrier[4];
                barriers[0] = CreateBarrier(mgr.MainOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                barriers[1] = CreateBarrier(mgr.MainVelocityImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                barriers[2] = CreateBarrier(mgr.MainLinearDepthImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                barriers[3] = CreateBarrier(mgr.MainUpscaleOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderWriteBit);

                fixed (ImageMemoryBarrier* pBarriers = barriers)
                {
                    VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 4, pBarriers);
                }
          
                // 3. Dispatch FSR 3
                Profiler.BeginSample("FSR3 - Native Call");
                int ret = FSR3Native.FSR_Upscale(
                    (IntPtr)cmd.Handle,
                    (IntPtr)mgr.MainOutputImage.Handle,
                    (IntPtr)mgr.MainVelocityImage.Handle,
                    (IntPtr)mgr.MainLinearDepthImage.Handle,
                    (IntPtr)mgr.MainUpscaleOutputImage.Handle,
                    mgr.RenderWidth, mgr.RenderHeight,
                    jitter.X * (float)mgr.RenderWidth, -jitter.Y * (float)mgr.RenderHeight,
                    0.0f, // Reset
                    1.0f, // Exposure
                    deltaMS,
                    camNear,
                    camFar,
                    camFov
                );
             
                Profiler.EndSample("FSR3 - Native Call");

                // 4. Post-Dispatch Synchronization
                ImageMemoryBarrier[] postBarriers = new ImageMemoryBarrier[6];
                // Transition MainUpscaleOutputImage back for general reading (e.g. UI)
                postBarriers[0] = CreateBarrier(mgr.MainUpscaleOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                postBarriers[1] = CreateBarrier(mgr.MainOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                postBarriers[2] = CreateBarrier(mgr.MainVelocityImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                postBarriers[3] = CreateBarrier(mgr.MainLinearDepthImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                postBarriers[4] = CreateBarrier(mgr.MainDepthImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                postBarriers[5] = CreateBarrier(mgr.MainNormalImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);

                fixed (ImageMemoryBarrier* pPostBarriers = postBarriers)
                {
                    VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 6, pPostBarriers);
                }

                mgr.Context.Vk.EndCommandBuffer(cmd);

                var sync = mgr.Context.FrameSync;
                var timeline = sync.TimelineSemaphore;
                int fIdx = GameRenderer.FrameIndex;
                ulong ppValue = sync.PpComplete(fIdx);

                if (ppValue == 0 || GameManager.CineExportInProgress)
                {
                    mgr.Context.SafeSubmit(
                        cmd,
                        _fences[fIdx],
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty);
                }
                else
                {
                    ReadOnlySpan<SemaphoreSubmitInfo> waitInfos = stackalloc SemaphoreSubmitInfo[]
                    {
                        VulkanFrameSync.TimelineWait(
                            timeline,
                            ppValue,
                            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.ColorAttachmentOutputBit),
                    };

                    ulong presentationSignal = sync.AllocateSignalValue();
                    sync.SetPresentationReady(fIdx, presentationSignal);
                    ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
                    {
                        VulkanFrameSync.TimelineSignal(timeline, presentationSignal),
                    };
                    mgr.Context.SafeSubmit(cmd, _fences[fIdx], waitInfos, signalInfos);
                }

                if (ret != 0)
                {
                    if (GameRenderer.FrameCount % 60 == 0)
                        Console.WriteLine($"[FSR3] Upscale Failed with error code: 0x{ret:X}.");
                }
            }
            return true;
        }

        public unsafe void WaitForGpuComplete(int frameIdx)
        {
            if (!_initialized || frameIdx < 0 || frameIdx >= _fences.Length)
                return;

            var mgr = VulkanRTManager.Current;
            if (mgr == null)
                return;

            var fence = _fences[frameIdx];
            if (fence.Handle != 0)
                mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, &fence, true, ulong.MaxValue);
        }

        private ImageMemoryBarrier CreateBarrier(Image image, ImageLayout oldLayout, ImageLayout newLayout, AccessFlags dstAccess)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.None,
                DstAccessMask = dstAccess,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored
            };

            if (oldLayout == ImageLayout.General) barrier.SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal) barrier.SrcAccessMask = AccessFlags.ShaderReadBit;

            if (newLayout == ImageLayout.General) barrier.DstAccessMask |= AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;

            return barrier;
        }

        public void Resize(int width, int height, int renderW = 0, int renderH = 0)
        {
            if (renderW == 0) renderW = width;
            if (renderH == 0) renderH = height;

            if (this._width == width && this._height == height && this._renderWidth == renderW && this._renderHeight == renderH) return;
            
            this._width = width;
            this._height = height;
            this._renderWidth = renderW;
            this._renderHeight = renderH;
            
            Dispose();
            var mgr = VulkanRTManager.Current;
            if (mgr != null) Initialize(mgr.Context);
        }

        public unsafe void Dispose()
        {
            if (_initialized)
            {
                var mgr = VulkanRTManager.Current;
                if (mgr != null)
                {
                    mgr.Context.SafeDeviceWaitIdle();
                    if (_fences[0].Handle != 0) mgr.Context.Vk.DestroyFence(mgr.Context.Device, _fences[0], null);
                    if (_fences[1].Handle != 0) mgr.Context.Vk.DestroyFence(mgr.Context.Device, _fences[1], null);
                    fixed (CommandBuffer* pCB = _commandBuffers) mgr.Context.Vk.FreeCommandBuffers(mgr.Context.Device, _commandPool, 2, pCB);
                    if (_commandPool.Handle != 0) mgr.Context.Vk.DestroyCommandPool(mgr.Context.Device, _commandPool, null);
                }
                FSR3Native.FSR_Destroy();
                _initialized = false;
            }
        }
    }
}
