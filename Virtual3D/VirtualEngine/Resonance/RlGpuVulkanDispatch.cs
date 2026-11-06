using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ResonanceLang.Ast;
using ResonanceLang.Gpu;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace VirtualEngine.Resonance;

/// <summary>
/// Compiles GClass GLSL → SPIR-V and dispatches Vulkan compute.
/// Pipelines + SSBOs cached; after the first frame, dispatch is async (1-frame lag) so
/// WaitForFences hits an already-signaled fence instead of stalling on this frame's work.
/// </summary>
public static unsafe class RlGpuVulkanDispatch
{
    static readonly object Gate = new();
    static readonly Dictionary<string, CachedPipeline> PipelineCache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, LiveResources> LiveCache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> GlslToShaderKey = new(StringComparer.Ordinal);
    static readonly HashSet<string> LoggedCompileFailures = new(StringComparer.Ordinal);
    const ulong FenceTimeoutNs = 2_000_000_000ul; // 2s

    struct CachedPipeline
    {
        public Pipeline Pipeline;
        public PipelineLayout Layout;
        public DescriptorSetLayout SetLayout;
        public ShaderModule Module;
        public int BufferCount;
        public uint PushSize;
        public byte[] Spirv;
    }

    sealed class LiveResources
    {
        public VulkanBuffer[] Buffers = Array.Empty<VulkanBuffer>();
        public DescriptorPool Pool;
        public DescriptorSet Set;
        public DescriptorSet[] SetArr = Array.Empty<DescriptorSet>();
        public int[] Sizes = Array.Empty<int>();
        public bool[] HasUploaded = Array.Empty<bool>();
        public string PipelineKey = "";
        public Fence Fence;
        public CommandPool CmdPool;
        public CommandBuffer Cmd;
        public bool Inflight;
        public bool Primed;
    }

    public static void Install()
    {
        RlGpuRuntime.VulkanDispatch = TryDispatch;
    }

    static VulkanRTContext? _headless;

    /// <summary>
    /// Installs dispatch without a running engine: creates a Vulkan device of its own (compute only,
    /// no window). Used by the test host. Returns false with the reason when no device can be made.
    /// </summary>
    public static bool InstallHeadless(out string error)
    {
        error = "";
        try
        {
            _headless ??= new VulkanRTContext();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        RlGpuRuntime.VulkanDispatch = TryDispatch;
        return true;
    }

    public static bool TryDispatch(RlGpuDispatchRequest req)
    {
        // The running engine's device when there is one; otherwise the headless device.
        var ctx = VulkanRTManager.Current?.Context ?? _headless;
        if (ctx == null)
            return false;
        if (ctx.Device.Handle == 0)
            return false;
        if (VulkanShaderCompiler.CompilerPath == null)
            return false;

        lock (Gate)
        {
            // Steady state: the key from the previous frame already has a pipeline. Skip the file-system
            // check and the GLSL hash, which otherwise run on every Process call.
            string shaderKey = req.ShaderCacheKey ?? "";
            if (!(shaderKey.Length > 0 && PipelineCache.ContainsKey(shaderKey)) &&
                !TryResolveShader(req, out shaderKey, out string err))
            {
                if (LoggedCompileFailures.Add(shaderKey))
                    EngineDiagnostics.Print($"[GClass] SPIR-V compile failed ({req.ClassName}): {err}");
                return false;
            }

            req.ShaderCacheKey = shaderKey;

            if (!PipelineCache.TryGetValue(shaderKey, out var cached) ||
                cached.BufferCount != req.Buffers.Count ||
                cached.PushSize != (uint)req.PushConstants.Length)
            {
                if (PipelineCache.ContainsKey(shaderKey))
                    DestroyCached(ctx, PipelineCache[shaderKey]);
                string spvPath = ShaderKeyToSpvPath(shaderKey);
                byte[] spirv = File.ReadAllBytes(spvPath);
                if (spirv.Length < 4)
                    return false;
                cached = CreatePipeline(ctx, spirv, req.Buffers.Count, (uint)Math.Max(16, req.PushConstants.Length));
                cached.Spirv = spirv;
                PipelineCache[shaderKey] = cached;
            }

            return DispatchOnce(ctx, cached, shaderKey, req);
        }
    }

    static string ShaderKeyToSpvPath(string shaderKey)
    {
        string cacheDir = VirtualInstall.ResolveWritableCacheDirectory("gclass_shaders");
        return Path.Combine(cacheDir, shaderKey + ".comp.spv");
    }

    static bool TryResolveShader(RlGpuDispatchRequest req, out string shaderKey, out string errors)
    {
        errors = "";
        if (!string.IsNullOrEmpty(req.ShaderCacheKey))
        {
            shaderKey = req.ShaderCacheKey!;
            string spv = ShaderKeyToSpvPath(shaderKey);
            if (File.Exists(spv))
                return true;
        }

        if (GlslToShaderKey.TryGetValue(req.GlslSource, out shaderKey!))
        {
            if (File.Exists(ShaderKeyToSpvPath(shaderKey)))
                return true;
        }

        string cacheDir = VirtualInstall.ResolveWritableCacheDirectory("gclass_shaders");
        Directory.CreateDirectory(cacheDir);
        string hash;
        using (var sha = SHA256.Create())
            hash = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(req.GlslSource)));

        shaderKey = $"{req.ClassName}_{hash}";
        string src = Path.Combine(cacheDir, shaderKey + ".comp");
        string spvPath = src + ".spv";
        GlslToShaderKey[req.GlslSource] = shaderKey;

        if (File.Exists(spvPath) && File.Exists(src))
            return true;

        File.WriteAllText(src, req.GlslSource, Encoding.UTF8);
        try
        {
            bool compiled = VulkanShaderCompiler.CompileShader(src, spvPath, out errors);
            if (compiled && OptimizeShaders)
                OptimizeSpirv(spvPath);
            return compiled;
        }
        catch (Exception ex)
        {
            errors = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Run SPIR-V optimisation (spirv-opt -O) on each newly compiled GClass shader. Falls back to the unoptimised
    /// module when the optimiser is missing or fails. Affects shaders compiled after the switch changes; cached
    /// modules keep their previous form until their GLSL changes.
    /// </summary>
    public static bool OptimizeShaders { get; set; } = true;

    static void OptimizeSpirv(string spvPath)
    {
        string? sdkBin = VulkanShaderCompiler.CompilerPath is { } compiler ? Path.GetDirectoryName(compiler) : null;
        if (string.IsNullOrEmpty(sdkBin))
            return;
        string optimizer = Path.Combine(sdkBin, "spirv-opt.exe");
        if (!File.Exists(optimizer))
            return;

        string tmp = spvPath + ".opt";
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(optimizer)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("-O");
            psi.ArgumentList.Add(spvPath);
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(tmp);
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null)
                return;
            proc.StandardError.ReadToEnd();
            proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode == 0 && File.Exists(tmp))
                File.Move(tmp, spvPath, true);
        }
        catch (Exception)
        {
            // Optimisation is best-effort: keep the unoptimised module.
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    static CachedPipeline CreatePipeline(VulkanRTContext ctx, byte[] spirv, int bufferCount, uint pushSize)
    {
        var module = CreateModule(ctx, spirv);
        var bindings = new DescriptorSetLayoutBinding[Math.Max(1, bufferCount)];
        for (int i = 0; i < bufferCount; i++)
        {
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)i,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
        }

        DescriptorSetLayout setLayout;
        fixed (DescriptorSetLayoutBinding* pBind = bindings)
        {
            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = (uint)bufferCount,
                PBindings = pBind
            };
            ctx.Vk.CreateDescriptorSetLayout(ctx.Device, &layoutInfo, null, out setLayout);
        }

        var pushRange = new PushConstantRange
        {
            StageFlags = ShaderStageFlags.ComputeBit,
            Offset = 0,
            Size = pushSize
        };
        var setLayouts = new[] { setLayout };
        PipelineLayout pipeLayout;
        fixed (DescriptorSetLayout* pSet = setLayouts)
        {
            var pli = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = pSet,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            ctx.Vk.CreatePipelineLayout(ctx.Device, &pli, null, out pipeLayout);
        }

        var stage = new PipelineShaderStageCreateInfo
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = module,
            PName = (byte*)Marshal.StringToHGlobalAnsi("main")
        };
        try
        {
            var ci = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = pipeLayout
            };
            ctx.Vk.CreateComputePipelines(ctx.Device, default, 1, &ci, null, out var pipeline);
            return new CachedPipeline
            {
                Pipeline = pipeline,
                Layout = pipeLayout,
                SetLayout = setLayout,
                Module = module,
                BufferCount = bufferCount,
                PushSize = pushSize,
                Spirv = spirv
            };
        }
        finally
        {
            Marshal.FreeHGlobal((nint)stage.PName);
        }
    }

    static ShaderModule CreateModule(VulkanRTContext ctx, byte[] code)
    {
        fixed (byte* p = code)
        {
            var info = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)code.Length,
                PCode = (uint*)p
            };
            ctx.Vk.CreateShaderModule(ctx.Device, &info, null, out var mod);
            return mod;
        }
    }

    static void DestroyCached(VulkanRTContext ctx, CachedPipeline c)
    {
        if (c.Pipeline.Handle != 0) ctx.Vk.DestroyPipeline(ctx.Device, c.Pipeline, null);
        if (c.Layout.Handle != 0) ctx.Vk.DestroyPipelineLayout(ctx.Device, c.Layout, null);
        if (c.SetLayout.Handle != 0) ctx.Vk.DestroyDescriptorSetLayout(ctx.Device, c.SetLayout, null);
        if (c.Module.Handle != 0) ctx.Vk.DestroyShaderModule(ctx.Device, c.Module, null);
    }

    static void DestroyLive(VulkanRTContext ctx, LiveResources live)
    {
        if (live.Inflight && live.Fence.Handle != 0)
        {
            var f = live.Fence;
            ctx.Vk.WaitForFences(ctx.Device, 1, ref f, true, FenceTimeoutNs);
            live.Inflight = false;
        }

        for (int i = 0; i < live.Buffers.Length; i++)
            live.Buffers[i]?.Dispose();
        live.Buffers = Array.Empty<VulkanBuffer>();

        if (live.CmdPool.Handle != 0)
        {
            ctx.Vk.DestroyCommandPool(ctx.Device, live.CmdPool, null);
            live.CmdPool = default;
            live.Cmd = default;
        }

        if (live.Pool.Handle != 0)
        {
            ctx.Vk.DestroyDescriptorPool(ctx.Device, live.Pool, null);
            live.Pool = default;
        }

        if (live.Fence.Handle != 0)
        {
            ctx.Vk.DestroyFence(ctx.Device, live.Fence, null);
            live.Fence = default;
        }

        live.Set = default;
        live.SetArr = Array.Empty<DescriptorSet>();
        live.Sizes = Array.Empty<int>();
        live.HasUploaded = Array.Empty<bool>();
        live.Primed = false;
        live.Inflight = false;
    }

    static bool EnsureLive(VulkanRTContext ctx, CachedPipeline cached, string pipelineKey, RlGpuDispatchRequest req, out LiveResources live)
    {
        string liveKey = $"{req.ClassName}|{pipelineKey}|{req.Count}|{req.Buffers.Count}";
        if (!LiveCache.TryGetValue(liveKey, out live!))
        {
            live = new LiveResources();
            LiveCache[liveKey] = live;
        }

        int bufCount = req.Buffers.Count;
        bool needRebuild = live.Buffers.Length != bufCount ||
                           live.PipelineKey != pipelineKey ||
                           live.Pool.Handle == 0 ||
                           live.CmdPool.Handle == 0 ||
                           live.Fence.Handle == 0;
        if (!needRebuild)
        {
            for (int i = 0; i < bufCount; i++)
            {
                int want = Math.Max(16, req.Buffers[i].Data.Length);
                if (live.Sizes[i] < want)
                {
                    needRebuild = true;
                    break;
                }
            }
        }

        if (needRebuild)
        {
            DestroyLive(ctx, live);
            live.PipelineKey = pipelineKey;
            live.Buffers = new VulkanBuffer[bufCount];
            live.Sizes = new int[bufCount];
            live.HasUploaded = new bool[bufCount];
            for (int i = 0; i < bufCount; i++)
            {
                int size = Math.Max(16, req.Buffers[i].Data.Length);
                live.Sizes[i] = size;
                // Write buffers are read back by the host every frame: prefer cached memory (much faster to read
                // than write-combined/uncached memory). Read buffers are only written by the host.
                bool readback = req.Buffers[i].Access is RlGpuBufferAccess.Write;
                live.Buffers[i] = new VulkanBuffer(
                    ctx.Vk, ctx.Device, ctx.PhysicalDevice, (ulong)size,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                    $"gclass.{req.ClassName}.{req.Buffers[i].Name}",
                    readback ? MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCachedBit : null);
            }

            var poolSize = new DescriptorPoolSize
            {
                Type = DescriptorType.StorageBuffer,
                DescriptorCount = (uint)Math.Max(1, bufCount)
            };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = 1,
                PoolSizeCount = 1,
                PPoolSizes = &poolSize
            };
            ctx.Vk.CreateDescriptorPool(ctx.Device, &poolInfo, null, out live.Pool);
            var setLayout = cached.SetLayout;
            var alloc = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = live.Pool,
                DescriptorSetCount = 1,
                PSetLayouts = &setLayout
            };
            DescriptorSet set;
            ctx.Vk.AllocateDescriptorSets(ctx.Device, &alloc, &set);
            live.Set = set;
            live.SetArr = new[] { set };

            var infos = new DescriptorBufferInfo[Math.Max(1, bufCount)];
            var writes = new WriteDescriptorSet[Math.Max(1, bufCount)];
            for (int i = 0; i < bufCount; i++)
            {
                infos[i] = new DescriptorBufferInfo
                {
                    Buffer = live.Buffers[i].Buffer,
                    Offset = 0,
                    Range = live.Buffers[i].Size
                };
            }
            fixed (DescriptorBufferInfo* pInfo = infos)
            fixed (WriteDescriptorSet* pWrite = writes)
            {
                for (int i = 0; i < bufCount; i++)
                {
                    pWrite[i] = new WriteDescriptorSet
                    {
                        SType = StructureType.WriteDescriptorSet,
                        DstSet = set,
                        DstBinding = (uint)i,
                        DescriptorCount = 1,
                        DescriptorType = DescriptorType.StorageBuffer,
                        PBufferInfo = pInfo + i
                    };
                }
                if (bufCount > 0)
                    ctx.Vk.UpdateDescriptorSets(ctx.Device, (uint)bufCount, pWrite, 0, null);
            }

            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            ctx.Vk.CreateFence(ctx.Device, &fenceInfo, null, out live.Fence);

            // Graphics family: SSBOs are host-visible without cross-queue sharing flags.
            var cmdPoolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.ResetCommandBufferBit
            };
            ctx.Vk.CreateCommandPool(ctx.Device, &cmdPoolInfo, null, out live.CmdPool);
            var cmdAlloc = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = live.CmdPool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            ctx.Vk.AllocateCommandBuffers(ctx.Device, &cmdAlloc, out live.Cmd);
        }

        return true;
    }

    static void ReadbackWrites(LiveResources live, RlGpuDispatchRequest req)
    {
        int bufCount = req.Buffers.Count;
        for (int i = 0; i < bufCount; i++)
        {
            var blob = req.Buffers[i];
            if (blob.Access is RlGpuBufferAccess.Read)
                continue;
            if (live.Buffers[i].MappedData == null)
                continue;
            live.Buffers[i].InvalidateHostRange();
            fixed (byte* dest = blob.Data)
                System.Buffer.MemoryCopy(live.Buffers[i].MappedData, dest, blob.Data.Length, blob.Data.Length);
        }
    }

    static void UploadHost(LiveResources live, RlGpuDispatchRequest req)
    {
        int bufCount = req.Buffers.Count;
        for (int i = 0; i < bufCount; i++)
        {
            var blob = req.Buffers[i];
            bool skip = blob.SkipHostUpload && live.HasUploaded[i];
            if (skip)
                continue;
            if (blob.Access is RlGpuBufferAccess.Write && live.HasUploaded[i])
                continue;

            fixed (byte* p = blob.Data)
                live.Buffers[i].CopyFrom(p, (ulong)blob.Data.Length);
            live.HasUploaded[i] = true;
        }
    }

    static bool DispatchOnce(VulkanRTContext ctx, CachedPipeline cached, string pipelineKey, RlGpuDispatchRequest req)
    {
        int bufCount = req.Buffers.Count;
        if (bufCount == 0)
            return true;

        if (!EnsureLive(ctx, cached, pipelineKey, req, out var live))
            return false;

        // Harvest previous frame (fence usually already signaled → near-zero wait).
        if (live.Inflight)
        {
            var fence = live.Fence;
            var wait = ctx.Vk.WaitForFences(ctx.Device, 1, ref fence, true, FenceTimeoutNs);
            if (wait != Result.Success)
                return false;
            ReadbackWrites(live, req);
            live.Inflight = false;
        }

        UploadHost(live, req);

        uint groups = ((uint)req.Count + 255u) / 256u;
        if (groups == 0) groups = 1;

        var fenceReset = live.Fence;
        ctx.Vk.ResetFences(ctx.Device, 1, ref fenceReset);

        ctx.Vk.ResetCommandBuffer(live.Cmd, 0);
        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        ctx.Vk.BeginCommandBuffer(live.Cmd, &beginInfo);
        ctx.Vk.CmdBindPipeline(live.Cmd, PipelineBindPoint.Compute, cached.Pipeline);
        fixed (DescriptorSet* pSet = live.SetArr)
            ctx.Vk.CmdBindDescriptorSets(live.Cmd, PipelineBindPoint.Compute, cached.Layout, 0, 1, pSet, 0, null);
        if (req.PushConstants.Length > 0)
        {
            fixed (byte* pPush = req.PushConstants)
                ctx.Vk.CmdPushConstants(live.Cmd, cached.Layout, ShaderStageFlags.ComputeBit, 0, (uint)req.PushConstants.Length, pPush);
        }
        ctx.Vk.CmdDispatch(live.Cmd, groups, 1, 1);
        ctx.Vk.EndCommandBuffer(live.Cmd);

        ctx.SafeSubmit(live.Cmd, live.Fence);

        live.Inflight = true;

        // First frame: sync once so callers have valid Write data immediately.
        if (!live.Primed)
        {
            var fence = live.Fence;
            var wait = ctx.Vk.WaitForFences(ctx.Device, 1, ref fence, true, FenceTimeoutNs);
            if (wait != Result.Success)
                return false;
            ReadbackWrites(live, req);
            live.Inflight = false;
            live.Primed = true;
        }

        return true;
    }
}
