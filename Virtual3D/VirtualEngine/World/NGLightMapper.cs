using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Virtual3D.Draw;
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
        private const string DLL_NAME = "LFCAccelerator.dll";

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

        // ============================================================================
        // OpenCL Structures
        // ============================================================================
        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        public struct TexelData
        {
            public Vector4 WorldPos;
            public Vector4 Normal;
            public Vector4 Tangent;
            public Vector4 Bitangent;
            public Vector2 AlbedoUV;
            public int Valid;
            private float _padding;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        public struct LightData
        {
            public Vector4 PositionAndRange;
            public Vector4 ColorAndType;
            public Vector4 DirectionAndUnused;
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
                    _cl.BuildProgram(_program, 1, pDev, (byte*)null, default(ObjectNotifyCallback), null);
                }

                _kernelDirect = _cl.CreateKernel(_program, "bakeLightmap", &err);
                _kernelIndirect = _cl.CreateKernel(_program, "bakeIndirect", &err);

                _clInitialized = true;
                Console.WriteLine("[NGLightMapper] OpenCL GPU Lightmapper initialized.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NGLightMapper] OpenCL Initialization failed: {ex.Message}");
                _clInitialized = false;
            }
        }

        public unsafe bool Unwrap(Mesh mesh, int resolution)
        {
            try
            {
                Console.WriteLine($"[NGLightMapper] Unwrapping mesh with resolution {resolution}...");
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

                for (int i = 0; i < mesh.Vertices.Length; i++)
                {
                    positions[i] = mesh.Vertices[i].Position;
                    // Unpack normals for xatlas
                    uint pn = mesh.Vertices[i].PackedNormal;
                    var n = new Vector3(
                        (float)(pn & 1023u) / 1023.0f * 2.0f - 1.0f,
                        (float)((pn >> 10) & 1023u) / 1023.0f * 2.0f - 1.0f,
                        (float)((pn >> 20) & 1023u) / 1023.0f * 2.0f - 1.0f
                    );
                    if (n.LengthSquared > 0.0001f)
                    {
                        n.Normalize();
                    }
                    else
                    {
                        n = Vector3.UnitY;
                    }
                    normals[i] = n;
                    uvs[i] = mesh.Vertices[i].UV;
                }

                // Filter out degenerate or zero-area triangles
                var validIndices = new List<uint>();
                for (int t = 0; t < mesh.Indices.Length; t += 3)
                {
                    uint i0 = mesh.Indices[t];
                    uint i1 = mesh.Indices[t + 1];
                    uint i2 = mesh.Indices[t + 2];

                    if (i0 == i1 || i1 == i2 || i2 == i0)
                        continue; // Duplicate indices

                    Vector3 p0 = positions[i0];
                    Vector3 p1 = positions[i1];
                    Vector3 p2 = positions[i2];

                    float area = 0.5f * Vector3.Cross(p1 - p0, p2 - p0).Length;
                    if (area < 1e-9f)
                        continue; // Zero area

                    validIndices.Add(i0);
                    validIndices.Add(i1);
                    validIndices.Add(i2);
                }

                if (validIndices.Count == 0)
                {
                    Console.WriteLine($"[NGLightMapper] Mesh {mesh} has no valid non-degenerate triangles!");
                    xatlasDestroy(atlas);
                    return false;
                }

                var indicesArray = validIndices.ToArray();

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
                        Console.WriteLine($"[NGLightMapper] xatlasAddMesh failed: {addError}");
                        xatlasDestroy(atlas);
                        return false;
                    }
                }

                xatlasChartOptions chartOpts;
                xatlasChartOptionsInit(&chartOpts);
                chartOpts.fixWinding = 1;
                xatlasPackOptions packOpts;
                xatlasPackOptionsInit(&packOpts);

                packOpts.resolution = (uint)resolution;
                packOpts.padding = 4;

                xatlasGenerate(atlas, &chartOpts, &packOpts);

                if (atlas->meshCount == 0 || atlas->meshes[0].vertexCount == 0)
                {
                    xatlasDestroy(atlas);
                    return false;
                }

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

                    newVertices[i] = originalVert;
                    newVertices[i].BoneWeights = new Vector4(newUv.X, newUv.Y, 0.0f, 0.0f);
                }

                var newIndices = new uint[outMesh.indexCount];
                for (uint i = 0; i < outMesh.indexCount; i++)
                {
                    newIndices[i] = outMesh.indexArray[i];
                }

                // Update original mesh buffers
                var type = typeof(Mesh);
                var vertsField = type.GetProperty("Vertices");
                var indsField = type.GetProperty("Indices");
                var countField = type.GetField("_indexCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                vertsField?.SetValue(mesh, newVertices);
                indsField?.SetValue(mesh, newIndices);
                countField?.SetValue(mesh, newIndices.Length);

                xatlasDestroy(atlas);
                Console.WriteLine($"[NGLightMapper] Unwrap complete. Vertices: {newVertices.Length}, Indices: {newIndices.Length}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NGLightMapper] Unwrap Exception: {ex.Message}");
                return false;
            }
        }

        public async Task BakeSceneAsync(GameGraph graph, LightmapperQuality quality, bool useGI, int shadowSamples, bool enableShadows, int giBounces, int giSamples, float giIntensity, bool useNormalMaps, Action<float, string> progressCallback)
        {
            await Task.Run(() =>
            {
                if (!_clInitialized)
                {
                    progressCallback(0.0f, "Error: OpenCL not initialized");
                    return;
                }

                progressCallback(0.05f, "Collecting scene rendering data...");

                // Collect renderable meshes and lights
                var meshes = new List<Mesh>();
                var meshOwners = new List<GraphNode>();
                var materials = new List<MaterialPBR>();
                var lights = new List<GameLight3D>();

                void Traverse(GraphNode node)
                {
                    if (!GraphNode.IsEffectivelyVisible(node)) return;
                    foreach (var comp in node.Components)
                    {
                        if (comp is StaticMeshComponent smc && smc.Mesh != null && smc.Material is MaterialPBR pbr)
                        {
                            meshes.Add(smc.Mesh);
                            meshOwners.Add(node);
                            materials.Add(pbr);
                        }
                        else if (comp is GameLight3D gl && gl.IsEnabled && gl.IsActive)
                        {
                            lights.Add(gl);
                        }
                    }
                    foreach (var child in node.Children)
                    {
                        if (child is GraphNode childNode) Traverse(childNode);
                    }
                }

                foreach (var r in graph.Roots)
                {
                    if (r is GraphNode gn) Traverse(gn);
                }

                if (meshes.Count == 0)
                {
                    progressCallback(0.0f, "No meshes found to bake");
                    return;
                }

                // 1. Gather all scene triangles in world space for trace occlusion
                progressCallback(0.1f, "Gathering scene triangles...");
                var sceneTriangles = new List<float>();
                for (int i = 0; i < meshes.Count; i++)
                {
                    var m = meshes[i];
                    var modelMat = meshOwners[i].WorldMatrix;
                    for (int t = 0; t < m.Indices.Length; t += 3)
                    {
                        Vector3 v0 = Vector3.TransformPosition(m.Vertices[m.Indices[t]].Position, modelMat);
                        Vector3 v1 = Vector3.TransformPosition(m.Vertices[m.Indices[t+1]].Position, modelMat);
                        Vector3 v2 = Vector3.TransformPosition(m.Vertices[m.Indices[t+2]].Position, modelMat);

                        sceneTriangles.Add(v0.X); sceneTriangles.Add(v0.Y); sceneTriangles.Add(v0.Z);
                        sceneTriangles.Add(v1.X); sceneTriangles.Add(v1.Y); sceneTriangles.Add(v1.Z);
                        sceneTriangles.Add(v2.X); sceneTriangles.Add(v2.Y); sceneTriangles.Add(v2.Z);
                    }
                }
                int numTriangles = sceneTriangles.Count / 9;

                // 2. Gather light data
                var clLights = new List<LightData>();
                foreach (var l in lights)
                {
                    LightData ld;
                    ld.PositionAndRange = new Vector4(l.Owner?.WorldPosition ?? Vector3.Zero, l.Range);
                    // Type: Spot = 1.0f, Point = 0.0f
                    float lType = l.Type == Light3DType.Spot ? 1.0f : 0.0f;
                    ld.ColorAndType = new Vector4(l.Color * l.Intensity, lType);
                    ld.DirectionAndUnused = new Vector4(l.Owner != null ? l.Owner.Forward : -Vector3.UnitZ, 0.0f);
                    clLights.Add(ld);
                }

                int resolution = quality == LightmapperQuality.Low ? 512 :
                                 quality == LightmapperQuality.Mid ? 1024 :
                                 quality == LightmapperQuality.High ? 2048 : 4096;

                float progressStep = 0.8f / meshes.Count;

                // 3. Process each mesh individually
                for (int i = 0; i < meshes.Count; i++)
                {
                    var mesh = meshes[i];
                    var owner = meshOwners[i];
                    var material = materials[i];

                    progressCallback(0.15f + i * progressStep, $"Unwrapping and parameterizing {owner.Name}...");

                    // Unwrap
                    if (!Unwrap(mesh, resolution))
                    {
                        Console.WriteLine($"[NGLightMapper] Failed to unwrap {owner.Name}, skipping.");
                        continue;
                    }

                    // Rasterize texels to world space positions/normals
                    progressCallback(0.15f + i * progressStep + progressStep * 0.2f, $"Rasterizing {owner.Name}...");
                    var texels = new TexelData[resolution * resolution];
                    Rasterize(mesh, owner.WorldMatrix, resolution, texels, material, useNormalMaps);

                    // Prepare normal map buffer
                    nint clNormalMap = 0;
                    int nmW = 1;
                    int nmH = 1;
                    int hasNormalMap = (useNormalMaps && material.NormalMap != null) ? 1 : 0;
                    byte[] normalBytes = null;
                    if (hasNormalMap == 1)
                    {
                        normalBytes = material.NormalMap.GetPixelData();
                        nmW = material.NormalMap.Width;
                        nmH = material.NormalMap.Height;
                    }
                    else
                    {
                        normalBytes = new byte[4] { 128, 128, 255, 255 }; // Default flat normal
                    }

                    int clErr = 0;
                    unsafe
                    {
                        fixed (byte* pNorm = normalBytes)
                        {
                            clNormalMap = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)normalBytes.Length, pNorm, &clErr);
                        }
                    }

                    progressCallback(0.15f + i * progressStep + progressStep * 0.4f, $"GPU Baking direct lighting for {owner.Name}...");
                    var directLight = new Vector3[resolution * resolution];
                    
                    // Direct bake
                    if (!GpuBakeDirect(texels, clLights, sceneTriangles, numTriangles, enableShadows, clNormalMap, nmW, nmH, hasNormalMap, directLight))
                    {
                        Console.WriteLine($"[NGLightMapper] GPU bake direct failed for {owner.Name}");
                        if (clNormalMap != 0) _cl.ReleaseMemObject(clNormalMap);
                        continue;
                    }

                    // Indirect GI bounce
                    if (useGI && giBounces > 0)
                    {
                        progressCallback(0.15f + i * progressStep + progressStep * 0.7f, $"GPU Baking global illumination for {owner.Name}...");
                        var indirectLight = new Vector3[resolution * resolution];
                        if (GpuBakeIndirect(texels, clLights, sceneTriangles, numTriangles, enableShadows, giSamples, giIntensity, clNormalMap, nmW, nmH, hasNormalMap, indirectLight))
                        {
                            for (int j = 0; j < directLight.Length; j++)
                            {
                                directLight[j] += indirectLight[j];
                            }
                        }
                    }

                    if (clNormalMap != 0) _cl.ReleaseMemObject(clNormalMap);

                    // Create texture and update on the main thread
                    var localDirect = directLight;
                    var localMesh = mesh;
                    var localMaterial = material;
                    VulkanRTManager.Current?.EnqueueMainThreadAction(() =>
                    {
                        var texture = CreateLightmapTexture(localDirect, resolution);
                        if (texture != null)
                        {
                            localMaterial.LightmapMap = texture;
                            VulkanRTManager.Current?.InvalidateMesh(localMesh);
                        }
                    });
                }

                graph.IsDirty = true;
                GameRenderer.InvalidateAllCaches();

                progressCallback(1.0f, "Baking completed successfully!");
            });
        }

        private unsafe void Rasterize(Mesh mesh, Matrix4 worldMatrix, int resolution, TexelData[] texels, MaterialPBR material, bool useNormalMaps)
        {
            var normalMatrix = Matrix3.Transpose(Matrix3.Invert(new Matrix3(worldMatrix)));

            for (int t = 0; t < mesh.Indices.Length; t += 3)
            {
                var v0 = mesh.Vertices[mesh.Indices[t]];
                var v1 = mesh.Vertices[mesh.Indices[t + 1]];
                var v2 = mesh.Vertices[mesh.Indices[t + 2]];

                Vector2 uv0 = new Vector2(v0.BoneWeights.X, v0.BoneWeights.Y);
                Vector2 uv1 = new Vector2(v1.BoneWeights.X, v1.BoneWeights.Y);
                Vector2 uv2 = new Vector2(v2.BoneWeights.X, v2.BoneWeights.Y);

                Vector2 p0 = uv0 * resolution;
                Vector2 p1 = uv1 * resolution;
                Vector2 p2 = uv2 * resolution;

                int minX = Math.Max(0, (int)Math.Floor(Math.Min(p0.X, Math.Min(p1.X, p2.X))));
                int maxX = Math.Min(resolution - 1, (int)Math.Ceiling(Math.Max(p0.X, Math.Max(p1.X, p2.X))));
                int minY = Math.Max(0, (int)Math.Floor(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y))));
                int maxY = Math.Min(resolution - 1, (int)Math.Ceiling(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))));

                float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
                if (Math.Abs(area) < 0.0001f) continue;

                for (int y = minY; y <= maxY; y++)
                {
                    for (int x = minX; x <= maxX; x++)
                    {
                        Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                        float w0 = ((p1.X - p.X) * (p2.Y - p.Y) - (p2.X - p.X) * (p1.Y - p.Y)) / area;
                        float w1 = ((p2.X - p.X) * (p0.Y - p.Y) - (p0.X - p.X) * (p2.Y - p.Y)) / area;
                        float w2 = 1.0f - w0 - w1;

                        if (w0 >= 0 && w1 >= 0 && w2 >= 0)
                        {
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
                            texels[idx].AlbedoUV = albedoUv;
                            texels[idx].Valid = 1;
                        }
                    }
                }
            }
        }

        private Vector3 UnpackNormalVector(uint pn)
        {
            return new Vector3(
                (float)(pn & 1023u) / 1023.0f * 2.0f - 1.0f,
                (float)((pn >> 10) & 1023u) / 1023.0f * 2.0f - 1.0f,
                (float)((pn >> 20) & 1023u) / 1023.0f * 2.0f - 1.0f
            );
        }

        private unsafe bool GpuBakeDirect(TexelData[] texels, List<LightData> lights, List<float> triangles, int numTriangles, bool enableShadows, nint clNormalMap, int nmW, int nmH, int hasNormalMap, Vector3[] output)
        {
            int err;
            int numTexels = texels.Length;
            int numLights = lights.Count;

            nint texelBuffer = 0;
            nint lightBuffer = 0;
            nint triangleBuffer = 0;
            nint outputBuffer = 0;

            fixed (TexelData* pTex = texels)
            {
                texelBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(numTexels * sizeof(TexelData)), pTex, &err);
            }

            if (numLights > 0)
            {
                var lightsArr = lights.ToArray();
                fixed (LightData* pLight = lightsArr)
                {
                    lightBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(numLights * sizeof(LightData)), pLight, &err);
                }
            }

            if (triangles.Count > 0)
            {
                var triArr = triangles.ToArray();
                fixed (float* pTri = triArr)
                {
                    triangleBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(triangles.Count * sizeof(float)), pTri, &err);
                }
            }

            outputBuffer = _cl.CreateBuffer(_context, MemFlags.WriteOnly, (nuint)(numTexels * 3 * sizeof(float)), (void*)null, &err);

            int argIdx = 0;
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &texelBuffer);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &lightBuffer);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &numLights);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &triangleBuffer);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &numTriangles);
            int sh = enableShadows ? 1 : 0;
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &sh);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &clNormalMap);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &nmW);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &nmH);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(int), &hasNormalMap);
            _cl.SetKernelArg(_kernelDirect, (uint)argIdx++, (nuint)sizeof(nint), &outputBuffer);

            nuint globalWorkSize = (nuint)numTexels;
            err = _cl.EnqueueNdrangeKernel(_queue, _kernelDirect, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);
            if (err != 0) return false;

            float[] rawOut = new float[numTexels * 3];
            fixed (float* pRaw = rawOut)
            {
                _cl.EnqueueReadBuffer(_queue, outputBuffer, true, 0, (nuint)(rawOut.Length * sizeof(float)), pRaw, 0, (nint*)null, (nint*)null);
            }

            for (int i = 0; i < numTexels; i++)
            {
                output[i] = new Vector3(rawOut[i * 3], rawOut[i * 3 + 1], rawOut[i * 3 + 2]);
            }

            _cl.ReleaseMemObject(texelBuffer);
            if (lightBuffer != 0) _cl.ReleaseMemObject(lightBuffer);
            if (triangleBuffer != 0) _cl.ReleaseMemObject(triangleBuffer);
            _cl.ReleaseMemObject(outputBuffer);

            return true;
        }

        private unsafe bool GpuBakeIndirect(TexelData[] texels, List<LightData> lights, List<float> triangles, int numTriangles, bool enableShadows, int samples, float intensity, nint clNormalMap, int nmW, int nmH, int hasNormalMap, Vector3[] output)
        {
            int err;
            int numTexels = texels.Length;
            int numLights = lights.Count;

            nint texelBuffer = 0;
            nint lightBuffer = 0;
            nint triangleBuffer = 0;
            nint outputBuffer = 0;

            fixed (TexelData* pTex = texels)
            {
                texelBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(numTexels * sizeof(TexelData)), pTex, &err);
            }

            if (numLights > 0)
            {
                var lightsArr = lights.ToArray();
                fixed (LightData* pLight = lightsArr)
                {
                    lightBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(numLights * sizeof(LightData)), pLight, &err);
                }
            }

            if (triangles.Count > 0)
            {
                var triArr = triangles.ToArray();
                fixed (float* pTri = triArr)
                {
                    triangleBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(triangles.Count * sizeof(float)), pTri, &err);
                }
            }

            outputBuffer = _cl.CreateBuffer(_context, MemFlags.WriteOnly, (nuint)(numTexels * 3 * sizeof(float)), (void*)null, &err);

            int argIdx = 0;
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &texelBuffer);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &lightBuffer);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &numLights);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &triangleBuffer);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &numTriangles);
            int sh = enableShadows ? 1 : 0;
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &sh);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &samples);
            int seed = new Random().Next();
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &seed);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(float), &intensity);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &clNormalMap);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &nmW);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &nmH);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(int), &hasNormalMap);
            _cl.SetKernelArg(_kernelIndirect, (uint)argIdx++, (nuint)sizeof(nint), &outputBuffer);

            nuint globalWorkSize = (nuint)numTexels;
            err = _cl.EnqueueNdrangeKernel(_queue, _kernelIndirect, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);
            if (err != 0) return false;

            float[] rawOut = new float[numTexels * 3];
            fixed (float* pRaw = rawOut)
            {
                _cl.EnqueueReadBuffer(_queue, outputBuffer, true, 0, (nuint)(rawOut.Length * sizeof(float)), pRaw, 0, (nint*)null, (nint*)null);
            }

            for (int i = 0; i < numTexels; i++)
            {
                output[i] = new Vector3(rawOut[i * 3], rawOut[i * 3 + 1], rawOut[i * 3 + 2]);
            }

            _cl.ReleaseMemObject(texelBuffer);
            if (lightBuffer != 0) _cl.ReleaseMemObject(lightBuffer);
            if (triangleBuffer != 0) _cl.ReleaseMemObject(triangleBuffer);
            _cl.ReleaseMemObject(outputBuffer);

            return true;
        }

        private Tex2D? CreateLightmapTexture(Vector3[] baked, int resolution)
        {
            byte[] rgba = new byte[resolution * resolution * 4];
            for (int i = 0; i < baked.Length; i++)
            {
                // Apply a linear brightness boost for LDR lightmaps
                Vector3 color = baked[i] * 8.0f;
                color = Vector3.Clamp(color, Vector3.Zero, Vector3.One);

                rgba[i * 4 + 0] = (byte)(color.X * 255.0f); // R
                rgba[i * 4 + 1] = (byte)(color.Y * 255.0f); // G
                rgba[i * 4 + 2] = (byte)(color.Z * 255.0f); // B
                rgba[i * 4 + 3] = 255;                      // A
            }

            try
            {
                return new Tex2D(resolution, resolution, rgba);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NGLightMapper] Failed to create lightmap texture in memory: {ex.Message}");
                return null;
            }
        }

        private string GetKernelSource()
        {
            return @"
#define EPSILON 1e-4f
#define SHADOW_BIAS 0.05f
#define MAX_DISTANCE 10000.0f
#define PI 3.14159265359f

typedef struct {
    float4 worldPos;
    float4 normal;
    float4 tangent;
    float4 bitangent;
    float2 albedoUv;
    int valid;
    float _padding;
} Texel;

typedef struct {
    float4 positionAndRange;
    float4 colorAndType;
    float4 direction;
} Light;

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
    if (fabs(a) < EPSILON) return -1.0f;
    float f = 1.0f / a;
    float3 s = rayOrigin - v0;
    float u = f * dot(s, h);
    if (u < 0.0f || u > 1.0f) return -1.0f;
    float3 q = cross(s, edge1);
    float v = f * dot(rayDir, q);
    if (v < 0.0f || u + v > 1.0f) return -1.0f;
    float t = f * dot(edge2, q);
    if (t > EPSILON) return t;
    return -1.0f;
}

float traceShadowRay(float3 origin, float3 rayDir, float maxDist, __global float* triangles, int numTriangles) {
    for (int i = 0; i < numTriangles; i++) {
        int idx = i * 9;
        float3 v0 = (float3)(triangles[idx + 0], triangles[idx + 1], triangles[idx + 2]);
        float3 v1 = (float3)(triangles[idx + 3], triangles[idx + 4], triangles[idx + 5]);
        float3 v2 = (float3)(triangles[idx + 6], triangles[idx + 7], triangles[idx + 8]);
        float t = rayTriangleIntersect(origin, rayDir, v0, v1, v2);
        if (t > 0.02f && t < maxDist - EPSILON) {
            return 0.0f;
        }
    }
    return 1.0f;
}

float findClosestIntersection(float3 origin, float3 rayDir, __global float* triangles, int numTriangles, int* outTriIndex) {
    float closestT = MAX_DISTANCE;
    int closestIdx = -1;
    for (int i = 0; i < numTriangles; i++) {
        int idx = i * 9;
        float3 v0 = (float3)(triangles[idx + 0], triangles[idx + 1], triangles[idx + 2]);
        float3 v1 = (float3)(triangles[idx + 3], triangles[idx + 4], triangles[idx + 5]);
        float3 v2 = (float3)(triangles[idx + 6], triangles[idx + 7], triangles[idx + 8]);
        float t = rayTriangleIntersect(origin, rayDir, v0, v1, v2);
        if (t > 0.02f && t < closestT) {
            closestT = t;
            closestIdx = i;
        }
    }
    if (closestIdx != -1) {
        *outTriIndex = closestIdx;
        return closestT;
    }
    return -1.0f;
}

float3 computeDirectLighting(float3 worldPos, float3 normal, __global Light* lights, int numLights, __global float* triangles, int numTriangles, int enableShadows) {
    float3 totalLight = (float3)(0.0f);
    for (int l = 0; l < numLights; l++) {
        Light light = lights[l];
        float3 lightPos = light.positionAndRange.xyz;
        float lightRange = light.positionAndRange.w;
        float3 lightColor = light.colorAndType.xyz;
        int lightType = (int)light.colorAndType.w;
        float3 lightDirection = normalize(light.direction.xyz);
        float3 L = (float3)(0.0f);
        float distance = MAX_DISTANCE;
        float attenuation = 1.0f;
        if (lightType == 0) {
            float3 toLight = lightPos - worldPos;
            distance = length(toLight);
            if (lightRange > 0.0f && distance > lightRange) continue;
            L = normalize(toLight);
            attenuation = 1.0f / (distance * distance + 0.001f);
            if (lightRange > 0.0f) {
                float rangeFactor = max(0.0f, 1.0f - distance / lightRange);
                attenuation *= rangeFactor;
            }
        } else if (lightType == 1) {
            L = -lightDirection;
            distance = MAX_DISTANCE;
        } else {
            continue;
        }
        float NdotL = max(0.0f, dot(normal, L));
        if (NdotL <= 0.0f) continue;
        float shadow = 1.0f;
        if (enableShadows && numTriangles > 0) {
            float3 shadowOrigin = worldPos + normal * SHADOW_BIAS;
            shadow = traceShadowRay(shadowOrigin, L, distance, triangles, numTriangles);
        }
        totalLight += lightColor * NdotL * attenuation * shadow;
    }
    return totalLight;
}

__kernel void bakeLightmap(__global Texel* texels, __global Light* lights, int numLights, __global float* triangles, int numTriangles, int enableShadows, __global uchar* normalMap, int normalMapWidth, int normalMapHeight, int hasNormalMap, __global float* outLighting) {
    int gid = get_global_id(0);
    Texel texel = texels[gid];
    if (texel.valid == 0) {
        outLighting[gid * 3 + 0] = 0.0f;
        outLighting[gid * 3 + 1] = 0.0f;
        outLighting[gid * 3 + 2] = 0.0f;
        return;
    }
    float3 normal = normalize(texel.normal.xyz);
    if (hasNormalMap) {
        float u = texel.albedoUv.x - floor(texel.albedoUv.x);
        float v = texel.albedoUv.y - floor(texel.albedoUv.y);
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
    float3 lighting = computeDirectLighting(texel.worldPos.xyz, normal, lights, numLights, triangles, numTriangles, enableShadows);
    outLighting[gid * 3 + 0] = lighting.x;
    outLighting[gid * 3 + 1] = lighting.y;
    outLighting[gid * 3 + 2] = lighting.z;
}

__kernel void bakeIndirect(__global Texel* texels, __global Light* lights, int numLights, __global float* triangles, int numTriangles, int enableShadows, int samples, int seedOffset, float intensity, __global uchar* normalMap, int normalMapWidth, int normalMapHeight, int hasNormalMap, __global float* outIndirect) {
    int gid = get_global_id(0);
    Texel texel = texels[gid];
    if (texel.valid == 0) {
        outIndirect[gid * 3 + 0] = 0.0f;
        outIndirect[gid * 3 + 1] = 0.0f;
        outIndirect[gid * 3 + 2] = 0.0f;
        return;
    }
    float3 worldPos = texel.worldPos.xyz;
    float3 normal = normalize(texel.normal.xyz);
    if (hasNormalMap) {
        float u = texel.albedoUv.x - floor(texel.albedoUv.x);
        float v = texel.albedoUv.y - floor(texel.albedoUv.y);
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
        float hitDist = findClosestIntersection(worldPos + normal * SHADOW_BIAS, dir, triangles, numTriangles, &hitTriIdx);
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
            float3 direct = computeDirectLighting(hitPos, faceNormal, lights, numLights, triangles, numTriangles, enableShadows);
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
