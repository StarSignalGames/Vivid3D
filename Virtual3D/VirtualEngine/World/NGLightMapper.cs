using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using OpenTK.Mathematics;
using Silk.NET.OpenCL;

namespace Virtual3D.World
{
    public enum LightmapperQuality
    {
        Low,
        Mid,
        High,
        Ultra
    }

    public class NGLightMapper
    {
        // ============================================================================
        // xatlas P/Invoke bindings
        // ============================================================================
        private const string DLL_NAME = Virtual3D.Draw.NativeLibNames.LFCAccelerator;

        static NGLightMapper()
        {
            Virtual3D.Draw.NativeLibraryBootstrap.EnsureRegistered();
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct xatlasChartOptions
        {
            public IntPtr paramFunc;
            public float maxChartArea;
            public float maxBoundaryLength;
            public float normalDeviationWeight;
            public float roundnessWeight;
            public float straightnessWeight;
            public float normalSeamWeight;
            public float textureSeamWeight;
            public float maxCost;
            public uint maxIterations;
            public byte useInputMeshUvs;
            public byte fixWinding;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct xatlasPackOptions
        {
            public uint maxChartSize;
            public uint padding;
            public float texelsPerUnit;
            public uint resolution;
            public byte bilinear;
            public byte blockAlign;
            public byte bruteForce;
            public byte createImage;
            public byte rotateChartsToAxis;
            public byte rotateCharts;
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct xatlasMeshDecl
        {
            public void* vertexPositionData;
            public void* vertexNormalData;
            public void* vertexUvData;
            public void* indexData;
            public byte* faceIgnoreData;
            public uint* faceMaterialData;
            public byte* faceVertexCount;
            public uint vertexCount;
            public uint vertexPositionStride;
            public uint vertexNormalStride;
            public uint vertexUvStride;
            public uint indexCount;
            public int indexOffset;
            public uint faceCount;
            public int indexFormat; // 1 = UInt32
            public float epsilon;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct xatlasVertex
        {
            public int atlasIndex;
            public int chartIndex;
            public float uvX, uvY;
            public uint xref;
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct xatlasChart
        {
            public uint* faceArray;
            public uint atlasIndex;
            public uint faceCount;
            public int type;
            public uint material;
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct xatlasMesh
        {
            public xatlasChart* chartArray;
            public uint* indexArray;
            public xatlasVertex* vertexArray;
            public uint chartCount;
            public uint indexCount;
            public uint vertexCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct xatlasAtlas
        {
            public uint* image;
            public xatlasMesh* meshes;
            public float* utilization;
            public uint width;
            public uint height;
            public uint atlasCount;
            public uint chartCount;
            public uint meshCount;
            public float texelsPerUnit;
        }

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern xatlasAtlas* xatlasCreate();

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern void xatlasDestroy(xatlasAtlas* atlas);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern int xatlasAddMesh(xatlasAtlas* atlas, xatlasMeshDecl* meshDecl, uint meshCountHint);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern void xatlasGenerate(xatlasAtlas* atlas, xatlasChartOptions* chartOptions, xatlasPackOptions* packOptions);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern void xatlasChartOptionsInit(xatlasChartOptions* chartOptions);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern void xatlasPackOptionsInit(xatlasPackOptions* packOptions);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte xatlasProgressFunc(int category, int progress, IntPtr userData);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static unsafe extern void xatlasSetProgressCallback(xatlasAtlas* atlas, xatlasProgressFunc? progressFunc, IntPtr progressUserData);

        /// <summary>Bindless push-constant slots per draw (shader batch size).</summary>
        public const int MaxLightmapAtlasesPerDrawBatch = 8;

        /// <summary>
        /// Max xatlas pages per mesh. Multi-page path kept for later; bake currently forces 1.
        /// </summary>
        public const int MaxLightmapAtlasesPerMesh = 64;

        /// <summary>Unused while <see cref="SingleAtlasPerMesh"/> is true.</summary>
        public const int PreferredAtlasesPerChunk = 16;

        /// <summary>
        /// One lightmap atlas per mesh (legacy). Disables auto-chunk, edge subdiv, and multi-page
        /// unwrap — restores pre-big-mesh packing (xatlas fills a single page).
        /// </summary>
        public const bool SingleAtlasPerMesh = true;

        // ============================================================================
        // OpenCL Structures
        // ============================================================================
        /// <summary>OpenCL texel - float4-only (80B) so device stride can't diverge from host.</summary>
        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        public struct TexelData
        {
            public Vector4 WorldPos;
            public Vector4 Normal;
            public Vector4 Tangent;
            public Vector4 Bitangent;
            /// <summary>xy = albedo UV, z = valid (1/0), w = pad.</summary>
            public Vector4 AlbedoUvValid;
        }

        /// <summary>
        /// OpenCL light record - types match <see cref="Light3DType"/> (0 Point, 1 Directional, 2 Spot).
        /// Cone angles are cos(inner/outer) like RTLight / deferred lighting.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        public struct LightData
        {
            public Vector4 PositionAndRange;      // xyz position, w range
            public Vector4 ColorAndType;          // rgb = Color*Intensity, w = type
            public Vector4 DirectionAndCosOuter;  // xyz unit direction (Owner.Forward), w = cos(outer)
            public Vector4 CosInnerSourceCast;    // x = cos(inner), y = SourceRadius, z = CastShadows, w pad
        }

        /// <summary>
        /// GPU BVH node - exactly 48 bytes: float4 + float4 + int4 (OpenCL-safe, no scalar padding drift).
        /// Interior: TriCount==0, LeftFirst=left child (right=left+1). Leaf: TriCount&gt;0, LeftFirst->triIndices.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        public struct BvhNodeGpu
        {
            public Vector4 BoundsMin;
            public Vector4 BoundsMax;
            public int LeftFirst;
            public int TriCount;
            public int Pad0;
            public int Pad1;
        }

        private sealed class SceneBvh
        {
            public BvhNodeGpu[] Nodes = Array.Empty<BvhNodeGpu>();
            public int[] TriIndices = Array.Empty<int>();
        }

        public class LightmapTexel
        {
            public Vector3 WorldPos;
            public Vector3 WorldNormal;
            public bool Valid = false;
        }

        private CL _cl;
        private nint _device;
        private nint _context;
        private nint _queue;
        private nint _program;
        private nint _kernelDirect;
        private nint _kernelIndirect;
        private bool _clInitialized = false;

        public NGLightMapper()
        {
            _cl = CL.GetApi();
            TryInitializeOpenCL();
        }

        private unsafe void TryInitializeOpenCL()
        {
            try
            {
                uint platformCount = 0;
                _cl.GetPlatformIDs(0, (nint*)null, &platformCount);
                if (platformCount == 0) return;

                nint[] platforms = new nint[platformCount];
                fixed (nint* pPlatforms = platforms) _cl.GetPlatformIDs(platformCount, pPlatforms, (uint*)null);

                foreach (var p in platforms)
                {
                    uint deviceCount = 0;
                    _cl.GetDeviceIDs(p, DeviceType.Gpu, 0, (nint*)null, &deviceCount);
                    if (deviceCount > 0)
                    {
                        nint[] devices = new nint[deviceCount];
                        fixed (nint* pDevices = devices) _cl.GetDeviceIDs(p, DeviceType.Gpu, deviceCount, pDevices, (uint*)null);
                        _device = devices[0];
                        break;
                    }
                }

                if (_device == 0) return;

                int err;
                fixed (nint* pDev = &_device)
                {
                    _context = _cl.CreateContext((nint*)null, 1, pDev, default(NotifyCallback), null, &err);
                }
                _queue = _cl.CreateCommandQueueWithProperties(_context, _device, (QueueProperties*)null, &err);

                string source = GetKernelSource();
                byte[] srcBytes = System.Text.Encoding.UTF8.GetBytes(source);
                fixed (byte* pSrc = srcBytes)
                {
                    byte*[] srcArrays = { pSrc };
                    nuint length = (nuint)srcBytes.Length;
                    fixed (byte** ppSrc = srcArrays)
                    {
                        _program = _cl.CreateProgramWithSource(_context, 1, ppSrc, &length, &err);
                    }
                }

                fixed (nint* pDev = &_device)
                {
                    err = _cl.BuildProgram(_program, 1, pDev, (byte*)null, default(ObjectNotifyCallback), null);
                }
                if (err != 0)
                {
                    LogClBuildError();
                    _clInitialized = false;
                    return;
                }

                _kernelDirect = _cl.CreateKernel(_program, "bakeLightmap", &err);
                if (err != 0 || _kernelDirect == 0)
                {
                    EngineDiagnostics.Log($"[NGLightMapper] CreateKernel bakeLightmap failed: {err}");
                    _clInitialized = false;
                    return;
                }
                _kernelIndirect = _cl.CreateKernel(_program, "bakeIndirect", &err);
                if (err != 0 || _kernelIndirect == 0)
                {
                    EngineDiagnostics.Log($"[NGLightMapper] CreateKernel bakeIndirect failed: {err}");
                    _clInitialized = false;
                    return;
                }

                _clInitialized = true;
                EngineDiagnostics.Log("[NGLightMapper] OpenCL GPU Lightmapper initialized.");
            }
            catch (Exception ex)
            {
                EngineDiagnostics.Log($"[NGLightMapper] OpenCL Initialization failed: {ex.Message}");
                _clInitialized = false;
            }
        }

        private unsafe void LogClBuildError()
        {
            try
            {
                nuint logSize = 0;
                _cl.GetProgramBuildInfo(_program, _device, (uint)ProgramBuildInfo.BuildLog, 0, null, &logSize);
                if (logSize == 0) return;
                byte[] log = new byte[logSize];
                fixed (byte* pLog = log)
                    _cl.GetProgramBuildInfo(_program, _device, (uint)ProgramBuildInfo.BuildLog, logSize, pLog, (nuint*)null);
                string text = System.Text.Encoding.UTF8.GetString(log).TrimEnd('\0', '\r', '\n', ' ');
                EngineDiagnostics.Log($"[NGLightMapper] OpenCL build failed:\n{text}");
            }
            catch (Exception ex)
            {
                EngineDiagnostics.Log($"[NGLightMapper] OpenCL build failed (no log): {ex.Message}");
            }
        }

        /// <summary>World-space texel density hint. Single-atlas mode fills the page for small meshes.</summary>
        public static float TexelsPerUnitForQuality(LightmapperQuality quality) => quality switch
        {
            // Restored pre-big-mesh presets (known-good torus/cube test look).
            LightmapperQuality.Low => 8f,
            LightmapperQuality.Mid => 20f,
            LightmapperQuality.High => 32f,
            LightmapperQuality.Ultra => 48f,
            _ => 20f
        };

        public static int AtlasResolutionForQuality(LightmapperQuality quality) => quality switch
        {
            // Soft-penumbra reference needs density; Mid/High share 2048 like the known-good bake.
            LightmapperQuality.Low => 1024,
            LightmapperQuality.Mid => 2048,
            LightmapperQuality.High => 2048,
            _ => 4096
        };

        /// <summary>
        /// Cap texelsPerUnit so estimated atlas count stays within the render budget.
        /// Clamping atlas indices after the fact silently destroys density - fit tpu first.
        /// </summary>
        public static float FitTexelsPerUnitToAtlasBudget(float surfaceArea, int resolution, float texelsPerUnit, int maxAtlases = MaxLightmapAtlasesPerMesh)
            => FitTexelsPerUnitToAtlasBudget(surfaceArea, resolution, texelsPerUnit, maxAtlases, log: true);

        public static float FitTexelsPerUnitToAtlasBudget(
            float surfaceArea, int resolution, float texelsPerUnit, int maxAtlases, bool log)
        {
            if (texelsPerUnit <= 0f || surfaceArea <= 1e-6f || resolution <= 0 || maxAtlases <= 0)
                return texelsPerUnit;

            // xatlas assumes ~75% pack util; stay a bit more conservative for gutters/blockAlign.
            const float util = 0.65f;
            float atlasTexels = (float)resolution * resolution * util;
            float needed = surfaceArea * (texelsPerUnit * texelsPerUnit);
            float atlases = needed / Math.Max(1f, atlasTexels);
            if (atlases <= maxAtlases)
                return texelsPerUnit;

            float fitted = texelsPerUnit * MathF.Sqrt(maxAtlases / atlases);
            if (log)
            {
                EngineDiagnostics.Log(
                    $"[NGLightMapper] tpu {texelsPerUnit:F1}->{fitted:F1} (est. atlases {atlases:F1}-><={maxAtlases}, area={surfaceArea:F1})");
            }
            return Math.Max(0.25f, fitted);
        }

        private static float EstimateMeshSurfaceArea(Vector3[] positions, uint[] indices)
        {
            double area = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                var a = positions[indices[t]];
                var b = positions[indices[t + 1]];
                var c = positions[indices[t + 2]];
                area += 0.5 * Vector3.Cross(b - a, c - a).Length;
            }
            return (float)area;
        }

        private static float EstimateMeshSurfaceAreaWorld(Mesh mesh, Matrix4 world)
        {
            var positions = new Vector3[mesh.Vertices.Length];
            for (int i = 0; i < mesh.Vertices.Length; i++)
                positions[i] = Vector3.TransformPosition(mesh.Vertices[i].Position, world);
            return EstimateMeshSurfaceArea(positions, mesh.Indices);
        }

        /// <summary>Max world-space surface area that fits in the per-mesh atlas budget at full tpu.</summary>
        public static float MaxSurfaceAreaForAtlasBudget(int resolution, float texelsPerUnit, int maxAtlases = MaxLightmapAtlasesPerMesh)
        {
            if (resolution <= 0 || texelsPerUnit <= 0f || maxAtlases <= 0)
                return float.MaxValue;
            const float util = 0.65f;
            float atlasTexels = (float)resolution * resolution * util * maxAtlases;
            return atlasTexels / (texelsPerUnit * texelsPerUnit);
        }

        /// <summary>
        /// Split world-space edges longer than <paramref name="maxEdgeWorld"/> so low-poly decks
        /// can form enough xatlas charts to honor texelsPerUnit (107-tri bridge decks otherwise
        /// pack into 1 atlas at ~6% util and look blocky).
        /// </summary>
        private static int SubdivideMeshForLightmapDensity(Mesh mesh, Matrix4 worldMatrix, float maxEdgeWorld, string label)
        {
            if (maxEdgeWorld <= 1e-4f || mesh.Vertices == null || mesh.Indices == null)
                return 0;

            var verts = new List<Vertex>(mesh.Vertices);
            var inds = new List<uint>(mesh.Indices);
            var edgeMid = new Dictionary<(uint, uint), uint>();
            int splits = 0;
            const int maxNewTris = 500_000;

            // Midpoint on longest edge, recursive via queue of triangles.
            var pending = new Queue<uint[]>();
            for (int t = 0; t + 2 < inds.Count; t += 3)
                pending.Enqueue(new[] { inds[t], inds[t + 1], inds[t + 2] });
            inds.Clear();

            while (pending.Count > 0)
            {
                uint[] tri = pending.Dequeue();
                uint i0 = tri[0], i1 = tri[1], i2 = tri[2];
                Vector3 w0 = Vector3.TransformPosition(verts[(int)i0].Position, worldMatrix);
                Vector3 w1 = Vector3.TransformPosition(verts[(int)i1].Position, worldMatrix);
                Vector3 w2 = Vector3.TransformPosition(verts[(int)i2].Position, worldMatrix);
                float e01 = (w1 - w0).Length;
                float e12 = (w2 - w1).Length;
                float e20 = (w0 - w2).Length;
                float longest = MathF.Max(e01, MathF.Max(e12, e20));
                if (longest <= maxEdgeWorld || inds.Count / 3 + pending.Count > maxNewTris)
                {
                    inds.Add(i0); inds.Add(i1); inds.Add(i2);
                    continue;
                }

                // Split longest edge
                uint a, b, c;
                if (e01 >= e12 && e01 >= e20) { a = i0; b = i1; c = i2; }
                else if (e12 >= e01 && e12 >= e20) { a = i1; b = i2; c = i0; }
                else { a = i2; b = i0; c = i1; }

                uint lo = Math.Min(a, b), hi = Math.Max(a, b);
                var key = (lo, hi);
                if (!edgeMid.TryGetValue(key, out uint mid))
                {
                    Vertex va = verts[(int)a];
                    Vertex vb = verts[(int)b];
                    mid = (uint)verts.Count;
                    edgeMid[key] = mid;
                    verts.Add(new Vertex
                    {
                        Position = (va.Position + vb.Position) * 0.5f,
                        PackedNormal = va.PackedNormal,
                        PackedTangent = va.PackedTangent,
                        UV = (va.UV + vb.UV) * 0.5f,
                        PackedColor = va.PackedColor,
                        BoneIndices = va.BoneIndices,
                        BoneWeights = Vector4.Zero
                    });
                    splits++;
                }

                pending.Enqueue(new[] { a, mid, c });
                pending.Enqueue(new[] { mid, b, c });
            }

            if (splits == 0)
                return 0;

            // ReplaceGeometry clears FlatBVH — required so scene pick / BLAS rebuild.
            mesh.ReplaceGeometry(verts.ToArray(), inds.ToArray());
            EngineDiagnostics.Log(
                $"[NGLightMapper] '{label}': subdivided {splits} edges (maxEdge={maxEdgeWorld:F1}) -> tris={inds.Count / 3}");
            return splits;
        }

        /// <summary>
        /// Unwrap with world-space texelsPerUnit + fixed atlas resolution so spatially large
        /// meshes get multiple lightmap atlases (xatlas atlasCount) instead of crushed density.
        /// Stores LM UV in BoneWeights.xy and atlas index in BoneWeights.z.
        /// </summary>
        public unsafe bool Unwrap(Mesh mesh, Matrix4 worldMatrix, int resolution, float texelsPerUnit, out int atlasCount)
            => Unwrap(mesh, worldMatrix, resolution, texelsPerUnit, meshName: null, progress: null, out atlasCount);

        public unsafe bool Unwrap(
            Mesh mesh,
            Matrix4 worldMatrix,
            int resolution,
            float texelsPerUnit,
            string? meshName,
            Action<float, string>? progress,
            out int atlasCount)
            => Unwrap(mesh, worldMatrix, resolution, texelsPerUnit, meshName, progress, out atlasCount, singleAtlasRetry: false);

        private unsafe bool Unwrap(
            Mesh mesh,
            Matrix4 worldMatrix,
            int resolution,
            float texelsPerUnit,
            string? meshName,
            Action<float, string>? progress,
            out int atlasCount,
            bool singleAtlasRetry)
        {
            atlasCount = 1;
            string label = string.IsNullOrEmpty(meshName) ? "mesh" : meshName;
            var sw = Stopwatch.StartNew();
            try
            {
                float qualityTpu = texelsPerUnit;
                float requestedTpu = texelsPerUnit;

                if (SingleAtlasPerMesh && singleAtlasRetry)
                {
                    // Caller already chose an explicit 1-page tpu — pack as-is.
                    requestedTpu = texelsPerUnit;
                }
                else if (SingleAtlasPerMesh)
                {
                    // Legacy: exactly one page. Small meshes fill the atlas (tpu=0); oversized
                    // meshes crush quality tpu into one page (bridges lose density until multi-page returns).
                    float area0 = (mesh.Vertices != null && mesh.Indices != null)
                        ? EstimateMeshSurfaceAreaWorld(mesh, worldMatrix) : 0f;
                    float est0 = qualityTpu > 0f && area0 > 1e-4f
                        ? area0 * (qualityTpu * qualityTpu) / Math.Max(1f, resolution * resolution * 0.65f)
                        : 0f;
                    if (est0 <= 1.0f)
                    {
                        texelsPerUnit = 0f; // xatlas packs to fill one atlas
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] '{label}': single-atlas fill (qualityTpu={qualityTpu:F0} estPages={est0:F2}, area={area0:F1})");
                    }
                    else
                    {
                        texelsPerUnit = FitTexelsPerUnitToAtlasBudget(area0, resolution, qualityTpu, maxAtlases: 1, log: true);
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] '{label}': single-atlas fit tpu {qualityTpu:F1}->{texelsPerUnit:F1} (estPages={est0:F2}->1, area={area0:F1})");
                    }
                    requestedTpu = texelsPerUnit;
                }
                else if (texelsPerUnit > 0f && mesh.Vertices != null && mesh.Indices != null)
                {
                    float area0 = EstimateMeshSurfaceAreaWorld(mesh, worldMatrix);
                    float atlasTexels = resolution * resolution * 0.65f;
                    float est0 = area0 * (texelsPerUnit * texelsPerUnit) / Math.Max(1f, atlasTexels);
                    if (est0 > MaxLightmapAtlasesPerMesh)
                    {
                        texelsPerUnit = FitTexelsPerUnitToAtlasBudget(
                            area0, resolution, texelsPerUnit, MaxLightmapAtlasesPerMesh, log: true);
                        requestedTpu = texelsPerUnit;
                    }
                }

                // Multi-page edge subdiv disabled in single-atlas mode.
                if (!SingleAtlasPerMesh && texelsPerUnit > 0f && resolution > 32)
                {
                    float pageWorld = resolution / texelsPerUnit;
                    SubdivideMeshForLightmapDensity(mesh, worldMatrix, pageWorld * 0.85f, label);
                }

                xatlasAtlas* atlas = xatlasCreate();
                if (atlas == null) return false;

                xatlasMeshDecl decl;
                decl.vertexCount = (uint)mesh.Vertices.Length;
                decl.vertexPositionStride = (uint)sizeof(Vector3);
                decl.vertexNormalStride = (uint)sizeof(Vector3);
                decl.vertexUvStride = (uint)sizeof(Vector2);

                var positions = new Vector3[mesh.Vertices.Length];
                var normals = new Vector3[mesh.Vertices.Length];
                var uvs = new Vector2[mesh.Vertices.Length];
                // Legacy single-atlas bake used local mesh space (known-good room/torus pack).
                // World positions only when packing to a target texelsPerUnit (bridges / multi-page).
                bool unwrapLocal = SingleAtlasPerMesh;
                var normalMatrix = unwrapLocal
                    ? Matrix3.Identity
                    : Matrix3.Transpose(Matrix3.Invert(new Matrix3(worldMatrix)));

                for (int i = 0; i < mesh.Vertices.Length; i++)
                {
                    positions[i] = unwrapLocal
                        ? mesh.Vertices[i].Position
                        : Vector3.TransformPosition(mesh.Vertices[i].Position, worldMatrix);
                    uint pn = mesh.Vertices[i].PackedNormal;
                    var n = new Vector3(
                        (float)(pn & 1023u) / 1023.0f * 2.0f - 1.0f,
                        (float)((pn >> 10) & 1023u) / 1023.0f * 2.0f - 1.0f,
                        (float)((pn >> 20) & 1023u) / 1023.0f * 2.0f - 1.0f
                    );
                    if (n.LengthSquared > 0.0001f) n.Normalize();
                    else n = Vector3.UnitY;
                    if (!unwrapLocal)
                        n = Vector3.Normalize(normalMatrix * n);
                    normals[i] = n;
                    // Albedo UVs are a chart *hint* only - never useInputMeshUvs (tiled/overlap breaks LM).
                    uvs[i] = mesh.Vertices[i].UV;
                }

                var validIndices = new List<uint>();
                for (int t = 0; t < mesh.Indices.Length; t += 3)
                {
                    uint i0 = mesh.Indices[t];
                    uint i1 = mesh.Indices[t + 1];
                    uint i2 = mesh.Indices[t + 2];
                    if (i0 == i1 || i1 == i2 || i2 == i0) continue;
                    float area = 0.5f * Vector3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]).Length;
                    if (area < 1e-9f) continue;
                    validIndices.Add(i0);
                    validIndices.Add(i1);
                    validIndices.Add(i2);
                }

                if (validIndices.Count == 0)
                {
                    EngineDiagnostics.Log($"[NGLightMapper] Mesh {label} has no valid non-degenerate triangles!");
                    xatlasDestroy(atlas);
                    return false;
                }

                var indicesArray = validIndices.ToArray();
                float surfaceArea = EstimateMeshSurfaceArea(positions, indicesArray);

                EngineDiagnostics.Log(
                    $"[NGLightMapper] Unwrap '{label}': verts={mesh.Vertices.Length} tris={indicesArray.Length / 3} area={surfaceArea:F1} res={resolution} tpu={texelsPerUnit:F2}" +
                    (requestedTpu > 0f && Math.Abs(requestedTpu - texelsPerUnit) > 0.05f ? $" (requested {requestedTpu:F2})" : ""));

                // Keep delegate alive across native Generate (xatlas may call from worker threads).
                int lastCat = -1;
                xatlasProgressFunc progressCb = (cat, pct, _) =>
                {
                    if (progress != null && (cat != lastCat || (pct % 10) == 0 || pct >= 99))
                    {
                        lastCat = cat;
                        string phase = cat switch
                        {
                            0 => "AddMesh",
                            1 => "ComputeCharts",
                            2 => "PackCharts",
                            3 => "BuildOutput",
                            _ => $"Cat{cat}"
                        };
                        progress(pct / 100f, $"Unwrap {label}: {phase} {pct}%");
                    }
                    return 1;
                };
                xatlasSetProgressCallback(atlas, progressCb, IntPtr.Zero);

                fixed (Vector3* pPos = positions)
                fixed (Vector3* pNorm = normals)
                fixed (Vector2* pUv = uvs)
                fixed (uint* pInd = indicesArray)
                {
                    decl.vertexPositionData = pPos;
                    decl.vertexNormalData = pNorm;
                    decl.vertexUvData = pUv;
                    decl.indexData = pInd;
                    decl.faceIgnoreData = null;
                    decl.faceMaterialData = null;
                    decl.faceVertexCount = null;
                    decl.indexCount = (uint)indicesArray.Length;
                    decl.indexOffset = 0;
                    decl.faceCount = (uint)(indicesArray.Length / 3);
                    decl.indexFormat = 1; // UInt32
                    decl.epsilon = 0.0f;

                    int addError = xatlasAddMesh(atlas, &decl, 1);
                    if (addError != 0)
                    {
                        EngineDiagnostics.Log($"[NGLightMapper] xatlasAddMesh failed on '{label}': {addError}");
                        xatlasSetProgressCallback(atlas, null, IntPtr.Zero);
                        xatlasDestroy(atlas);
                        GC.KeepAlive(progressCb);
                        return false;
                    }
                }

                xatlasChartOptions chartOpts;
                xatlasChartOptionsInit(&chartOpts);
                chartOpts.fixWinding = 1;

                xatlasPackOptions packOpts;
                xatlasPackOptionsInit(&packOpts);

                // Legacy single-atlas: only resolution + padding=4 (D:\git Virtual3D) — fill pack.
                // Multi-page / bridge path keeps tighter chart caps + world tpu.
                if (SingleAtlasPerMesh)
                {
                    packOpts.resolution = (uint)resolution;
                    packOpts.padding = 4;
                    packOpts.texelsPerUnit = texelsPerUnit > 0f ? texelsPerUnit : 0f;
                }
                else
                {
                    // Prefer seams at hard edges (architecture / props).
                    chartOpts.normalSeamWeight = 8f;
                    chartOpts.maxIterations = 1;

                    uint packPadding = 6u;
                    if (texelsPerUnit > 0f && resolution > (int)(packPadding * 2 + 8))
                    {
                        float maxLinear = (resolution - packPadding * 2) / texelsPerUnit * 0.85f;
                        if (maxLinear > 0.01f)
                        {
                            chartOpts.maxChartArea = maxLinear * maxLinear;
                            chartOpts.maxBoundaryLength = maxLinear * 3.5f;
                        }
                        chartOpts.maxCost = 1.5f;
                    }

                    packOpts.resolution = (uint)resolution;
                    packOpts.texelsPerUnit = texelsPerUnit > 0f ? texelsPerUnit : 0f;
                    packOpts.padding = packPadding;
                    packOpts.bilinear = 1;
                    packOpts.blockAlign = 1;
                    packOpts.bruteForce = 0;
                    packOpts.createImage = 0;
                    packOpts.rotateCharts = 0;
                    packOpts.rotateChartsToAxis = 1;
                }

                var genSw = Stopwatch.StartNew();
                xatlasGenerate(atlas, &chartOpts, &packOpts);
                genSw.Stop();

                xatlasSetProgressCallback(atlas, null, IntPtr.Zero);
                GC.KeepAlive(progressCb);

                if (atlas->meshCount == 0 || atlas->meshes[0].vertexCount == 0)
                {
                    xatlasDestroy(atlas);
                    return false;
                }

                int rawAtlasCount = atlas->atlasCount > 0 ? (int)atlas->atlasCount : 1;
                // If fill-pack still spilled pages, rebuild with an explicit 1-page tpu fit.
                if (SingleAtlasPerMesh && rawAtlasCount > 1 && surfaceArea > 1e-4f && !singleAtlasRetry)
                {
                    float retryTpu = FitTexelsPerUnitToAtlasBudget(
                        surfaceArea, resolution, Math.Max(qualityTpu, 1f), maxAtlases: 1, log: false);
                    retryTpu = Math.Max(0.25f, retryTpu * 0.92f);
                    EngineDiagnostics.Log(
                        $"[NGLightMapper] '{label}': xatlas emitted {rawAtlasCount} pages in single-atlas mode — retry tpu={retryTpu:F2}");
                    xatlasDestroy(atlas);
                    return Unwrap(mesh, worldMatrix, resolution, retryTpu, meshName, progress, out atlasCount, singleAtlasRetry: true);
                }
                if (SingleAtlasPerMesh && rawAtlasCount > 1)
                {
                    EngineDiagnostics.Log(
                        $"[NGLightMapper] '{label}': warning — still {rawAtlasCount} pages after retry; using atlas 0 only");
                }

                atlasCount = SingleAtlasPerMesh ? 1 : rawAtlasCount;
                float achievedTpu = atlas->texelsPerUnit;
                uint charts = atlas->chartCount;
                float util0 = (atlas->utilization != null && atlas->atlasCount > 0) ? atlas->utilization[0] : 0f;

                var outMesh = atlas->meshes[0];
                var newVertices = new Vertex[outMesh.vertexCount];
                for (uint i = 0; i < outMesh.vertexCount; i++)
                {
                    var xv = outMesh.vertexArray[i];
                    var originalVert = mesh.Vertices[xv.xref];

                    Vector2 newUv = Vector2.Zero;
                    if (atlas->width > 0 && atlas->height > 0)
                    {
                        newUv.X = xv.uvX / atlas->width;
                        newUv.Y = xv.uvY / atlas->height;
                    }

                    // Single-atlas mode: always page 0 (ignore xatlas multi-page indices).
                    int aIdx = SingleAtlasPerMesh ? 0 : Math.Max(0, xv.atlasIndex);
                    newVertices[i] = originalVert;
                    newVertices[i].BoneWeights = new Vector4(newUv.X, newUv.Y, aIdx, 0.0f);
                }

                var newIndices = new uint[outMesh.indexCount];
                for (uint i = 0; i < outMesh.indexCount; i++)
                    newIndices[i] = outMesh.indexArray[i];

                // Must clear FlatBVH/LocalAABB — reflection SetValue left stale pick BVH so
                // nested props inside large rooms failed GPU triangle tests (room stole hits).
                mesh.ReplaceGeometry(newVertices, newIndices);

                xatlasDestroy(atlas);
                sw.Stop();

                float measuredTpu = MeasureLightmapTexelsPerUnit(mesh, worldMatrix, resolution);
                EngineDiagnostics.Log(
                    $"[NGLightMapper] Unwrap '{label}' done in {sw.Elapsed.TotalSeconds:F1}s (generate {genSw.Elapsed.TotalSeconds:F1}s): " +
                    $"verts={newVertices.Length} charts={charts} atlases={atlasCount}" +
                    (rawAtlasCount != atlasCount ? $" (xatlas emitted {rawAtlasCount})" : "") +
                    $" tpu={achievedTpu:F2} measuredTpu={measuredTpu:F2} util0={util0:P0}" +
                    (SingleAtlasPerMesh ? " (single-atlas)" : ""));

                // Multi-page planar fallback disabled while SingleAtlasPerMesh is on.
                if (!SingleAtlasPerMesh && requestedTpu > 0f && surfaceArea > 50f)
                {
                    bool densityMiss = measuredTpu < requestedTpu * 0.55f
                        || (achievedTpu > 0f && achievedTpu < requestedTpu * 0.6f);
                    bool underPacked = (util0 < 0.25f && atlasCount <= 2) || densityMiss;
                    if (underPacked)
                    {
                        float planarTpu = texelsPerUnit > 0f ? texelsPerUnit : requestedTpu;
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] '{label}': xatlas under-packed (measuredTpu={measuredTpu:F1} vs {planarTpu:F1}, util={util0:P0}) - planar grid unwrap");
                        float pageWorld = resolution / Math.Max(1e-3f, planarTpu);
                        SubdivideMeshForLightmapDensity(mesh, worldMatrix, pageWorld * 0.35f, label);
                        if (UnwrapPlanarGrid(mesh, worldMatrix, resolution, planarTpu, out atlasCount))
                        {
                            float fixedTpu = MeasureLightmapTexelsPerUnit(mesh, worldMatrix, resolution);
                            EngineDiagnostics.Log(
                                $"[NGLightMapper] '{label}': planar grid -> atlases={atlasCount} measuredTpu={fixedTpu:F2}");
                            return true;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                EngineDiagnostics.Log($"[NGLightMapper] Unwrap Exception ({label}): {ex.Message}");
                return false;
            }
        }

        /// <summary>Average sqrt(texelArea/worldArea) from BoneWeights LM UVs - detects xatlas under-pack.</summary>
        private static float MeasureLightmapTexelsPerUnit(Mesh mesh, Matrix4 world, int resolution)
        {
            if (mesh?.Vertices == null || mesh.Indices == null || resolution <= 0)
                return 0f;
            double sum = 0;
            int n = 0;
            var v = mesh.Vertices;
            var idx = mesh.Indices;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                var v0 = v[idx[t]];
                var v1 = v[idx[t + 1]];
                var v2 = v[idx[t + 2]];
                int a0 = (int)(v0.BoneWeights.Z + 0.5f);
                int a1 = (int)(v1.BoneWeights.Z + 0.5f);
                int a2 = (int)(v2.BoneWeights.Z + 0.5f);
                if (a0 != a1 || a1 != a2) continue;
                Vector3 w0 = Vector3.TransformPosition(v0.Position, world);
                Vector3 w1 = Vector3.TransformPosition(v1.Position, world);
                Vector3 w2 = Vector3.TransformPosition(v2.Position, world);
                float worldArea = 0.5f * Vector3.Cross(w1 - w0, w2 - w0).Length;
                if (worldArea < 1e-10f) continue;
                Vector2 uv0 = new(v0.BoneWeights.X, v0.BoneWeights.Y);
                Vector2 uv1 = new(v1.BoneWeights.X, v1.BoneWeights.Y);
                Vector2 uv2 = new(v2.BoneWeights.X, v2.BoneWeights.Y);
                float uvArea = MathF.Abs(0.5f * ((uv1.X - uv0.X) * (uv2.Y - uv0.Y) - (uv2.X - uv0.X) * (uv1.Y - uv0.Y)));
                if (uvArea < 1e-12f) continue;
                float texelArea = uvArea * resolution * resolution;
                sum += Math.Sqrt(texelArea / worldArea);
                n++;
            }
            return n > 0 ? (float)(sum / n) : 0f;
        }

        /// <summary>
        /// Orthographic lightmap UVs at exact texelsPerUnit, tiled into resolutionxresolution pages.
        /// Used when xatlas fails to honor density on large decks (bridge road).
        /// </summary>
        private static bool UnwrapPlanarGrid(Mesh mesh, Matrix4 worldMatrix, int resolution, float texelsPerUnit, out int atlasCount)
        {
            atlasCount = 1;
            if (texelsPerUnit <= 0f || resolution <= 0 || mesh.Vertices == null || mesh.Indices == null)
                return false;

            var srcV = mesh.Vertices;
            var srcI = mesh.Indices;
            // Average area-weighted normal -> projection plane.
            Vector3 nSum = Vector3.Zero;
            int samples = 0;
            for (int t = 0; t + 2 < srcI.Length; t += 3)
            {
                Vector3 w0 = Vector3.TransformPosition(srcV[srcI[t]].Position, worldMatrix);
                Vector3 w1 = Vector3.TransformPosition(srcV[srcI[t + 1]].Position, worldMatrix);
                Vector3 w2 = Vector3.TransformPosition(srcV[srcI[t + 2]].Position, worldMatrix);
                Vector3 c = Vector3.Cross(w1 - w0, w2 - w0);
                if (c.LengthSquared < 1e-20f) continue;
                nSum += c;
                samples++;
            }
            if (samples == 0 || nSum.LengthSquared < 1e-12f)
                return false;
            Vector3 N = Vector3.Normalize(nSum);
            Vector3 up = MathF.Abs(N.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 T = Vector3.Normalize(Vector3.Cross(up, N));
            Vector3 B = Vector3.Normalize(Vector3.Cross(N, T));

            float minU = float.MaxValue, minV = float.MaxValue;
            var worldPos = new Vector3[srcV.Length];
            for (int i = 0; i < srcV.Length; i++)
            {
                worldPos[i] = Vector3.TransformPosition(srcV[i].Position, worldMatrix);
                float u = Vector3.Dot(worldPos[i], T) * texelsPerUnit;
                float v = Vector3.Dot(worldPos[i], B) * texelsPerUnit;
                if (u < minU) minU = u;
                if (v < minV) minV = v;
            }

            float page = resolution;
            int maxAx = 0, maxAy = 0;
            var newVerts = new List<Vertex>(srcI.Length * 2);
            var newInds = new List<uint>(srcI.Length * 2);
            var workV = new List<Vertex>(srcV);
            var workW = new List<Vector3>(worldPos);
            var pending = new Queue<(uint i0, uint i1, uint i2, int depth)>();
            for (int t = 0; t + 2 < srcI.Length; t += 3)
                pending.Enqueue((srcI[t], srcI[t + 1], srcI[t + 2], 0));

            static int PageOf(float u, float v, float pageSize)
            {
                int ax = Math.Max(0, (int)MathF.Floor(u / pageSize));
                int ay = Math.Max(0, (int)MathF.Floor(v / pageSize));
                return ax | (ay << 16);
            }

            while (pending.Count > 0)
            {
                var (i0, i1, i2, depth) = pending.Dequeue();
                float u0 = Vector3.Dot(workW[(int)i0], T) * texelsPerUnit - minU;
                float v0 = Vector3.Dot(workW[(int)i0], B) * texelsPerUnit - minV;
                float u1 = Vector3.Dot(workW[(int)i1], T) * texelsPerUnit - minU;
                float v1 = Vector3.Dot(workW[(int)i1], B) * texelsPerUnit - minV;
                float u2 = Vector3.Dot(workW[(int)i2], T) * texelsPerUnit - minU;
                float v2 = Vector3.Dot(workW[(int)i2], B) * texelsPerUnit - minV;
                int p0 = PageOf(u0, v0, page);
                int p1 = PageOf(u1, v1, page);
                int p2 = PageOf(u2, v2, page);

                // Split tris that straddle lightmap pages - UV clamp was scrambling shadows.
                if (p0 != p1 || p1 != p2)
                {
                    if (depth < 12)
                    {
                        float e01 = MathF.Sqrt((u1 - u0) * (u1 - u0) + (v1 - v0) * (v1 - v0));
                        float e12 = MathF.Sqrt((u2 - u1) * (u2 - u1) + (v2 - v1) * (v2 - v1));
                        float e20 = MathF.Sqrt((u0 - u2) * (u0 - u2) + (v0 - v2) * (v0 - v2));
                        uint a, b, c;
                        if (e01 >= e12 && e01 >= e20) { a = i0; b = i1; c = i2; }
                        else if (e12 >= e01 && e12 >= e20) { a = i1; b = i2; c = i0; }
                        else { a = i2; b = i0; c = i1; }

                        Vertex va = workV[(int)a], vb = workV[(int)b];
                        uint mid = (uint)workV.Count;
                        workV.Add(new Vertex
                        {
                            Position = (va.Position + vb.Position) * 0.5f,
                            PackedNormal = va.PackedNormal,
                            PackedTangent = va.PackedTangent,
                            UV = (va.UV + vb.UV) * 0.5f,
                            PackedColor = va.PackedColor,
                            BoneIndices = va.BoneIndices,
                            BoneWeights = Vector4.Zero
                        });
                        workW.Add((workW[(int)a] + workW[(int)b]) * 0.5f);
                        pending.Enqueue((a, mid, c, depth + 1));
                        pending.Enqueue((mid, b, c, depth + 1));
                        continue;
                    }
                }

                float uc = (u0 + u1 + u2) * (1f / 3f);
                float vc = (v0 + v1 + v2) * (1f / 3f);
                int ax = Math.Max(0, (int)MathF.Floor(uc / page));
                int ay = Math.Max(0, (int)MathF.Floor(vc / page));
                if (ax > maxAx) maxAx = ax;
                if (ay > maxAy) maxAy = ay;
                int enc = ax | (ay << 16);

                void AddCorner(uint srcIdx, float u, float v)
                {
                    float lu = Math.Clamp((u - ax * page) / page, 0f, 1f);
                    float lv = Math.Clamp((v - ay * page) / page, 0f, 1f);
                    var ov = workV[(int)srcIdx];
                    ov.BoneWeights = new Vector4(lu, lv, enc, 0f);
                    newInds.Add((uint)newVerts.Count);
                    newVerts.Add(ov);
                }
                AddCorner(i0, u0, v0);
                AddCorner(i1, u1, v1);
                AddCorner(i2, u2, v2);
            }

            int gridW = maxAx + 1;
            int gridH = maxAy + 1;
            atlasCount = gridW * gridH;
            if (atlasCount > MaxLightmapAtlasesPerMesh)
            {
                EngineDiagnostics.Log(
                    $"[NGLightMapper] Planar grid {gridW}x{gridH}={atlasCount} exceeds {MaxLightmapAtlasesPerMesh} — clamping pages (lower tpu or split mesh).");
                // Keep UVs; clamp atlas index into range (density preserved for first N pages only).
                atlasCount = MaxLightmapAtlasesPerMesh;
            }

            // Remap encoded ax|ay<<16 -> linear atlas index, drop tris outside cap.
            var finalVerts = new List<Vertex>(newVerts.Count);
            var finalInds = new List<uint>(newInds.Count);
            for (int t = 0; t + 2 < newInds.Count; t += 3)
            {
                int enc = (int)(newVerts[(int)newInds[t]].BoneWeights.Z + 0.5f);
                int ax = enc & 0xFFFF;
                int ay = (enc >> 16) & 0xFFFF;
                int linear = ax + ay * gridW;
                if (linear < 0 || linear >= atlasCount)
                    continue;
                for (int k = 0; k < 3; k++)
                {
                    var ov = newVerts[(int)newInds[t + k]];
                    var bw = ov.BoneWeights;
                    ov.BoneWeights = new Vector4(bw.X, bw.Y, linear, 0f);
                    finalInds.Add((uint)finalVerts.Count);
                    finalVerts.Add(ov);
                }
            }
            if (finalVerts.Count < 3)
                return false;

            mesh.ReplaceGeometry(finalVerts.ToArray(), finalInds.ToArray());
            return true;
        }

        /// <summary>Legacy single-atlas unwrap (local space, density fit to one atlas).</summary>
        public bool Unwrap(Mesh mesh, int resolution)
            => Unwrap(mesh, Matrix4.Identity, resolution, texelsPerUnit: 0f, out _);

        private static void ClampMeshAtlasIndex(Mesh mesh, int maxAtlas)
        {
            var verts = mesh.Vertices;
            for (int i = 0; i < verts.Length; i++)
            {
                var w = verts[i].BoneWeights;
                float a = Math.Clamp(w.Z, 0f, maxAtlas);
                verts[i].BoneWeights = new Vector4(w.X, w.Y, a, w.W);
            }
        }

        private readonly object _clGate = new();
        // Tile bounds: small scenes keep large tiles (fast); huge BVH scenes start smaller and shrink on timing.
        private const int OpenClTexelTileMin = 2048;
        private const int OpenClTexelTileMax = 65536;
        private const int OpenClTexelTileMaxBvh = 262144; // full 512²; TDR guard shrinks if Finish is slow
        /// <summary>GI is heavier per texel — still allow large tiles on tiny scenes.</summary>
        private const int OpenClGiTexelTileMax = 65536;
        /// <summary>Only shrink when a tile exceeds this (WDDM TDR is ~2s).</summary>
        private const double OpenClMaxTileMs = 900.0;
        /// <summary>Yield to the compositor only after slow tiles — never pad fast ones.</summary>
        private const double OpenClYieldTileMs = 200.0;
        private const int BvhLeafSize = 4;
        private const int BvhSahBins = 16;
        private const float BvhSahTraversalCost = 1.0f;
        private const float BvhSahIntersectCost = 1.0f;

        /// <summary>True while a bake job holds OpenCL — editor should avoid heavy GPU submit races.</summary>
        public static bool IsBakeActive { get; private set; }

        /// <summary>
        /// Max texel tile for this scene. Tiny test rooms stay near full-atlas dispatches;
        /// bridge-scale BVHs start smaller so the first Finish cannot TDR.
        /// </summary>
        private static int MaxOpenClTexelTile(int numTriangles, bool gi)
        {
            int hardMax = gi ? OpenClGiTexelTileMax : OpenClTexelTileMaxBvh;
            if (numTriangles >= 100_000) return Math.Min(hardMax, 8192);
            if (numTriangles >= 40_000) return Math.Min(hardMax, 32768);
            if (numTriangles >= 15_000) return Math.Min(hardMax, 65536);
            return hardMax;
        }

        /// <summary>Initial tile size from scene cost, clamped to the scene-aware max.</summary>
        private static int ChooseOpenClTexelTile(int numTriangles, int samplesPerTexel, bool useBvh, bool gi = false)
        {
            int samples = Math.Max(1, samplesPerTexel);
            double logT = Math.Max(1.0, Math.Log(Math.Max(8, numTriangles), 2.0));
            double triCost = useBvh
                ? 24.0 * logT
                : Math.Max(128.0, numTriangles);
            double costPerTexel = samples * triCost;
            // Generous budget — runtime shrink handles GPUs that are actually slow.
            const double OpsBudget = 1.2e9;
            int tile = (int)(OpsBudget / Math.Max(1.0, costPerTexel));
            int maxTile = useBvh ? MaxOpenClTexelTile(numTriangles, gi) : OpenClTexelTileMax;
            return Math.Clamp(tile, OpenClTexelTileMin, maxTile);
        }

        /// <summary>Sleep only after slow kernels so WDDM can present; fast tiles stay back-to-back.</summary>
        private static void YieldAfterOpenClTile(double tileMs)
        {
            if (tileMs < OpenClYieldTileMs) return;
            Thread.Sleep(Math.Clamp((int)(tileMs * 0.15), 4, 40));
        }

        private static float AabbSurfaceArea(Vector3 bMin, Vector3 bMax)
        {
            Vector3 e = Vector3.ComponentMax(bMax - bMin, Vector3.Zero);
            return 2f * (e.X * e.Y + e.Y * e.Z + e.Z * e.X);
        }

        private static SceneBvh BuildSceneBvh(List<float> triangles, int numTriangles)
        {
            var result = new SceneBvh();
            if (numTriangles <= 0)
            {
                result.Nodes = new[]
                {
                    new BvhNodeGpu
                    {
                        BoundsMin = new Vector4(float.MaxValue),
                        BoundsMax = new Vector4(float.MinValue),
                        LeftFirst = 0,
                        TriCount = 0
                    }
                };
                result.TriIndices = Array.Empty<int>();
                return result;
            }

            var triMin = new Vector3[numTriangles];
            var triMax = new Vector3[numTriangles];
            var centroid = new Vector3[numTriangles];
            var indices = new int[numTriangles];
            for (int i = 0; i < numTriangles; i++)
            {
                int o = i * 9;
                var v0 = new Vector3(triangles[o], triangles[o + 1], triangles[o + 2]);
                var v1 = new Vector3(triangles[o + 3], triangles[o + 4], triangles[o + 5]);
                var v2 = new Vector3(triangles[o + 6], triangles[o + 7], triangles[o + 8]);
                Vector3 mn = Vector3.ComponentMin(v0, Vector3.ComponentMin(v1, v2));
                Vector3 mx = Vector3.ComponentMax(v0, Vector3.ComponentMax(v1, v2));
                triMin[i] = mn;
                triMax[i] = mx;
                centroid[i] = (mn + mx) * 0.5f;
                indices[i] = i;
            }

            var nodes = new List<BvhNodeGpu>(numTriangles * 2) { default };
            var binCounts = new int[BvhSahBins];
            var binMin = new Vector3[BvhSahBins];
            var binMax = new Vector3[BvhSahBins];

            void Subdivide(int nodeIdx, int first, int count)
            {
                Vector3 bMin = new Vector3(float.MaxValue);
                Vector3 bMax = new Vector3(float.MinValue);
                for (int i = 0; i < count; i++)
                {
                    int t = indices[first + i];
                    bMin = Vector3.ComponentMin(bMin, triMin[t]);
                    bMax = Vector3.ComponentMax(bMax, triMax[t]);
                }

                var node = new BvhNodeGpu
                {
                    BoundsMin = new Vector4(bMin, 0f),
                    BoundsMax = new Vector4(bMax, 0f)
                };

                if (count <= BvhLeafSize)
                {
                    node.LeftFirst = first;
                    node.TriCount = count;
                    nodes[nodeIdx] = node;
                    return;
                }

                // Centroid bounds for SAH binning.
                Vector3 cMin = new Vector3(float.MaxValue);
                Vector3 cMax = new Vector3(float.MinValue);
                for (int i = 0; i < count; i++)
                {
                    Vector3 c = centroid[indices[first + i]];
                    cMin = Vector3.ComponentMin(cMin, c);
                    cMax = Vector3.ComponentMax(cMax, c);
                }

                float parentSa = AabbSurfaceArea(bMin, bMax);
                float leafCost = count * BvhSahIntersectCost;
                float bestCost = leafCost;
                int bestAxis = -1;
                int bestSplitBin = -1; // left gets bins [0 .. bestSplitBin]
                int bestLeftCount = 0;

                Vector3 cExtent = cMax - cMin;
                for (int axis = 0; axis < 3; axis++)
                {
                    float extent = axis == 0 ? cExtent.X : axis == 1 ? cExtent.Y : cExtent.Z;
                    if (extent < 1e-8f)
                        continue;

                    for (int b = 0; b < BvhSahBins; b++)
                    {
                        binCounts[b] = 0;
                        binMin[b] = new Vector3(float.MaxValue);
                        binMax[b] = new Vector3(float.MinValue);
                    }

                    float invExtent = (BvhSahBins * (1f - 1e-5f)) / extent;
                    float origin = axis == 0 ? cMin.X : axis == 1 ? cMin.Y : cMin.Z;
                    for (int i = 0; i < count; i++)
                    {
                        int t = indices[first + i];
                        float c = axis == 0 ? centroid[t].X : axis == 1 ? centroid[t].Y : centroid[t].Z;
                        int bin = Math.Clamp((int)((c - origin) * invExtent), 0, BvhSahBins - 1);
                        binCounts[bin]++;
                        binMin[bin] = Vector3.ComponentMin(binMin[bin], triMin[t]);
                        binMax[bin] = Vector3.ComponentMax(binMax[bin], triMax[t]);
                    }

                    // Prefix: left side growing from bin 0.
                    var leftCount = new int[BvhSahBins];
                    var leftMin = new Vector3[BvhSahBins];
                    var leftMax = new Vector3[BvhSahBins];
                    var rightCount = new int[BvhSahBins];
                    var rightMin = new Vector3[BvhSahBins];
                    var rightMax = new Vector3[BvhSahBins];

                    Vector3 curMin = new Vector3(float.MaxValue);
                    Vector3 curMax = new Vector3(float.MinValue);
                    int curCount = 0;
                    for (int b = 0; b < BvhSahBins; b++)
                    {
                        if (binCounts[b] > 0)
                        {
                            curMin = Vector3.ComponentMin(curMin, binMin[b]);
                            curMax = Vector3.ComponentMax(curMax, binMax[b]);
                            curCount += binCounts[b];
                        }
                        leftCount[b] = curCount;
                        leftMin[b] = curMin;
                        leftMax[b] = curMax;
                    }

                    curMin = new Vector3(float.MaxValue);
                    curMax = new Vector3(float.MinValue);
                    curCount = 0;
                    for (int b = BvhSahBins - 1; b >= 0; b--)
                    {
                        if (binCounts[b] > 0)
                        {
                            curMin = Vector3.ComponentMin(curMin, binMin[b]);
                            curMax = Vector3.ComponentMax(curMax, binMax[b]);
                            curCount += binCounts[b];
                        }
                        rightCount[b] = curCount;
                        rightMin[b] = curMin;
                        rightMax[b] = curMax;
                    }

                    for (int split = 0; split < BvhSahBins - 1; split++)
                    {
                        int nL = leftCount[split];
                        int nR = rightCount[split + 1];
                        if (nL == 0 || nR == 0)
                            continue;

                        float saL = AabbSurfaceArea(leftMin[split], leftMax[split]);
                        float saR = AabbSurfaceArea(rightMin[split + 1], rightMax[split + 1]);
                        float cost = BvhSahTraversalCost
                            + (parentSa > 1e-12f
                                ? (saL / parentSa) * nL * BvhSahIntersectCost + (saR / parentSa) * nR * BvhSahIntersectCost
                                : (nL + nR) * BvhSahIntersectCost);
                        if (cost < bestCost)
                        {
                            bestCost = cost;
                            bestAxis = axis;
                            bestSplitBin = split;
                            bestLeftCount = nL;
                        }
                    }
                }

                int leftCountFinal;
                if (bestAxis < 0 || bestLeftCount <= 0 || bestLeftCount >= count)
                {
                    // Degenerate / no SAH gain - object median fallback.
                    leftCountFinal = count / 2;
                    int mid = first + leftCountFinal;
                    // Partition by largest centroid extent axis so halves aren't random.
                    Vector3 ext = cExtent;
                    int axis = 0;
                    if (ext.Y > ext.X) axis = 1;
                    if (ext.Z > (axis == 0 ? ext.X : ext.Y)) axis = 2;
                    Array.Sort(indices, first, count, Comparer<int>.Create((a, b) =>
                    {
                        float ca = axis == 0 ? centroid[a].X : axis == 1 ? centroid[a].Y : centroid[a].Z;
                        float cb = axis == 0 ? centroid[b].X : axis == 1 ? centroid[b].Y : centroid[b].Z;
                        return ca.CompareTo(cb);
                    }));
                    // mid already set; indices sorted in place
                    leftCountFinal = count / 2;
                }
                else
                {
                    float extent = bestAxis == 0 ? cExtent.X : bestAxis == 1 ? cExtent.Y : cExtent.Z;
                    float origin = bestAxis == 0 ? cMin.X : bestAxis == 1 ? cMin.Y : cMin.Z;
                    float invExtent = (BvhSahBins * (1f - 1e-5f)) / Math.Max(extent, 1e-8f);
                    int i0 = first;
                    int i1 = first + count - 1;
                    while (i0 <= i1)
                    {
                        int t = indices[i0];
                        float c = bestAxis == 0 ? centroid[t].X : bestAxis == 1 ? centroid[t].Y : centroid[t].Z;
                        int bin = Math.Clamp((int)((c - origin) * invExtent), 0, BvhSahBins - 1);
                        if (bin <= bestSplitBin) i0++;
                        else
                        {
                            (indices[i0], indices[i1]) = (indices[i1], indices[i0]);
                            i1--;
                        }
                    }
                    leftCountFinal = i0 - first;
                    if (leftCountFinal == 0 || leftCountFinal == count)
                        leftCountFinal = count / 2;
                }

                int leftChild = nodes.Count;
                nodes.Add(default);
                nodes.Add(default);
                node.LeftFirst = leftChild;
                node.TriCount = 0;
                nodes[nodeIdx] = node;

                Subdivide(leftChild, first, leftCountFinal);
                Subdivide(leftChild + 1, first + leftCountFinal, count - leftCountFinal);
            }

            Subdivide(0, 0, numTriangles);
            result.Nodes = nodes.ToArray();
            result.TriIndices = indices;
            EngineDiagnostics.Log($"[NGLightMapper] BVH SAH: {numTriangles} tris -> {result.Nodes.Length} nodes (leaf<={BvhLeafSize}, bins={BvhSahBins}, nodeBytes={Marshal.SizeOf<BvhNodeGpu>()})");
            return result;
        }

        private static bool ClOk(int err, string where)
        {
            if (err == 0) return true;
            EngineDiagnostics.Log($"[NGLightMapper] OpenCL error {err} at {where}");
            return false;
        }

        private sealed class BakeContext
        {
            public GameGraph Graph = null!;
            public LightmapperQuality Quality;
            public bool UseGI;
            public int ShadowSamples;
            public bool EnableShadows;
            public int GiBounces;
            public int GiSamples;
            public float GiIntensity;
            public bool UseNormalMaps;
            public Action<float, string> Report = null!;
            public List<BakeMeshTarget> Targets = new();
            public List<float> SceneTriangles = new();
            public int NumTriangles;
            public SceneBvh SceneBvh = null!;
            public List<LightData> Lights = new();
            public int Resolution;
            public float TexelsPerUnit;
            /// <summary>UI density scale (â‰¥1). Multiplies quality tpu -> smaller world texel size + denser subdiv.</summary>
            public float TexelDensity = 1f;
            public string? LastError;
            /// <summary>Captured <see cref="EngineJobProgress.CurrentJobId"/> for ParallelFor Report calls.</summary>
            public int ProgressJobId;
        }

        /// <summary>
        /// Two-phase bake: <b>Lightmap Unwrap</b> then <b>Lightmapper</b>
        /// (<c>Lightmapper.DependsOnSuccess(Unwrap)</c>).
        /// </summary>
        public Task BakeSceneAsync(
            GameGraph graph,
            LightmapperQuality quality,
            bool useGI,
            int shadowSamples,
            bool enableShadows,
            int giBounces,
            int giSamples,
            float giIntensity,
            bool useNormalMaps,
            Action<float, string> progressCallback,
            float texelDensity = 1f)
        {
            float density = Math.Clamp(texelDensity, 1f, 8f);
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ctx = new BakeContext
            {
                Graph = graph,
                Quality = quality,
                UseGI = useGI,
                ShadowSamples = shadowSamples,
                EnableShadows = enableShadows,
                GiBounces = giBounces,
                GiSamples = giSamples,
                GiIntensity = giIntensity,
                UseNormalMaps = useNormalMaps,
                Resolution = AtlasResolutionForQuality(quality),
                TexelDensity = density,
                // Density multiplies tpu -> smaller world texels; subdiv maxEdge uses pageWorld=res/tpu so it densifies automatically.
                TexelsPerUnit = TexelsPerUnitForQuality(quality) * density
            };

            void Report(float p, string status)
            {
                // Prefer captured job id - ParallelFor workers don't inherit ThreadStatic CurrentJobId.
                int id = ctx.ProgressJobId != 0 ? ctx.ProgressJobId : EngineJobProgress.CurrentJobId;
                if (id != 0)
                    EngineJobProgress.Report(id, p, status);
                try { progressCallback(p, status); } catch { /* UI may tear down */ }
            }
            ctx.Report = Report;

            // Job 1 - parallel scene unwrap / multi-atlas UV gen
            var unwrapHandle = EngineJobProgress.ScheduleEditor("Lightmap Unwrap", () =>
            {
                ctx.ProgressJobId = EngineJobProgress.CurrentJobId;
                if (!UnwrapSceneCore(ctx))
                    throw new InvalidOperationException(ctx.LastError ?? "Unwrap failed");
            }, status: "Unwrapping...");

            // Job 2 - GPU light bake (only if unwrap succeeded). Not shown in status until it runs.
            var bakeHandle = EngineJobProgress.ScheduleEditorOnSuccess("Lightmapper", () =>
            {
                ctx.ProgressJobId = EngineJobProgress.CurrentJobId;
                if (!BakeLightingCore(ctx))
                    throw new InvalidOperationException(ctx.LastError ?? "Bake failed");
            }, unwrapHandle, status: "Baking...");

            // Resolve Task when bake handle finishes (success or fault).
            EngineJobSystem.Schedule(() =>
            {
                if (bakeHandle.Succeeded)
                    tcs.TrySetResult();
                else
                {
                    string err = bakeHandle.Fault?.Message
                                 ?? unwrapHandle.Fault?.Message
                                 ?? ctx.LastError
                                 ?? "Bake failed";
                    try { progressCallback(0f, "Error: " + err); } catch { }
                    tcs.TrySetResult(); // dialog re-enables; status already reported
                }
            }, bakeHandle, dependsOnSuccess: false);

            return tcs.Task;
        }

        private sealed class BakeMeshTarget
        {
            public StaticMeshComponent Component = null!;
            public GraphNode Owner = null!;
            public Mesh Mesh = null!;
            public MaterialPBR Material = null!;
            public int AtlasCount = 1;
            /// <summary>Optional label for progress (e.g. Bridge_LMchunk3).</summary>
            public string? ChunkLabel;
            public string ProgressName => ChunkLabel ?? Owner?.Name ?? "mesh";
        }

        /// <summary>IsStatic occluder for bake shadow rays (never includes non-static / physics).</summary>
        private sealed class BakeShadowCaster
        {
            public StaticMeshComponent Component = null!;
            public Mesh Mesh = null!;
            public GraphNode Owner = null!;
        }

        /// <summary>
        /// Spatially split meshes that would need more than <see cref="PreferredAtlasesPerChunk"/>
        /// pages at the quality tpu. Each chunk keeps full density; bake memory stays bounded.
        /// </summary>
        private static int AutoChunkOversizedTargets(
            List<BakeMeshTarget> targets,
            List<BakeShadowCaster> casters,
            int resolution,
            float texelsPerUnit)
        {
            if (texelsPerUnit <= 0f || resolution <= 0 || targets.Count == 0)
                return 0;

            float maxArea = MaxSurfaceAreaForAtlasBudget(resolution, texelsPerUnit, PreferredAtlasesPerChunk);
            if (maxArea >= float.MaxValue * 0.5f)
                return 0;

            var next = new List<BakeMeshTarget>(targets.Count);
            int chunksCreated = 0;

            for (int ti = 0; ti < targets.Count; ti++)
            {
                var t = targets[ti];
                float area = EstimateMeshSurfaceAreaWorld(t.Mesh, t.Owner.WorldMatrix);
                int triCount = t.Mesh.Indices?.Length / 3 ?? 0;
                // Low-poly rooms/floors must stay whole — splitting a 12-tri deck into 3-tri
                // chunks leaves giant UV islands that dilate into soft realtime-looking shadows.
                if (area <= maxArea * 1.05f || t.Mesh.Indices == null || triCount < 64)
                {
                    next.Add(t);
                    continue;
                }

                var pieces = new List<Mesh> { t.Mesh };
                // Binary-split along longest world axis until every piece fits the page budget.
                for (int guard = 0; guard < 64 && pieces.Exists(m => EstimateMeshSurfaceAreaWorld(m, t.Owner.WorldMatrix) > maxArea * 1.05f); guard++)
                {
                    var grown = new List<Mesh>(pieces.Count + 1);
                    bool splitAny = false;
                    foreach (var piece in pieces)
                    {
                        float a = EstimateMeshSurfaceAreaWorld(piece, t.Owner.WorldMatrix);
                        int pieceTris = piece.Indices?.Length / 3 ?? 0;
                        if (a <= maxArea * 1.05f || pieceTris < 128
                            || !TrySplitMeshLongestAxis(piece, t.Owner.WorldMatrix, out Mesh left, out Mesh right))
                        {
                            grown.Add(piece);
                            continue;
                        }
                        // Reject splits that create near-degenerate lightmap pieces.
                        if ((left.Indices?.Length ?? 0) < 96 || (right.Indices?.Length ?? 0) < 96)
                        {
                            grown.Add(piece);
                            continue;
                        }
                        grown.Add(left);
                        grown.Add(right);
                        splitAny = true;
                    }
                    pieces = grown;
                    if (!splitAny) break;
                }

                if (pieces.Count <= 1)
                {
                    next.Add(t);
                    continue;
                }

                EngineDiagnostics.Log(
                    $"[NGLightMapper] Auto-chunk '{t.ProgressName}': area={area:F0} > budget={maxArea:F0} " +
                    $"(tpu={texelsPerUnit:F0}, <={PreferredAtlasesPerChunk} pages/chunk) -> {pieces.Count} spatial chunks");

                // First chunk keeps the original component; extras get new SMCs on the same node.
                for (int pi = 0; pi < pieces.Count; pi++)
                {
                    Mesh chunkMesh = pieces[pi];
                    MaterialPBR chunkMat = pi == 0 ? t.Material : CloneMaterialPbrForLightmap(t.Material);
                    StaticMeshComponent smc;
                    if (pi == 0)
                    {
                        smc = t.Component;
                        smc.Mesh = chunkMesh;
                        smc.Material = chunkMat;
                    }
                    else
                    {
                        smc = new StaticMeshComponent
                        {
                            Mesh = chunkMesh,
                            Material = chunkMat,
                            CastShadows = t.Component.CastShadows,
                            Queue = t.Component.Queue
                        };
                        t.Owner.AddComponent(smc);
                        chunksCreated++;
                    }

                    next.Add(new BakeMeshTarget
                    {
                        Component = smc,
                        Owner = t.Owner,
                        Mesh = chunkMesh,
                        Material = chunkMat,
                        ChunkLabel = $"{t.ProgressName}_LMchunk{pi}"
                    });
                }

                // Replace single caster entry for this component with per-chunk casters.
                for (int ci = casters.Count - 1; ci >= 0; ci--)
                {
                    if (!ReferenceEquals(casters[ci].Component, t.Component))
                        continue;
                    casters.RemoveAt(ci);
                    break;
                }
                for (int pi = 0; pi < pieces.Count; pi++)
                {
                    var chunkTarget = next[next.Count - pieces.Count + pi];
                    if (chunkTarget.Owner.CastShadows && chunkTarget.Component.CastShadows
                        && !chunkTarget.Mesh.ExcludeFromShadows)
                    {
                        casters.Add(new BakeShadowCaster
                        {
                            Component = chunkTarget.Component,
                            Mesh = chunkTarget.Mesh,
                            Owner = chunkTarget.Owner
                        });
                    }
                }
            }

            targets.Clear();
            targets.AddRange(next);
            return chunksCreated;
        }

        /// <summary>Partition mesh triangles by world centroid along the longest AABB axis.</summary>
        private static bool TrySplitMeshLongestAxis(Mesh mesh, Matrix4 world, out Mesh left, out Mesh right)
        {
            left = null!;
            right = null!;
            if (mesh.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 18)
                return false;

            var verts = mesh.Vertices;
            var inds = mesh.Indices;
            int triCount = inds.Length / 3;
            var centroids = new Vector3[triCount];
            Vector3 bmin = new(float.MaxValue), bmax = new(float.MinValue);
            for (int t = 0; t < triCount; t++)
            {
                Vector3 w0 = Vector3.TransformPosition(verts[inds[t * 3]].Position, world);
                Vector3 w1 = Vector3.TransformPosition(verts[inds[t * 3 + 1]].Position, world);
                Vector3 w2 = Vector3.TransformPosition(verts[inds[t * 3 + 2]].Position, world);
                Vector3 c = (w0 + w1 + w2) * (1f / 3f);
                centroids[t] = c;
                bmin = Vector3.ComponentMin(bmin, Vector3.ComponentMin(w0, Vector3.ComponentMin(w1, w2)));
                bmax = Vector3.ComponentMax(bmax, Vector3.ComponentMax(w0, Vector3.ComponentMax(w1, w2)));
            }

            Vector3 ext = bmax - bmin;
            int axis = 0;
            if (ext.Y >= ext.X && ext.Y >= ext.Z) axis = 1;
            else if (ext.Z >= ext.X && ext.Z >= ext.Y) axis = 2;
            float mid = 0.5f * (bmin[axis] + bmax[axis]);

            var leftTris = new List<int>(triCount / 2 + 8);
            var rightTris = new List<int>(triCount / 2 + 8);
            for (int t = 0; t < triCount; t++)
            {
                if (centroids[t][axis] < mid) leftTris.Add(t);
                else rightTris.Add(t);
            }
            if (leftTris.Count == 0 || rightTris.Count == 0)
                return false;

            left = BuildMeshFromTriangles(mesh, leftTris);
            right = BuildMeshFromTriangles(mesh, rightTris);
            return left.Indices.Length >= 3 && right.Indices.Length >= 3;
        }

        private static Mesh BuildMeshFromTriangles(Mesh src, List<int> triIndices)
        {
            var remap = new Dictionary<uint, uint>();
            var newVerts = new List<Vertex>(triIndices.Count * 3);
            var newInds = new List<uint>(triIndices.Count * 3);
            var srcV = src.Vertices;
            var srcI = src.Indices;
            foreach (int t in triIndices)
            {
                for (int k = 0; k < 3; k++)
                {
                    uint old = srcI[t * 3 + k];
                    if (!remap.TryGetValue(old, out uint neu))
                    {
                        neu = (uint)newVerts.Count;
                        remap[old] = neu;
                        newVerts.Add(srcV[old]);
                    }
                    newInds.Add(neu);
                }
            }
            return new Mesh(newVerts.ToArray(), newInds.ToArray())
            {
                ExcludeFromShadows = src.ExcludeFromShadows
            };
        }

        /// <summary>
        /// Deep-copy mesh geometry for a bake target so unwrap/lightmap UVs (BoneWeights.xy)
        /// never mutate a Mesh shared by NodeInstance / Array copies.
        /// </summary>
        private static Mesh CloneMeshForLightmap(Mesh src)
        {
            var verts = (Vertex[])src.Vertices.Clone();
            var inds = (uint[])src.Indices.Clone();
            return new Mesh(verts, inds)
            {
                ExcludeFromShadows = src.ExcludeFromShadows
            };
        }

        /// <summary>
        /// Per-target MaterialPBR so each instance can own its own LightmapMap without
        /// stomping siblings that still share the source material reference.
        /// </summary>
        private static MaterialPBR CloneMaterialPbrForLightmap(MaterialPBR src)
        {
            string baseName = string.IsNullOrWhiteSpace(src.Name) ? "MaterialPBR" : src.Name;
            return new MaterialPBR
            {
                Name = baseName + "_LM",
                AlbedoColor = src.AlbedoColor,
                Metallic = src.Metallic,
                Roughness = src.Roughness,
                AO = src.AO,
                EmissiveColor = src.EmissiveColor,
                UsePOM = src.UsePOM,
                UseSelfShadows = src.UseSelfShadows,
                Transparent = src.Transparent,
                Opacity = src.Opacity,
                AlbedoMap = src.AlbedoMap,
                ImportedAlbedoSourcePath = src.ImportedAlbedoSourcePath,
                NormalMap = src.NormalMap,
                MetallicMap = src.MetallicMap,
                RoughnessMap = src.RoughnessMap,
                AOMap = src.AOMap,
                EmissiveMap = src.EmissiveMap,
                HeightMap = src.HeightMap,
                LightmapMap = null,
                LightmapMaps = null,
                HeightScale = src.HeightScale,
                BoneMatrices = null,
                IsSkeletal = false,
                DisableCulling = src.DisableCulling
            };
        }

        /// <summary>
        /// NodeInstance / Array previews share Mesh+Material refs. Unwrap mutates BoneWeights
        /// in-place and LightmapMap is per-material - expand shared refs to unique copies
        /// before gather/unwrap so every bake target gets its own lightmap UVs + texture.
        /// </summary>
        private static int ExpandSharedMeshesForLightmap(List<BakeMeshTarget> targets)
        {
            if (targets.Count == 0) return 0;

            var meshUse = new Dictionary<Mesh, int>();
            var matUse = new Dictionary<MaterialPBR, int>();
            var bakeMeshSet = new HashSet<Mesh>();
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                meshUse[t.Mesh] = meshUse.TryGetValue(t.Mesh, out int mc) ? mc + 1 : 1;
                matUse[t.Material] = matUse.TryGetValue(t.Material, out int ac) ? ac + 1 : 1;
                bakeMeshSet.Add(t.Mesh);
            }

            // Meshes / materials also referenced by non-bake (dynamic) components must be
            // cloned — in-place unwrap would corrupt pick/render geometry, and assigning
            // LightmapMap to a shared material would pull dynamics onto the baked path.
            var sharedWithNonBake = new HashSet<Mesh>();
            var matSharedWithNonBake = new HashSet<MaterialPBR>();
            if (targets[0].Owner?.Graph is GameGraph graph)
            {
                void Scan(GraphNode node)
                {
                    if (!GraphNode.IsEffectivelyVisible(node)) return;
                    foreach (var comp in node.Components)
                    {
                        if (comp is StaticMeshComponent smc && !IsLightmapBakeNode(node))
                        {
                            if (smc.Mesh != null && bakeMeshSet.Contains(smc.Mesh))
                                sharedWithNonBake.Add(smc.Mesh);
                            if (smc.Material is MaterialPBR dynMat && matUse.ContainsKey(dynMat))
                                matSharedWithNonBake.Add(dynMat);
                        }
                    }
                    foreach (var child in node.Children)
                    {
                        if (child is GraphNode gn) Scan(gn);
                    }
                }
                foreach (var r in graph.Roots)
                {
                    if (r is GraphNode gn) Scan(gn);
                }
            }

            int expanded = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                Mesh origMesh = t.Mesh;
                MaterialPBR origMat = t.Material;
                bool sharedMesh = meshUse[origMesh] > 1 || sharedWithNonBake.Contains(origMesh);
                bool sharedMat = matUse[origMat] > 1 || matSharedWithNonBake.Contains(origMat);
                // Also force unique copies under NodeInstance even if counts look unique
                // (e.g. source temporarily hidden / not collected).
                bool underInstance = t.Owner is NodeInstance || OwnerIsUnderNodeInstance(t.Owner);

                if (sharedMesh || underInstance)
                {
                    var meshCopy = CloneMeshForLightmap(origMesh);
                    t.Component.Mesh = meshCopy;
                    t.Mesh = meshCopy;
                    expanded++;
                }

                if (sharedMat || sharedMesh || underInstance)
                {
                    var matCopy = CloneMaterialPbrForLightmap(origMat);
                    t.Component.Material = matCopy;
                    t.Material = matCopy;
                }
            }

            return expanded;
        }

        private static bool OwnerIsUnderNodeInstance(GraphNode? node)
        {
            for (GameObject? n = node; n != null; n = n.Parent)
            {
                if (n is NodeInstance) return true;
            }
            return false;
        }

        private static bool NodeHasWater(GraphNode node)
        {
            foreach (var comp in node.Components)
            {
                if (comp is WaterComponent)
                    return true;
                if (comp is StaticMeshComponent sm && sm.Material is MaterialWater)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Only <see cref="GraphNode.IsStatic"/> nodes receive/cast baked lightmaps.
        /// Terrain colliders are always static (IsStatic toggle is hidden in the editor).
        /// Non-static nodes stay fully dynamic (realtime lighting + shadows).
        /// </summary>
        private static bool IsLightmapBakeNode(GraphNode node) =>
            node.IsStatic || node.PhysicsType == PhysicsType.Terrain;

        /// <summary>Drop leftover LM textures on dynamic nodes so they never stay on the baked path.</summary>
        private static void ClearLightmapsOnNonStaticNodes(GameGraph graph)
        {
            void Traverse(GraphNode node)
            {
                if (!node.IsStatic)
                {
                    foreach (var comp in node.Components)
                    {
                        if (comp is StaticMeshComponent smc && smc.Material is MaterialPBR pbr)
                        {
                            pbr.LightmapMap = null;
                            pbr.LightmapMaps = null;
                        }
                    }
                }
                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn) Traverse(gn);
                }
            }
            foreach (var r in graph.Roots)
            {
                if (r is GraphNode gn) Traverse(gn);
            }
        }

        /// <summary>
        /// Job 1: collect targets, expand instances, parallel unwrap with multi-atlas,
        /// gather occlusion tris + BVH + lights for the bake job.
        /// </summary>
        private bool UnwrapSceneCore(BakeContext ctx)
        {
            var progressCallback = ctx.Report;
            progressCallback(0.05f, "Collecting scene rendering data...");

            var targets = new List<BakeMeshTarget>();
            var casters = new List<BakeShadowCaster>();
            var lights = new List<GameLight3D>();

            void Traverse(GraphNode node)
            {
                // Hidden hierarchy (node or any ancestor) - skip bake + occlusion.
                if (!GraphNode.IsEffectivelyVisible(node)) return;

                bool isWaterPlane = NodeHasWater(node);

                foreach (var comp in node.Components)
                {
                    // Water planes (WaterComponent / MaterialWater) - never unwrap, bake, or occlude.
                    if (isWaterPlane || comp is WaterComponent)
                        continue;

                    if (comp is GameLight3D gl && gl.IsEnabled && gl.IsActive
                        && (gl.Type == Light3DType.Point
                            || gl.Type == Light3DType.Spot
                            || gl.Type == Light3DType.Directional))
                    {
                        lights.Add(gl);
                        continue;
                    }

                    // Non-IsStatic stay realtime deferred; only IsStatic meshes bake.
                    if (!IsLightmapBakeNode(node))
                        continue;

                    if (comp is StaticMeshComponent smc
                        && smc.IsEnabled && smc.IsVisible
                        && smc.Mesh != null)
                    {
                        // Bake shadow casters: bakeable node + cast flags. Transparent/alpha cards
                        // (stop signs, decals) still occlude - only skip water / ExcludeFromShadows.
                        if (node.CastShadows && smc.CastShadows && !smc.Mesh.ExcludeFromShadows
                            && smc.Material is not MaterialWater)
                        {
                            casters.Add(new BakeShadowCaster
                            {
                                Component = smc,
                                Mesh = smc.Mesh,
                                Owner = node
                            });
                        }

                        if (smc.Material is MaterialPBR pbr
                            && !pbr.Transparent
                            && smc.Queue != RenderQueue.Transparent)
                        {
                            // Opaque visible bakeable meshes receive lightmaps.
                            targets.Add(new BakeMeshTarget
                            {
                                Component = smc,
                                Owner = node,
                                Mesh = smc.Mesh,
                                Material = pbr
                            });
                        }
                    }
                }
                foreach (var child in node.Children)
                {
                    if (child is GraphNode childNode) Traverse(childNode);
                }
            }

            foreach (var r in ctx.Graph.Roots)
            {
                if (r is GraphNode gn) Traverse(gn);
            }

            // Strip any prior LM from dynamic nodes so they cannot look baked.
            ClearLightmapsOnNonStaticNodes(ctx.Graph);

            if (targets.Count == 0)
            {
                ctx.LastError = "No meshes found to bake (need opaque StaticMesh on IsStatic nodes)";
                progressCallback(0.0f, "Error: " + ctx.LastError);
                EngineDiagnostics.Log("[NGLightMapper] " + ctx.LastError);
                return false;
            }

            progressCallback(0.1f, "Expanding shared instance meshes for lightmaps...");
            int expanded = ExpandSharedMeshesForLightmap(targets);
            if (expanded > 0)
                EngineDiagnostics.Log($"[NGLightMapper] Expanded {expanded} shared/instance mesh ref(s) ({targets.Count} targets).");

            // Expand may replace Component.Mesh - keep caster refs on the live mesh.
            for (int ci = 0; ci < casters.Count; ci++)
            {
                var c = casters[ci];
                if (c.Component?.Mesh != null)
                    c.Mesh = c.Component.Mesh;
            }

            if (!SingleAtlasPerMesh)
            {
                progressCallback(0.12f, "Auto-chunking oversized meshes for lightmap budget...");
                int chunked = AutoChunkOversizedTargets(targets, casters, ctx.Resolution, ctx.TexelsPerUnit);
                if (chunked > 0)
                    EngineDiagnostics.Log($"[NGLightMapper] Auto-chunk added {chunked} SMC(s); bake targets={targets.Count}");
            }

            // Serial unwrap: xatlas already uses an internal thread pool.
            progressCallback(0.15f, SingleAtlasPerMesh
                ? $"Unwrapping {targets.Count} meshes (single atlas)..."
                : $"Unwrapping {targets.Count} meshes (multi-atlas)...");
            int unwrapFail = 0;
            int multiAtlasMeshes = 0;
            var unwrapTotal = Stopwatch.StartNew();
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                float baseP = 0.15f + 0.55f * ((float)i / Math.Max(1, targets.Count));
                float span = 0.55f / Math.Max(1, targets.Count);
                void MeshProgress(float local, string msg)
                    => progressCallback(baseP + span * Math.Clamp(local, 0f, 1f), msg);

                if (!Unwrap(t.Mesh, t.Owner.WorldMatrix, ctx.Resolution, ctx.TexelsPerUnit,
                        t.ProgressName, MeshProgress, out int atlasCount))
                {
                    unwrapFail++;
                    EngineDiagnostics.Log($"[NGLightMapper] Failed to unwrap {t.ProgressName}");
                    t.AtlasCount = 0;
                    continue;
                }
                t.AtlasCount = SingleAtlasPerMesh ? 1 : Math.Max(1, atlasCount);
                if (!SingleAtlasPerMesh && t.AtlasCount > MaxLightmapAtlasesPerMesh)
                {
                    EngineDiagnostics.Log(
                        $"[NGLightMapper] {t.ProgressName}: {t.AtlasCount} pages > {MaxLightmapAtlasesPerMesh} — baking first {MaxLightmapAtlasesPerMesh} only.");
                    t.AtlasCount = MaxLightmapAtlasesPerMesh;
                }
                if (t.AtlasCount > 1)
                    multiAtlasMeshes++;
                progressCallback(baseP + span,
                    $"Unwrapped {t.ProgressName} ({t.AtlasCount} lightmap page{(t.AtlasCount > 1 ? "s" : "")})");
            }
            unwrapTotal.Stop();

            // Drop failed unwraps
            targets.RemoveAll(t => t.AtlasCount <= 0);
            if (targets.Count == 0)
            {
                ctx.LastError = "All mesh unwraps failed";
                progressCallback(0f, "Error: All mesh unwraps failed");
                return false;
            }
            EngineDiagnostics.Log(
                $"[NGLightMapper] Unwrap done in {unwrapTotal.Elapsed.TotalSeconds:F1}s: {targets.Count} ok, {unwrapFail} failed, {multiAtlasMeshes} multi-atlas, tpu={ctx.TexelsPerUnit:F1} (densityx{ctx.TexelDensity:F1})");

            // Occlusion BVH from IsStatic casters only - non-static never cast bake shadows.
            progressCallback(0.75f, $"Gathering bake shadow casters ({casters.Count})...");
            var perMeshTris = new List<float>[Math.Max(1, casters.Count)];
            if (casters.Count > 0)
            {
                EngineJobSystem.ParallelFor(casters.Count, i =>
                {
                    var local = new List<float>();
                    var m = casters[i].Mesh;
                    var modelMat = casters[i].Owner.WorldMatrix;
                    for (int t = 0; t < m.Indices.Length; t += 3)
                    {
                        Vector3 v0 = Vector3.TransformPosition(m.Vertices[m.Indices[t]].Position, modelMat);
                        Vector3 v1 = Vector3.TransformPosition(m.Vertices[m.Indices[t + 1]].Position, modelMat);
                        Vector3 v2 = Vector3.TransformPosition(m.Vertices[m.Indices[t + 2]].Position, modelMat);
                        local.Add(v0.X); local.Add(v0.Y); local.Add(v0.Z);
                        local.Add(v1.X); local.Add(v1.Y); local.Add(v1.Z);
                        local.Add(v2.X); local.Add(v2.Y); local.Add(v2.Z);
                    }
                    perMeshTris[i] = local;
                }, minCount: 1);
            }
            var sceneTriangles = new List<float>();
            for (int i = 0; i < casters.Count; i++)
            {
                if (perMeshTris[i] != null)
                    sceneTriangles.AddRange(perMeshTris[i]);
            }
            int numTriangles = sceneTriangles.Count / 9;
            EngineDiagnostics.Log($"[NGLightMapper] Bake shadow casters={casters.Count} (IsStatic only), tris={numTriangles}");
            for (int ci = 0; ci < casters.Count; ci++)
            {
                var c = casters[ci];
                int tris = c.Mesh?.Indices != null ? c.Mesh.Indices.Length / 3 : 0;
                bool transparent = c.Component?.Material is MaterialPBR mp && mp.Transparent;
                EngineDiagnostics.Log(
                    $"[NGLightMapper]   caster[{ci}] '{c.Owner?.Name}' tris={tris} castNode={c.Owner?.CastShadows} castSmc={c.Component?.CastShadows} transparent={transparent}");
            }

            progressCallback(0.85f, $"Building BVH ({numTriangles} tris)...");
            SceneBvh sceneBvh = BuildSceneBvh(sceneTriangles, numTriangles);

            var clLights = new List<LightData>();
            foreach (var l in lights)
            {
                Vector3 dir = l.Direction;
                float dirLenSq = dir.LengthSquared;
                if (dirLenSq > 1e-12f)
                    dir *= 1f / MathF.Sqrt(dirLenSq);
                else
                    dir = -Vector3.UnitY;

                float innerRad = l.InnerAngle * (MathF.PI / 180f);
                float outerRad = l.OuterAngle * (MathF.PI / 180f);
                float cosInner = MathF.Cos(innerRad);
                float cosOuter = MathF.Cos(outerRad);
                if (cosInner < cosOuter)
                    (cosInner, cosOuter) = (cosOuter, cosInner);

                LightData ld;
                ld.PositionAndRange = new Vector4(l.Owner?.WorldPosition ?? Vector3.Zero, Math.Max(l.Range, 0.01f));
                ld.ColorAndType = new Vector4(l.Color * l.Intensity, (float)(int)l.Type);
                ld.DirectionAndCosOuter = new Vector4(dir, cosOuter);
                ld.CosInnerSourceCast = new Vector4(
                    cosInner,
                    Math.Max(0f, l.SourceRadius),
                    l.CastShadows ? 1f : 0f,
                    0f);
                clLights.Add(ld);
                EngineDiagnostics.Log(
                    $"[NGLightMapper] Light '{l.Owner?.Name}': type={l.Type} intensity={l.Intensity} range={l.Range} " +
                    $"sourceRadius={l.SourceRadius} castShadows={l.CastShadows}");
            }

            ctx.Targets = targets;
            ctx.SceneTriangles = sceneTriangles;
            ctx.NumTriangles = numTriangles;
            ctx.SceneBvh = sceneBvh;
            ctx.Lights = clLights;
            progressCallback(1f, $"Unwrap done ({targets.Count} meshes, {multiAtlasMeshes} multi-atlas)");
            return true;
        }

        /// <summary>Job 2: GPU light bake per mesh / per atlas (DependsOnSuccess Unwrap).</summary>
        private bool BakeLightingCore(BakeContext ctx)
        {
            if (!_clInitialized)
            {
                ctx.LastError = "OpenCL not initialized";
                ctx.Report(0.0f, "Error: OpenCL not initialized");
                return false;
            }

            var targets = ctx.Targets;
            var sceneTriangles = ctx.SceneTriangles;
            int numTriangles = ctx.NumTriangles;
            var sceneBvh = ctx.SceneBvh;
            var clLights = ctx.Lights;
            int resolution = ctx.Resolution;
            bool useGI = ctx.UseGI;
            bool enableShadows = ctx.EnableShadows;
            bool useNormalMaps = ctx.UseNormalMaps;
            int shadowSamples = ctx.ShadowSamples;
            int giBounces = ctx.GiBounces;
            int giSamples = ctx.GiSamples;
            float giIntensity = ctx.GiIntensity;
            var progressCallback = ctx.Report;
            var graph = ctx.Graph;

            // All scene lights are uploaded once and accumulated into each lightmap atlas
            // (not one bake/texture per light). Multi-atlas meshes (large bridge) repeat per UV atlas.
            EngineDiagnostics.Log(
                $"[NGLightMapper] Bake: {clLights.Count} light(s) -> single combined lightmap per atlas; " +
                $"tris={numTriangles} bvhNodes={sceneBvh.Nodes.Length}");

            float progressStep = 0.9f / Math.Max(1, targets.Count);
            int meshesOk = 0;
            int meshesFailed = 0;
            var pendingAssign = new List<(Mesh Mesh, MaterialPBR Material, Tex2D?[] Maps)>();

            // Upload scene geometry/lights once — per-atlas path only swaps TexelData (was the OOM cause).
            SceneClCache? sceneCl = null;
            IsBakeActive = true;
            lock (_clGate)
            {
                sceneCl = CreateSceneClCache(clLights, sceneTriangles, numTriangles, sceneBvh);
                if (sceneCl == null)
                {
                    IsBakeActive = false;
                    ctx.LastError = "Failed to upload scene to OpenCL";
                    progressCallback(0f, "Error: " + ctx.LastError);
                    return false;
                }
            }

            try
            {
            for (int i = 0; i < targets.Count; i++)
            {
                if (VulkanEngine.DeviceLost)
                {
                    ctx.LastError = "GPU DeviceLost (driver reset / TDR). Restart editor and rebake.";
                    progressCallback(0f, "Error: " + ctx.LastError);
                    meshesFailed++;
                    break;
                }

                var mesh = targets[i].Mesh;
                var owner = targets[i].Owner;
                var material = targets[i].Material;
                string meshName = targets[i].ProgressName;
                int atlasCount = Math.Max(1, targets[i].AtlasCount);
                float meshBase = 0.05f + i * progressStep;

                var atlasTextures = new Tex2D?[atlasCount];
                bool meshOk = true;

                for (int a = 0; a < atlasCount; a++)
                {
                    if (VulkanEngine.DeviceLost)
                    {
                        meshOk = false;
                        meshesFailed++;
                        ctx.LastError = "GPU DeviceLost (driver reset / TDR). Restart editor and rebake.";
                        progressCallback(0f, "Error: " + ctx.LastError);
                        break;
                    }

                    progressCallback(meshBase + progressStep * (0.05f + 0.05f * a / atlasCount),
                        $"Rasterizing {meshName} UV atlas {a + 1}/{atlasCount} (mesh {i + 1}/{targets.Count}, {clLights.Count} lights)...");
                    var texels = new TexelData[resolution * resolution];
                    Rasterize(mesh, owner.WorldMatrix, resolution, texels, material, useNormalMaps, atlasFilter: a,
                        triProgress: p => progressCallback(
                            meshBase + progressStep * ((0.05f + 0.1f * ((a + p) / atlasCount))),
                            $"Rasterizing {meshName} UV atlas {a + 1}/{atlasCount}... {(int)(p * 100)}%"));

                    nint clNormalMap = 0;
                    int nmW = 1, nmH = 1;
                    int hasNormalMap = (useNormalMaps && material.NormalMap != null) ? 1 : 0;
                    byte[] normalBytes = hasNormalMap == 1
                        ? material.NormalMap!.GetPixelData()
                        : new byte[4] { 128, 128, 255, 255 };
                    if (hasNormalMap == 1)
                    {
                        nmW = material.NormalMap!.Width;
                        nmH = material.NormalMap.Height;
                    }

                    var directLight = new Vector3[resolution * resolution];
                    bool directOk = false;
                    bool giOk = false;
                    Vector3[]? indirectLight = null;
                    lock (_clGate)
                    {
                        int clErr = 0;
                        unsafe
                        {
                            fixed (byte* pNorm = normalBytes)
                            {
                                clNormalMap = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)normalBytes.Length, pNorm, &clErr);
                            }
                        }

                        int directShadowSamples = Math.Clamp(shadowSamples, 1, 64);
                        directOk = GpuBakeDirect(texels, sceneCl!, enableShadows,
                            directShadowSamples, clNormalMap, nmW, nmH, hasNormalMap, directLight,
                            p => progressCallback(meshBase + progressStep * (0.2f + 0.4f * ((a + p) / atlasCount)),
                                $"GPU bake {meshName} UV atlas {a + 1}/{atlasCount} . {clLights.Count} lights... {(int)(p * 100)}%"));

                        if (directOk && useGI && giBounces > 0)
                        {
                            indirectLight = new Vector3[resolution * resolution];
                            giOk = GpuBakeIndirect(texels, sceneCl!, enableShadows,
                                giSamples, giIntensity, clNormalMap, nmW, nmH, hasNormalMap, indirectLight,
                                p => progressCallback(meshBase + progressStep * (0.65f + 0.25f * ((a + p) / atlasCount)),
                                    $"GPU GI {meshName} UV atlas {a + 1}/{atlasCount}... {(int)(p * 100)}%"));
                        }

                        if (clNormalMap != 0)
                            _cl.ReleaseMemObject(clNormalMap);
                    }

                    if (!directOk)
                    {
                        EngineDiagnostics.Log($"[NGLightMapper] GPU bake direct failed for {meshName} atlas {a}");
                        meshesFailed++;
                        progressCallback(meshBase, $"Error: GPU bake failed on {meshName} (driver timeout/OOM?). Try Mid or split mesh.");
                        meshOk = false;
                        break;
                    }

                    if (giOk && indirectLight != null)
                    {
                        progressCallback(meshBase + progressStep * ((a + 0.92f) / atlasCount),
                            $"Combining GI {meshName} UV atlas {a + 1}/{atlasCount}...");
                        // Soft GI — fills corners/umbras like the known-good torus reference.
                        DenoiseLightmapSoft(indirectLight, resolution, texels);
                        Vector3[] gi = indirectLight;
                        EngineJobSystem.ParallelFor(directLight.Length, j => { directLight[j] += gi[j]; });
                    }

                    if (!HasUsefulLighting(directLight, texels))
                    {
                        bool anyValid = false;
                        for (int ti = 0; ti < texels.Length; ti++)
                        {
                            if (texels[ti].AlbedoUvValid.Z >= 0.5f) { anyValid = true; break; }
                        }
                        if (anyValid)
                        {
                            EngineDiagnostics.Log($"[NGLightMapper] Discarding empty bake for {meshName} atlas {a}");
                            meshesFailed++;
                            progressCallback(meshBase, $"Error: Empty lighting on {meshName} after GPU fault. Rebake at High or lower.");
                            meshOk = false;
                            break;
                        }
                    }
                    else
                    {
                        float finBase = meshBase + progressStep * ((a + 0.93f) / atlasCount);
                        const int dilateIters = 4;
                        progressCallback(finBase, $"Dilating {meshName} UV atlas {a + 1}/{atlasCount} ({dilateIters}x)...");
                        var dilateSw = Stopwatch.StartNew();
                        DilateLightmap(directLight, resolution, texels, iterations: dilateIters);
                        dilateSw.Stop();
                        // One edge-preserve pass: softens texel stairs into penumbra without mud.
                        progressCallback(finBase + progressStep * (0.03f / atlasCount),
                            $"Denoising {meshName} UV atlas {a + 1}/{atlasCount}...");
                        var denoiseSw = Stopwatch.StartNew();
                        DenoiseLightmap(directLight, resolution, texels);
                        denoiseSw.Stop();
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] Finalize '{meshName}' atlas {a}: dilate {dilateSw.Elapsed.TotalSeconds:F1}s, denoise {denoiseSw.Elapsed.TotalSeconds:F1}s");
                    }

                    progressCallback(meshBase + progressStep * ((a + 0.98f) / atlasCount),
                        $"Writing lightmap {meshName} UV atlas {a + 1}/{atlasCount}...");
                    atlasTextures[a] = CreateLightmapTexture(directLight, resolution);

                    // Drop per-atlas working sets before the next 320MB TexelData allocation.
                    texels = null!;
                    directLight = null!;
                    indirectLight = null;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
                }

                if (!meshOk)
                    break;

                pendingAssign.Add((mesh, material, atlasTextures));
                meshesOk++;
            }

            // Free OpenCL scene buffers before any Vulkan lightmap upload.
            lock (_clGate)
            {
                sceneCl?.Dispose();
                sceneCl = null;
            }

            if (pendingAssign.Count > 0 && !VulkanEngine.DeviceLost)
            {
                progressCallback(0.95f, $"Uploading {pendingAssign.Count} lightmap mesh(es) to GPU...");
                var uploadDone = new ManualResetEventSlim(false);
                bool uploadOk = true;
                var rt = VulkanRTManager.Current;
                if (rt != null)
                {
                    rt.EnqueueMainThreadAction(() =>
                    {
                        try
                        {
                            foreach (var (localMesh, localMaterial, maps) in pendingAssign)
                            {
                                var ordered = new Tex2D[maps.Length];
                                Tex2D? first = null;
                                for (int ai = 0; ai < maps.Length; ai++)
                                {
                                    if (maps[ai] == null) continue;
                                    maps[ai]!.EnsureGpuUpload();
                                    if (maps[ai]!.VulkanTexture == null && VulkanEngine.Context != null)
                                    {
                                        uploadOk = false;
                                        VulkanEngine.MarkDeviceLost($"lightmap upload mesh#{localMesh.MeshId} atlas {ai}");
                                        break;
                                    }
                                    ordered[ai] = maps[ai]!;
                                    first ??= maps[ai];
                                }
                                if (!uploadOk || first == null)
                                    continue;
                                for (int ai = 0; ai < ordered.Length; ai++)
                                    ordered[ai] ??= first;
                                localMaterial.LightmapMaps = ordered;
                                localMaterial.LightmapMap = first;
                                VulkanRTManager.Current?.InvalidateMesh(localMesh);
                                // Queue bindless imports now so the first post-bake Render's
                                // ProcessPendingTextureImports binds real maps (not Dummy2D).
                                var rtImport = VulkanRTManager.Current;
                                if (rtImport != null)
                                {
                                    for (int ai = 0; ai < ordered.Length; ai++)
                                    {
                                        if (ordered[ai] != null)
                                            rtImport.GetOrImportTexture(ordered[ai]);
                                    }
                                }
                            }

                            graph.IsDirty = true;
                            graph.StructureDirty = true;
                            graph.ScenePick.InvalidateStructure();
                            GameRenderer.ForceDirtyBakeFramesAll(3);
                        }
                        finally
                        {
                            uploadDone.Set();
                        }
                    });
                    if (!uploadDone.Wait(TimeSpan.FromMinutes(10)))
                    {
                        uploadOk = false;
                        EngineDiagnostics.Log("[NGLightMapper] Timed out waiting for main-thread lightmap upload");
                    }
                }
                else
                {
                    // No RT manager — keep CPU maps assigned without GPU upload.
                    foreach (var (localMesh, localMaterial, maps) in pendingAssign)
                    {
                        var ordered = new Tex2D[maps.Length];
                        Tex2D? first = null;
                        for (int ai = 0; ai < maps.Length; ai++)
                        {
                            if (maps[ai] == null) continue;
                            ordered[ai] = maps[ai]!;
                            first ??= maps[ai];
                        }
                        if (first == null) continue;
                        for (int ai = 0; ai < ordered.Length; ai++)
                            ordered[ai] ??= first;
                        localMaterial.LightmapMaps = ordered;
                        localMaterial.LightmapMap = first;
                    }
                }

                if (!uploadOk || VulkanEngine.DeviceLost)
                {
                    ctx.LastError = "GPU DeviceLost while uploading lightmaps. Restart editor and rebake.";
                    progressCallback(0f, "Error: " + ctx.LastError);
                    return false;
                }
            }
            else
            {
                VulkanRTManager.Current?.EnqueueMainThreadAction(() =>
                {
                    graph.IsDirty = true;
                    graph.StructureDirty = true;
                    GameRenderer.ForceDirtyBakeFramesAll(3);
                });
            }

            if (meshesOk == 0)
            {
                ctx.LastError = !string.IsNullOrEmpty(ctx.LastError)
                    ? ctx.LastError
                    : meshesFailed > 0
                        ? "Bake produced no valid lightmaps (GPU timeout/OOM). Use Mid or fewer samples."
                        : "Bake produced no lightmaps";
                progressCallback(0f, "Error: " + ctx.LastError);
                return false;
            }

            progressCallback(1.0f, meshesFailed > 0
                ? $"Done ({meshesOk} ok, {meshesFailed} failed)"
                : "Baking completed successfully!");
            return true;
            }
            finally
            {
                lock (_clGate)
                    sceneCl?.Dispose();
                IsBakeActive = false;
            }
        }

        private sealed class SceneClCache : IDisposable
        {
            public nint LightBuffer;
            public nint TriangleBuffer;
            public nint BvhBuffer;
            public nint TriIndexBuffer;
            public int NumLights;
            public int NumTriangles;
            public int NumNodes;
            private readonly CL _cl;
            private bool _disposed;

            public SceneClCache(CL cl) => _cl = cl;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (LightBuffer != 0) { _cl.ReleaseMemObject(LightBuffer); LightBuffer = 0; }
                if (TriangleBuffer != 0) { _cl.ReleaseMemObject(TriangleBuffer); TriangleBuffer = 0; }
                if (BvhBuffer != 0) { _cl.ReleaseMemObject(BvhBuffer); BvhBuffer = 0; }
                if (TriIndexBuffer != 0) { _cl.ReleaseMemObject(TriIndexBuffer); TriIndexBuffer = 0; }
            }
        }

        private unsafe SceneClCache? CreateSceneClCache(
            List<LightData> lights, List<float> triangles, int numTriangles, SceneBvh bvh)
        {
            var cache = new SceneClCache(_cl);
            int err;
            cache.NumLights = lights.Count;
            cache.NumTriangles = numTriangles;
            cache.NumNodes = Math.Max(1, bvh.Nodes.Length);

            if (lights.Count > 0)
            {
                var lightsArr = lights.ToArray();
                fixed (LightData* pLight = lightsArr)
                    cache.LightBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                        (nuint)(lights.Count * sizeof(LightData)), pLight, &err);
                if (!ClOk(err, "CreateBuffer lights") || cache.LightBuffer == 0)
                {
                    cache.Dispose();
                    return null;
                }
            }
            else
            {
                LightData dummy = default;
                cache.LightBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                    (nuint)sizeof(LightData), &dummy, &err);
            }

            if (triangles.Count > 0)
            {
                var triArr = triangles.ToArray();
                fixed (float* pTri = triArr)
                    cache.TriangleBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                        (nuint)(triangles.Count * sizeof(float)), pTri, &err);
                if (!ClOk(err, "CreateBuffer triangles") || cache.TriangleBuffer == 0)
                {
                    cache.Dispose();
                    return null;
                }
            }
            else
            {
                float dummyTri = 0f;
                cache.TriangleBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                    (nuint)sizeof(float), &dummyTri, &err);
            }

            BvhNodeGpu[] nodesArr = bvh.Nodes.Length > 0 ? bvh.Nodes : new[] { new BvhNodeGpu() };
            fixed (BvhNodeGpu* pNodes = nodesArr)
                cache.BvhBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                    (nuint)(nodesArr.Length * sizeof(BvhNodeGpu)), pNodes, &err);
            if (!ClOk(err, "CreateBuffer BVH") || cache.BvhBuffer == 0)
            {
                cache.Dispose();
                return null;
            }

            if (bvh.TriIndices.Length > 0)
            {
                fixed (int* pIdx = bvh.TriIndices)
                    cache.TriIndexBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                        (nuint)(bvh.TriIndices.Length * sizeof(int)), pIdx, &err);
                if (!ClOk(err, "CreateBuffer triIndices") || cache.TriIndexBuffer == 0)
                {
                    cache.Dispose();
                    return null;
                }
            }
            else
            {
                int dummy = 0;
                cache.TriIndexBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                    (nuint)sizeof(int), &dummy, &err);
            }

            EngineDiagnostics.Log(
                $"[NGLightMapper] Scene OpenCL cache ready: lights={cache.NumLights} tris={cache.NumTriangles} bvhNodes={cache.NumNodes}");
            return cache;
        }

        /// <summary>True if any valid texel has meaningful radiance (guards post-TDR zero buffers).</summary>
        private static bool HasUsefulLighting(Vector3[] lighting, TexelData[] texels)
        {
            float maxL = 0f;
            int valid = 0;
            int n = Math.Min(lighting.Length, texels.Length);
            for (int i = 0; i < n; i++)
            {
                if (texels[i].AlbedoUvValid.Z < 0.5f) continue;
                valid++;
                Vector3 c = lighting[i];
                maxL = Math.Max(maxL, Math.Max(c.X, Math.Max(c.Y, c.Z)));
                if (maxL > 1e-4f && valid > 16)
                    return true;
            }
            return valid > 0 && maxL > 1e-4f;
        }

        private unsafe void Rasterize(
            Mesh mesh,
            Matrix4 worldMatrix,
            int resolution,
            TexelData[] texels,
            MaterialPBR material,
            bool useNormalMaps,
            int atlasFilter = 0,
            Action<float>? triProgress = null)
        {
            var normalMatrix = Matrix3.Transpose(Matrix3.Invert(new Matrix3(worldMatrix)));
            // Cover chart borders so dilation has neighbors (soft reference bake).
            const float conservativePixels = 0.85f;
            int indexCount = mesh.Indices.Length;
            int reportEvery = Math.Max(3, (indexCount / 3) / 20 * 3); // ~20 updates
            if (reportEvery % 3 != 0) reportEvery += 3 - (reportEvery % 3);

            for (int t = 0; t < indexCount; t += 3)
            {
                if (triProgress != null && reportEvery > 0 && (t == 0 || t % reportEvery == 0))
                    triProgress(t / (float)Math.Max(1, indexCount));
                var v0 = mesh.Vertices[mesh.Indices[t]];
                var v1 = mesh.Vertices[mesh.Indices[t + 1]];
                var v2 = mesh.Vertices[mesh.Indices[t + 2]];

                // BoneWeights.z = atlas index from unwrap — skip mixed-page tris (would bake garbage UVs).
                int atlas0 = (int)(v0.BoneWeights.Z + 0.5f);
                int atlas1 = (int)(v1.BoneWeights.Z + 0.5f);
                int atlas2 = (int)(v2.BoneWeights.Z + 0.5f);
                if (atlas0 != atlasFilter || atlas1 != atlasFilter || atlas2 != atlasFilter) continue;

                Vector2 uv0 = new Vector2(v0.BoneWeights.X, v0.BoneWeights.Y);
                Vector2 uv1 = new Vector2(v1.BoneWeights.X, v1.BoneWeights.Y);
                Vector2 uv2 = new Vector2(v2.BoneWeights.X, v2.BoneWeights.Y);

                Vector2 p0 = uv0 * resolution;
                Vector2 p1 = uv1 * resolution;
                Vector2 p2 = uv2 * resolution;

                int minX = Math.Max(0, (int)Math.Floor(Math.Min(p0.X, Math.Min(p1.X, p2.X)) - conservativePixels));
                int maxX = Math.Min(resolution - 1, (int)Math.Ceiling(Math.Max(p0.X, Math.Max(p1.X, p2.X)) + conservativePixels));
                int minY = Math.Max(0, (int)Math.Floor(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)) - conservativePixels));
                int maxY = Math.Min(resolution - 1, (int)Math.Ceiling(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)) + conservativePixels));

                float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
                if (Math.Abs(area) < 0.0001f) continue;
                // Negative barycentric slack ~ conservativePixels of coverage past edges.
                float edgeEps = conservativePixels / Math.Abs(area);

                for (int y = minY; y <= maxY; y++)
                {
                    for (int x = minX; x <= maxX; x++)
                    {
                        Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                        float w0 = ((p1.X - p.X) * (p2.Y - p.Y) - (p2.X - p.X) * (p1.Y - p.Y)) / area;
                        float w1 = ((p2.X - p.X) * (p0.Y - p.Y) - (p0.X - p.X) * (p2.Y - p.Y)) / area;
                        float w2 = 1.0f - w0 - w1;

                        if (w0 >= -edgeEps && w1 >= -edgeEps && w2 >= -edgeEps)
                        {
                            // Clamp barycentrics so extrapolated edge samples stay on the triangle surface.
                            float sumW = w0 + w1 + w2;
                            if (sumW < 1e-6f) continue;
                            w0 = Math.Max(0f, w0) / sumW;
                            w1 = Math.Max(0f, w1) / sumW;
                            w2 = Math.Max(0f, w2) / sumW;
                            // Renormalize after clamp
                            sumW = w0 + w1 + w2;
                            if (sumW < 1e-6f) continue;
                            w0 /= sumW; w1 /= sumW; w2 /= sumW;

                            int idx = y * resolution + x;
                            Vector3 localPos = w0 * v0.Position + w1 * v1.Position + w2 * v2.Position;
                            Vector3 worldPos = Vector3.TransformPosition(localPos, worldMatrix);

                            // Unpack normals for interpolation
                            Vector3 n0 = UnpackNormalVector(v0.PackedNormal);
                            Vector3 n1 = UnpackNormalVector(v1.PackedNormal);
                            Vector3 n2 = UnpackNormalVector(v2.PackedNormal);
                            Vector3 localNormal = (w0 * n0 + w1 * n1 + w2 * n2).Normalized();
                            Vector3 worldNormal = (localNormal * normalMatrix).Normalized();

                            // Unpack tangents and build TBN for normal mapping
                            Vector3 t0 = UnpackNormalVector(v0.PackedTangent);
                            Vector3 t1 = UnpackNormalVector(v1.PackedTangent);
                            Vector3 t2 = UnpackNormalVector(v2.PackedTangent);
                            Vector3 localTangent = (w0 * t0 + w1 * t1 + w2 * t2).Normalized();
                            localTangent = (localTangent - Vector3.Dot(localTangent, localNormal) * localNormal).Normalized();
                            Vector3 localBitangent = Vector3.Cross(localNormal, localTangent).Normalized();

                            Vector3 worldTangent = Vector3.TransformNormal(localTangent, worldMatrix).Normalized();
                            Vector3 worldBitangent = Vector3.TransformNormal(localBitangent, worldMatrix).Normalized();

                            Vector2 albedoUv = w0 * v0.UV + w1 * v1.UV + w2 * v2.UV;

                            texels[idx].WorldPos = new Vector4(worldPos, 0.0f);
                            texels[idx].Normal = new Vector4(worldNormal, 0.0f);
                            texels[idx].Tangent = new Vector4(worldTangent, 0.0f);
                            texels[idx].Bitangent = new Vector4(worldBitangent, 0.0f);
                            texels[idx].AlbedoUvValid = new Vector4(albedoUv.X, albedoUv.Y, 1f, 0f);
                        }
                    }
                }
            }
            triProgress?.Invoke(1f);
        }

        private Vector3 UnpackNormalVector(uint pn)
        {
            return new Vector3(
                (float)(pn & 1023u) / 1023.0f * 2.0f - 1.0f,
                (float)((pn >> 10) & 1023u) / 1023.0f * 2.0f - 1.0f,
                (float)((pn >> 20) & 1023u) / 1023.0f * 2.0f - 1.0f
            );
        }

        private unsafe bool GpuBakeDirect(
            TexelData[] texels, SceneClCache scene,
            bool enableShadows, int shadowSamples, nint clNormalMap, int nmW, int nmH, int hasNormalMap,
            Vector3[] output, Action<float>? tileProgress)
        {
            int err;
            int numTexels = texels.Length;
            int numLights = scene.NumLights;
            int numTriangles = scene.NumTriangles;
            int numNodes = scene.NumNodes;
            int samples = Math.Clamp(shadowSamples, 1, 64);

            nint texelBuffer = 0;
            nint outputBuffer = 0;
            nint lightBuffer = scene.LightBuffer;
            nint triangleBuffer = scene.TriangleBuffer;
            nint bvhBuffer = scene.BvhBuffer;
            nint triIndexBuffer = scene.TriIndexBuffer;

            long texelBytes = (long)numTexels * sizeof(TexelData);
            EngineDiagnostics.Log(
                $"[NGLightMapper] Direct bake: {numTexels} texels ({texelBytes / (1024.0 * 1024.0):F1} MB TexelData), " +
                $"{numTriangles} tris, {samples} samples, BVH nodes={numNodes} (scene cache reused)");

            fixed (TexelData* pTex = texels)
                texelBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)texelBytes, pTex, &err);
            if (!ClOk(err, "CreateBuffer texels") || texelBuffer == 0)
                return false;

            outputBuffer = _cl.CreateBuffer(_context, MemFlags.WriteOnly, (nuint)(numTexels * 3 * sizeof(float)), (void*)null, &err);
            if (!ClOk(err, "CreateBuffer output") || outputBuffer == 0)
            {
                if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                return false;
            }

            float[] rawOut = new float[numTexels * 3];
            int maxTile = MaxOpenClTexelTile(numTriangles, gi: false);
            int tileSize = ChooseOpenClTexelTile(numTriangles, enableShadows ? samples : 1, useBvh: true, gi: false);
            int sh = enableShadows ? 1 : 0;
            int offset = 0;
            int tileIndex = 0;
            var tileTotalSw = Stopwatch.StartNew();
            EngineDiagnostics.Log(
                $"[NGLightMapper] Direct: tiles start={tileSize} max={maxTile} texels={numTexels} tris={numTriangles}");
            while (offset < numTexels)
            {
                if (VulkanEngine.DeviceLost)
                {
                    EngineDiagnostics.Log("[NGLightMapper] Abort Direct: GPU DeviceLost");
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }

                int count = Math.Min(tileSize, numTexels - offset);
                int argIdx = 0;
                int off = offset;
                var sw = Stopwatch.StartNew();
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &texelBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &lightBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &numLights);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &triangleBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &bvhBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &triIndexBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &numTriangles);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &numNodes);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &sh);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &samples);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &clNormalMap);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &nmW);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &nmH);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &hasNormalMap);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &outputBuffer);
                _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &off);

                nuint globalWorkSize = (nuint)count;
                err = _cl.EnqueueNdrangeKernel(_queue, _kernelDirect, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);
                if (!ClOk(err, $"EnqueueNdrange direct tile {tileIndex}"))
                {
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }
                err = _cl.Finish(_queue);
                sw.Stop();
                if (!ClOk(err, $"Finish direct tile {tileIndex}"))
                {
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }

                double ms = sw.Elapsed.TotalMilliseconds;
                if (ms > OpenClMaxTileMs && tileSize > OpenClTexelTileMin)
                {
                    int next = Math.Max(OpenClTexelTileMin, tileSize / 2);
                    if (next != tileSize)
                    {
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] Direct: tile {tileSize} took {ms:F0}ms — shrink to {next} (TDR guard)");
                        tileSize = next;
                    }
                }
                else if (ms < OpenClYieldTileMs * 0.5 && tileSize < maxTile && count >= tileSize)
                {
                    tileSize = Math.Min(maxTile, tileSize * 2);
                }

                offset += count;
                tileIndex++;
                tileProgress?.Invoke(offset / (float)numTexels);
                YieldAfterOpenClTile(ms);
            }
            EngineDiagnostics.Log(
                $"[NGLightMapper] Direct: {tileIndex} tiles in {tileTotalSw.Elapsed.TotalSeconds:F1}s (finalTile={tileSize})");

            fixed (float* pRaw = rawOut)
                err = _cl.EnqueueReadBuffer(_queue, outputBuffer, true, 0, (nuint)(rawOut.Length * sizeof(float)), pRaw, 0, (nint*)null, (nint*)null);
            if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
            if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
            if (!ClOk(err, "ReadBuffer direct"))
                return false;

            EngineJobSystem.ParallelFor(numTexels, i =>
            {
                output[i] = new Vector3(rawOut[i * 3], rawOut[i * 3 + 1], rawOut[i * 3 + 2]);
            });
            return true;
        }

        private unsafe bool GpuBakeIndirect(
            TexelData[] texels, SceneClCache scene,
            bool enableShadows, int samples, float intensity, nint clNormalMap, int nmW, int nmH, int hasNormalMap,
            Vector3[] output, Action<float>? tileProgress)
        {
            int err;
            int numTexels = texels.Length;
            int numLights = scene.NumLights;
            int numTriangles = scene.NumTriangles;
            int numNodes = scene.NumNodes;

            nint texelBuffer = 0;
            nint outputBuffer = 0;
            nint lightBuffer = scene.LightBuffer;
            nint triangleBuffer = scene.TriangleBuffer;
            nint bvhBuffer = scene.BvhBuffer;
            nint triIndexBuffer = scene.TriIndexBuffer;

            fixed (TexelData* pTex = texels)
                texelBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr,
                    (nuint)((long)numTexels * sizeof(TexelData)), pTex, &err);
            if (!ClOk(err, "CreateBuffer GI texels") || texelBuffer == 0)
                return false;

            outputBuffer = _cl.CreateBuffer(_context, MemFlags.WriteOnly, (nuint)(numTexels * 3 * sizeof(float)), (void*)null, &err);
            if (!ClOk(err, "CreateBuffer GI output") || outputBuffer == 0)
            {
                if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                return false;
            }

            float[] rawOut = new float[numTexels * 3];
            int seed = new Random().Next();
            int giCostSamples = Math.Max(8, samples) * Math.Max(1, numLights) * (enableShadows ? 2 : 1);
            int maxTile = MaxOpenClTexelTile(numTriangles, gi: true);
            int tileSize = Math.Clamp(
                ChooseOpenClTexelTile(numTriangles, giCostSamples, useBvh: true, gi: true),
                OpenClTexelTileMin, maxTile);
            int sh = enableShadows ? 1 : 0;
            int offset = 0;
            int tileIndex = 0;
            var giSw = Stopwatch.StartNew();
            EngineDiagnostics.Log(
                $"[NGLightMapper] GI: tiles start={tileSize} max={maxTile} samples={samples} lights={numLights} tris={numTriangles}");
            while (offset < numTexels)
            {
                if (VulkanEngine.DeviceLost)
                {
                    EngineDiagnostics.Log("[NGLightMapper] Abort GI: GPU DeviceLost");
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }

                int count = Math.Min(tileSize, numTexels - offset);
                int argIdx = 0;
                int off = offset;
                var sw = Stopwatch.StartNew();
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &texelBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &lightBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &numLights);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &triangleBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &bvhBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &triIndexBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &numTriangles);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &numNodes);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &sh);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &samples);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &seed);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(float), &intensity);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &clNormalMap);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &nmW);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &nmH);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &hasNormalMap);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &outputBuffer);
                _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &off);

                nuint globalWorkSize = (nuint)count;
                err = _cl.EnqueueNdrangeKernel(_queue, _kernelIndirect, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);
                if (!ClOk(err, $"EnqueueNdrange GI tile {tileIndex}"))
                {
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }
                err = _cl.Finish(_queue);
                sw.Stop();
                if (!ClOk(err, $"Finish GI tile {tileIndex}"))
                {
                    if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
                    if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
                    return false;
                }

                double ms = sw.Elapsed.TotalMilliseconds;
                if (ms > OpenClMaxTileMs && tileSize > OpenClTexelTileMin)
                {
                    int next = Math.Max(OpenClTexelTileMin, tileSize / 2);
                    if (next != tileSize)
                    {
                        EngineDiagnostics.Log(
                            $"[NGLightMapper] GI: tile {tileSize} took {ms:F0}ms — shrink to {next} (TDR guard)");
                        tileSize = next;
                    }
                }
                else if (ms < OpenClYieldTileMs * 0.5 && tileSize < maxTile && count >= tileSize)
                {
                    tileSize = Math.Min(maxTile, tileSize * 2);
                }

                offset += count;
                tileIndex++;
                tileProgress?.Invoke(offset / (float)numTexels);
                YieldAfterOpenClTile(ms);
            }
            giSw.Stop();
            EngineDiagnostics.Log(
                $"[NGLightMapper] GI: {tileIndex} tiles in {giSw.Elapsed.TotalSeconds:F1}s (finalTile={tileSize}) - reading back.");
            tileProgress?.Invoke(1f);

            fixed (float* pRaw = rawOut)
                err = _cl.EnqueueReadBuffer(_queue, outputBuffer, true, 0, (nuint)(rawOut.Length * sizeof(float)), pRaw, 0, (nint*)null, (nint*)null);
            if (texelBuffer != 0) _cl.ReleaseMemObject(texelBuffer);
            if (outputBuffer != 0) _cl.ReleaseMemObject(outputBuffer);
            if (!ClOk(err, "ReadBuffer GI"))
                return false;

            EngineJobSystem.ParallelFor(numTexels, i =>
            {
                output[i] = new Vector3(rawOut[i * 3], rawOut[i * 3 + 1], rawOut[i * 3 + 2]);
            });
            return true;
        }

        /// <summary>
        /// 3x3 average over valid texels that share a similar normal - removes GI speckles
        /// without smearing hard shadow edges across chart boundaries.
        /// </summary>
        private static void DenoiseLightmap(Vector3[] lighting, int resolution, TexelData[] texels)
            => DenoiseLightmapInternal(lighting, resolution, texels, edgePreserve: true);

        /// <summary>
        /// Softer filter for raw GI (high variance). Allows blending across larger luminance
        /// jumps so umbra speckles flatten into smooth fill before combining with direct.
        /// </summary>
        private static void DenoiseLightmapSoft(Vector3[] lighting, int resolution, TexelData[] texels)
            => DenoiseLightmapInternal(lighting, resolution, texels, edgePreserve: false);

        private static void DenoiseLightmapInternal(Vector3[] lighting, int resolution, TexelData[] texels, bool edgePreserve)
        {
            var src = (Vector3[])lighting.Clone();
            EngineJobSystem.ParallelFor(resolution * resolution, i =>
            {
                if (texels[i].AlbedoUvValid.Z < 0.5f)
                    return;

                int x = i % resolution;
                int y = i / resolution;
                Vector3 n0 = texels[i].Normal.Xyz;
                if (n0.LengthSquared > 1e-8f) n0.Normalize();
                float lum0 = src[i].X * 0.2126f + src[i].Y * 0.7152f + src[i].Z * 0.0722f;
                Vector3 sum = Vector3.Zero;
                float wSum = 0f;
                int radius = edgePreserve ? 1 : 2;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int ny = y + dy;
                    if ((uint)ny >= (uint)resolution) continue;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int nx = x + dx;
                        if ((uint)nx >= (uint)resolution) continue;
                        int j = ny * resolution + nx;
                        if (texels[j].AlbedoUvValid.Z < 0.5f) continue;
                        Vector3 n1 = texels[j].Normal.Xyz;
                        if (n1.LengthSquared > 1e-8f) n1.Normalize();
                        if (Vector3.Dot(n0, n1) < (edgePreserve ? 0.85f : 0.7f)) continue;
                        float lum1 = src[j].X * 0.2126f + src[j].Y * 0.7152f + src[j].Z * 0.0722f;
                        float dLum = MathF.Abs(lum1 - lum0);
                        float lumCap = edgePreserve
                            ? MathF.Max(0.04f, lum0 * 0.35f)
                            : MathF.Max(0.35f, lum0 * 2.5f + 0.08f);
                        if (dLum > lumCap) continue;
                        float w = (dx == 0 && dy == 0) ? 2f : 1f;
                        sum += src[j] * w;
                        wSum += w;
                    }
                }
                if (wSum > 0f)
                    lighting[i] = sum / wSum;
            });
        }

        /// <summary>
        /// Expand baked radiance into empty chart padding. Without this, bilinear UV samples
        /// at seams pull in black gutters -> black strips on torus rings / cube hard edges.
        /// </summary>
        private static void DilateLightmap(Vector3[] lighting, int resolution, TexelData[] texels, int iterations)
        {
            if (iterations < 1) return;
            var filled = new bool[lighting.Length];
            for (int i = 0; i < lighting.Length; i++)
                filled[i] = texels[i].AlbedoUvValid.Z >= 0.5f;

            var nextLit = new Vector3[lighting.Length];
            var nextFilled = new bool[lighting.Length];

            for (int iter = 0; iter < iterations; iter++)
            {
                Array.Copy(lighting, nextLit, lighting.Length);
                Array.Copy(filled, nextFilled, filled.Length);

                EngineJobSystem.ParallelFor(resolution * resolution, i =>
                {
                    if (filled[i]) return;
                    int x = i % resolution;
                    int y = i / resolution;
                    Vector3 sum = Vector3.Zero;
                    int count = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if ((uint)ny >= (uint)resolution) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx;
                            if ((uint)nx >= (uint)resolution) continue;
                            int j = ny * resolution + nx;
                            if (!filled[j]) continue;
                            sum += lighting[j];
                            count++;
                        }
                    }
                    if (count > 0)
                    {
                        nextLit[i] = sum / count;
                        nextFilled[i] = true;
                    }
                });

                Array.Copy(nextLit, lighting, lighting.Length);
                Array.Copy(nextFilled, filled, filled.Length);
            }
        }

        private Tex2D? CreateLightmapTexture(Vector3[] baked, int resolution)
        {
            byte[] rgba = new byte[resolution * resolution * 4];
            EngineJobSystem.ParallelFor(baked.Length, i =>
            {
                Vector3 color = Vector3.Clamp(baked[i] * 8.0f, Vector3.Zero, Vector3.One);
                rgba[i * 4 + 0] = (byte)(color.X * 255.0f);
                rgba[i * 4 + 1] = (byte)(color.Y * 255.0f);
                rgba[i * 4 + 2] = (byte)(color.Z * 255.0f);
                rgba[i * 4 + 3] = 255;
            });

            try
            {
                // CPU-only here — worker-thread QueueSubmit during OpenCL/present → DeviceLost.
                return Tex2D.CreateDeferredCpu(resolution, resolution, rgba, clampUVs: true);
            }
            catch (Exception ex)
            {
                EngineDiagnostics.Log($"[NGLightMapper] Failed to create lightmap texture in memory: {ex.Message}");
                return null;
            }
        }

        private string GetKernelSource()
        {
            return @"
#define EPSILON 1e-7f
// Tiny bias so thin props still occlude; graze term only in computeDirectLighting.
// BVH traversal unchanged — lighting/shadow sampling only.
#define SHADOW_BIAS 0.0015f
#define SHADOW_BIAS_GRAZE 0.006f
#define SHADOW_RAY_MIN_T 1e-5f
#define MAX_DISTANCE 10000.0f
#define PI 3.14159265359f

typedef struct {
    float4 worldPos;
    float4 normal;
    float4 tangent;
    float4 bitangent;
    float4 albedoUvValid; // xy albedo UV, z valid, w pad - float4-only stride
} Texel;

typedef struct {
    float4 positionAndRange;     // xyz pos, w range
    float4 colorAndType;         // rgb radiance, w type (0 Point, 1 Directional, 2 Spot)
    float4 directionAndCosOuter; // xyz unit dir (Owner.Forward), w cos(outer)
    float4 cosInnerSourceCast;   // x cos(inner), y SourceRadius, z CastShadows, w pad
} Light;

// Tight 48-byte node: float4 + float4 + int4 (matches host BvhNodeGpu Pack=16).
typedef struct {
    float4 bmin;
    float4 bmax;
    int4 meta; // x=leftFirst, y=triCount, zw pad
} BvhNode;

uint wang_hash(uint seed) {
    seed = (seed ^ 61) ^ (seed >> 16);
    seed *= 9;
    seed = seed ^ (seed >> 4);
    seed *= 0x27d4eb2d;
    seed = seed ^ (seed >> 15);
    return seed;
}

float randomFloat(uint* seed) {
    *seed = wang_hash(*seed);
    return (float)(*seed) / (float)(0xFFFFFFFF);
}

float3 sampleHemisphere(float3 normal, uint* seed) {
    float r1 = randomFloat(seed);
    float r2 = randomFloat(seed);
    float theta = 2.0f * PI * r1;
    float phi = acos(sqrt(r2));
    float x = sin(phi) * cos(theta);
    float y = sin(phi) * sin(theta);
    float z = cos(phi);
    float3 up = fabs(normal.z) < 0.999f ? (float3)(0.0f, 0.0f, 1.0f) : (float3)(1.0f, 0.0f, 0.0f);
    float3 tangent = normalize(cross(up, normal));
    float3 bitangent = cross(normal, tangent);
    return tangent * x + bitangent * y + normal * z;
}

float rayTriangleIntersect(float3 rayOrigin, float3 rayDir, float3 v0, float3 v1, float3 v2) {
    float3 edge1 = v1 - v0;
    float3 edge2 = v2 - v0;
    float3 h = cross(rayDir, edge2);
    float a = dot(edge1, h);
    // Parallel only - do NOT cull backfaces (thin stop-sign / single-sided cards).
    if (fabs(a) < EPSILON) return -1.0f;
    float f = 1.0f / a;
    float3 s = rayOrigin - v0;
    float u = f * dot(s, h);
    // Slight barycentric slack so thin silhouettes don't speck-miss.
    const float baryEps = 1e-4f;
    if (u < -baryEps || u > 1.0f + baryEps) return -1.0f;
    float3 q = cross(s, edge1);
    float v = f * dot(rayDir, q);
    if (v < -baryEps || u + v > 1.0f + baryEps) return -1.0f;
    float t = f * dot(edge2, q);
    if (t > SHADOW_RAY_MIN_T) return t;
    return -1.0f;
}

float3 safeInvDir(float3 d) {
    return (float3)(
        1.0f / (fabs(d.x) > 1e-8f ? d.x : (d.x >= 0.0f ? 1e-8f : -1e-8f)),
        1.0f / (fabs(d.y) > 1e-8f ? d.y : (d.y >= 0.0f ? 1e-8f : -1e-8f)),
        1.0f / (fabs(d.z) > 1e-8f ? d.z : (d.z >= 0.0f ? 1e-8f : -1e-8f))
    );
}

// Returns 1 if hit with tNear < tMax; writes tNear (may be negative if origin inside).
int intersectAABBNear(float3 origin, float3 invDir, float3 bmin, float3 bmax, float tMax, float* outNear) {
    float3 t0 = (bmin - origin) * invDir;
    float3 t1 = (bmax - origin) * invDir;
    float3 tmin3 = fmin(t0, t1);
    float3 tmax3 = fmax(t0, t1);
    float tNear = fmax(fmax(tmin3.x, tmin3.y), tmin3.z);
    float tFar = fmin(fmin(tmax3.x, tmax3.y), tmax3.z);
    *outNear = tNear;
    return (tFar >= fmax(tNear, 0.0f) && tNear < tMax) ? 1 : 0;
}

void pushOrderedChildren(int* stack, int* sp, int leftFirst, float tNearL, float tNearR) {
    // LIFO: push farther first so nearer is processed next (early hit / tighter closestT).
    int right = leftFirst + 1;
    if (tNearL < tNearR) {
        stack[(*sp)++] = right;
        stack[(*sp)++] = leftFirst;
    } else {
        stack[(*sp)++] = leftFirst;
        stack[(*sp)++] = right;
    }
}

float traceShadowRay(float3 origin, float3 rayDir, float maxDist, __global float* triangles, __global BvhNode* nodes, __global int* triIndices, int numNodes) {
    int stack[48];
    int sp = 0;
    stack[sp++] = 0;
    float3 invDir = safeInvDir(rayDir);
    while (sp > 0) {
        int ni = stack[--sp];
        if (ni < 0 || ni >= numNodes) continue;
        BvhNode n = nodes[ni];
        float tNear;
        if (!intersectAABBNear(origin, invDir, n.bmin.xyz, n.bmax.xyz, maxDist, &tNear))
            continue;
        int leftFirst = n.meta.x;
        int triCount = n.meta.y;
        if (triCount > 0) {
            for (int i = 0; i < triCount; i++) {
                int tri = triIndices[leftFirst + i];
                int idx = tri * 9;
                float3 v0 = (float3)(triangles[idx + 0], triangles[idx + 1], triangles[idx + 2]);
                float3 v1 = (float3)(triangles[idx + 3], triangles[idx + 4], triangles[idx + 5]);
                float3 v2 = (float3)(triangles[idx + 6], triangles[idx + 7], triangles[idx + 8]);
                float t = rayTriangleIntersect(origin, rayDir, v0, v1, v2);
                if (t > SHADOW_RAY_MIN_T && t < maxDist - EPSILON)
                    return 0.0f;
            }
        } else if (leftFirst > 0 && sp < 46) {
            float tL = 0.0f, tR = 0.0f;
            BvhNode left = nodes[leftFirst];
            BvhNode right = nodes[leftFirst + 1];
            int hitL = intersectAABBNear(origin, invDir, left.bmin.xyz, left.bmax.xyz, maxDist, &tL);
            int hitR = intersectAABBNear(origin, invDir, right.bmin.xyz, right.bmax.xyz, maxDist, &tR);
            if (hitL && hitR)
                pushOrderedChildren(stack, &sp, leftFirst, tL, tR);
            else if (hitL)
                stack[sp++] = leftFirst;
            else if (hitR)
                stack[sp++] = leftFirst + 1;
        }
    }
    return 1.0f;
}

float findClosestIntersection(float3 origin, float3 rayDir, __global float* triangles, __global BvhNode* nodes, __global int* triIndices, int numNodes, int* outTriIndex) {
    float closestT = MAX_DISTANCE;
    int closestIdx = -1;
    int stack[48];
    int sp = 0;
    stack[sp++] = 0;
    float3 invDir = safeInvDir(rayDir);
    while (sp > 0) {
        int ni = stack[--sp];
        if (ni < 0 || ni >= numNodes) continue;
        BvhNode n = nodes[ni];
        float tNear;
        if (!intersectAABBNear(origin, invDir, n.bmin.xyz, n.bmax.xyz, closestT, &tNear))
            continue;
        int leftFirst = n.meta.x;
        int triCount = n.meta.y;
        if (triCount > 0) {
            for (int i = 0; i < triCount; i++) {
                int tri = triIndices[leftFirst + i];
                int idx = tri * 9;
                float3 v0 = (float3)(triangles[idx + 0], triangles[idx + 1], triangles[idx + 2]);
                float3 v1 = (float3)(triangles[idx + 3], triangles[idx + 4], triangles[idx + 5]);
                float3 v2 = (float3)(triangles[idx + 6], triangles[idx + 7], triangles[idx + 8]);
                float t = rayTriangleIntersect(origin, rayDir, v0, v1, v2);
                if (t > SHADOW_RAY_MIN_T && t < closestT) {
                    closestT = t;
                    closestIdx = tri;
                }
            }
        } else if (leftFirst > 0 && sp < 46) {
            float tL = 0.0f, tR = 0.0f;
            BvhNode left = nodes[leftFirst];
            BvhNode right = nodes[leftFirst + 1];
            int hitL = intersectAABBNear(origin, invDir, left.bmin.xyz, left.bmax.xyz, closestT, &tL);
            int hitR = intersectAABBNear(origin, invDir, right.bmin.xyz, right.bmax.xyz, closestT, &tR);
            if (hitL && hitR)
                pushOrderedChildren(stack, &sp, leftFirst, tL, tR);
            else if (hitL)
                stack[sp++] = leftFirst;
            else if (hitR)
                stack[sp++] = leftFirst + 1;
        }
    }
    if (closestIdx != -1) {
        *outTriIndex = closestIdx;
        return closestT;
    }
    return -1.0f;
}

float2 poissonDisk(int i) {
    // Deterministic soft-shadow offsets (OpenCL-safe; no local array init).
    switch (i & 15) {
        case 0: return (float2)(-0.94201624f, -0.39906216f);
        case 1: return (float2)(0.94558609f, -0.76890725f);
        case 2: return (float2)(-0.094184101f, -0.92938870f);
        case 3: return (float2)(0.34495938f, 0.29387760f);
        case 4: return (float2)(-0.91588581f, 0.45771432f);
        case 5: return (float2)(-0.81544232f, -0.87912464f);
        case 6: return (float2)(-0.38277543f, 0.27676845f);
        case 7: return (float2)(0.97484398f, 0.75648379f);
        case 8: return (float2)(0.44323325f, -0.97511554f);
        case 9: return (float2)(0.53742981f, -0.47373420f);
        case 10: return (float2)(-0.26496911f, -0.41893023f);
        case 11: return (float2)(0.79197514f, 0.19090188f);
        case 12: return (float2)(-0.24188840f, 0.99706507f);
        case 13: return (float2)(-0.81409955f, 0.91437590f);
        case 14: return (float2)(0.19984126f, 0.78641367f);
        default: return (float2)(0.14383161f, -0.14100790f);
    }
}

// Spot/dir use deferred-style windowed falloff. Point lights use classic 1/r^2 * range
// (same as the last known-good lightmapper bake) - deferred (1-x^2)^2 stays too flat
// after the lightmap *8 encode and washes the bake to full-bright.
float deferredDistanceAttenuation(float dist, float range) {
    float r = max(range, 0.01f);
    float x = clamp(dist / r, 0.0f, 1.0f);
    float a = 1.0f - x * x;
    return a * a;
}

float pointDistanceAttenuation(float dist, float range) {
    float attenuation = 1.0f / (dist * dist + 0.001f);
    if (range > 0.0f) {
        float rangeFactor = max(0.0f, 1.0f - dist / range);
        attenuation *= rangeFactor;
    }
    return attenuation;
}

// Spot cone - Inner/Outer are cos(angle), same as RTLight upload.
float spotAttenuation(float3 L_world, float3 lightDir, float cosInner, float cosOuter) {
    float cosAngle = dot(-L_world, lightDir);
    return clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001f), 0.0f, 1.0f);
}

float3 computeDirectLighting(float3 worldPos, float3 normal, __global Light* lights, int numLights, __global float* triangles, __global BvhNode* nodes, __global int* triIndices, int numTriangles, int numNodes, int enableShadows, int shadowSamples) {
    float3 totalLight = (float3)(0.0f);
    int samples = shadowSamples < 1 ? 1 : (shadowSamples > 64 ? 64 : shadowSamples);
    for (int l = 0; l < numLights; l++) {
        Light light = lights[l];
        float3 lightPos = light.positionAndRange.xyz;
        float lightRange = light.positionAndRange.w;
        float3 lightColor = light.colorAndType.xyz;
        int lightType = (int)(light.colorAndType.w + 0.5f);
        float3 lightDir = normalize(light.directionAndCosOuter.xyz);
        float cosOuter = light.directionAndCosOuter.w;
        float cosInner = light.cosInnerSourceCast.x;
        float sourceRadius = light.cosInnerSourceCast.y;

        float3 L = (float3)(0.0f);
        float distance = MAX_DISTANCE;
        float attenuation = 1.0f;

        if (lightType == 0) {
            // Point - omnidirectional, ranged (classic lightmap falloff)
            float3 toLight = lightPos - worldPos;
            distance = length(toLight);
            if (lightRange > 0.0f && distance > lightRange) continue;
            L = toLight / max(distance, 1e-6f);
            attenuation = pointDistanceAttenuation(distance, lightRange);
            if (attenuation <= 1e-5f) continue;
        } else if (lightType == 1) {
            // Directional - infinite reach (same as realtime: no range cut)
            L = -lightDir;
            distance = MAX_DISTANCE;
            attenuation = 1.0f;
        } else if (lightType == 2) {
            // Spot - ranged + cone
            float3 toLight = lightPos - worldPos;
            distance = length(toLight);
            if (distance > lightRange) continue;
            L = toLight / max(distance, 1e-6f);
            float distAtten = deferredDistanceAttenuation(distance, lightRange);
            if (distAtten <= 1e-5f) continue;
            float coneAtten = spotAttenuation(L, lightDir, cosInner, cosOuter);
            if (coneAtten <= 0.0f) continue;
            attenuation = distAtten * coneAtten;
        } else {
            continue;
        }

        float NdotL = max(0.0f, dot(normal, L));
        if (NdotL <= 0.0f) continue;

        float shadow = 1.0f;
        // Dialog Enable Shadows AND per-light CastShadows (cosInnerSourceCast.z).
        int castShadows = (int)(light.cosInnerSourceCast.z + 0.5f);
        if (enableShadows && castShadows != 0 && numTriangles > 0) {
            float graze = 1.0f - NdotL;
            float bias = SHADOW_BIAS + SHADOW_BIAS_GRAZE * graze * graze;
            float3 shadowOrigin = worldPos + normal * bias + L * (bias * 0.2f);
            // Soft penumbra: SourceRadius, or mild distance disk for point lights when samples > 1.
            float radius = max(sourceRadius, 0.0f);
            if (radius <= 1e-6f && samples > 1 && lightType == 0) {
                radius = clamp(distance * 0.02f, 0.03f, 0.35f);
            }

            if (samples <= 1 || radius <= 1e-6f) {
                shadow = traceShadowRay(shadowOrigin, L, distance, triangles, nodes, triIndices, numNodes);
            } else {
                // Weight hard center so soft disks don't erase thin prop umbras.
                float hard = traceShadowRay(shadowOrigin, L, distance, triangles, nodes, triIndices, numNodes);
                float acc = hard * 3.0f;
                float wSum = 3.0f;
                float3 up = fabs(L.y) < 0.99f ? (float3)(0.0f, 1.0f, 0.0f) : (float3)(1.0f, 0.0f, 0.0f);
                float3 t = normalize(cross(up, L));
                float3 b = cross(L, t);
                for (int s = 0; s < samples; s++) {
                    float2 o = poissonDisk(s);
                    float ring = 1.0f + (float)(s / 16) * 0.35f;
                    float3 dir = normalize(L + (t * o.x + b * o.y) * (radius * ring));
                    acc += traceShadowRay(shadowOrigin, dir, distance, triangles, nodes, triIndices, numNodes);
                    wSum += 1.0f;
                }
                shadow = acc / wSum;
            }
        }
        totalLight += lightColor * NdotL * attenuation * shadow;
    }
    return totalLight;
}

__kernel void bakeLightmap(__global Texel* texels, __global Light* lights, int numLights, __global float* triangles, __global BvhNode* bvhNodes, __global int* triIndices, int numTriangles, int numNodes, int enableShadows, int shadowSamples, __global uchar* normalMap, int normalMapWidth, int normalMapHeight, int hasNormalMap, __global float* outLighting, int texelOffset) {
    int gid = get_global_id(0) + texelOffset;
    Texel texel = texels[gid];
    if (texel.albedoUvValid.z < 0.5f) {
        outLighting[gid * 3 + 0] = 0.0f;
        outLighting[gid * 3 + 1] = 0.0f;
        outLighting[gid * 3 + 2] = 0.0f;
        return;
    }
    float3 normal = normalize(texel.normal.xyz);
    if (hasNormalMap) {
        float u = texel.albedoUvValid.x - floor(texel.albedoUvValid.x);
        float v = texel.albedoUvValid.y - floor(texel.albedoUvValid.y);
        int tx = (int)(u * normalMapWidth);
        int ty = (int)(v * normalMapHeight);
        tx = clamp(tx, 0, normalMapWidth - 1);
        ty = clamp(ty, 0, normalMapHeight - 1);
        int idx = (ty * normalMapWidth + tx) * 4;
        float nx = normalMap[idx + 0] / 255.0f * 2.0f - 1.0f;
        float ny = normalMap[idx + 1] / 255.0f * 2.0f - 1.0f;
        float nz = normalMap[idx + 2] / 255.0f * 2.0f - 1.0f;
        float3 tangentNormal = (float3)(nx, ny, nz);
        normal = normalize(
            texel.tangent.xyz * tangentNormal.x +
            texel.bitangent.xyz * tangentNormal.y +
            texel.normal.xyz * tangentNormal.z
        );
    }
    float3 lighting = computeDirectLighting(texel.worldPos.xyz, normal, lights, numLights, triangles, bvhNodes, triIndices, numTriangles, numNodes, enableShadows, shadowSamples);
    outLighting[gid * 3 + 0] = lighting.x;
    outLighting[gid * 3 + 1] = lighting.y;
    outLighting[gid * 3 + 2] = lighting.z;
}

__kernel void bakeIndirect(__global Texel* texels, __global Light* lights, int numLights, __global float* triangles, __global BvhNode* bvhNodes, __global int* triIndices, int numTriangles, int numNodes, int enableShadows, int samples, int seedOffset, float intensity, __global uchar* normalMap, int normalMapWidth, int normalMapHeight, int hasNormalMap, __global float* outIndirect, int texelOffset) {
    int gid = get_global_id(0) + texelOffset;
    Texel texel = texels[gid];
    if (texel.albedoUvValid.z < 0.5f) {
        outIndirect[gid * 3 + 0] = 0.0f;
        outIndirect[gid * 3 + 1] = 0.0f;
        outIndirect[gid * 3 + 2] = 0.0f;
        return;
    }
    float3 worldPos = texel.worldPos.xyz;
    float3 normal = normalize(texel.normal.xyz);
    if (hasNormalMap) {
        float u = texel.albedoUvValid.x - floor(texel.albedoUvValid.x);
        float v = texel.albedoUvValid.y - floor(texel.albedoUvValid.y);
        int tx = (int)(u * normalMapWidth);
        int ty = (int)(v * normalMapHeight);
        tx = clamp(tx, 0, normalMapWidth - 1);
        ty = clamp(ty, 0, normalMapHeight - 1);
        int idx = (ty * normalMapWidth + tx) * 4;
        float nx = normalMap[idx + 0] / 255.0f * 2.0f - 1.0f;
        float ny = normalMap[idx + 1] / 255.0f * 2.0f - 1.0f;
        float nz = normalMap[idx + 2] / 255.0f * 2.0f - 1.0f;
        float3 tangentNormal = (float3)(nx, ny, nz);
        normal = normalize(
            texel.tangent.xyz * tangentNormal.x +
            texel.bitangent.xyz * tangentNormal.y +
            texel.normal.xyz * tangentNormal.z
        );
    }
    uint seed = gid + seedOffset * 719393;
    float3 accumulatedLight = (float3)(0.0f);
    for (int s = 0; s < samples; s++) {
        float3 dir = sampleHemisphere(normal, &seed);
        int hitTriIdx = -1;
        float hitDist = findClosestIntersection(worldPos + normal * SHADOW_BIAS, dir, triangles, bvhNodes, triIndices, numNodes, &hitTriIdx);
        if (hitTriIdx != -1) {
            float3 hitPos = worldPos + normal * SHADOW_BIAS + dir * hitDist;
            int idx = hitTriIdx * 9;
            float3 v0 = (float3)(triangles[idx+0], triangles[idx+1], triangles[idx+2]);
            float3 v1 = (float3)(triangles[idx+3], triangles[idx+4], triangles[idx+5]);
            float3 v2 = (float3)(triangles[idx+6], triangles[idx+7], triangles[idx+8]);
            float3 faceNormal = normalize(cross(v1 - v0, v2 - v0));
            if (dot(faceNormal, dir) > 0.0f) {
                faceNormal = -faceNormal;
            }
            float3 direct = computeDirectLighting(hitPos, faceNormal, lights, numLights, triangles, bvhNodes, triIndices, numTriangles, numNodes, enableShadows, 1);
            accumulatedLight += min(direct, (float3)(5.0f));
        }
    }
    float3 indirect = accumulatedLight / (float)samples * intensity;
    outIndirect[gid * 3 + 0] = indirect.x;
    outIndirect[gid * 3 + 1] = indirect.y;
    outIndirect[gid * 3 + 2] = indirect.z;
}
";
        }
    }
}
