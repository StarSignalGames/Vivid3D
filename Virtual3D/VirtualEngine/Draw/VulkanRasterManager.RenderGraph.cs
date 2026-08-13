using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;
namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private RenderGraph? _renderGraph;

        private void EnsureRenderGraph()
        {
            if (_renderGraph == null)
            {
                _renderGraph = new RenderGraph();
            }
        }

        private void ExecuteCompiledBarriers(CommandBuffer cmd, List<VirtualRustIO.CompiledBarrier> barriers, uint resIdFilter = 0)
        {
            if (barriers.Count == 0) return;

            foreach (var b in barriers)
            {
                if (resIdFilter > 0 && b.ResourceId != resIdFilter)
                    continue;

                // Map resource ID to corresponding Vulkan image
                Image img = default;
                ImageAspectFlags aspect = ImageAspectFlags.ColorBit;

                switch (b.ResourceId)
                {
                    case 1: // VSM Depth Atlas
                        if (_vsm != null)
                        {
                            img = _vsm.DepthAtlasImage;
                            aspect = ImageAspectFlags.DepthBit;
                        }
                        break;
                    case 2: // RenderColorImage (GBuffer Color)
                        img = _rt.RenderColorImage;
                        break;
                    case 3: // MainAlbedoImage
                        img = _rt.MainAlbedoImage;
                        break;
                    case 4: // MainNormalImage
                        img = _rt.MainNormalImage;
                        break;
                    case 5: // MainVelocityImage
                        img = _rt.MainVelocityImage;
                        break;
                    case 6: // MainVisImage
                        img = _rt.MainVisImage;
                        break;
                    case 7: // MainDepthImage
                        img = _rt.MainDepthImage;
                        aspect = ImageAspectFlags.DepthBit;
                        break;
                    case 8: // Hi-Z Buffer (Linear Depth Image)
                        img = _rt.MainLinearDepthImage;
                        break;
                    case 10: // FroxelImage (Fog)
                        img = _rt.FroxelImage;
                        break;
                }

                if (img.Handle == 0)
                    continue;

                // Sync engine-side tracked layouts with the compiled plan
                if (b.ResourceId == 1)
                {
                    if (_vsm != null) _vsm.DepthAtlasLayout = (ImageLayout)b.NewLayout;
                }
                else if (b.ResourceId == 2) _renderColorLayout = (ImageLayout)b.NewLayout;
                else if (b.ResourceId == 3) _mainAlbedoLayout = (ImageLayout)b.NewLayout;
                else if (b.ResourceId == 4) _mainNormalLayout = (ImageLayout)b.NewLayout;
                else if (b.ResourceId == 5) _mainVelocityLayout = (ImageLayout)b.NewLayout;
                else if (b.ResourceId == 7) _mainDepthLayout = (ImageLayout)b.NewLayout;
                else if (b.ResourceId == 10) _froxelImageLayout = (ImageLayout)b.NewLayout;

                static Virtual3D.Graphics.ResourceState ToHal(ImageLayout layout) => layout switch
                {
                    ImageLayout.General => Virtual3D.Graphics.ResourceState.General,
                    ImageLayout.ColorAttachmentOptimal => Virtual3D.Graphics.ResourceState.ColorAttachment,
                    ImageLayout.DepthStencilAttachmentOptimal => Virtual3D.Graphics.ResourceState.DepthAttachment,
                    ImageLayout.DepthAttachmentOptimal => Virtual3D.Graphics.ResourceState.DepthAttachment,
                    ImageLayout.ShaderReadOnlyOptimal => Virtual3D.Graphics.ResourceState.ShaderRead,
                    ImageLayout.DepthStencilReadOnlyOptimal => Virtual3D.Graphics.ResourceState.DepthRead,
                    ImageLayout.TransferSrcOptimal => Virtual3D.Graphics.ResourceState.TransferSrc,
                    ImageLayout.TransferDstOptimal => Virtual3D.Graphics.ResourceState.TransferDst,
                    _ => Virtual3D.Graphics.ResourceState.Undefined
                };

                Hal(cmd).TransitionImage(
                    (nint)(long)img.Handle,
                    ToHal((ImageLayout)b.OldLayout),
                    ToHal((ImageLayout)b.NewLayout),
                    depthAspect: aspect == ImageAspectFlags.DepthBit);
            }
        }
    }
}
