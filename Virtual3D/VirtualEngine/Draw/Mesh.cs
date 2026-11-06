using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public class Mesh : IDisposable
    {
        private static int _nextMeshId = 1;
        public int MeshId { get; private set; }
        private int _vao;
        private int _vbo;
        private int _ebo;
        private int _instanceVbo;
        private int _indexCount;
        // Dedicated VAO for Visibility Pass - only float attribs, no integer bone indices
        private int _visVao;
        private int _visInstanceVbo;
        public Vertex[] Vertices { get; private set; }
        public uint[] Indices { get; private set; }
        public Virtual3D.Core.MeshBVH? BVH { get; private set; }
        public Virtual3D.Core.MeshBVH.GPUBVHNode[]? FlatBVH { get; private set; }
        public int[]? TriIndices { get; private set; }

        public Virtual3D.Core.BoundingBox LocalAABB { get; private set; }

        /// <summary>Generated LOD chain for static meshes (LOD0 is this mesh).</summary>
        public MeshLodGroup? LodGroup { get; set; }

        /// <summary>
        /// Optional ODO ("changlings") payload built from the LOD chain.
        /// Phase 1 uses this only for raster continuous LOD on static meshes.
        /// </summary>
        public OdoAsset? OdoAsset { get; set; }

        /// <summary>
        /// Diagnostic status describing the most recent ODO cook/build outcome for this mesh.
        /// Used to explain why a renderable is excluded from ODO at runtime.
        /// </summary>
        public string OdoBuildStatus { get; set; } = "uninitialized";

        /// <summary>Cluster meshlets plus optional Flux parents. Null until the raster path builds it.</summary>
        public ClusterLodAsset? ClusterLod { get; set; }

        /// <summary><see cref="GameRenderer.MeshletCookStamp"/> this mesh was last cooked or failed for.</summary>
        public int ClusterLodCookStamp { get; set; } = -1;

        internal readonly object ClusterLodGate = new();
        internal ClusterLodAsset? ClusterLodReady;
        internal int ClusterLodReadyStamp = -1;
        internal bool ClusterLodReadyFailed;
        internal int ClusterLodCookingStamp = -1;
        /// <summary>1 while the background cook is running. 0 once it has finished or never started.</summary>
        internal int ClusterLodCookActive;
        /// <summary>Why the last cook produced nothing. Empty when it has not failed.</summary>
        internal string ClusterLodFailReason = "";

        /// <summary>Build was attempted and produced nothing. Not retried until the cook stamp changes.</summary>
        public bool ClusterLodFailed { get; set; }

        /// <summary>Editor overlays (viewport grid, etc.) must not cast or register for shadow maps.</summary>
        public bool ExcludeFromShadows { get; set; }

        /// <summary>
        /// When true, raster prefers the host-visible imported VB (updated via Upsert) over the
        /// device-local global atlas — for per-frame CPU/GClass deformation without atlas GPU copies.
        /// </summary>
        public bool DynamicVertexStream { get; set; }

        /// <summary>Flag to indicate if this is a temporary interactive mesh that should be disposed after use.</summary>
        public bool IsInteractive { get; set; }

        public bool IsSkeletal
        {
            get
            {
                if (Vertices == null) return false;
                for (int i = 0; i < Vertices.Length; i++)
                {
                    var w = Vertices[i].BoneWeights;
                    if (w.X + w.Y + w.Z + w.W > 0.0f) return true;
                }
                return false;
            }
        }

        public int VertexCount => Vertices?.Length ?? 0;
        public int IndexCount => Indices?.Length ?? 0;
        public int TriangleCount => (Indices?.Length ?? 0) / 3;
        public Vector3 AABBMin => LocalAABB.Min;
        public Vector3 AABBMax => LocalAABB.Max;

        public Mesh(Vertex[] vertices, uint[] indices)
        {
            MeshId = _nextMeshId++;
            Vertices = vertices;
            Indices = indices;
            _indexCount = indices.Length;
            LocalAABB = ComputeAABB(vertices);

            if (!Renderer.IsVulkan)
            {
                // VAO
                _vao = GL.GenVertexArray();
                GL.BindVertexArray(_vao);

                // VBO
                _vbo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
                GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * Vertex.SizeInBytes, vertices, BufferUsageHint.StaticDraw);

                // EBO
                _ebo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
                GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(uint), indices, BufferUsageHint.StaticDraw);

                // Attributes
                int stride = Vertex.SizeInBytes;

                // Position
                GL.EnableVertexAttribArray(0);
                GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);

                // Normal (Packed in 10-10-10-2)
                GL.EnableVertexAttribArray(1);
                GL.VertexAttribPointer(1, 4, VertexAttribPointerType.UnsignedInt2101010Rev, true, stride, 12);

                // UV
                GL.EnableVertexAttribArray(2);
                GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, 16);

                // Tangent (Packed in 10-10-10-2)
                GL.EnableVertexAttribArray(3);
                GL.VertexAttribPointer(3, 4, VertexAttribPointerType.UnsignedInt2101010Rev, true, stride, 24);

                // Color (Packed RGBA8)
                GL.EnableVertexAttribArray(4);
                GL.VertexAttribPointer(4, 4, VertexAttribPointerType.UnsignedByte, true, stride, 28);

                // Bone Indices
                GL.EnableVertexAttribArray(5);
                GL.VertexAttribIPointer(5, 4, VertexAttribIntegerType.Int, stride, 32);

                // Bone Weights
                GL.EnableVertexAttribArray(6);
                GL.VertexAttribPointer(6, 4, VertexAttribPointerType.Float, false, stride, 48);

                // Instance VBO (Matrix4 = 64 bytes, 2 of them = 128 bytes per instance)
                _instanceVbo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
                // We just allocate it now, we will fill it dynamically in DrawInstanced
                // 7-10: aInstanceModel (mat4)
                for (int i = 0; i < 4; i++) {
                    GL.EnableVertexAttribArray(7 + i);
                    GL.VertexAttribPointer(7 + i, 4, VertexAttribPointerType.Float, false, 128, i * 16);
                    GL.VertexAttribDivisor(7 + i, 1);
                }
                // 11-14: aInstancePrevModel (mat4)
                for (int i = 0; i < 4; i++) {
                    GL.EnableVertexAttribArray(11 + i);
                    GL.VertexAttribPointer(11 + i, 4, VertexAttribPointerType.Float, false, 128, 64 + i * 16);
                    GL.VertexAttribDivisor(11 + i, 1);
                }

                // Unbind
                GL.BindVertexArray(0);
            }
        }

        public void SetPrebuiltBVH(Virtual3D.Core.MeshBVH.GPUBVHNode[] nodes, int[] triIndices)
        {
            FlatBVH = nodes;
            TriIndices = triIndices;
            
            // We don't have the original recursive tree, but the engine only uses the FlatBVH for GPU/Picking
            // and the TriIndices for lookup. We can mark BVH as 'loaded' by creating a shell if needed,
            // but for now, the flat data is sufficient for rendering and picking.
        }

        /// <summary>
        /// Replace CPU vertex/index data while keeping the same <see cref="MeshId"/> (editor overlays).
        /// Caller must re-upload GPU buffers (Vulkan Upsert / DX12 UpsertMeshGpu).
        /// </summary>
        public void ReplaceGeometry(Vertex[] vertices, uint[] indices)
        {
            Vertices = vertices ?? Array.Empty<Vertex>();
            Indices = indices ?? Array.Empty<uint>();
            _indexCount = Indices.Length;
            LocalAABB = ComputeAABB(Vertices);
            BVH = null;
            FlatBVH = null;
            TriIndices = null;
            _meshletCullSpheres = null;
            _meshletCullSpheresBuilt = false;
        }

        /// <summary>
        /// Soft cap on meshlet spheres uploaded for GPU instance cull (Hi-Z / frustum).
        /// </summary>
        public const int MaxMeshletCullSpheres = 24;
        public const int MeshletCullMinTriangles = 256;

        private Vector4[]? _meshletCullSpheres;
        private bool _meshletCullSpheresBuilt;

        /// <summary>
        /// Local-space meshlet spheres for tighter GPU cull than the mesh AABB.
        /// Empty when the mesh is small or meshoptimizer is unavailable.
        /// </summary>
        public ReadOnlySpan<Vector4> GetMeshletCullSpheres()
        {
            EnsureMeshletCullSpheres();
            return _meshletCullSpheres ?? ReadOnlySpan<Vector4>.Empty;
        }

        private void EnsureMeshletCullSpheres()
        {
            if (_meshletCullSpheresBuilt)
                return;
            _meshletCullSpheresBuilt = true;
            _meshletCullSpheres = null;

            if (TriangleCount < MeshletCullMinTriangles || !MeshOptNative.IsAvailable)
                return;

            try
            {
                uint indexCount = (uint)Indices.Length;
                uint vertexCount = (uint)Vertices.Length;
                if (indexCount < 3 || vertexCount == 0)
                    return;

                var positions = new float[vertexCount * 3];
                for (int i = 0; i < Vertices.Length; i++)
                {
                    var p = Vertices[i].Position;
                    positions[i * 3 + 0] = p.X;
                    positions[i * 3 + 1] = p.Y;
                    positions[i * 3 + 2] = p.Z;
                }

                const uint maxVerts = 64;
                const uint maxTris = 64;
                // meshopt_buildMeshletsFlex expects triangle limits divisible by 4.
                const uint minTris = 32;
                uint bound = MeshOptNative.LF_MeshOpt_BuildMeshletsBound(indexCount, maxVerts, maxTris);
                if (bound == 0)
                    return;

                var meshlets = new MeshOptNative.Meshlet[Math.Max(bound, 1u)];
                var meshletVertices = new uint[Math.Max(indexCount, 1u)];
                var meshletTriangles = new byte[Math.Max(indexCount, 1u)];
                uint meshletCount = MeshOptNative.LF_MeshOpt_BuildMeshletsFlex(
                    meshlets,
                    meshletVertices,
                    meshletTriangles,
                    Indices,
                    indexCount,
                    positions,
                    vertexCount,
                    12,
                    maxVerts,
                    minTris,
                    maxTris,
                    0.0f,
                    0.5f);

                if (meshletCount == 0)
                    return;

                int keep = (int)Math.Min(meshletCount, (uint)MaxMeshletCullSpheres);
                // When there are more meshlets than the soft cap, keep a uniform subsample
                // so distant clusters still represent the mesh silhouette.
                float step = meshletCount > (uint)keep ? (float)meshletCount / keep : 1f;
                var spheres = new Vector4[keep];
                int written = 0;
                for (int s = 0; s < keep; s++)
                {
                    int meshletIndex = Math.Min((int)(s * step), (int)meshletCount - 1);
                    var meshlet = meshlets[meshletIndex];
                    int triBytes = (int)meshlet.TriangleCount * 3;
                    if (meshlet.TriangleCount == 0 || meshlet.VertexCount == 0)
                        continue;

                    var localIndices = new uint[triBytes];
                    var localPositions = new float[meshlet.VertexCount * 3];
                    for (int v = 0; v < meshlet.VertexCount; v++)
                    {
                        uint src = meshletVertices[(int)meshlet.VertexOffset + v];
                        localPositions[v * 3 + 0] = positions[src * 3 + 0];
                        localPositions[v * 3 + 1] = positions[src * 3 + 1];
                        localPositions[v * 3 + 2] = positions[src * 3 + 2];
                    }
                    for (int t = 0; t < triBytes; t++)
                        localIndices[t] = meshletTriangles[(int)meshlet.TriangleOffset + t];

                    var bounds = MeshOptNative.LF_MeshOpt_ComputeClusterBounds(
                        localIndices,
                        (uint)triBytes,
                        localPositions,
                        meshlet.VertexCount,
                        12);
                    spheres[written++] = new Vector4(bounds.CenterX, bounds.CenterY, bounds.CenterZ, MathF.Max(bounds.Radius, 1e-4f));
                }

                if (written > 0)
                {
                    if (written != spheres.Length)
                        Array.Resize(ref spheres, written);
                    _meshletCullSpheres = spheres;
                }
            }
            catch
            {
                _meshletCullSpheres = null;
            }
        }

        /// <summary>Recompute bounds from the CPU <see cref="Vertices"/> copy.</summary>
        public void RecomputeBounds() => LocalAABB = ComputeAABB(Vertices);

        /// <summary>
        /// Refresh bounds from a position array without touching <see cref="Vertices"/>. Used by the per-frame
        /// deformation fast path, which writes positions straight to the GPU buffer.
        /// </summary>
        public void SetLocalBoundsFromPositions(Vector3[] positions)
        {
            if (positions == null || positions.Length == 0)
                return;
            Vector3 min = positions[0];
            Vector3 max = positions[0];
            for (int i = 1; i < positions.Length; i++)
            {
                min = Vector3.ComponentMin(min, positions[i]);
                max = Vector3.ComponentMax(max, positions[i]);
            }
            LocalAABB = new Virtual3D.Core.BoundingBox(min, max);
        }

        private static Virtual3D.Core.BoundingBox ComputeAABB(Vertex[] vertices)
        {
            if (vertices == null || vertices.Length == 0)
                return new Virtual3D.Core.BoundingBox(Vector3.Zero, Vector3.Zero);

            Vector3 min = vertices[0].Position;
            Vector3 max = vertices[0].Position;
            for (int i = 1; i < vertices.Length; i++)
            {
                min = Vector3.ComponentMin(min, vertices[i].Position);
                max = Vector3.ComponentMax(max, vertices[i].Position);
            }
            return new Virtual3D.Core.BoundingBox(min, max);
        }

        public void EnsureBVH()
        {
            if (BVH != null || FlatBVH != null) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int triCount = Indices.Length / 3;

            // Modern engine settings: Use hierarchical BVH for > 2,000 tris. 
            // This ensures O(log N) performance for high-poly models, while
            // keeping small meshes in a simple 'Flat' (Brute Force) single-node leaf.
            bool useHierarchy = triCount >= 2000;

            BVH = new Virtual3D.Core.MeshBVH(Vertices, Indices, useHierarchy);
            FlatBVH = BVH.Flatten();
            TriIndices = BVH.GetTriIndices();
            sw.Stop();
            
            int nodeCount = BVH.GetNodeCount();
            int leafCount = BVH.GetLeafCount();
            double avg = leafCount > 0 ? (triCount / (double)leafCount) : 0;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[BLAS] Built {(useHierarchy ? "Hierarchical" : "Flat")} BVH for Mesh {MeshId} in {sw.Elapsed.TotalMilliseconds:F4}ms");
            Console.WriteLine($"       Tris: {triCount}, Nodes: {nodeCount}, Avg Tris/Leaf: {avg:F1}");
        }

        public PrimitiveType PrimitiveType { get; set; } = PrimitiveType.Triangles;

        public void Draw()
        {
            GL.BindVertexArray(_vao);
            GL.DrawElements(PrimitiveType, _indexCount, DrawElementsType.UnsignedInt, 0);
            GL.BindVertexArray(0);
        }

        public void DrawInstanced(Matrix4[] models, Matrix4[] prevModels, int count)
        {
            if (count == 0) return;
            
            // Interleave models and prevModels into a single float array for fast upload
            // Each instance takes 32 floats (2 * mat4)
            float[] instanceData = new float[count * 32];
            for (int i = 0; i < count; i++)
            {
                int offset = i * 32;
                
                // Model matrix
                instanceData[offset + 0] = models[i].M11; instanceData[offset + 1] = models[i].M12; instanceData[offset + 2] = models[i].M13; instanceData[offset + 3] = models[i].M14;
                instanceData[offset + 4] = models[i].M21; instanceData[offset + 5] = models[i].M22; instanceData[offset + 6] = models[i].M23; instanceData[offset + 7] = models[i].M24;
                instanceData[offset + 8] = models[i].M31; instanceData[offset + 9] = models[i].M32; instanceData[offset + 10] = models[i].M33; instanceData[offset + 11] = models[i].M34;
                instanceData[offset + 12] = models[i].M41; instanceData[offset + 13] = models[i].M42; instanceData[offset + 14] = models[i].M43; instanceData[offset + 15] = models[i].M44;

                // PrevModel matrix
                instanceData[offset + 16] = prevModels[i].M11; instanceData[offset + 17] = prevModels[i].M12; instanceData[offset + 18] = prevModels[i].M13; instanceData[offset + 19] = prevModels[i].M14;
                instanceData[offset + 20] = prevModels[i].M21; instanceData[offset + 21] = prevModels[i].M22; instanceData[offset + 22] = prevModels[i].M23; instanceData[offset + 23] = prevModels[i].M24;
                instanceData[offset + 24] = prevModels[i].M31; instanceData[offset + 25] = prevModels[i].M32; instanceData[offset + 26] = prevModels[i].M33; instanceData[offset + 27] = prevModels[i].M34;
                instanceData[offset + 28] = prevModels[i].M41; instanceData[offset + 29] = prevModels[i].M42; instanceData[offset + 30] = prevModels[i].M43; instanceData[offset + 31] = prevModels[i].M44;
            }

            GL.BindVertexArray(_vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, instanceData.Length * sizeof(float), instanceData, BufferUsageHint.StreamDraw);

            // Re-set pointers for instance attributes to be safe with some drivers (mat4 + mat4 = 8 slots)
            for (int i = 0; i < 8; i++) {
                GL.EnableVertexAttribArray(7 + i);
                GL.VertexAttribPointer(7 + i, 4, VertexAttribPointerType.Float, false, 128, i * 16);
                GL.VertexAttribDivisor(7 + i, 1);
            }

            GL.DrawElementsInstanced(PrimitiveType, _indexCount, DrawElementsType.UnsignedInt, (IntPtr)0, count);
            GL.BindVertexArray(0);
        }

        /// <summary>
        /// Draw instanced using a dedicated vis-pass VAO that contains only float attributes.
        /// Required for AMD hardware: having VertexAttribIPointer (bone indices at loc 5) enabled
        /// in the main VAO causes GL_INVALID_OPERATION when drawing to an integer-format FBO (R32UI).
        /// </summary>
        public void DrawInstancedVisibility(Matrix4[] models, int count)
        {
            if (count == 0) return;

            // Lazy-create a minimal VAO: position (loc 0) + instance model matrix (loc 7-10) only
            if (_visVao == 0)
            {
                _visVao = GL.GenVertexArray();
                GL.BindVertexArray(_visVao);

                // Reuse the existing VBO and EBO
                GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);

                int stride = Vertex.SizeInBytes;
                // Position only (loc 0)
                GL.EnableVertexAttribArray(0);
                GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);

                // Instance VBO for model matrix (mat4 = 4x vec4, locs 7-10)
                _visInstanceVbo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ArrayBuffer, _visInstanceVbo);
                for (int i = 0; i < 4; i++) {
                    GL.EnableVertexAttribArray(7 + i);
                    GL.VertexAttribPointer(7 + i, 4, VertexAttribPointerType.Float, false, 64, i * 16);
                    GL.VertexAttribDivisor(7 + i, 1);
                }

                GL.BindVertexArray(0);
            }

            // Upload model matrices (16 floats each)
            float[] instanceData = new float[count * 16];
            for (int i = 0; i < count; i++)
            {
                int o = i * 16;
                instanceData[o+ 0]=models[i].M11; instanceData[o+ 1]=models[i].M12; instanceData[o+ 2]=models[i].M13; instanceData[o+ 3]=models[i].M14;
                instanceData[o+ 4]=models[i].M21; instanceData[o+ 5]=models[i].M22; instanceData[o+ 6]=models[i].M23; instanceData[o+ 7]=models[i].M24;
                instanceData[o+ 8]=models[i].M31; instanceData[o+ 9]=models[i].M32; instanceData[o+10]=models[i].M33; instanceData[o+11]=models[i].M34;
                instanceData[o+12]=models[i].M41; instanceData[o+13]=models[i].M42; instanceData[o+14]=models[i].M43; instanceData[o+15]=models[i].M44;
            }

            GL.BindVertexArray(_visVao);
            
            // Explicitly ensure EBO and VBO are bound. Core profile DrawElements will throw InvalidOperation if EBO is missing.
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);

            GL.BindBuffer(BufferTarget.ArrayBuffer, _visInstanceVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, instanceData.Length * sizeof(float), instanceData, BufferUsageHint.StreamDraw);
            
            GL.DrawElementsInstanced(PrimitiveType, _indexCount, DrawElementsType.UnsignedInt, (IntPtr)0, count);
            GL.BindVertexArray(0);
        }

        public void Dispose()
        {
            OdoAsset?.DisposeOwnedMeshes(this);
            OdoAsset = null;

            if (!Renderer.IsVulkan)
            {
                GL.DeleteBuffer(_vbo);
                GL.DeleteBuffer(_ebo);
                GL.DeleteBuffer(_instanceVbo);
                GL.DeleteVertexArray(_vao);
                if (_visVao != 0) { GL.DeleteVertexArray(_visVao); GL.DeleteBuffer(_visInstanceVbo); }
            }
        }

        /// <summary>
        /// Flat XZ grid mesh (Y up). <paramref name="segmentsX"/>/<paramref name="segmentsZ"/> are
        /// quad counts — vertex count is (segmentsX+1)×(segmentsZ+1).
        /// </summary>
        public static Mesh CreateGrid(int segmentsX = 16, int segmentsZ = 16, float sizeX = 6f, float sizeZ = 6f)
        {
            segmentsX = Math.Max(1, segmentsX);
            segmentsZ = Math.Max(1, segmentsZ);
            int vx = segmentsX + 1;
            int vz = segmentsZ + 1;
            var vertices = new Vertex[vx * vz];
            float hx = sizeX * 0.5f;
            float hz = sizeZ * 0.5f;
            for (int z = 0; z < vz; z++)
            {
                float v = (float)z / segmentsZ;
                float pz = -hz + v * sizeZ;
                for (int x = 0; x < vx; x++)
                {
                    float u = (float)x / segmentsX;
                    float px = -hx + u * sizeX;
                    vertices[z * vx + x] = new Vertex(
                        new Vector3(px, 0f, pz),
                        Vector3.UnitY,
                        new Vector2(u, v),
                        Vector3.UnitX,
                        Vector4.One);
                }
            }

            var indices = new uint[segmentsX * segmentsZ * 6];
            int ii = 0;
            for (int z = 0; z < segmentsZ; z++)
            {
                for (int x = 0; x < segmentsX; x++)
                {
                    uint i0 = (uint)(z * vx + x);
                    uint i1 = i0 + 1;
                    uint i2 = (uint)((z + 1) * vx + x);
                    uint i3 = i2 + 1;
                    // CCW from +Y (Vulkan FrontFace=CCW).
                    indices[ii++] = i0; indices[ii++] = i2; indices[ii++] = i1;
                    indices[ii++] = i1; indices[ii++] = i2; indices[ii++] = i3;
                }
            }

            return new Mesh(vertices, indices);
        }

        /// <summary>
        /// Overwrite vertex positions in place (same MeshId). Caller must re-upload GPU buffers.
        /// Mutates the existing <see cref="Vertices"/> array (no realloc) and refreshes AABB.
        /// </summary>
        public void SetVertexPositions(Vector3[] positions)
        {
            if (positions == null || positions.Length != Vertices.Length)
                throw new ArgumentException("positions length must match Vertices.Length", nameof(positions));
            var verts = Vertices;
            for (int i = 0; i < verts.Length; i++)
                verts[i].Position = positions[i];
            LocalAABB = ComputeAABB(verts);
        }

        /// <summary>
        /// Apply packed std430 xyz(w) (stride typically 16) into vertex positions. Same MeshId.
        /// Does not upload — call <see cref="CommitDynamicVertexStream"/> when the GPU should see it.
        /// </summary>
        public void SetVertexPositionsFromPacked(byte[] data, int count, int stride = 16)
        {
            if (data == null || stride < 12)
                throw new ArgumentException("packed positions require stride >= 12", nameof(stride));
            var verts = Vertices;
            int n = Math.Min(count, verts.Length);
            n = Math.Min(n, data.Length / stride);
            for (int i = 0; i < n; i++)
            {
                int o = i * stride;
                verts[i].Position = new Vector3(
                    BitConverter.ToSingle(data, o),
                    BitConverter.ToSingle(data, o + 4),
                    BitConverter.ToSingle(data, o + 8));
            }
            LocalAABB = ComputeAABB(verts);
        }

        /// <summary>Obsolete name — use <see cref="SetVertexPositionsFromPacked"/>.</summary>
        public void SetVertexPositionsFromVec4Bytes(byte[] data, int count, int stride = 16) =>
            SetVertexPositionsFromPacked(data, count, stride);

        /// <summary>
        /// Mark <see cref="DynamicVertexStream"/> and upload the host-visible VB (Vulkan Upsert).
        /// Project-wide path for per-frame deformation (CPU, compute write buffers, tools).
        /// </summary>
        public void CommitDynamicVertexStream()
        {
            DynamicVertexStream = true;
            var rt = VulkanRTManager.Current;
            if (rt == null)
                return;
            rt.GetOrImportMesh(this);
            rt.UpsertImportedMesh(this);
        }

        /// <summary>
        /// Set positions from a packed xyz(w) buffer and commit the dynamic vertex stream.
        /// </summary>
        public void ApplyDynamicVertexPositionsPacked(byte[] data, int count, int stride = 16)
        {
            SetVertexPositionsFromPacked(data, count, stride);
            CommitDynamicVertexStream();
        }

        /// <summary>
        /// Set positions from Vector3[] and commit the dynamic vertex stream.
        /// </summary>
        public void ApplyDynamicVertexPositions(Vector3[] positions)
        {
            SetVertexPositions(positions);
            CommitDynamicVertexStream();
        }

        static Vector4 UnpackColor(uint packed)
        {
            float r = (packed & 255u) / 255f;
            float g = ((packed >> 8) & 255u) / 255f;
            float b = ((packed >> 16) & 255u) / 255f;
            float a = ((packed >> 24) & 255u) / 255f;
            return new Vector4(r, g, b, a);
        }

        /// <summary>
        /// Pick UV-sphere segments/rings so triangle count ≈ <paramref name="targetTriangleCount"/>.
        /// Tris = segments × rings × 2.
        /// </summary>
        public static void ChooseUvSphereDivisions(int targetTriangleCount, out int segments, out int rings)
        {
            int tris = Math.Max(8, targetTriangleCount);
            int side = (int)MathF.Ceiling(MathF.Sqrt(tris * 0.5f));
            segments = Math.Max(3, side);
            rings = Math.Max(3, side);
        }

        /// <summary>
        /// UV sphere (lat/long). Triangle count = <paramref name="segments"/> × <paramref name="rings"/> × 2.
        /// Use <see cref="ChooseUvSphereDivisions"/> for a target face count (e.g. 20 000).
        /// </summary>
        public static Mesh CreateUvSphere(float radius = 0.5f, int segments = 32, int rings = 16)
        {
            segments = Math.Max(3, segments);
            rings = Math.Max(3, rings);
            int vertCount = (rings + 1) * (segments + 1);
            var vertices = new Vertex[vertCount];
            int vi = 0;
            for (int r = 0; r <= rings; r++)
            {
                float phi = MathF.PI * r / rings;
                float sinPhi = MathF.Sin(phi);
                float cosPhi = MathF.Cos(phi);
                for (int s = 0; s <= segments; s++)
                {
                    float theta = 2f * MathF.PI * s / segments;
                    float sinTheta = MathF.Sin(theta);
                    float cosTheta = MathF.Cos(theta);
                    Vector3 normal = new Vector3(sinPhi * cosTheta, cosPhi, sinPhi * sinTheta);
                    Vector3 position = normal * radius;
                    Vector2 uv = new Vector2((float)s / segments, (float)r / rings);
                    Vector3 tangent = new Vector3(-sinTheta, 0f, cosTheta);
                    tangent -= normal * Vector3.Dot(normal, tangent);
                    float tanLenSq = tangent.LengthSquared;
                    if (tanLenSq > 1e-10f)
                        tangent /= MathF.Sqrt(tanLenSq);
                    else
                        tangent = MathF.Abs(normal.Y) < 0.999f
                            ? Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal))
                            : Vector3.UnitX;
                    vertices[vi++] = new Vertex(position, normal, uv, tangent, Vector4.One);
                }
            }

            var indices = new uint[rings * segments * 6];
            int ii = 0;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segments; s++)
                {
                    uint i0 = (uint)(r * (segments + 1) + s);
                    uint i1 = i0 + 1;
                    uint i2 = (uint)((r + 1) * (segments + 1) + s);
                    uint i3 = i2 + 1;
                    indices[ii++] = i0; indices[ii++] = i1; indices[ii++] = i2;
                    indices[ii++] = i1; indices[ii++] = i3; indices[ii++] = i2;
                }
            }

            return new Mesh(vertices, indices);
        }

        /// <summary>UV sphere with about <paramref name="targetTriangleCount"/> triangles.</summary>
        public static Mesh CreateUvSphereTargetFaces(float radius, int targetTriangleCount)
        {
            ChooseUvSphereDivisions(targetTriangleCount, out int segments, out int rings);
            return CreateUvSphere(radius, segments, rings);
        }

        // -----------------------------------------------------------------------
        // Icosphere factory for light volumes
        // Produces a unit sphere (radius = 1) centered at the origin.
        // Scale it to the light's Range in the vertex shader.
        // subdivisions=2 gives 320 triangles — plenty of curvature for culling.
        // -----------------------------------------------------------------------
        public static Mesh CreateIcoSphere(int subdivisions = 2)
        {
            // Golden ratio
            float phi = (1f + MathF.Sqrt(5f)) / 2f;

            // 12 vertices of a unit icosahedron
            var positions = new System.Collections.Generic.List<Vector3>
            {
                Vector3.Normalize(new Vector3(-1,  phi,  0)),
                Vector3.Normalize(new Vector3( 1,  phi,  0)),
                Vector3.Normalize(new Vector3(-1, -phi,  0)),
                Vector3.Normalize(new Vector3( 1, -phi,  0)),
                Vector3.Normalize(new Vector3( 0, -1,  phi)),
                Vector3.Normalize(new Vector3( 0,  1,  phi)),
                Vector3.Normalize(new Vector3( 0, -1, -phi)),
                Vector3.Normalize(new Vector3( 0,  1, -phi)),
                Vector3.Normalize(new Vector3( phi,  0, -1)),
                Vector3.Normalize(new Vector3( phi,  0,  1)),
                Vector3.Normalize(new Vector3(-phi,  0, -1)),
                Vector3.Normalize(new Vector3(-phi,  0,  1)),
            };

            // 20 faces of the icosahedron
            var indices = new System.Collections.Generic.List<int>
            {
                0,11, 5,  0, 5, 1,  0, 1, 7,  0, 7,10,  0,10,11,
                1, 5, 9,  5,11, 4, 11,10, 2, 10, 7, 6,  7, 1, 8,
                3, 9, 4,  3, 4, 2,  3, 2, 6,  3, 6, 8,  3, 8, 9,
                4, 9, 5,  2, 4,11,  6, 2,10,  8, 6, 7,  9, 8, 1,
            };

            // Subdivide
            var midCache = new System.Collections.Generic.Dictionary<long, int>();
            int GetMid(int a, int b)
            {
                long key = (long)Math.Min(a, b) << 32 | (uint)Math.Max(a, b);
                if (midCache.TryGetValue(key, out int idx)) return idx;
                var mid = Vector3.Normalize((positions[a] + positions[b]) * 0.5f);
                positions.Add(mid);
                midCache[key] = positions.Count - 1;
                return positions.Count - 1;
            }

            for (int s = 0; s < subdivisions; s++)
            {
                var next = new System.Collections.Generic.List<int>(indices.Count * 4);
                for (int i = 0; i < indices.Count; i += 3)
                {
                    int v0 = indices[i], v1 = indices[i + 1], v2 = indices[i + 2];
                    int m01 = GetMid(v0, v1), m12 = GetMid(v1, v2), m20 = GetMid(v2, v0);
                    next.AddRange(new[] { v0, m01, m20,  v1, m12, m01,  v2, m20, m12,  m01, m12, m20 });
                }
                indices = next;
                midCache.Clear();
            }

            // Convert to Vertex[] (normals = position on unit sphere; UVs not needed for light volumes)
            var verts = new Vertex[positions.Count];
            for (int i = 0; i < positions.Count; i++)
            {
                Vector3 p = positions[i];
                verts[i] = new Vertex(p, p, new Vector2(0, 0), Vector3.UnitX, Vector4.One);
            }

            var uints = new uint[indices.Count];
            for (int i = 0; i < indices.Count; i++) uints[i] = (uint)indices[i];

            return new Mesh(verts, uints);
        }
        public static Mesh CreateCube()
        {
            var vertices = new Vertex[]
            {
                // Front face
                new Vertex(new Vector3(-0.5f, -0.5f,  0.5f), Vector3.UnitZ, new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f, -0.5f,  0.5f), Vector3.UnitZ, new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f,  0.5f), Vector3.UnitZ, new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-0.5f,  0.5f,  0.5f), Vector3.UnitZ, new Vector2(0, 1), Vector3.UnitX, Vector4.One),
                // Back face
                new Vertex(new Vector3(-0.5f, -0.5f, -0.5f), -Vector3.UnitZ, new Vector2(1, 0), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-0.5f,  0.5f, -0.5f), -Vector3.UnitZ, new Vector2(1, 1), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f, -0.5f), -Vector3.UnitZ, new Vector2(0, 1), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f, -0.5f, -0.5f), -Vector3.UnitZ, new Vector2(0, 0), -Vector3.UnitX, Vector4.One),
                // Top face
                new Vertex(new Vector3(-0.5f,  0.5f, -0.5f), Vector3.UnitY, new Vector2(0, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-0.5f,  0.5f,  0.5f), Vector3.UnitY, new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f,  0.5f), Vector3.UnitY, new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f, -0.5f), Vector3.UnitY, new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                // Bottom face
                new Vertex(new Vector3(-0.5f, -0.5f, -0.5f), -Vector3.UnitY, new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f, -0.5f, -0.5f), -Vector3.UnitY, new Vector2(0, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( 0.5f, -0.5f,  0.5f), -Vector3.UnitY, new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-0.5f, -0.5f,  0.5f), -Vector3.UnitY, new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                // Right face
                new Vertex(new Vector3( 0.5f, -0.5f, -0.5f), Vector3.UnitX, new Vector2(1, 0), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f, -0.5f), Vector3.UnitX, new Vector2(1, 1), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( 0.5f,  0.5f,  0.5f), Vector3.UnitX, new Vector2(0, 1), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( 0.5f, -0.5f,  0.5f), Vector3.UnitX, new Vector2(0, 0), -Vector3.UnitZ, Vector4.One),
                // Left face
                new Vertex(new Vector3(-0.5f, -0.5f, -0.5f), -Vector3.UnitX, new Vector2(0, 0), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-0.5f, -0.5f,  0.5f), -Vector3.UnitX, new Vector2(1, 0), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-0.5f,  0.5f,  0.5f), -Vector3.UnitX, new Vector2(1, 1), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-0.5f,  0.5f, -0.5f), -Vector3.UnitX, new Vector2(0, 1), Vector3.UnitZ, Vector4.One),
            };

            var indices = new uint[]
            {
                0, 1, 2, 2, 3, 0,
                4, 5, 6, 6, 7, 4,
                8, 9, 10, 10, 11, 8,
                12, 13, 14, 14, 15, 12,
                16, 17, 18, 18, 19, 16,
                20, 21, 22, 22, 23, 20
            };

            return new Mesh(vertices, indices);
        }
    }
}
