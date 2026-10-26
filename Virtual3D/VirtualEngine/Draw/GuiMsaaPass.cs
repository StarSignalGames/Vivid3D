using System;
using Silk.NET.Vulkan;
using Virtual3D.Graphics;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.UI;
using GraphicsHal = Virtual3D.Graphics.Graphics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Whole-GUI MSAA (Vulkan only) with alpha parity vs MSAA-off:
    /// copy destination (scene) → opaque-seed MSAA → draw UI on top → resolve → copy back.
    /// Same blend order as drawing UI directly on the scene; final copy avoids SrcAlpha re-wash.
    /// </summary>
    public static unsafe class GuiMsaaPass
    {
        private static int _activeDepth;
        private static int _appliedSamples = 1;
        private static int _retireSlot = -2;
        private static int _retireSteps;
        private static int _width;
        private static int _height;
        private static Format _format = Format.Undefined;

        private static TextureVK? _msaaColor;
        private static TextureVK? _resolveColor;
        private static ImageLayout _msaaLayout = ImageLayout.Undefined;
        private static ImageLayout _resolveLayout = ImageLayout.Undefined;
        private static Tex2D? _resolveTex;
        private static ImageView _msaaView;
        private static ImageView _resolveView;

        public static bool IsActive => _activeDepth > 0;

        public static bool TryBegin(Draw2D draw, GameUI ui)
        {
            if (draw == null || ui == null)
                return false;
            return TryBegin(draw, ui.ResolvedMsaaSampleCount);
        }

        public static bool TryBegin(Draw2D draw, int sampleCount)
        {
            if (draw == null || !draw.IsRecording)
                return false;
            if (!GraphicsHal.IsInitialized || GraphicsHal.Backend != GraphicsBackend.Vulkan)
                return false;

            int samples = GameRenderer.ClampMsaaSampleCount(sampleCount);
            if (samples <= 1)
            {
                // The previous present may still be resolving these images.
                // Destroying them in this recording times the driver out.
                // Drop them only after the swapchain has moved on a few frames.
                if (_activeDepth <= 0 && (_msaaColor != null || _resolveColor != null))
                {
                    int slot = (int)GraphicsHal.API.CurrentFrameIndex;
                    if (slot != _retireSlot)
                    {
                        _retireSlot = slot;
                        _retireSteps++;
                    }
                    if (_retireSteps >= 3)
                        DestroyResources();
                }
                return false;
            }
            _retireSteps = 0;
            _retireSlot = -2;

            if (_activeDepth > 0)
            {
                _activeDepth++;
                return true;
            }

            Format format = draw.CurrentColorFormat;
            int width = Math.Max(1, draw.CurrentWidth);
            int height = Math.Max(1, draw.CurrentHeight);

            try
            {
                EnsureResources(samples, width, height, format);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GuiMSAA] Resource setup failed: {ex.Message}");
                DestroyResources();
                return false;
            }

            if (_msaaColor == null || _resolveColor == null)
                return false;

            draw.Flush();
            draw.EnsureOutsideRenderPass();

            _msaaView = new ImageView((ulong)(long)_msaaColor.NativeViewHandle);
            _resolveView = new ImageView((ulong)(long)_resolveColor.NativeViewHandle);

            // Capture whatever is already on screen (3D scene / prior UI) so UI blends like MSAA-off.
            if (!TryCopyDestinationToResolve(draw))
            {
                Console.WriteLine("[GuiMSAA] Destination copy failed — aborting MSAA scope.");
                return false;
            }

            Transition(draw, _msaaColor, ref _msaaLayout, ImageLayout.ColorAttachmentOptimal);
            if (!draw.BeginGuiMsaaTarget(_msaaView, (uint)width, (uint)height, samples))
                return false;

            // Seed MSAA with scene RGB via One/Zero (swapchain alpha is often 0 — SrcAlpha would black out).
            Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.ShaderReadOnlyOptimal);
            _resolveColor.Inner.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
            if (_resolveTex?.HalTexture != _resolveColor)
                _resolveTex = Tex2D.FromHal(_resolveColor);
            _resolveTex.VulkanTexture = _resolveColor.Inner;

            draw.EnsureInsideRenderPass(clear: true);
            draw.DrawOpaqueReplaceRect(
                OpenTK.Mathematics.Vector2.Zero,
                new OpenTK.Mathematics.Vector2(width, height),
                _resolveTex);
            draw.Flush();

            _activeDepth = 1;
            return true;
        }

        public static void End(Draw2D draw)
        {
            if (_activeDepth <= 0 || draw == null)
                return;

            _activeDepth--;
            if (_activeDepth > 0)
                return;

            try
            {
                draw.Flush();
                draw.EnsureOutsideRenderPass();

                if (_msaaColor == null || _resolveColor == null)
                {
                    draw.EndGuiMsaaTarget();
                    return;
                }

                var vkApi = GraphicsAPIVK.TryGet(GraphicsHal.API);
                if (vkApi == null)
                {
                    draw.EndGuiMsaaTarget();
                    return;
                }

                ResolveMsaa(draw, vkApi);
                draw.EndGuiMsaaTarget();

                // Pixel copy — do NOT DrawRect/SrcAlpha (panel a<1 would wash translucency again).
                if (!TryCopyResolveToDestination(draw))
                {
                    // Fallback: opaque replace still preserves RGB better than SrcAlpha composite.
                    Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.ShaderReadOnlyOptimal);
                    _resolveColor.Inner.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
                    if (_resolveTex?.HalTexture != _resolveColor)
                        _resolveTex = Tex2D.FromHal(_resolveColor);
                    _resolveTex.VulkanTexture = _resolveColor.Inner;
                    draw.DrawOpaqueReplaceRect(
                        OpenTK.Mathematics.Vector2.Zero,
                        new OpenTK.Mathematics.Vector2(draw.CurrentWidth, draw.CurrentHeight),
                        _resolveTex);
                    draw.Flush();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GuiMSAA] End/composite failed: {ex.Message}");
                try { draw.EndGuiMsaaTarget(); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Draw GameVideo with a 1× pipeline into the resolve (scene still present),
        /// then opaque-stamp scene+video into MSAA so panels blend on top with correct alpha.
        /// </summary>
        public static bool TryStampVideoBackground(Draw2D draw, Action drawVideo1x)
        {
            if (!IsActive || draw == null || _resolveColor == null || _msaaColor == null)
                return false;

            try
            {
                draw.Flush();
                draw.EnsureOutsideRenderPass();

                // Resolve currently has the scene copy from TryBegin — keep it (no clear).
                Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.ColorAttachmentOptimal);
                draw.BeginGuiMsaaSubTarget(_resolveView, (uint)_width, (uint)_height, sampleCount: 1);
                draw.EnsureInsideRenderPass(clear: false);
                drawVideo1x();
                draw.Flush();
                draw.EnsureOutsideRenderPass();
                draw.EndGuiMsaaSubTarget();

                Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.ShaderReadOnlyOptimal);
                _resolveColor.Inner.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
                if (_resolveTex?.HalTexture != _resolveColor)
                    _resolveTex = Tex2D.FromHal(_resolveColor);
                _resolveTex.VulkanTexture = _resolveColor.Inner;

                Transition(draw, _msaaColor, ref _msaaLayout, ImageLayout.ColorAttachmentOptimal);
                draw.EnsureInsideRenderPass(clear: false);
                draw.DrawOpaqueReplaceRect(
                    OpenTK.Mathematics.Vector2.Zero,
                    new OpenTK.Mathematics.Vector2(draw.CurrentWidth, draw.CurrentHeight),
                    _resolveTex);
                draw.Flush();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GuiMSAA] Video stamp failed: {ex.Message}");
                try
                {
                    draw.EnsureOutsideRenderPass();
                    draw.EndGuiMsaaSubTarget();
                }
                catch { /* ignore */ }
                return false;
            }
        }

        public static void MarkMsaaCleared() { }

        private static bool TryCopyDestinationToResolve(Draw2D draw)
        {
            var vkApi = GraphicsAPIVK.TryGet(GraphicsHal.API);
            if (vkApi == null || _resolveColor == null)
                return false;

            try
            {
                var swapchain = vkApi.Swapchain;
                if (swapchain == null)
                    return false;

                using var src = vkApi.WrapSwapchainTexture(
                    swapchain.CurrentImageIndex,
                    ResourceState.ColorAttachment);

                Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.TransferDstOptimal);
                var cmd = draw.ActiveHalCommandBuffer;
                cmd.TransitionTexture(src, ResourceState.ColorAttachment, ResourceState.TransferSrc);

                uint w = (uint)Math.Min(_width, (int)swapchain.Extent.Width);
                uint h = (uint)Math.Min(_height, (int)swapchain.Extent.Height);
                cmd.CopyTextureRegion(
                    src, ResourceState.TransferSrc,
                    _resolveColor, ResourceState.TransferDst,
                    0, 0, 0, 0, w, h);

                cmd.TransitionTexture(src, ResourceState.TransferSrc, ResourceState.ColorAttachment);
                _resolveLayout = ImageLayout.TransferDstOptimal;
                _resolveColor.Inner.CachedLayout = _resolveLayout;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GuiMSAA] CopyDestinationToResolve: {ex.Message}");
                return false;
            }
        }

        private static bool TryCopyResolveToDestination(Draw2D draw)
        {
            var vkApi = GraphicsAPIVK.TryGet(GraphicsHal.API);
            if (vkApi == null || _resolveColor == null)
                return false;

            try
            {
                var swapchain = vkApi.Swapchain;
                if (swapchain == null)
                    return false;

                draw.EnsureOutsideRenderPass();
                using var dst = vkApi.WrapSwapchainTexture(
                    swapchain.CurrentImageIndex,
                    ResourceState.ColorAttachment);

                Transition(draw, _resolveColor, ref _resolveLayout, ImageLayout.TransferSrcOptimal);
                var cmd = draw.ActiveHalCommandBuffer;
                cmd.TransitionTexture(dst, ResourceState.ColorAttachment, ResourceState.TransferDst);

                uint w = (uint)Math.Min(_width, (int)swapchain.Extent.Width);
                uint h = (uint)Math.Min(_height, (int)swapchain.Extent.Height);
                cmd.CopyTextureRegion(
                    _resolveColor, ResourceState.TransferSrc,
                    dst, ResourceState.TransferDst,
                    0, 0, 0, 0, w, h);

                cmd.TransitionTexture(dst, ResourceState.TransferDst, ResourceState.ColorAttachment);
                _resolveLayout = ImageLayout.TransferSrcOptimal;
                _resolveColor.Inner.CachedLayout = _resolveLayout;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GuiMSAA] CopyResolveToDestination: {ex.Message}");
                return false;
            }
        }

        private static void EnsureResources(int samples, int width, int height, Format format)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            samples = Math.Max(1, samples);

            if (_msaaColor != null
                && _resolveColor != null
                && _appliedSamples == samples
                && _width == width
                && _height == height
                && _format == format)
                return;

            var vkApi = GraphicsAPIVK.TryGet(GraphicsHal.API)
                ?? throw new InvalidOperationException("GUI MSAA requires Vulkan.");

            try { GraphicsHal.API.WaitIdle(); } catch { /* ignore */ }

            DestroyResources();

            var gpuFormat = VulkanConversions.FromVk(format);
            if (gpuFormat == GPUFormat.Undefined)
                gpuFormat = GPUFormat.B8G8R8A8Unorm;

            _msaaColor = (TextureVK)vkApi.CreateTexture(new TextureDesc
            {
                Width = (uint)width,
                Height = (uint)height,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = gpuFormat,
                Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSrc,
                Dimension = TextureDimension.Tex2D,
                SampleCount = samples
            });
            _msaaLayout = ImageLayout.Undefined;

            _resolveColor = (TextureVK)vkApi.CreateTexture(new TextureDesc
            {
                Width = (uint)width,
                Height = (uint)height,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = gpuFormat,
                Usage = TextureUsage.Sampled | TextureUsage.TransferDst | TextureUsage.ColorAttachment | TextureUsage.TransferSrc,
                Dimension = TextureDimension.Tex2D,
                SampleCount = 1
            });
            _resolveLayout = ImageLayout.Undefined;
            _resolveTex = null;

            _appliedSamples = samples;
            _width = width;
            _height = height;
            _format = format;
            Console.WriteLine($"[GuiMSAA] Allocated {samples}× {width}x{height} ({format}).");
        }

        private static void DestroyResources()
        {
            _resolveTex = null;
            try { _msaaColor?.Dispose(); } catch { /* ignore */ }
            try { _resolveColor?.Dispose(); } catch { /* ignore */ }
            _msaaColor = null;
            _resolveColor = null;
            _msaaLayout = ImageLayout.Undefined;
            _resolveLayout = ImageLayout.Undefined;
            _appliedSamples = 1;
            _width = 0;
            _height = 0;
            _format = Format.Undefined;
            _msaaView = default;
            _resolveView = default;
        }

        private static void ResolveMsaa(Draw2D draw, GraphicsAPIVK vkApi)
        {
            Transition(draw, _msaaColor!, ref _msaaLayout, ImageLayout.TransferSrcOptimal);
            Transition(draw, _resolveColor!, ref _resolveLayout, ImageLayout.TransferDstOptimal);

            var cmd = ((CommandBufferVK)draw.ActiveHalCommandBuffer).Inner;
            var region = new ImageResolve
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                Extent = new Extent3D((uint)_width, (uint)_height, 1)
            };
            vkApi.Context.Vk.CmdResolveImage(
                cmd.Handle,
                _msaaColor!.VkImage,
                ImageLayout.TransferSrcOptimal,
                _resolveColor!.VkImage,
                ImageLayout.TransferDstOptimal,
                1,
                &region);
            _msaaLayout = ImageLayout.TransferSrcOptimal;
            _resolveLayout = ImageLayout.TransferDstOptimal;
            _msaaColor.Inner.CachedLayout = _msaaLayout;
            _resolveColor.Inner.CachedLayout = _resolveLayout;
        }

        private static void Transition(Draw2D draw, TextureVK texture, ref ImageLayout layout, ImageLayout after)
        {
            if (layout == after)
                return;

            var before = layout == ImageLayout.Undefined
                ? ResourceState.Undefined
                : layout switch
                {
                    ImageLayout.ColorAttachmentOptimal => ResourceState.ColorAttachment,
                    ImageLayout.ShaderReadOnlyOptimal => ResourceState.ShaderRead,
                    ImageLayout.TransferSrcOptimal => ResourceState.TransferSrc,
                    ImageLayout.TransferDstOptimal => ResourceState.TransferDst,
                    ImageLayout.General => ResourceState.General,
                    _ => ResourceState.Undefined
                };
            var afterState = after switch
            {
                ImageLayout.ColorAttachmentOptimal => ResourceState.ColorAttachment,
                ImageLayout.ShaderReadOnlyOptimal => ResourceState.ShaderRead,
                ImageLayout.TransferSrcOptimal => ResourceState.TransferSrc,
                ImageLayout.TransferDstOptimal => ResourceState.TransferDst,
                ImageLayout.General => ResourceState.General,
                _ => ResourceState.ShaderRead
            };

            draw.ActiveHalCommandBuffer.TransitionTexture(texture, before, afterState);
            layout = after;
            texture.Inner.CachedLayout = after;
        }
    }
}
