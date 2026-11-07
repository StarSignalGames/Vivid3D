using System;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Virtual3D.Draw;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Testing;

/// <summary>
/// Test helpers for compute dispatch, push descriptors and capability probing. Each helper runs one
/// operation and returns engine or .NET types, so test projects never name a raw Vulkan type.
/// </summary>
public static unsafe class VulkanComputeSupport
{
    /// <summary>
    /// Dispatches the test compute shader (test_fill.comp): writes <c>value + i</c> to element i of a storage
    /// buffer for every i below <paramref name="count"/>, then returns the buffer contents.
    /// </summary>
    public static uint[] ComputeFill(VulkanRTContext ctx, VulkanTransfer transfer, uint count, uint value)
    {
        if (count == 0)
            throw new ArgumentException("Count must be positive.");

        var vk = ctx.Vk;
        var device = ctx.Device;
        ulong bytes = (ulong)count * sizeof(uint);
        var code = VulkanShaderCompiler.LoadShaderBytes("test_fill.comp.spv");

        using var buffer = new VulkanBuffer(vk, device, ctx.PhysicalDevice, bytes,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        var binding = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.StorageBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };
        var layoutInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding
        };
        DescriptorSetLayout setLayout;
        Check(vk.CreateDescriptorSetLayout(device, &layoutInfo, null, &setLayout), "CreateDescriptorSetLayout");

        var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = 8 };
        var pipeLayoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };
        PipelineLayout pipeLayout;
        Check(vk.CreatePipelineLayout(device, &pipeLayoutInfo, null, &pipeLayout), "CreatePipelineLayout");

        ShaderModule module;
        fixed (byte* pCode = code)
        {
            var moduleInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)code.Length,
                PCode = (uint*)pCode
            };
            Check(vk.CreateShaderModule(device, &moduleInfo, null, &module), "CreateShaderModule");
        }

        Pipeline pipeline;
        var entry = System.Text.Encoding.ASCII.GetBytes("main\0");
        fixed (byte* pEntry = entry)
        {
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = pEntry
            };
            var pipeInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = pipeLayout
            };
            Check(vk.CreateComputePipelines(device, default, 1, &pipeInfo, null, &pipeline), "CreateComputePipelines");
        }

        // A pool sized for one storage buffer. The engine's shared pool only sizes for image samplers.
        var poolSize = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 1 };
        var poolInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &poolSize };
        DescriptorPool descriptorPool;
        Check(vk.CreateDescriptorPool(device, &poolInfo, null, &descriptorPool), "CreateDescriptorPool");
        var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = descriptorPool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
        DescriptorSet set;
        Check(vk.AllocateDescriptorSets(device, &allocInfo, &set), "AllocateDescriptorSets");
        var bufferInfo = new DescriptorBufferInfo { Buffer = buffer.Buffer, Offset = 0, Range = bytes };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };
        vk.UpdateDescriptorSets(device, 1, &write, 0, null);

        // The lambda gets copies: a handle whose address is taken cannot be captured by reference.
        var pipelineCopy = pipeline;
        var layoutCopy = pipeLayout;
        var setCopy = set;
        bool ok = transfer.ExecuteOneTimeCommand(cmd =>
        {
            var s = setCopy;
            vk.CmdBindPipeline(cmd.Handle, PipelineBindPoint.Compute, pipelineCopy);
            vk.CmdBindDescriptorSets(cmd.Handle, PipelineBindPoint.Compute, layoutCopy, 0, 1, &s, 0, null);
            uint* push = stackalloc uint[2];
            push[0] = value;
            push[1] = count;
            vk.CmdPushConstants(cmd.Handle, layoutCopy, ShaderStageFlags.ComputeBit, 0, 8, push);
            vk.CmdDispatch(cmd.Handle, (count + 63) / 64, 1, 1);
        });

        // Per-call Vulkan objects. The pool is disposed by its using block.
        vk.DestroyDescriptorPool(device, descriptorPool, null);
        vk.DestroyPipeline(device, pipeline, null);
        vk.DestroyShaderModule(device, module, null);
        vk.DestroyPipelineLayout(device, pipeLayout, null);
        vk.DestroyDescriptorSetLayout(device, setLayout, null);

        if (!ok)
            throw new InvalidOperationException("Compute dispatch command failed.");

        buffer.InvalidateHostRange();
        var result = new uint[count];
        fixed (uint* dst = result)
        {
            System.Buffer.MemoryCopy(buffer.MappedData, dst, bytes, bytes);
        }
        return result;
    }

    /// <summary>True when the device enabled VK_KHR_push_descriptor.</summary>
    public static bool PushDescriptorAvailable(VulkanRTContext ctx)
        => ctx.Vk.TryGetDeviceExtension(ctx.Instance, ctx.Device, out KhrPushDescriptor _);

    /// <summary>
    /// Pushes an empty write list, which the wrapper must treat as a no-op. Returns true when it returned normally.
    /// Returns false when the extension is not enabled.
    /// </summary>
    public static bool PushEmptyDescriptorWrites(VulkanRTContext ctx, VulkanTransfer transfer)
    {
        if (!ctx.Vk.TryGetDeviceExtension(ctx.Instance, ctx.Device, out KhrPushDescriptor push))
            return false;
        return transfer.ExecuteOneTimeCommand(cmd =>
        {
            VulkanPushDescriptors.Push(push, cmd.Handle, PipelineBindPoint.Compute, default, 0, ReadOnlySpan<WriteDescriptorSet>.Empty);
        });
    }

    /// <summary>Runs the device capability probe. Returns true when it completes.</summary>
    public static bool CapabilityProbeRuns(VulkanRTContext ctx)
    {
        _ = VulkanDeviceCapabilities.Probe(ctx.Vk, ctx.PhysicalDevice);
        return true;
    }

    private static void Check(Result result, string call)
    {
        if (result != Result.Success)
            throw new InvalidOperationException($"{call} failed: {result}");
    }
}
