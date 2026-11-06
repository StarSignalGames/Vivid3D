using System;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Image = Silk.NET.Vulkan.Image;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanSwapchain : IDisposable
    {
        /// <summary>
        /// When true, prefers Mailbox/Immediate over Fifo. GamePlayer sets this before
        /// creating the window; the editor leaves it false so present stays vsync-paced.
        /// </summary>
        public static bool PreferUncappedPresent { get; set; }
        private Draw.VulkanRTContext _ctx;
        private SwapchainKHR _swapchain;
        private SurfaceKHR _surface;
        private KhrSurface _khrSurface;
        private KhrSwapchain _khrSwapchain;
        private KhrPresentWait? _khrPresentWait;
        private bool _presentWaitEnabled;
        private ulong _nextPresentId = 1;
        private ulong[] _pendingPresentIds = Array.Empty<ulong>();

        private Image[] _images;
        private ImageView[] _imageViews;
        private Format _imageFormat;
        private ColorSpaceKHR _colorSpace = ColorSpaceKHR.SpaceSrgbNonlinearKhr;
        private Extent2D _extent;
        private bool _preferTransparentAlpha;

        /// <summary>When true, CreateOrRecreate prefers HDR surface formats.</summary>
        public bool PreferHdr { get; set; }
        public Format PreferredHdrFormat { get; set; } = Format.R16G16B16A16Sfloat;
        public ColorSpaceKHR PreferredHdrColorSpace { get; set; } = ColorSpaceKHR.SpaceExtendedSrgbLinearExt;

        // Synchronization primitives for async rendering
        private Silk.NET.Vulkan.Semaphore[] _imageAvailableSemaphores;
        private Silk.NET.Vulkan.Semaphore[] _renderFinishedSemaphores;
        private Silk.NET.Vulkan.Semaphore[] _uiDrawFinishedSemaphores;
        private Fence[] _inFlightFences;
        private int _maxFramesInFlight = 3;
        private int _currentFrame = 0;

        public int MaxFramesInFlight => _maxFramesInFlight;
        public int CurrentFrame => _currentFrame;
        public Silk.NET.Vulkan.Semaphore ImageAvailableSemaphore => _imageAvailableSemaphores[_currentFrame];
        public Silk.NET.Vulkan.Semaphore RenderFinishedSemaphore => _renderFinishedSemaphores[_currentFrame];
        /// <summary>Signaled when the game UI blit to the swapchain image has been submitted.</summary>
        public Silk.NET.Vulkan.Semaphore UiDrawFinishedSemaphore => _uiDrawFinishedSemaphores[_currentFrame];
        public Fence InFlightFence => _inFlightFences[_currentFrame];

        public SwapchainKHR Handle => _swapchain;
        public SurfaceKHR Surface => _surface;
        public Image[] Images => _images;
        public ImageView[] ImageViews => _imageViews;
        public Format ImageFormat => _imageFormat;
        public ColorSpaceKHR ColorSpace => _colorSpace;
        public bool IsHdrSwapchain => _colorSpace != ColorSpaceKHR.SpaceSrgbNonlinearKhr;
        public Extent2D Extent => _extent;
        /// <summary>True when swapchain images were created with TRANSFER_SRC (UI region capture).</summary>
        public bool SupportsTransferSrc { get; private set; }

        public bool SupportsHdrFormat(Format format, ColorSpaceKHR colorSpace)
        {
            try
            {
                uint formatCount = 0;
                _khrSurface.GetPhysicalDeviceSurfaceFormats(_ctx.PhysicalDevice, _surface, &formatCount, null);
                if (formatCount == 0) return false;
                var formats = stackalloc SurfaceFormatKHR[(int)formatCount];
                _khrSurface.GetPhysicalDeviceSurfaceFormats(_ctx.PhysicalDevice, _surface, &formatCount, formats);
                for (int i = 0; i < formatCount; i++)
                {
                    if (formats[i].Format == format && formats[i].ColorSpace == colorSpace)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private SurfaceFormatKHR ChooseSurfaceFormat(SurfaceFormatKHR* formats, uint formatCount)
        {
            if (PreferHdr)
            {
                for (int i = 0; i < formatCount; i++)
                {
                    if (formats[i].Format == PreferredHdrFormat && formats[i].ColorSpace == PreferredHdrColorSpace)
                        return formats[i];
                }
                // Fall through to SDR if preferred HDR pair missing.
            }

            SurfaceFormatKHR surfaceFormat = formats[0];
            for (int i = 0; i < formatCount; i++)
            {
                if (formats[i].Format == Format.B8G8R8A8Unorm && formats[i].ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                    return formats[i];
            }
            for (int i = 0; i < formatCount; i++)
            {
                if (formats[i].Format == Format.R8G8B8A8Unorm && formats[i].ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                    return formats[i];
            }
            return surfaceFormat;
        }

        public unsafe VulkanSwapchain(Draw.VulkanRTContext ctx, Window* window, uint width, uint height, bool preferTransparentAlpha = false)
        {
            _ctx = ctx;
            _preferTransparentAlpha = preferTransparentAlpha;

            if (!_ctx.Vk.TryGetInstanceExtension(_ctx.Instance, out _khrSurface))
                throw new Exception("VK_KHR_surface not found.");
            if (!_ctx.Vk.TryGetDeviceExtension(_ctx.Instance, _ctx.Device, out _khrSwapchain))
                throw new Exception("VK_KHR_swapchain not found.");

            // PreferUncappedPresent already cleared SupportsPresentWait at device create;
            // still refuse wiring if someone toggles pacing later while uncapped.
            if (PresentPacingFramesBack > 0
                && !PreferUncappedPresent
                && _ctx.SupportsPresentWait
                && _ctx.Vk.TryGetDeviceExtension(_ctx.Instance, _ctx.Device, out KhrPresentWait pw))
            {
                _khrPresentWait = pw;
                _presentWaitEnabled = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] VK_KHR_present_wait wired on swapchain (pacing: {PresentPacingFramesBack} frame(s) back).");
            }
            else if (PreferUncappedPresent && PresentPacingFramesBack > 0)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] present_wait pacing skipped (PreferUncappedPresent — ICD vblank pace fights Mailbox).");
            }

            // Let GLFW create the platform surface for the OpenTK window. This avoids
            // constructing a separate Win32 surface from HWND/HINSTANCE behind GLFW's back.
            var instanceHandle = new OpenTK.Windowing.GraphicsLibraryFramework.VkHandle((IntPtr)_ctx.Instance.Handle);
            var surfResult = GLFW.CreateWindowSurface(instanceHandle, window, null, out var surfaceHandle);
            if ((int)surfResult != 0)
            {
                throw new Exception($"Failed to create Vulkan surface. Error: {surfResult}");
            }
            _surface = new SurfaceKHR((ulong)surfaceHandle.Handle.ToInt64());

            Bool32 supported;
            _khrSurface.GetPhysicalDeviceSurfaceSupport(_ctx.PhysicalDevice, _ctx.QueueFamilyIndex, _surface, out supported);
            if (!supported)
            {
                throw new Exception($"Surface not supported on queue family {_ctx.QueueFamilyIndex}.");
            }

            CreateOrRecreate(width, height);
        }

        public void Recreate(uint width, uint height)
        {
            CreateOrRecreate(width, height);
        }

        private void CreateOrRecreate(uint width, uint height)
        {
            _ctx.SafeDeviceWaitIdle();
            Cleanup();

            // Present ids are per-swapchain; reset when the swapchain handle changes.
            _nextPresentId = 1;
            _currentFrame = 0;
            if (_pendingPresentIds.Length > 0)
                Array.Clear(_pendingPresentIds, 0, _pendingPresentIds.Length);

            _khrSurface.GetPhysicalDeviceSurfaceCapabilities(_ctx.PhysicalDevice, _surface, out var capabilities);

            uint formatCount = 0;
            _khrSurface.GetPhysicalDeviceSurfaceFormats(_ctx.PhysicalDevice, _surface, &formatCount, null);
            var formats = stackalloc SurfaceFormatKHR[(int)formatCount];
            _khrSurface.GetPhysicalDeviceSurfaceFormats(_ctx.PhysicalDevice, _surface, &formatCount, formats);

            SurfaceFormatKHR surfaceFormat = ChooseSurfaceFormat(formats, formatCount);

            uint presentModeCount = 0;
            _khrSurface.GetPhysicalDeviceSurfacePresentModes(_ctx.PhysicalDevice, _surface, &presentModeCount, null);
            var presentModes = stackalloc PresentModeKHR[(int)presentModeCount];
            _khrSurface.GetPhysicalDeviceSurfacePresentModes(_ctx.PhysicalDevice, _surface, &presentModeCount, presentModes);

            // Default Fifo (vsync). PreferUncappedPresent: Immediate first (true uncapped).
            // Mailbox is tear-free but DWM often presents at refresh — that hides GPU hitch,
            // it does not fix it. FifoRelaxed, then Fifo as last resorts.
            PresentModeKHR presentMode = PresentModeKHR.FifoKhr;
            if (PreferUncappedPresent)
            {
                bool immediateSupported = false;
                bool mailboxSupported = false;
                bool fifoRelaxedSupported = false;
                for (int i = 0; i < presentModeCount; i++)
                {
                    if (presentModes[i] == PresentModeKHR.ImmediateKhr)
                        immediateSupported = true;
                    else if (presentModes[i] == PresentModeKHR.MailboxKhr)
                        mailboxSupported = true;
                    else if (presentModes[i] == PresentModeKHR.FifoRelaxedKhr)
                        fifoRelaxedSupported = true;
                }
                if (immediateSupported)
                    presentMode = PresentModeKHR.ImmediateKhr;
                else if (mailboxSupported)
                    presentMode = PresentModeKHR.MailboxKhr;
                else if (fifoRelaxedSupported)
                    presentMode = PresentModeKHR.FifoRelaxedKhr;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] Swapchain present mode: {presentMode} (uncappedPrefer={PreferUncappedPresent})");

            Extent2D actualExtent;
            if (capabilities.CurrentExtent.Width != uint.MaxValue)
            {
                actualExtent = capabilities.CurrentExtent;
            }
            else
            {
                actualExtent = new Extent2D(
                    Math.Clamp(width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                    Math.Clamp(height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height)
                );
            }
            _extent = actualExtent;
            _imageFormat = surfaceFormat.Format;
            _colorSpace = surfaceFormat.ColorSpace;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] Swapchain format={_imageFormat} colorSpace={_colorSpace} hdrPrefer={PreferHdr}");

            uint imageCount = Math.Max(capabilities.MinImageCount + 1, 3u);
            if (capabilities.MaxImageCount > 0 && imageCount > capabilities.MaxImageCount)
                imageCount = capabilities.MaxImageCount;

            CompositeAlphaFlagsKHR compositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr;
            if (_preferTransparentAlpha)
            {
                if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.PreMultipliedBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.PreMultipliedBitKhr;
                else if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.PostMultipliedBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.PostMultipliedBitKhr;
                else if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.InheritBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.InheritBitKhr;
            }
            else if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.OpaqueBitKhr) == 0)
            {
                if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.PreMultipliedBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.PreMultipliedBitKhr;
                else if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.PostMultipliedBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.PostMultipliedBitKhr;
                else if ((capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.InheritBitKhr) != 0)
                    compositeAlpha = CompositeAlphaFlagsKHR.InheritBitKhr;
            }

            // Color attachment always. TransferDst for clear/copy-into; TransferSrc for
            // IBlurBG / DigitalGlitchFilter / GuiMsaa region captures (vkCmdCopyImage).
            ImageUsageFlags usage = ImageUsageFlags.ColorAttachmentBit;
            if ((capabilities.SupportedUsageFlags & ImageUsageFlags.TransferDstBit) != 0)
                usage |= ImageUsageFlags.TransferDstBit;
            if ((capabilities.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) != 0)
                usage |= ImageUsageFlags.TransferSrcBit;
            else
                Console.WriteLine("[VulkanSwapchain] Surface lacks TRANSFER_SRC — UI backdrop capture disabled.");
            SupportsTransferSrc = (usage & ImageUsageFlags.TransferSrcBit) != 0;

            var createInfo = new SwapchainCreateInfoKHR
            {
                SType = StructureType.SwapchainCreateInfoKhr,
                Surface = _surface,
                MinImageCount = imageCount,
                ImageFormat = surfaceFormat.Format,
                ImageColorSpace = surfaceFormat.ColorSpace,
                ImageExtent = _extent,
                ImageArrayLayers = 1,
                ImageUsage = usage,
                ImageSharingMode = SharingMode.Exclusive,
                PreTransform = capabilities.CurrentTransform,
                CompositeAlpha = compositeAlpha,
                PresentMode = presentMode,
                Clipped = true,
                OldSwapchain = default
            };

            var result = _khrSwapchain.CreateSwapchain(_ctx.Device, &createInfo, null, out _swapchain);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to create Swapchain. Error: {result}");
            }

            _khrSwapchain.GetSwapchainImages(_ctx.Device, _swapchain, &imageCount, null);
            _images = new Image[imageCount];
            fixed (Image* pImages = _images)
            {
                _khrSwapchain.GetSwapchainImages(_ctx.Device, _swapchain, &imageCount, pImages);
            }

            _imageViews = new ImageView[imageCount];
            for (int i = 0; i < imageCount; i++)
            {
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = _images[i],
                    ViewType = ImageViewType.Type2D,
                    Format = surfaceFormat.Format,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };
                _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _imageViews[i]);
            }

            // OS-owned images; estimate VRAM from extent × bpp × count for the memory trace.
            try
            {
                int bpp = surfaceFormat.Format switch
                {
                    Format.R16G16B16A16Sfloat or Format.A2B10G10R10UnormPack32 => 8,
                    Format.B8G8R8A8Srgb or Format.B8G8R8A8Unorm or Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm => 4,
                    _ => 4
                };
                long est = (long)_extent.Width * _extent.Height * bpp * imageCount;
                ResourceLoadTrace.NoteGpuResourceLive(
                    "swapchain.Images",
                    est,
                    $"{imageCount}×{_extent.Width}x{_extent.Height} {surfaceFormat.Format} (est)");
            }
            catch { /* ignore */ }

            // Create Semaphores and Fences
            _imageAvailableSemaphores = new Silk.NET.Vulkan.Semaphore[_maxFramesInFlight];
            _renderFinishedSemaphores = new Silk.NET.Vulkan.Semaphore[_maxFramesInFlight];
            _uiDrawFinishedSemaphores = new Silk.NET.Vulkan.Semaphore[_maxFramesInFlight];
            _inFlightFences = new Fence[_maxFramesInFlight];

            var semaphoreInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };

            for (int i = 0; i < _maxFramesInFlight; i++)
            {
                _ctx.Vk.CreateSemaphore(_ctx.Device, &semaphoreInfo, null, out _imageAvailableSemaphores[i]);
                _ctx.Vk.CreateSemaphore(_ctx.Device, &semaphoreInfo, null, out _renderFinishedSemaphores[i]);
                _ctx.Vk.CreateSemaphore(_ctx.Device, &semaphoreInfo, null, out _uiDrawFinishedSemaphores[i]);
                _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _inFlightFences[i]);
            }

            _pendingPresentIds = new ulong[_maxFramesInFlight];
        }

        private void Cleanup()
        {
            if (_imageViews != null)
            {
                foreach (var view in _imageViews)
                {
                    _ctx.Vk.DestroyImageView(_ctx.Device, view, null);
                }
                _imageViews = null!;
            }

            if (_swapchain.Handle != 0)
            {
                for (int i = 0; i < _maxFramesInFlight; i++)
                {
                    _ctx.Vk.DestroySemaphore(_ctx.Device, _imageAvailableSemaphores[i], null);
                    _ctx.Vk.DestroySemaphore(_ctx.Device, _renderFinishedSemaphores[i], null);
                    _ctx.Vk.DestroySemaphore(_ctx.Device, _uiDrawFinishedSemaphores[i], null);
                    _ctx.Vk.DestroyFence(_ctx.Device, _inFlightFences[i], null);
                }

                _khrSwapchain.DestroySwapchain(_ctx.Device, _swapchain, null);
                _swapchain = default;
            }
        }

        public uint CurrentImageIndex { get; private set; }

        public (uint imageIndex, Result result) AcquireNextImage(bool nonBlocking = false)
        {
            var fence = InFlightFence;
            if (!nonBlocking)
            {
                // Join previous PresentSrc only — do NOT Reset here. Transfer resets InFlightFence
                // immediately before PresentSrc submit. Resetting in Acquire left the fence
                // NotReady; PresentSrc then fell back to the sync fence and never signaled
                // InFlightFence, so the next WaitForFences(ulong.MaxValue) hung forever (Linux splash).
                Result waitRes = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, 2_000_000_000UL);
                if (waitRes == Result.Timeout)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] Acquire: InFlightFence wait timed out (2s) — skipping frame.");
                    return (0, Result.Timeout);
                }
                if (waitRes != Result.Success)
                    return (0, waitRes);
            }
            else
            {
                // Editor uncapped path: never Acquire while the previous PresentSrc InFlightFence
                // is still live. That re-signals ImageAvailable while ColorAttachment / PresentSrc
                // (queued behind a heavy SceneView frame) still wait on it → VUID-01779 crash.
                // Do not ResetFences here — Transfer resets before PresentSrc submit. Resetting
                // without a later signal would leave the slot NotReady forever after a skipped frame.
                Result status = _ctx.Vk.GetFenceStatus(_ctx.Device, fence);
                if (status == Result.NotReady)
                    return (0, Result.Timeout);
                if (status != Result.Success)
                    return (0, status);
            }

            uint imageIndex;
            Result result;
            lock (_ctx.QueueLock)
            {
                result = _khrSwapchain.AcquireNextImage(_ctx.Device, _swapchain, ulong.MaxValue, ImageAvailableSemaphore, default, &imageIndex);
            }
            CurrentImageIndex = imageIndex;
            return (imageIndex, result);
        }

        /// <summary>
        /// Whether VK_KHR_present_wait is active on this swapchain. When true, <see cref="Present"/>
        /// tags each present with a unique id and <see cref="WaitForPreviousPresent"/> can block on
        /// the actual on-screen presentation.
        /// </summary>
        public bool PresentWaitEnabled => _presentWaitEnabled;

        /// <summary>
        /// When &gt; 0, <see cref="Pace"/> waits until the present submitted this many frames ago
        /// has reached the display. 1 = tight pacing (locks the CPU to display refresh),
        /// 2 = looser. 0 = disabled (uncapped; simulation uses delta time).
        /// Automatically becomes a no-op when VK_KHR_present_wait is not available on the driver.
        /// </summary>
        public static int PresentPacingFramesBack { get; set; } = 0;

        /// <summary>
        /// Optional frame-pacing hook. Call at the start of each frame (before AcquireNextImage)
        /// to gate CPU work on actual display presentation rather than in-flight fences.
        /// </summary>
        public void Pace()
        {
            int back = PresentPacingFramesBack;
            if (back <= 0)
                return;
            WaitForPreviousPresent(back);
        }

        public Result Present(uint imageIndex, bool waitOnRenderFinished = true)
        {
            var waitSemaphore = RenderFinishedSemaphore;
            var swapchain = _swapchain;

            ulong presentId = _presentWaitEnabled ? _nextPresentId++ : 0;
            var presentIdKhr = new PresentIdKHR
            {
                SType = (StructureType)1000294000,
                SwapchainCount = 1,
                PPresentIds = &presentId,
            };

            var presentInfo = new PresentInfoKHR
            {
                SType = StructureType.PresentInfoKhr,
                WaitSemaphoreCount = waitOnRenderFinished ? 1u : 0u,
                PWaitSemaphores = waitOnRenderFinished ? &waitSemaphore : null,
                SwapchainCount = 1,
                PSwapchains = &swapchain,
                PImageIndices = &imageIndex,
                PNext = _presentWaitEnabled ? &presentIdKhr : null,
            };

            Result res;
            // TEMP DIAGNOSTIC: report both components through the in-editor profiler so the
            // measurements always belong to the exact editor process/window being observed.
            System.Threading.Monitor.Enter(_ctx.QueueLock);
            try
            {
                res = _khrSwapchain.QueuePresent(_ctx.Queue, &presentInfo);
            }
            finally
            {
                System.Threading.Monitor.Exit(_ctx.QueueLock);
            }

            if (_presentWaitEnabled && res == Result.Success && _pendingPresentIds.Length == _maxFramesInFlight)
                _pendingPresentIds[_currentFrame] = presentId;

            AdvanceFrame();
            return res;
        }

        /// <summary>
        /// Rotate the in-flight frame slot without QueuePresent. Used when PresentSrc
        /// transition timed out — otherwise Draw2D reuses the same CB while it is still pending.
        /// </summary>
        public void AdvanceFrame()
        {
            _currentFrame = (_currentFrame + 1) % _maxFramesInFlight;
        }

        /// <summary>
        /// Blocks until the present submitted <paramref name="framesBack"/> frames ago has actually
        /// reached the display. Requires VK_KHR_present_wait; falls back to a no-op otherwise.
        /// </summary>
        /// <param name="framesBack">1 = the previous frame's present, 2 = two frames ago, etc.</param>
        /// <param name="timeoutNanos">Wait timeout in nanoseconds (default: 1 s).</param>
        /// <returns>true if the wait completed (or the extension is unavailable), false on timeout/error.</returns>
        public bool WaitForPreviousPresent(int framesBack = 1, ulong timeoutNanos = 1_000_000_000UL)
        {
            if (!_presentWaitEnabled || _khrPresentWait == null || _pendingPresentIds.Length == 0)
                return true;
            if (framesBack <= 0 || framesBack >= _maxFramesInFlight)
                return true;

            int slot = ((_currentFrame - framesBack) % _maxFramesInFlight + _maxFramesInFlight) % _maxFramesInFlight;
            ulong id = _pendingPresentIds[slot];
            if (id == 0)
                return true;

            var res = _khrPresentWait.WaitForPresent(_ctx.Device, _swapchain, id, timeoutNanos);
            return res == Result.Success;
        }

        public void Dispose()
        {
            Cleanup();
            if (_surface.Handle != 0)
            {
                _khrSurface.DestroySurface(_ctx.Instance, _surface, null);
                _surface = default;
            }
            _khrSurface?.Dispose();
            _khrSwapchain?.Dispose();
            _khrPresentWait?.Dispose();
        }
    }
}
