using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;

namespace ResonanceLang.Gpu;

/// <summary>One SSBO payload for a GClass buffer field.</summary>
public sealed class RlGpuBufferBlob
{
    public RlGpuBufferBlob(string name, RlGpuBufferAccess access, string elementType, byte[] data, int elementCount, int stride)
    {
        Name = name;
        Access = access;
        ElementType = elementType;
        Data = data;
        ElementCount = elementCount;
        Stride = stride;
    }

    public string Name { get; }
    public RlGpuBufferAccess Access { get; }
    public string ElementType { get; }
    public byte[] Data { get; set; }
    public int ElementCount { get; }
    public int Stride { get; }
    /// <summary>When true, Vulkan may skip host→SSBO upload (unchanged Read buffer).</summary>
    public bool SkipHostUpload { get; set; }
}

/// <summary>Request handed to the engine Vulkan dispatcher (or ignored → CPU fallback).</summary>
public sealed class RlGpuDispatchRequest
{
    public required string ClassName { get; init; }
    public required string GlslSource { get; init; }
    public required int Count { get; init; }
    public required IReadOnlyList<RlGpuBufferBlob> Buffers { get; init; }
    public required byte[] PushConstants { get; init; }
    /// <summary>In/out: persistent shader cache key (<c>Class_HASH</c>) to skip re-hashing GLSL.</summary>
    public string? ShaderCacheKey { get; set; }
}

/// <summary>
/// GClass <c>Process(count, …)</c>: emit GLSL, try Vulkan dispatch, else CPU interpret.
/// </summary>
public static class RlGpuRuntime
{
    public const int LocalSize = 256;

    /// <summary>
    /// Engine sets this to compile/dispatch via Vulkan. Return true on success
    /// (write buffers updated in-place). Null/false → CPU fallback.
    /// </summary>
    public static Func<RlGpuDispatchRequest, bool>? VulkanDispatch { get; set; }

    /// <summary>Write/Read blobs from the most recent <see cref="Process"/> (debug / legacy).</summary>
    public static IReadOnlyList<RlGpuBufferBlob>? LastProcessBuffers { get; private set; }

    /// <summary>Default unpack when an instance has no per-object override yet.</summary>
    public static bool UnpackWritesToScript { get; set; } = true;

    /// <summary>Obsolete alias — use <see cref="UnpackWritesToScript"/>.</summary>
    public static bool UnpackWritesToRl
    {
        get => UnpackWritesToScript;
        set => UnpackWritesToScript = value;
    }

    static readonly ConditionalWeakTable<Interpreter, Dictionary<string, RlClassType>> TypeMapCache = new();
    static readonly ConditionalWeakTable<RlObject, PackScratch> PackScratches = new();
    static readonly ConditionalWeakTable<RlObject, InstanceComputeState> InstanceState = new();

    sealed class InstanceComputeState
    {
        public IReadOnlyList<RlGpuBufferBlob>? Buffers;
        public bool? UnpackWritesToScript;
    }

    sealed class PackScratch
    {
        public readonly Dictionary<string, CachedPack> ByField = new(StringComparer.Ordinal);
    }

    sealed class CachedPack
    {
        public byte[] Data = Array.Empty<byte>();
        public int Count;
        public int ListMutVersion = int.MinValue;
        public RlList? ListRef;
    }

    public static RlValue Process(
        Interpreter interp,
        RlObject gpuObj,
        IReadOnlyList<RlValue> args)
    {
        var type = gpuObj.Type;
        if (!type.IsGpu)
            throw new RlRuntimeException($"'{type.Name}' is not a GClass");
        if (!type.Methods.TryGetValue("Process", out var procs) || procs.Count == 0)
            throw new RlRuntimeException($"GClass '{type.Name}' has no GProcess");
        var process = procs[0];
        if (args.Count < 1)
            throw new RlRuntimeException("Process requires invocation count as first argument");

        int count = (int)Math.Max(0, Math.Round(args[0].AsNumber()));
        EnsureBufferLists(interp, gpuObj, count);

        var known = GetTypeMap(interp);
        string glsl = type.CachedGlsl ?? (type.CachedGlsl = RlGpuGlslEmitter.Emit(type, known));
        var buffers = PackBuffers(interp, gpuObj, count);
        byte[] push = PackPushConstants(process, args, known);

        var req = new RlGpuDispatchRequest
        {
            ClassName = type.Name,
            GlslSource = glsl,
            Count = count,
            Buffers = buffers,
            PushConstants = push,
            ShaderCacheKey = type.CachedShaderKey
        };

        bool unpack = ShouldUnpackWrites(gpuObj);

        if (ForceCpu)
        {
            RunCpuAndPack(interp, gpuObj, process, args, count, buffers);
            return RlValue.Null;
        }

        bool ranGpu = false;
        string? gpuError = null;
        try
        {
            ranGpu = VulkanDispatch?.Invoke(req) == true;
            if (ranGpu && !string.IsNullOrEmpty(req.ShaderCacheKey))
                type.CachedShaderKey = req.ShaderCacheKey;
        }
        catch (Exception ex)
        {
            interp.PrintSink?.Invoke($"[GClass] Vulkan dispatch failed ({type.Name}): {ex.Message}");
            gpuError = ex.Message;
            ranGpu = false;
        }

        if (ranGpu)
        {
            GpuDispatchCount++;
            AttachBuffers(gpuObj, buffers);
            if (unpack)
                ScheduleUnpackWriteBuffers(interp, gpuObj, buffers, count);
            return RlValue.Null;
        }

        if (!CpuFallbackEnabled)
        {
            // Fallback is off while GPU bring-up is in progress: fail loudly instead of running on the CPU.
            throw new RlRuntimeException(
                $"GClass '{type.Name}' did not run on the GPU" +
                (gpuError != null ? $": {gpuError}" : " (no Vulkan dispatch installed)") +
                ". CPU fallback is disabled (RlGpuRuntime.CpuFallbackEnabled).");
        }

        // CPU fallback — same semantics; re-pack Writes onto the instance for mesh apply.
        RunCpuAndPack(interp, gpuObj, process, args, count, buffers);
        return RlValue.Null;
    }

    /// <summary>Runs GProcess on the CPU, then packs Write lists into the blobs and attaches them.</summary>
    static void RunCpuAndPack(
        Interpreter interp, RlObject gpuObj, FuncDecl process, IReadOnlyList<RlValue> args,
        int count, IReadOnlyList<RlGpuBufferBlob> buffers)
    {
        RunCpu(interp, gpuObj, process, args, count);
        PackWriteBuffersFromLists(interp, gpuObj, buffers, count);
        AttachBuffers(gpuObj, buffers);
    }

    /// <summary>
    /// Automatic CPU fallback when a GPU dispatch does not run. Off while GPU bring-up is in progress:
    /// a failed GPU dispatch then throws with the reason.
    /// </summary>
    public static bool CpuFallbackEnabled { get; set; } = false;

    /// <summary>Run every GProcess on the CPU, never the GPU. Used by the CPU tests.</summary>
    public static bool ForceCpu { get; set; } = false;

    /// <summary>Number of Process calls that ran on the GPU (diagnostics and tests).</summary>
    public static int GpuDispatchCount { get; private set; }

    static void AttachBuffers(RlObject gpuObj, IReadOnlyList<RlGpuBufferBlob> buffers)
    {
        LastProcessBuffers = buffers;
        var state = InstanceState.GetValue(gpuObj, static _ => new InstanceComputeState());
        state.Buffers = buffers;
    }

    /// <summary>Per-GClass: when false, next <see cref="Process"/> keeps Write buffers packed only.</summary>
    public static void SetUnpackWrites(RlObject gpuObj, bool unpackToScriptLists)
    {
        if (gpuObj == null) return;
        var state = InstanceState.GetValue(gpuObj, static _ => new InstanceComputeState());
        state.UnpackWritesToScript = unpackToScriptLists;
    }

    static bool ShouldUnpackWrites(RlObject gpuObj)
    {
        if (InstanceState.TryGetValue(gpuObj, out var state) && state.UnpackWritesToScript is bool b)
            return b;
        return UnpackWritesToScript;
    }

    /// <summary>Find a Write buffer on a specific GClass instance (from its last <see cref="Process"/>).</summary>
    public static bool TryGetWriteBuffer(RlObject? gpuObj, string name, out RlGpuBufferBlob blob)
    {
        blob = null!;
        if (string.IsNullOrEmpty(name))
            return false;
        IReadOnlyList<RlGpuBufferBlob>? buffers = null;
        if (gpuObj != null && InstanceState.TryGetValue(gpuObj, out var state))
            buffers = state.Buffers;
        // Legacy fallback only when no instance was supplied
        if (buffers == null && gpuObj == null)
            buffers = LastProcessBuffers;
        if (buffers == null)
            return false;
        for (int i = 0; i < buffers.Count; i++)
        {
            var b = buffers[i];
            if (b.Access is RlGpuBufferAccess.Read) continue;
            if (string.Equals(b.Name, name, StringComparison.Ordinal))
            {
                blob = b;
                return true;
            }
        }
        return false;
    }

    /// <summary>Obsolete — prefer <see cref="TryGetWriteBuffer"/> with the GClass instance.</summary>
    public static bool TryGetLastWriteBuffer(string name, out RlGpuBufferBlob blob) =>
        TryGetWriteBuffer(null, name, out blob);

    static Dictionary<string, RlClassType> GetTypeMap(Interpreter interp) =>
        TypeMapCache.GetValue(interp, static i =>
        {
            var map = new Dictionary<string, RlClassType>(StringComparer.Ordinal);
            foreach (var name in i.ClassNames)
            {
                if (i.TryGetClass(name, out var t))
                    map[name] = t;
            }
            return map;
        });

    static void EnsureBufferLists(Interpreter interp, RlObject gpuObj, int count)
    {
        foreach (var field in gpuObj.Type.Fields.Where(f => f.GpuAccess != RlGpuBufferAccess.None))
        {
            if (!gpuObj.Fields.TryGetValue(field.Name, out var cur) || cur.Kind != RlValueKind.List)
            {
                var list = new RlList();
                gpuObj.Fields[field.Name] = RlValue.FromList(list);
                cur = gpuObj.Fields[field.Name];
            }
            var rl = (RlList)cur.Raw!;
            string elem = field.ElementTypeName ?? "float";
            // Raw count: must not run the pending unpack of the previous frame's output here.
            while (rl.RawCount < count)
                rl.AddRaw(DefaultElement(interp, elem));
        }
    }

    static RlValue DefaultElement(Interpreter interp, string typeName)
    {
        if (typeName is "float" or "int" or "bool")
            return typeName == "bool" ? RlValue.FromBool(false) : RlValue.FromNumber(0);
        if (interp.TryGetClass(typeName, out var t))
            return interp.Construct(t);
        return RlValue.Null;
    }

    static List<RlGpuBufferBlob> PackBuffers(Interpreter interp, RlObject gpuObj, int count)
    {
        var scratch = PackScratches.GetValue(gpuObj, static _ => new PackScratch());
        var list = new List<RlGpuBufferBlob>();
        foreach (var field in gpuObj.Type.Fields.Where(f => f.GpuAccess != RlGpuBufferAccess.None))
        {
            string elem = field.ElementTypeName ?? "float";
            int stride = StrideOf(interp, elem);
            int bytes = Math.Max(1, count) * stride;
            if (!scratch.ByField.TryGetValue(field.Name, out var cached))
            {
                cached = new CachedPack();
                scratch.ByField[field.Name] = cached;
            }
            if (cached.Data.Length < bytes)
                cached.Data = new byte[bytes];

            bool skipUpload = false;
            // Write-only: GPU fills it — no host pack / upload needed after first alloc.
            if (field.GpuAccess is RlGpuBufferAccess.Write)
            {
                skipUpload = cached.Count == count && cached.Data.Length >= bytes;
                cached.Count = count;
            }
            else if (gpuObj.Fields.TryGetValue(field.Name, out var v) && v.Kind == RlValueKind.List)
            {
                var rl = (RlList)v.Raw!;
                if (ReferenceEquals(cached.ListRef, rl) &&
                    cached.ListMutVersion == rl.MutVersion &&
                    cached.Count == count)
                {
                    skipUpload = true;
                }
                else
                {
                    int n = Math.Min(count, rl.Count);
                    for (int i = 0; i < n; i++)
                        WriteElement(cached.Data, i * stride, rl[i], elem, interp);
                    // Clear unused tail so stale verts don't leak into dispatch.
                    int clearFrom = n * stride;
                    if (clearFrom < bytes)
                        Array.Clear(cached.Data, clearFrom, bytes - clearFrom);
                    cached.ListRef = rl;
                    cached.ListMutVersion = rl.MutVersion;
                    cached.Count = count;
                }
            }
            else
            {
                Array.Clear(cached.Data, 0, bytes);
                cached.Count = count;
                cached.ListRef = null;
                cached.ListMutVersion = int.MinValue;
            }

            list.Add(new RlGpuBufferBlob(field.Name, field.GpuAccess, elem, cached.Data, count, stride)
            {
                SkipHostUpload = skipUpload
            });
        }
        return list;
    }

    /// <summary>After CPU Process: sync Write Lists → packed blobs (parity with GPU SSBO readback).</summary>
    static void PackWriteBuffersFromLists(
        Interpreter interp, RlObject gpuObj, IReadOnlyList<RlGpuBufferBlob> buffers, int count)
    {
        foreach (var blob in buffers)
        {
            if (blob.Access is RlGpuBufferAccess.Read) continue;
            if (!gpuObj.Fields.TryGetValue(blob.Name, out var v) || v.Kind != RlValueKind.List)
                continue;
            var rl = (RlList)v.Raw!;
            string elem = blob.ElementType;
            int stride = blob.Stride;
            int need = count * stride;
            if (blob.Data == null || blob.Data.Length < need)
                blob.Data = new byte[need];
            int n = Math.Min(count, rl.Count);
            for (int i = 0; i < n; i++)
                WriteElement(blob.Data, i * stride, rl[i], elem, interp);
        }
    }

    /// <summary>One numeric std430 field as the double the struct accessor stores (float, double, int, bool).</summary>
    static double ReadNumeric(byte[] src, int offset, string typeName) => typeName switch
    {
        "float" => BitConverter.ToSingle(src, offset),
        "double" => BitConverter.ToDouble(src, offset),
        "int" or "uint" => BitConverter.ToInt32(src, offset),
        "bool" => BitConverter.ToInt32(src, offset) != 0 ? 1 : 0,
        _ => 0,
    };

    /// <summary>
    /// Defers the unpack of each Write output into its list: it runs on the first access to the list, and
    /// hosts can read the packed bytes meanwhile (see <see cref="RlPackedElements"/>).
    /// </summary>
    static void ScheduleUnpackWriteBuffers(Interpreter interp, RlObject gpuObj, IReadOnlyList<RlGpuBufferBlob> buffers, int count)
    {
        foreach (var blob in buffers)
        {
            if (blob.Access is RlGpuBufferAccess.Read) continue;
            if (!gpuObj.Fields.TryGetValue(blob.Name, out var v) || v.Kind != RlValueKind.List)
                continue;
            var rl = (RlList)v.Raw!;
            var b = blob;
            rl.Packed = PackedFor(interp, b, count);
            rl.Pending = _ => UnpackWriteBuffers(interp, gpuObj, new[] { b }, count);
        }
    }

    /// <summary>Byte offsets of x, y and z inside one packed element of the blob's type.</summary>
    static RlPackedElements PackedFor(Interpreter interp, RlGpuBufferBlob blob, int count)
    {
        string elem = blob.ElementType;
        int offX = -1, offY = -1, offZ = -1;
        if (elem is "Vec2" or "Vec3" or "Vec4")
        {
            offX = 0;
            offY = 4;
            offZ = elem == "Vec2" ? -1 : 8;
        }
        else if (interp.TryGetClass(elem, out var t) && t.Decl != null)
        {
            var layout = Std430StructOf(interp, t);
            int ix = Array.IndexOf(layout.Names, "x");
            int iy = Array.IndexOf(layout.Names, "y");
            int iz = Array.IndexOf(layout.Names, "z");
            offX = ix >= 0 ? layout.Offsets[ix] : -1;
            offY = iy >= 0 ? layout.Offsets[iy] : -1;
            offZ = iz >= 0 ? layout.Offsets[iz] : -1;
        }
        return new RlPackedElements(blob.Data, count, blob.Stride, offX, offY, offZ);
    }

    static void UnpackWriteBuffers(Interpreter interp, RlObject gpuObj, IReadOnlyList<RlGpuBufferBlob> buffers, int count)
    {
        foreach (var blob in buffers)
        {
            if (blob.Access is RlGpuBufferAccess.Read) continue;
            if (!gpuObj.Fields.TryGetValue(blob.Name, out var v) || v.Kind != RlValueKind.List)
                continue;
            var rl = (RlList)v.Raw!;
            string elem = blob.ElementType;

            // Numeric struct element: resolve the layout once per blob, then write each field straight into
            // the element's payload. No RlValue per field and no string lookup per element.
            RlStructInfo? payloadInfo = null;
            Std430Struct? layout = null;
            if (interp.TryGetClass(elem, out var elemType) && elemType.Decl.IsStruct &&
                RlStructLayout.TryEmit(elemType, out var emitted))
            {
                payloadInfo = emitted;
                layout = Std430StructOf(interp, elemType);
            }
            var bulkCopy = payloadInfo?.BulkCopy;

            for (int i = 0; i < count; i++)
            {
                int off = i * blob.Stride;
                if (payloadInfo != null && layout != null && i < rl.Count && rl[i].Kind == RlValueKind.Object)
                {
                    var obj = rl[i].AsObject();
                    if (obj.Payload != null && ReferenceEquals(obj.PayloadInfo, payloadInfo))
                    {
                        if (bulkCopy != null)
                        {
                            bulkCopy(obj.Payload, blob.Data, off);
                            continue;
                        }
                        for (int k = 0; k < layout.Names.Length; k++)
                            payloadInfo.WriteNumber(obj.Payload, k, ReadNumeric(blob.Data, off + layout.Offsets[k], layout.Types[k]));
                        continue;
                    }
                }

                // Mutate existing Vec/object in place — avoids Construct + MutVersion churn on the list.
                if (i < rl.Count &&
                    rl[i].Kind == RlValueKind.Object &&
                    TryWriteElementInPlace(interp, rl[i].AsObject(), blob.Data, off, elem))
                    continue;

                var el = ReadElement(blob.Data, off, elem, interp);
                if (i < rl.Count) rl[i] = el;
                else rl.Add(el);
            }
        }
    }

    static bool TryWriteElementInPlace(Interpreter interp, RlObject obj, byte[] src, int offset, string typeName)
    {
        switch (typeName)
        {
            case "float":
                obj.Fields["x"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset));
                return true;
            case "Vec2":
                if (obj.Type.Name != "Vec2") return false;
                obj.Fields["x"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset));
                obj.Fields["y"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 4));
                return true;
            case "Vec3":
                if (obj.Type.Name != "Vec3") return false;
                obj.Fields["x"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset));
                obj.Fields["y"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 4));
                obj.Fields["z"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 8));
                return true;
            case "Vec4":
                if (obj.Type.Name != "Vec4") return false;
                obj.Fields["x"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset));
                obj.Fields["y"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 4));
                obj.Fields["z"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 8));
                obj.Fields["w"] = RlValue.FromNumber(BitConverter.ToSingle(src, offset + 12));
                return true;
            default:
            {
                // User struct element: refill the existing object's fields, so the script's list keeps
                // its objects across frames instead of allocating new ones every Process.
                if (interp == null || obj.Type.Name != typeName || !interp.TryGetClass(typeName, out var t))
                    return false;
                var layout = Std430StructOf(interp, t);
                for (int i = 0; i < layout.Names.Length; i++)
                    obj.SetField(layout.Names[i], ReadElement(src, offset + layout.Offsets[i], layout.Types[i], interp));
                return true;
            }
        }
    }

    /// <summary>std430 array stride of one element type (array stride = size rounded up to alignment).</summary>
    public static int StrideOf(Interpreter interp, string typeName)
    {
        var (size, align) = Std430Of(interp, typeName);
        return Align(size, align);
    }

    /// <summary>std430 size and base alignment of a type. Vec3 is 12 bytes aligned to 16.</summary>
    public static (int Size, int Align) Std430Of(Interpreter interp, string typeName)
    {
        switch (typeName)
        {
            case "float":
            case "int":
            case "bool":
            case "uint":
                return (4, 4);
            case "Vec2":
                return (8, 8);
            case "Vec3":
                return (12, 16);
            case "Vec4":
                return (16, 16);
            case "Matrix3":
                return (48, 16); // 3 × vec3 columns, each on a 16-byte stride
            case "Matrix4":
                return (64, 16);
            default:
                if (interp.TryGetClass(typeName, out var t) && t.Decl != null)
                {
                    var layout = Std430StructOf(interp, t);
                    return (layout.Size, layout.Align);
                }
                return (4, 4);
        }
    }

    /// <summary>
    /// std430 layout of a struct: each instance field at its own alignment, in declaration order, and
    /// the struct padded to its largest member alignment. Matches the GLSL struct the emitter declares.
    /// </summary>
    public sealed class Std430Struct
    {
        public string[] Names { get; init; } = Array.Empty<string>();
        public string[] Types { get; init; } = Array.Empty<string>();
        public int[] Offsets { get; init; } = Array.Empty<int>();
        public int Size { get; init; }
        public int Align { get; init; }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<RlClassType, Std430Struct> StructLayouts =
        new(ReferenceEqualityComparer.Instance);

    public static Std430Struct Std430StructOf(Interpreter interp, RlClassType t) =>
        StructLayouts.GetOrAdd(t, static (type, ip) => BuildStd430Struct(ip, type), interp);

    static Std430Struct BuildStd430Struct(Interpreter interp, RlClassType t)
    {
        var names = new List<string>();
        var types = new List<string>();
        var offsets = new List<int>();
        int offset = 0;
        int align = 1;
        foreach (var f in t.Fields)
        {
            if (f.IsStatic)
                continue;
            string typeName = f.TypeName ?? "float";
            var (size, a) = Std430Of(interp, typeName);
            offset = Align(offset, a);
            names.Add(f.Name);
            types.Add(typeName);
            offsets.Add(offset);
            offset += size;
            align = Math.Max(align, a);
        }
        return new Std430Struct
        {
            Names = names.ToArray(),
            Types = types.ToArray(),
            Offsets = offsets.ToArray(),
            Size = Align(offset, align),
            Align = align,
        };
    }

    static int Align(int value, int a) => (value + a - 1) / a * a;

    static void WriteElement(byte[] dest, int offset, RlValue value, string typeName, Interpreter interp)
    {
        switch (typeName)
        {
            case "float":
                BitConverter.TryWriteBytes(dest.AsSpan(offset, 4), (float)value.AsNumber());
                break;
            case "int":
            case "uint":
                BitConverter.TryWriteBytes(dest.AsSpan(offset, 4), (int)Math.Round(value.AsNumber()));
                break;
            case "bool":
                BitConverter.TryWriteBytes(dest.AsSpan(offset, 4), value.AsBool() ? 1 : 0);
                break;
            case "Vec2":
                WriteVec(dest, offset, value, 2);
                break;
            case "Vec3":
                WriteVec(dest, offset, value, 3);
                // std430 pad to 16
                break;
            case "Vec4":
                WriteVec(dest, offset, value, 4);
                break;
            default:
                if (value.Kind == RlValueKind.Object && interp.TryGetClass(typeName, out var t))
                {
                    // Field API, not Fields: numeric structs keep their values in the emitted payload.
                    var layout = Std430StructOf(interp, t);
                    var obj = value.AsObject();
                    for (int i = 0; i < layout.Names.Length; i++)
                    {
                        obj.TryGetField(layout.Names[i], out var fv);
                        WriteElement(dest, offset + layout.Offsets[i], fv, layout.Types[i], interp);
                    }
                }
                break;
        }
    }

    static void WriteVec(byte[] dest, int offset, RlValue value, int comps)
    {
        if (value.Kind != RlValueKind.Object) return;
        var o = value.AsObject();
        string[] names = comps >= 4 ? new[] { "x", "y", "z", "w" }
            : comps == 3 ? new[] { "x", "y", "z" }
            : new[] { "x", "y" };
        for (int i = 0; i < comps; i++)
        {
            float f = 0f;
            if (o.TryGetField(names[i], out var c) && c.Kind == RlValueKind.Number)
                f = (float)c.AsNumber();
            BitConverter.TryWriteBytes(dest.AsSpan(offset + i * 4, 4), f);
        }
    }

    static RlValue ReadElement(byte[] src, int offset, string typeName, Interpreter interp)
    {
        switch (typeName)
        {
            case "float":
                return RlValue.FromNumber(BitConverter.ToSingle(src, offset));
            case "int":
            case "uint":
                return RlValue.FromNumber(BitConverter.ToInt32(src, offset));
            case "bool":
                return RlValue.FromBool(BitConverter.ToInt32(src, offset) != 0);
            case "Vec2":
            case "Vec3":
            case "Vec4":
            {
                if (!interp.TryGetClass(typeName, out var vt))
                    return RlValue.Null;
                var obj = interp.Construct(vt).AsObject();
                int n = typeName == "Vec2" ? 2 : typeName == "Vec3" ? 3 : 4;
                string[] names = n == 4 ? new[] { "x", "y", "z", "w" }
                    : n == 3 ? new[] { "x", "y", "z" } : new[] { "x", "y" };
                for (int i = 0; i < n; i++)
                    obj.SetField(names[i], RlValue.FromNumber(BitConverter.ToSingle(src, offset + i * 4)));
                return RlValue.FromObject(obj);
            }
            default:
            {
                if (!interp.TryGetClass(typeName, out var t))
                    return RlValue.Null;
                var layout = Std430StructOf(interp, t);
                var obj = interp.Construct(t).AsObject();
                for (int i = 0; i < layout.Names.Length; i++)
                    obj.SetField(layout.Names[i], ReadElement(src, offset + layout.Offsets[i], layout.Types[i], interp));
                return RlValue.FromObject(obj);
            }
        }
    }

    static byte[] PackPushConstants(FuncDecl process, IReadOnlyList<RlValue> args, Dictionary<string, RlClassType> known)
    {
        // uint count + padded floats/ints/vecs (std430-ish sequential for push)
        var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms))
        {
            uint count = args.Count > 0 ? (uint)Math.Max(0, Math.Round(args[0].AsNumber())) : 0u;
            bw.Write(count);
            for (int p = 1; p < process.Parameters.Count; p++)
            {
                var prm = process.Parameters[p];
                RlValue val = p < args.Count ? args[p] : RlValue.Null;
                WritePushValue(bw, prm.TypeName ?? "float", val, known);
            }
            // Pad to 16 bytes (Vulkan push constant friendly)
            while (ms.Length % 16 != 0)
                bw.Write((byte)0);
        }
        return ms.ToArray();
    }

    static void WritePushValue(BinaryWriter bw, string typeName, RlValue val, Dictionary<string, RlClassType> known)
    {
        switch (typeName)
        {
            case "int":
            case "uint":
                bw.Write(val.Kind == RlValueKind.Null ? 0 : (int)Math.Round(val.AsNumber()));
                break;
            case "bool":
                bw.Write(val.AsBool() ? 1 : 0);
                break;
            case "float":
                bw.Write(val.Kind == RlValueKind.Null ? 0f : (float)val.AsNumber());
                break;
            case "Vec2":
                WritePushVec(bw, val, 2);
                break;
            case "Vec3":
                WritePushVec(bw, val, 3);
                bw.Write(0f); // pad to 16
                break;
            case "Vec4":
                WritePushVec(bw, val, 4);
                break;
            default:
                if (known.TryGetValue(typeName, out var t) && (t.IsGStruct || t.Fields.Count > 0))
                {
                    if (val.Kind == RlValueKind.Object)
                    {
                        var o = val.AsObject();
                        foreach (var f in t.Fields)
                        {
                            o.TryGetField(f.Name, out var fv);
                            WritePushValue(bw, f.TypeName ?? "float", fv, known);
                        }
                    }
                }
                else
                    bw.Write(val.Kind == RlValueKind.Null ? 0f : (float)val.AsNumber());
                break;
        }
    }

    static void WritePushVec(BinaryWriter bw, RlValue val, int n)
    {
        float x = 0, y = 0, z = 0, w = 0;
        if (val.Kind == RlValueKind.Object)
        {
            var o = val.AsObject();
            if (o.TryGetField("x", out var vx)) x = (float)vx.AsNumber();
            if (o.TryGetField("y", out var vy)) y = (float)vy.AsNumber();
            if (n >= 3 && o.TryGetField("z", out var vz)) z = (float)vz.AsNumber();
            if (n >= 4 && o.TryGetField("w", out var vw)) w = (float)vw.AsNumber();
        }
        bw.Write(x); bw.Write(y);
        if (n >= 3) bw.Write(z);
        if (n >= 4) bw.Write(w);
    }

    static void RunCpu(Interpreter interp, RlObject gpuObj, FuncDecl process, IReadOnlyList<RlValue> args, int count)
    {
        // Bind buffer lists + params into a temporary env via method invoke per index
        // by evaluating the Process body with built-in `index` injected.
        for (int i = 0; i < count; i++)
        {
            var envArgs = new List<RlValue>();
            for (int p = 0; p < process.Parameters.Count; p++)
                envArgs.Add(p < args.Count ? args[p] : RlValue.Null);

            // Use a dedicated lightweight evaluator
            var ctx = new CpuProcessContext(interp, gpuObj, process, envArgs, i);
            ctx.Run();
        }
    }

    sealed class CpuProcessContext
    {
        readonly Interpreter _interp;
        readonly RlObject _self;
        readonly FuncDecl _process;
        readonly IReadOnlyList<RlValue> _args;
        readonly int _i;
        readonly Dictionary<string, RlValue> _locals = new(StringComparer.Ordinal);

        public CpuProcessContext(Interpreter interp, RlObject self, FuncDecl process, IReadOnlyList<RlValue> args, int i)
        {
            _interp = interp;
            _self = self;
            _process = process;
            _args = args;
            _i = i;
            _locals["index"] = RlValue.FromNumber(i);
            for (int p = 0; p < process.Parameters.Count; p++)
                _locals[process.Parameters[p].Name] = p < args.Count ? args[p] : RlValue.Null;
        }

        public void Run()
        {
            foreach (var stmt in _process.Body)
            {
                if (!Exec(stmt))
                    break;
            }
        }

        bool Exec(Stmt stmt)
        {
            switch (stmt)
            {
                case BindingStmt b:
                    _locals[b.Name] = b.Initializer != null ? Eval(b.Initializer) : RlValue.Null;
                    return true;
                case ExpressionStmt e:
                    Eval(e.Expression);
                    return true;
                case ReturnStmt r:
                    // helpers only; Process ignores
                    _ = r.Value != null ? Eval(r.Value) : RlValue.Null;
                    return false;
                case IfStmt iff:
                    if (Eval(iff.Condition).AsBool())
                    {
                        foreach (var s in iff.ThenBody)
                            if (!Exec(s)) return false;
                    }
                    else
                    {
                        bool hit = false;
                        foreach (var elif in iff.Elifs)
                        {
                            if (Eval(elif.Condition).AsBool())
                            {
                                foreach (var s in elif.Body)
                                    if (!Exec(s)) return false;
                                hit = true;
                                break;
                            }
                        }
                        if (!hit && iff.ElseBody != null)
                        {
                            foreach (var s in iff.ElseBody)
                                if (!Exec(s)) return false;
                        }
                    }
                    return true;
                default:
                    return true;
            }
        }

        RlValue Eval(Expr expr) => expr switch
        {
            NumberExpr n => RlValue.FromNumber(
                n.CachedNumber ?? (n.CachedNumber = double.Parse(n.Literal, CultureInfo.InvariantCulture)).Value),
            BoolExpr b => RlValue.FromBool(b.Value),
            NameExpr n => Lookup(n.Name),
            UnaryExpr u => EvalUnary(u),
            BinaryExpr b => EvalBinary(b),
            GroupedExpr g => Eval(g.Inner),
            MemberExpr m => EvalMember(m),
            IndexExpr ix => EvalIndex(ix),
            AssignExpr a => EvalAssign(a),
            CallExpr c => EvalCall(c),
            NewExpr n => EvalNew(n),
            _ => RlValue.Null
        };

        RlValue Lookup(string name)
        {
            if (_locals.TryGetValue(name, out var v)) return v;
            if (_self.TryGetField(name, out v)) return v;
            // Helper method as callable — handled in EvalCall
            return RlValue.Null;
        }

        RlValue EvalUnary(UnaryExpr u)
        {
            var v = Eval(u.Operand);
            return u.Op switch
            {
                UnaryOp.Minus => RlValue.FromNumber(-v.AsNumber()),
                UnaryOp.Not => RlValue.FromBool(!v.AsBool()),
                _ => v
            };
        }

        RlValue EvalBinary(BinaryExpr b)
        {
            var l = Eval(b.Left);
            var r = Eval(b.Right);
            if (b.Op is BinaryOp.And) return RlValue.FromBool(l.AsBool() && r.AsBool());
            if (b.Op is BinaryOp.Or) return RlValue.FromBool(l.AsBool() || r.AsBool());
            // Vec op via interpreter method when possible
            if (l.Kind == RlValueKind.Object)
            {
                string opName = b.Op switch
                {
                    BinaryOp.Add => "operator+",
                    BinaryOp.Sub => "operator-",
                    BinaryOp.Mul => "operator*",
                    BinaryOp.Div => "operator/",
                    _ => ""
                };
                if (opName.Length > 0 && _interp.TryCallMethod(l.AsObject(), opName, new[] { r }, out var ov))
                    return ov;
            }
            double ln = l.AsNumber(), rn = r.AsNumber();
            return b.Op switch
            {
                BinaryOp.Add => RlValue.FromNumber(ln + rn),
                BinaryOp.Sub => RlValue.FromNumber(ln - rn),
                BinaryOp.Mul => RlValue.FromNumber(ln * rn),
                BinaryOp.Div => RlValue.FromNumber(rn == 0 ? 0 : ln / rn),
                BinaryOp.Mod => RlValue.FromNumber(rn == 0 ? 0 : ln % rn),
                BinaryOp.Equal => RlValue.FromBool(Math.Abs(ln - rn) < 1e-9),
                BinaryOp.NotEqual => RlValue.FromBool(Math.Abs(ln - rn) >= 1e-9),
                BinaryOp.Less => RlValue.FromBool(ln < rn),
                BinaryOp.LessEqual => RlValue.FromBool(ln <= rn),
                BinaryOp.Greater => RlValue.FromBool(ln > rn),
                BinaryOp.GreaterEqual => RlValue.FromBool(ln >= rn),
                _ => RlValue.Null
            };
        }

        RlValue EvalMember(MemberExpr m)
        {
            var t = Eval(m.Target);
            if (t.Kind == RlValueKind.Object && t.AsObject().TryGetField(m.Name, out var f))
                return f;
            return RlValue.Null;
        }

        RlValue EvalIndex(IndexExpr ix)
        {
            var t = Eval(ix.Target);
            int i = (int)Math.Round(Eval(ix.Index).AsNumber());
            if (t.Kind == RlValueKind.List)
                return ((RlList)t.Raw!)[i];
            return RlValue.Null;
        }

        RlValue EvalAssign(AssignExpr a)
        {
            var value = Eval(a.Value);
            if (a.Op != AssignOp.Assign)
            {
                var cur = Eval(a.Target);
                double c = cur.AsNumber(), v = value.AsNumber();
                value = a.Op switch
                {
                    AssignOp.AddAssign => RlValue.FromNumber(c + v),
                    AssignOp.SubAssign => RlValue.FromNumber(c - v),
                    AssignOp.MulAssign => RlValue.FromNumber(c * v),
                    AssignOp.DivAssign => RlValue.FromNumber(v == 0 ? 0 : c / v),
                    _ => value
                };
            }
            AssignTo(a.Target, value);
            return value;
        }

        void AssignTo(Expr target, RlValue value)
        {
            switch (target)
            {
                case NameExpr n:
                    if (_self.HasField(n.Name))
                        _self.SetField(n.Name, value);
                    else
                        _locals[n.Name] = value;
                    break;
                case MemberExpr m:
                {
                    var t = Eval(m.Target);
                    if (t.Kind == RlValueKind.Object)
                        t.AsObject().SetField(m.Name, value);
                    break;
                }
                case IndexExpr ix:
                {
                    var t = Eval(ix.Target);
                    int i = (int)Math.Round(Eval(ix.Index).AsNumber());
                    if (t.Kind == RlValueKind.List)
                        ((RlList)t.Raw!)[i] = value;
                    break;
                }
            }
        }

        RlValue EvalCall(CallExpr c)
        {
            // Builtins
            if (c.Callee is NameExpr bn)
            {
                string name = bn.Name;
                if (name is "sin" or "Sin")
                    return RlValue.FromNumber(Math.Sin(Eval(c.Args[0]).AsNumber()));
                if (name is "cos" or "Cos")
                    return RlValue.FromNumber(Math.Cos(Eval(c.Args[0]).AsNumber()));
                if (name is "abs" or "Abs")
                    return RlValue.FromNumber(Math.Abs(Eval(c.Args[0]).AsNumber()));
                if (name is "sqrt" or "Sqrt")
                    return RlValue.FromNumber(Math.Sqrt(Eval(c.Args[0]).AsNumber()));
                if (name is "vec2" or "vec3" or "vec4")
                    return EvalNew(new NewExpr(char.ToUpperInvariant(name[0]) + name.Substring(1), c.Args, c.Span));

                // GClass helper method
                if (_self.Type.Methods.TryGetValue(name, out var helpers) && helpers.Count > 0)
                {
                    var fn = helpers[0];
                    // Evaluate args in the caller frame before swapping locals.
                    var argVals = new RlValue[fn.Parameters.Count];
                    for (int i = 0; i < fn.Parameters.Count; i++)
                        argVals[i] = i < c.Args.Count ? Eval(c.Args[i]) : RlValue.Null;
                    var saved = new Dictionary<string, RlValue>(_locals, StringComparer.Ordinal);
                    _locals.Clear();
                    for (int i = 0; i < fn.Parameters.Count; i++)
                        _locals[fn.Parameters[i].Name] = argVals[i];
                    RlValue ret = RlValue.Null;
                    foreach (var s in fn.Body)
                    {
                        if (s is ReturnStmt r)
                        {
                            ret = r.Value != null ? Eval(r.Value) : RlValue.Null;
                            break;
                        }
                        Exec(s);
                    }
                    _locals.Clear();
                    foreach (var kv in saved) _locals[kv.Key] = kv.Value;
                    return ret;
                }
            }
            return RlValue.Null;
        }

        RlValue EvalNew(NewExpr n)
        {
            if (!_interp.TryGetClass(n.TypeName, out var t))
                return RlValue.Null;
            var args = n.Args.Select(Eval).ToArray();
            return _interp.Construct(t, args);
        }
    }
}
