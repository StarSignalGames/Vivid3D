using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.Core;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// FSR3 upscale-only plug-in stage. Same graphics queue after PostComplete; signals PresentReady.
    /// Native (lifecycle Off) never constructs or waits on this path.
    /// </summary>
    public class FSR3Upscaler : IUpscaler, IDisposable
    {
        private int _width;
        private int _height;
        private int _renderWidth;
        private int _renderHeight;
        private bool _initialized;
        /// <summary>
        /// Remaining FSR dispatches that pass reset=1. Mid-session enable needs several frames
        /// so history is not seeded from pre-jitter PrevViewProj / camera motion.
        /// </summary>
        private int _resetFramesRemaining;
        private const int HistoryResetFrames = 16;
        /// <summary>After a CPU hitch, a short reset avoids one-frame “rewind” from stale FSR history.</summary>
        private const int HitchResetFrames = 2;
        float _deltaEmaMs = -1f;
        /// <summary>One settle frame after Init before first dispatch (FFX context warm-up).</summary>
        private bool _deferFirstDispatch;
        /// <summary>Per-worker ping-pong slot (overlapped Task.Run must not share instance fields).</summary>
        [ThreadStatic] private static int t_dispatchSlot;

        private CommandPool _commandPool;
        private CommandBuffer[] _commandBuffers = new CommandBuffer[2];
        private Fence[] _fences = new Fence[2];

        public string Name => "FSR 3.1";
        public bool IsNativeReady => _initialized;

        public void SetDispatchSlot(int frameIdx) => t_dispatchSlot = frameIdx & 1;

        public FSR3Upscaler() { }

        public FSR3Upscaler(int width, int height)
        {
            _width = width;
            _height = height;
            _renderWidth = width;
            _renderHeight = height;
        }

        public void Initialize(int width, int height)
        {
            _width = width;
            _height = height;
            if (_renderWidth <= 0) _renderWidth = width;
            if (_renderHeight <= 0) _renderHeight = height;
        }

        public unsafe void Initialize(VulkanRTContext ctxVk)
        {
            if (_initialized) return;

            var rt = VulkanRTManager.Current;
            if (rt != null)
            {
                if (rt.Width > 0) _width = rt.Width;
                if (rt.Height > 0) _height = rt.Height;
                if (rt.RenderWidth > 0) _renderWidth = rt.RenderWidth;
                if (rt.RenderHeight > 0) _renderHeight = rt.RenderHeight;
            }

            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = ctxVk.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.ResetCommandBufferBit
            };
            ctxVk.Vk.CreateCommandPool(ctxVk.Device, &poolInfo, null, out _commandPool);

            var allocInfoCB = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = _commandPool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 2
            };
            fixed (CommandBuffer* pCB = _commandBuffers)
                ctxVk.Vk.AllocateCommandBuffers(ctxVk.Device, &allocInfoCB, pCB);

            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            ctxVk.Vk.CreateFence(ctxVk.Device, &fenceInfo, null, out _fences[0]);
            ctxVk.Vk.CreateFence(ctxVk.Device, &fenceInfo, null, out _fences[1]);

            IntPtr procAddr = ctxVk.Vk.Context.GetProcAddress("vkGetDeviceProcAddr");
            int rw = _renderWidth > 0 ? _renderWidth : _width;
            int rh = _renderHeight > 0 ? _renderHeight : _height;

            EngineDiagnostics.PrintEditor(
                $"[FSR3] Initializing SDR render {rw}x{rh} -> display {_width}x{_height}. ProcAddr: {procAddr}");

            int ret = FSR3Native.FSR_Init(
                (IntPtr)ctxVk.Instance.Handle,
                (IntPtr)ctxVk.Device.Handle,
                (IntPtr)ctxVk.PhysicalDevice.Handle,
                procAddr,
                rw, rh,
                _width, _height);

            if (ret == 0)
            {
                _initialized = true;
                RequestHistoryReset(HistoryResetFrames);
                _deferFirstDispatch = true;
                EngineDiagnostics.PrintEditor("[FSR3] Native Init Success (dispatch next frame)");
                LogNativeDllHashes();
            }
            else
            {
                EngineDiagnostics.PrintEditor($"[FSR3] Native Init Failed with code: 0x{ret:X}");
                DestroyGpuObjects(ctxVk);
            }
        }

        private static void LogNativeDllHashes()
        {
            try
            {
                string dir = AppContext.BaseDirectory;
                string lfc = Sha16(Path.Combine(dir, NativeLibNames.LFCAcceleratorFile));
                string ffx = Sha16(Path.Combine(dir, NativeLibNames.FidelityFxVkFile));
                Console.WriteLine($"[FSR3] Native libs dir={dir}");
                Console.WriteLine($"[FSR3] Native libs LFCAccelerator={lfc} amd_fidelityfx_vk={ffx}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FSR3] Native DLL hash log failed: {ex.Message}");
            }
        }

        private static string Sha16(string path)
        {
            if (!File.Exists(path))
                return "MISSING";
            using var fs = File.OpenRead(path);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash.AsSpan(0, 8));
        }

        public bool Upscale(RenderTarget2D input, RenderTarget2D velocity, RenderTarget2D depth, RenderTarget2D output, Vector2 jitter)
        {
            unsafe
            {
                var mgr = VulkanRTManager.Current;
                if (mgr == null)
                    return false;

                if (!_initialized)
                {
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                if (_deferFirstDispatch)
                {
                    _deferFirstDispatch = false;
                    mgr.UpscalePresentWritten = false;
                    EngineDiagnostics.PrintEditor("[FSR3] First dispatch deferred one frame after Init");
                    return false;
                }

                if (mgr.MainSdrColorImage.Handle == 0 || mgr.MainUpscaleOutputImage.Handle == 0)
                {
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                if (mgr.MainVelocityImage.Handle == 0 || mgr.MainDepthImage.Handle == 0)
                {
                    Console.WriteLine("[FSR3] Missing velocity/device-depth — skip dispatch");
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                float camNear = GameRenderer.NearPlane;
                float camFar = GameRenderer.FarPlane;
                float camFov = GameRenderer.CurrentFOV * (float)Math.PI / 180.0f;
                float deltaMS = (float)GameManager.DeltaTime * 1000.0f;
                if (deltaMS < 1e-3f)
                    deltaMS = 16.0f;

                // Large frame-time spikes leave FSR history on the pre-hitch camera pose.
                // Reprojecting that into the next frame reads as “went back one frame.”
                if (_deltaEmaMs < 0f)
                    _deltaEmaMs = deltaMS;
                else
                {
                    if (deltaMS > 28f && deltaMS > _deltaEmaMs * 2.75f)
                        RequestHistoryReset(HitchResetFrames);
                    _deltaEmaMs = _deltaEmaMs * 0.90f + MathF.Min(deltaMS, 50f) * 0.10f;
                }
                // Cap what we tell FSR — a 100ms hitch as “frame delta” warps temporal weights.
                if (deltaMS > 33.3f)
                    deltaMS = 33.3f;

                var sync = mgr.Context.FrameSync;
                int fIdx = t_dispatchSlot & 1;
                ulong ppValue = sync.PpComplete(fIdx);
                ulong rasterValue = sync.RasterComplete(fIdx);
                ulong waitValue = ppValue > rasterValue ? ppValue : rasterValue;

                if (waitValue == 0 || GameManager.CineExportInProgress)
                {
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                var cmd = _commandBuffers[fIdx];
                var fence = _fences[fIdx];
                var waitRes = mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, &fence, true, 2_000_000_000UL);
                if (waitRes != Result.Success)
                {
                    Console.WriteLine($"[FSR3] Fence wait failed ({waitRes}) — skipping upscale");
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                mgr.Context.Vk.ResetCommandBuffer(cmd, CommandBufferResetFlags.None);
                var beginInfo = new CommandBufferBeginInfo
                {
                    SType = StructureType.CommandBufferBeginInfo,
                    Flags = CommandBufferUsageFlags.OneTimeSubmitBit
                };
                mgr.Context.Vk.BeginCommandBuffer(cmd, &beginInfo);

                // Color / velocity / output stay GENERAL (ColorBit).
                BarrierColorResources(mgr.Context.Vk, cmd,
                    mgr.MainSdrColorImage, mgr.MainVelocityImage, mgr.MainUpscaleOutputImage);

                // Device depth: raster often leaves DepthStencil* — move to GENERAL for FFX.
                var raster = GameRenderer.Current?.RasterManager;
                ImageLayout depthOld = raster?.MainDepthLayout ?? ImageLayout.DepthStencilAttachmentOptimal;
                if (depthOld == ImageLayout.Undefined)
                    depthOld = ImageLayout.DepthStencilAttachmentOptimal;
                BarrierDeviceDepth(mgr.Context.Vk, cmd, mgr.MainDepthImage, depthOld, ImageLayout.General);
                raster?.SetMainDepthLayout(ImageLayout.General);

                float reset = _resetFramesRemaining > 0 ? 1.0f : 0.0f;

                int ret = FSR3Native.FSR_Upscale(
                    (IntPtr)cmd.Handle,
                    (IntPtr)mgr.MainSdrColorImage.Handle,
                    (IntPtr)mgr.MainVelocityImage.Handle,
                    (IntPtr)mgr.MainDepthImage.Handle,
                    (IntPtr)mgr.MainUpscaleOutputImage.Handle,
                    IntPtr.Zero, // no reactive / transparency mask
                    mgr.RenderWidth, mgr.RenderHeight,
                    // Cauldron: jitterOffset = (−jx, −jy) when proj NDC used (−2jx/W, +2jy/H).
                    -jitter.X, -jitter.Y,
                    reset,
                    1.0f,
                    deltaMS,
                    camNear,
                    camFar,
                    camFov);

                BarrierColorResources(mgr.Context.Vk, cmd,
                    mgr.MainSdrColorImage, mgr.MainVelocityImage, mgr.MainUpscaleOutputImage);
                BarrierDeviceDepth(mgr.Context.Vk, cmd, mgr.MainDepthImage, ImageLayout.General, ImageLayout.General);

                mgr.Context.Vk.EndCommandBuffer(cmd);

                if (ret != 0)
                {
                    Console.WriteLine($"[FSR3] Upscale record failed: 0x{ret:X} — not submitting");
                    mgr.UpscalePresentWritten = false;
                    return false;
                }

                if (_resetFramesRemaining > 0)
                    _resetFramesRemaining--;

                var timeline = sync.TimelineSemaphore;
                ulong presentationSignal = sync.AllocateSignalValue();
                sync.SetPresentationReadyFromFsr(fIdx, presentationSignal);

                ReadOnlySpan<SemaphoreSubmitInfo> waitInfos = ReadOnlySpan<SemaphoreSubmitInfo>.Empty;
                ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
                {
                    VulkanFrameSync.TimelineSignal(timeline, presentationSignal),
                };

                if (GameRenderer.FrameCount < 8 || GameRenderer.FrameCount % 300 == 0)
                {
                    Console.WriteLine(
                        $"[FSR3] Submitting SDR+deviceDepth dispatch fIdx={fIdx} {mgr.RenderWidth}x{mgr.RenderHeight}->{mgr.Width}x{mgr.Height} " +
                        $"waitTimeline=0 (pp={ppValue} raster={rasterValue}) presentSig={presentationSignal} reset={reset}");
                }

                mgr.Context.Vk.ResetFences(mgr.Context.Device, 1, &fence);
                try
                {
                    mgr.Context.SafeSubmit(cmd, fence, waitInfos, signalInfos);
                }
                catch
                {
                    sync.HostSignal(presentationSignal);
                    throw;
                }

                mgr.UpscalePresentWritten = false;
                return true;
            }
        }

        public unsafe bool IsGpuComplete(int frameIdx)
        {
            if (!_initialized || frameIdx < 0 || frameIdx >= _fences.Length)
                return true;
            var mgr = VulkanRTManager.Current;
            if (mgr == null)
                return true;
            var fence = _fences[frameIdx];
            if (fence.Handle == 0)
                return true;
            return mgr.Context.Vk.GetFenceStatus(mgr.Context.Device, fence) == Result.Success;
        }

        public unsafe void WaitForGpuComplete(int frameIdx)
            => WaitForGpuComplete(frameIdx, 2_000_000_000UL);

        public unsafe void WaitForGpuComplete(int frameIdx, ulong timeoutNs)
        {
            if (!_initialized || frameIdx < 0 || frameIdx >= _fences.Length)
                return;

            var mgr = VulkanRTManager.Current;
            if (mgr == null)
                return;

            var fence = _fences[frameIdx];
            if (fence.Handle == 0)
                return;
            var waitRes = mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, &fence, true, timeoutNs);
            if (waitRes != Result.Success)
                Console.WriteLine($"[FSR3] WaitForGpuComplete frame {frameIdx} → {waitRes}");
        }

        private static void BarrierColorResources(Vk vk, CommandBuffer cmd, Image color, Image velocity, Image output)
        {
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            Span<ImageMemoryBarrier2> barriers = stackalloc ImageMemoryBarrier2[3];
            barriers[0] = GenBarrier(color, range);
            barriers[1] = GenBarrier(velocity, range);
            barriers[2] = GenBarrier(output, range);
            VulkanSync.PipelineBarrier2(vk, cmd, 0, ReadOnlySpan<MemoryBarrier2>.Empty,
                ReadOnlySpan<BufferMemoryBarrier2>.Empty, barriers);
        }

        private static void BarrierDeviceDepth(Vk vk, CommandBuffer cmd, Image depth, ImageLayout oldLayout, ImageLayout newLayout)
        {
            var range = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1);
            Span<ImageMemoryBarrier2> barriers = stackalloc ImageMemoryBarrier2[1];
            barriers[0] = new ImageMemoryBarrier2
            {
                SType = StructureType.ImageMemoryBarrier2,
                SrcStageMask = PipelineStageFlags2.AllCommandsBit,
                DstStageMask = PipelineStageFlags2.ComputeShaderBit,
                SrcAccessMask = AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit
                    | AccessFlags2.DepthStencilAttachmentWriteBit | AccessFlags2.DepthStencilAttachmentReadBit,
                DstAccessMask = AccessFlags2.ShaderReadBit,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = depth,
                SubresourceRange = range
            };
            VulkanSync.PipelineBarrier2(vk, cmd, 0, ReadOnlySpan<MemoryBarrier2>.Empty,
                ReadOnlySpan<BufferMemoryBarrier2>.Empty, barriers);
        }

        private static ImageMemoryBarrier2 GenBarrier(Image image, ImageSubresourceRange range) => new()
        {
            SType = StructureType.ImageMemoryBarrier2,
            SrcStageMask = PipelineStageFlags2.AllCommandsBit,
            DstStageMask = PipelineStageFlags2.ComputeShaderBit,
            SrcAccessMask = AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit,
            DstAccessMask = AccessFlags2.ShaderReadBit | AccessFlags2.ShaderWriteBit,
            OldLayout = ImageLayout.General,
            NewLayout = ImageLayout.General,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = range
        };

        public void Resize(int width, int height, int renderW = 0, int renderH = 0)
        {
            if (renderW == 0) renderW = width;
            if (renderH == 0) renderH = height;

            bool displayChanged = _width != width || _height != height;
            bool renderChanged = _renderWidth != renderW || _renderHeight != renderH;
            if (!displayChanged && !renderChanged)
                return;

            _width = width;
            _height = height;
            _renderWidth = renderW;
            _renderHeight = renderH;
            RequestHistoryReset(HistoryResetFrames);

            if (!_initialized || !displayChanged)
                return;

            ShutdownNative();
            var mgr = VulkanRTManager.Current;
            if (mgr != null)
                Initialize(mgr.Context);
        }

        /// <summary>Destroy native FFX context + GPU objects; safe when already Off.</summary>
        public void ShutdownNative()
        {
            if (!_initialized && _commandPool.Handle == 0)
                return;
            Dispose();
        }

        private unsafe void DestroyGpuObjects(VulkanRTContext ctxVk)
        {
            if (_fences[0].Handle != 0) ctxVk.Vk.DestroyFence(ctxVk.Device, _fences[0], null);
            if (_fences[1].Handle != 0) ctxVk.Vk.DestroyFence(ctxVk.Device, _fences[1], null);
            if (_commandPool.Handle != 0)
            {
                fixed (CommandBuffer* pCB = _commandBuffers)
                    ctxVk.Vk.FreeCommandBuffers(ctxVk.Device, _commandPool, 2, pCB);
                ctxVk.Vk.DestroyCommandPool(ctxVk.Device, _commandPool, null);
            }
            _fences[0] = default;
            _fences[1] = default;
            _commandPool = default;
            _commandBuffers[0] = default;
            _commandBuffers[1] = default;
        }

        public unsafe void Dispose()
        {
            var mgr = VulkanRTManager.Current;
            if (mgr != null && _initialized)
            {
                WaitForGpuComplete(0);
                WaitForGpuComplete(1);
                try { mgr.Context.SafeWaitIdle(); }
                catch { /* best-effort */ }
            }

            if (_initialized)
            {
                FSR3Native.FSR_Destroy();
                _initialized = false;
            }

            if (mgr != null)
                DestroyGpuObjects(mgr.Context);

            _deferFirstDispatch = false;
            _resetFramesRemaining = 0;
            _deltaEmaMs = -1f;
        }

        /// <summary>
        /// Force FFX history discard for the next <paramref name="frames"/> successful dispatches.
        /// Mid-session enable must clear more than one frame (camera/PrevViewProj were unjittered).
        /// </summary>
        public void RequestHistoryReset(int frames = HistoryResetFrames)
        {
            if (frames < 1)
                frames = 1;
            if (frames > _resetFramesRemaining)
                _resetFramesRemaining = frames;
        }
    }
}
