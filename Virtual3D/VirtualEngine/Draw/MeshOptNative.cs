using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    internal static unsafe class MeshOptNative
    {
        private const string DllName = "LFCAccelerator.dll";

        /// <summary>Why the native library did not load. Empty when the probe succeeded.</summary>
        public static string LoadError { get; private set; } = "";

        static MeshOptNative()
        {
            NativeLibrary.SetDllImportResolver(typeof(MeshOptNative).Assembly, ResolveLibrary);
        }

        static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!libraryName.Contains("LFCAccelerator", StringComparison.OrdinalIgnoreCase))
                return IntPtr.Zero;
            string dir = AppContext.BaseDirectory;
            string ffx = Path.Combine(dir, "amd_fidelityfx_vk.dll");
            if (File.Exists(ffx))
                NativeLibrary.TryLoad(ffx, out _);
            string path = Path.Combine(dir, DllName);
            if (!File.Exists(path))
            {
                LoadError = "missing " + path;
                return IntPtr.Zero;
            }
            if (NativeLibrary.TryLoad(path, out IntPtr handle))
                return handle;
            LoadError = "could not load " + path;
            return IntPtr.Zero;
        }

        public const uint SimplifyLockBorder = 1u << 0;
        public const uint SimplifySparse = 1u << 1;
        public const uint SimplifyErrorAbsolute = 1u << 2;
        public const uint SimplifyPrune = 1u << 3;
        public const uint SimplifyRegularize = 1u << 4;
        public const uint SimplifyPermissive = 1u << 5;
        public const uint SimplifyRegularizeLight = 1u << 6;

        public const byte SimplifyVertexLock = 1 << 0;
        public const byte SimplifyVertexProtect = 1 << 1;
        public const byte SimplifyVertexPriority = 1 << 2;

        private static bool? _available;

        [StructLayout(LayoutKind.Sequential)]
        public struct Meshlet
        {
            public uint VertexOffset;
            public uint TriangleOffset;
            public uint VertexCount;
            public uint TriangleCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Bounds
        {
            public float CenterX;
            public float CenterY;
            public float CenterZ;
            public float Radius;
            public float ConeApexX;
            public float ConeApexY;
            public float ConeApexZ;
            public float ConeAxisX;
            public float ConeAxisY;
            public float ConeAxisZ;
            public float ConeCutoff;
            public sbyte ConeAxisS8X;
            public sbyte ConeAxisS8Y;
            public sbyte ConeAxisS8Z;
            public sbyte ConeCutoffS8;
        }

        public static bool IsAvailable
        {
            get
            {
                if (_available.HasValue)
                    return _available.Value;

                try
                {
                    float err = 0f;
                    var dst = new uint[3];
                    var ib = new uint[] { 0, 1, 2 };
                    var pos = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
                    _ = LF_MeshOpt_Simplify(dst, ib, 3, pos, 3, 12, 3, 0.01f, 0, ref err);
                    _available = true;
                    LoadError = "";
                }
                catch (Exception ex)
                {
                    _available = false;
                    LoadError = ex.GetType().Name + ": " + ex.Message;
                }

                return _available.Value;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_Simplify(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint targetIndexCount,
            float targetError,
            uint options,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_SimplifySloppy(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint targetIndexCount,
            float targetError,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_SimplifySloppyLocked(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            byte[] vertexLock,
            uint targetIndexCount,
            float targetError,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_SimplifyWithAttributes(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            float[] vertexAttributes,
            uint vertexAttributesStrideBytes,
            float[] attributeWeights,
            uint attributeCount,
            uint targetIndexCount,
            float targetError,
            uint options,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_SimplifyWithAttributesLocked(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            float[] vertexAttributes,
            uint vertexAttributesStrideBytes,
            float[] attributeWeights,
            uint attributeCount,
            byte[] vertexLock,
            uint targetIndexCount,
            float targetError,
            uint options,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_SimplifyWithUpdate(
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            float[] vertexAttributes,
            uint vertexAttributesStrideBytes,
            float[] attributeWeights,
            uint attributeCount,
            byte[] vertexLock,
            uint targetIndexCount,
            float targetError,
            uint options,
            ref float resultError);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_OptimizeVertexCache(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            uint vertexCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_OptimizeVertexFetchRemap(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            uint vertexCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_RemapIndexBuffer(
            uint[] destination,
            uint[] indices,
            uint indexCount,
            uint[] remap);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_RemapVertexBuffer(
            byte[] destination,
            byte[] vertices,
            uint vertexCount,
            uint vertexSizeBytes,
            uint[] remap);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern float LF_MeshOpt_SimplifyScale(
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_GeneratePositionRemap(
            uint[] destination,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_BuildMeshletsBound(
            uint indexCount,
            uint maxVertices,
            uint maxTriangles);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_BuildMeshletsFlex(
            [In, Out] Meshlet[] meshlets,
            [In, Out] uint[] meshletVertices,
            [In, Out] byte[] meshletTriangles,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint maxVertices,
            uint minTriangles,
            uint maxTriangles,
            float coneWeight,
            float splitFactor);

        // Array marshalling of the meshlet table can copy back a single element.
        // The pointer entry writes the full table in place.
        [DllImport(DllName, EntryPoint = "LF_MeshOpt_BuildMeshletsFlex", CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_BuildMeshletsFlexPtr(
            Meshlet* meshlets,
            uint* meshletVertices,
            byte* meshletTriangles,
            uint* indices,
            uint indexCount,
            float* vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint maxVertices,
            uint minTriangles,
            uint maxTriangles,
            float coneWeight,
            float splitFactor);

        [DllImport(DllName, EntryPoint = "LF_MeshOpt_OptimizeMeshlet", CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_OptimizeMeshletPtr(
            uint* meshletVertices,
            byte* meshletTriangles,
            uint triangleCount,
            uint vertexCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_BuildMeshletsSpatial(
            [In, Out] Meshlet[] meshlets,
            [In, Out] uint[] meshletVertices,
            [In, Out] byte[] meshletTriangles,
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint maxVertices,
            uint minTriangles,
            uint maxTriangles,
            float fillWeight);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern Bounds LF_MeshOpt_ComputeClusterBounds(
            uint[] indices,
            uint indexCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_ExtractMeshletIndices(
            uint[] vertices,
            byte[] triangles,
            uint[] indices,
            uint indexCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LF_MeshOpt_OptimizeMeshlet(
            uint[] meshletVertices,
            byte[] meshletTriangles,
            uint triangleCount,
            uint vertexCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint LF_MeshOpt_PartitionClusters(
            uint[] destination,
            uint[] clusterIndices,
            uint totalIndexCount,
            uint[] clusterIndexCounts,
            uint clusterCount,
            float[] vertexPositions,
            uint vertexCount,
            uint vertexPositionsStrideBytes,
            uint targetPartitionSize);
    }
}
