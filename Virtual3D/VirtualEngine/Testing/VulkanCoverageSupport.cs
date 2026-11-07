using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Testing;

/// <summary>
/// Test helpers for Vulkan-level classes that the test projects cannot touch directly. Each helper does one
/// thing and returns plain engine or .NET types, so tests never name a raw Vulkan type.
/// </summary>
public static unsafe class VulkanCoverageSupport
{
    /// <summary>Writes <paramref name="data"/> into a host-visible buffer, reads it back, and returns the bytes.</summary>
    public static byte[] HostBufferRoundTrip(VulkanRTContext ctx, byte[] data)
    {
        if (data == null || data.Length == 0)
            throw new ArgumentException("Data must not be empty.");

        ulong size = (ulong)data.Length;
        using var buffer = new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, size,
            BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        fixed (byte* src = data)
        {
            buffer.CopyFrom(src, size);
        }

        buffer.InvalidateHostRange();
        var result = new byte[data.Length];
        fixed (byte* dst = result)
        {
            System.Buffer.MemoryCopy(buffer.MappedData, dst, size, size);
        }
        return result;
    }

    /// <summary>Allocates a primary command buffer from the transfer pool and records an empty begin/end pair.</summary>
    public static bool RecordEmptyCommandBuffer(VulkanTransfer transfer)
    {
        if (transfer == null)
            throw new ArgumentNullException(nameof(transfer));

        var cmd = transfer.AllocateCommandBuffer();
        cmd.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
        cmd.End();
        return cmd.Handle.Handle != 0;
    }

    /// <summary>Creates a frame-sync object on the device (timeline semaphore plus per-slot bookkeeping).</summary>
    public static VulkanFrameSync CreateFrameSync(VulkanRTContext ctx) => new VulkanFrameSync(ctx.Vk, ctx.Device);

    /// <summary>True when the frame-sync timeline semaphore exists.</summary>
    public static bool TimelineExists(VulkanFrameSync sync) => sync.TimelineSemaphore.Handle != 0;

    /// <summary>Reads the current value of the frame-sync timeline semaphore.</summary>
    public static ulong ReadTimelineValue(VulkanRTContext ctx, VulkanFrameSync sync)
    {
        ulong value = 0;
        Check(ctx.Vk.GetSemaphoreCounterValue(ctx.Device, sync.TimelineSemaphore, &value), "GetSemaphoreCounterValue");
        return value;
    }

    /// <summary>Waits until the timeline reaches <paramref name="value"/>. Returns false on timeout.</summary>
    public static bool WaitTimeline(VulkanRTContext ctx, VulkanFrameSync sync, ulong value, ulong timeoutNs)
    {
        var semaphore = sync.TimelineSemaphore;
        var info = new SemaphoreWaitInfo
        {
            SType = StructureType.SemaphoreWaitInfo,
            SemaphoreCount = 1,
            PSemaphores = &semaphore,
            PValues = &value
        };
        var result = ctx.Vk.WaitSemaphores(ctx.Device, &info, timeoutNs);
        if (result == Result.Timeout)
            return false;
        Check(result, "WaitSemaphores");
        return true;
    }

    /// <summary>Moves a freshly created colour target from Undefined to shader-read, and marks it as such.</summary>
    public static bool TransitionToShaderRead(VulkanRTContext ctx, VulkanTransfer transfer, VulkanTexture texture)
    {
        bool ok = transfer.ExecuteOneTimeCommand(cmd =>
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.Undefined,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = texture.Image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            VulkanSync.SubmitBarriers(ctx.Vk, cmd.Handle, 0, 0, null, 0, null, 1, &barrier);
        });
        if (ok)
            texture.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
        return ok;
    }

    private static void Check(Result result, string call)
    {
        if (result != Result.Success)
            throw new InvalidOperationException($"{call} failed: {result}");
    }

    /// <summary>
    /// Builds the shipped bindless 2D pipeline (ui_bindless SPIR-V) against a bindless table layout, then destroys it.
    /// Returns true when the pipeline was created.
    /// </summary>
    public static bool BuildBindless2DPipeline(VulkanRTContext ctx)
    {
        using var table = new BindlessTableVK(ctx);
        var vert = VulkanShaderCompiler.LoadShaderBytes("ui_bindless.vert.spv");
        var frag = VulkanShaderCompiler.LoadShaderBytes("ui_bindless.frag.spv");

        // Same push block the 2D pipeline uses: projection (64 bytes) plus four HDR parameters.
        var push = new[]
        {
            new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, Offset = 0, Size = 80 }
        };

        using var pipeline = new VulkanPipeline(ctx, vert, frag, new[] { table.Layout }, Format.B8G8R8A8Unorm,
            enableBlending: true,
            srcBlend: BlendFactor.SrcAlpha,
            dstBlend: BlendFactor.OneMinusSrcAlpha,
            blendOp: BlendOp.Add,
            pushConstants: push,
            wideVertex2D: true);
        return pipeline.Handle.Handle != 0;
    }
}
