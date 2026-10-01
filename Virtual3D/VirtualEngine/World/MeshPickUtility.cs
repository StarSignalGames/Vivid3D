using OpenTK.Mathematics;
using System;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Shared mesh raycast helpers for editor picking. Skeletal meshes are tested against
    /// their current posed vertices (animation / blend space) in model-root space.
    /// </summary>
    public static class MeshPickUtility
    {
        private const int MaxShaderBones = 100;
        private const float BroadPhasePad = 0.02f;

        public static GraphNode GetPickRoot(NodeComponent comp)
        {
            if (comp is SkeletalMeshComponent sk)
            {
                if (sk.ModelRoot != null)
                    return sk.ModelRoot;
                if (sk.Owner != null)
                    return ResolveModelRoot(sk) ?? sk.Owner;
            }

            return comp.Owner!;
        }

        public static Matrix4 GetPickWorldMatrix(NodeComponent comp) =>
            GetPickRoot(comp).WorldMatrix;

        /// <summary>
        /// Scene node to select when a skeletal mesh is clicked. Mesh components often live on
        /// leaf nodes (e.g. Ch24) that do not drive the rig; prefer the owning GameNode
        /// (TestAgent) or the Armature under the model root.
        /// </summary>
        public static GraphNode ResolveSelectionNode(NodeComponent comp)
        {
            if (comp is SkeletalMeshComponent sk)
                return ResolveSkeletalSelectionNode(sk);

            // Mesh comps on children of a NodeInstance should select the instance root.
            for (GraphNode? walk = comp.Owner; walk != null; walk = walk.Parent as GraphNode)
            {
                if (walk is NodeInstance ni)
                    return ni;
            }

            return comp.Owner!;
        }

        public static GraphNode ResolveSkeletalSelectionNode(SkeletalMeshComponent sk)
        {
            GraphNode? modelRoot = sk.ModelRoot ?? ResolveModelRoot(sk);

            if (sk.Owner == null)
            {
                if (modelRoot == null)
                    return new GraphNode();
                return FindChildByName(modelRoot, "Armature") ?? modelRoot;
            }

            // Scene object (e.g. TestAgent : GameNode) — moving this relocates the whole character.
            // NodeInstance roots (Array copies) should likewise be selected as a unit.
            for (GraphNode? walk = sk.Owner; walk != null; walk = walk.Parent as GraphNode)
            {
                if (walk is NodeInstance ni)
                    return ni;
                if (walk is GameNode)
                    return walk;
            }

            if (modelRoot != null)
            {
                GraphNode? armature = FindChildByName(modelRoot, "Armature");
                if (armature != null)
                    return armature;

                return modelRoot;
            }

            return sk.Owner;
        }

        private static GraphNode? FindChildByName(GraphNode parent, string name)
        {
            foreach (var child in parent.Children)
            {
                if (child is not GraphNode gn)
                    continue;
                if (string.Equals(gn.Name, name, StringComparison.OrdinalIgnoreCase))
                    return gn;
            }
            return null;
        }

        public static void EnsurePickSetup(SkeletalMeshComponent sk)
        {
            if (sk.Owner == null || sk.Skeleton == null)
                return;

            sk.ModelRoot ??= ResolveModelRoot(sk);
            if (sk.ModelRoot == null)
                return;

            if (sk.BoneNodes == null || sk.BoneNodes.Count == 0)
            {
                sk.BoneNodes = new Dictionary<int, GraphNode>();
                ModelImporter.LinkBoneNodes(sk.ModelRoot, sk.Skeleton, sk.BoneNodes);
            }
        }

        private static void RefreshBoneWorldTransforms(SkeletalMeshComponent sk)
        {
            if (sk.Owner?.Graph == null)
                return;

            foreach (var r in sk.Owner.Graph.Roots)
                r.UpdateWorldTransform(Matrix4.Identity);
        }

        public static GraphNode? ResolveModelRoot(SkeletalMeshComponent sk)
        {
            if (sk.ModelRoot != null)
                return sk.ModelRoot;

            GraphNode? node = sk.Owner;
            while (node != null)
            {
                if (node.Parent is GameNode)
                    return node;
                node = node.Parent as GraphNode;
            }

            node = sk.Owner;
            while (node?.Parent is GraphNode parent)
                node = parent;
            return node;
        }

        /// <summary>Matches skinning.comp: blended bone matrix then transform (CullMode.None rendering).</summary>
        public static Vector3 SkinPosition(in Vertex v, SkeletalMeshComponent sk)
        {
            Matrix4[] bones = sk.BoneMatrices;
            Matrix4 skinMat = Matrix4.Zero;

            AccumulateSkinMatrix(ref skinMat, bones, v.BoneIndices.X, v.BoneWeights.X);
            AccumulateSkinMatrix(ref skinMat, bones, v.BoneIndices.Y, v.BoneWeights.Y);
            AccumulateSkinMatrix(ref skinMat, bones, v.BoneIndices.Z, v.BoneWeights.Z);
            AccumulateSkinMatrix(ref skinMat, bones, v.BoneIndices.W, v.BoneWeights.W);

            float skinWeight = v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W;
            if (skinWeight <= 0f)
                return v.Position;

            // OpenTK Matrix4 is row-vector (v * M). GPU uploads that memory as GLSL mat4
            // columns, so skinning.comp `skinMat * vec4(pos)` is OpenTK `pos * skinMat`.
            // `skinMat * Vector4` is the transpose and shifts the pick mesh in XZ.
            return Vector3.TransformPosition(v.Position, skinMat);
        }

        /// <summary>Blended bone matrix used by <see cref="SkinPosition"/>, or identity if unweighted.</summary>
        public static bool TryGetSkinMatrix(in Vertex v, SkeletalMeshComponent sk, out Matrix4 skinMat)
        {
            skinMat = Matrix4.Identity;
            Matrix4[] bones = sk.BoneMatrices;
            if (bones == null || bones.Length == 0)
                return false;

            Matrix4 sum = Matrix4.Zero;
            AccumulateSkinMatrix(ref sum, bones, v.BoneIndices.X, v.BoneWeights.X);
            AccumulateSkinMatrix(ref sum, bones, v.BoneIndices.Y, v.BoneWeights.Y);
            AccumulateSkinMatrix(ref sum, bones, v.BoneIndices.Z, v.BoneWeights.Z);
            AccumulateSkinMatrix(ref sum, bones, v.BoneIndices.W, v.BoneWeights.W);

            float skinWeight = v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W;
            if (skinWeight <= 0f)
                return false;

            skinMat = sum;
            return true;
        }

        private static void AccumulateSkinMatrix(ref Matrix4 sum, Matrix4[] bones, int index, float weight)
        {
            // Match skinning.comp: zero weight contributes nothing; non-zero uses bones[index].
            if (weight == 0f || index < 0 || index >= MaxShaderBones || index >= bones.Length)
                return;

            sum += bones[index] * weight;
        }

        public static Vector3[] BuildPosedVertices(SkeletalMeshComponent sk, Mesh mesh)
        {
            EnsurePickSetup(sk);
            // Bone locals may have been written by BlendSpacePlayer / Animator this frame.
            RefreshBoneWorldTransforms(sk);
            sk.UpdateBoneMatrices();

            var posed = new Vector3[mesh.Vertices.Length];
            for (int i = 0; i < mesh.Vertices.Length; i++)
                posed[i] = SkinPosition(mesh.Vertices[i], sk);
            return posed;
        }

        public static Vector3[] BuildPosedVerticesWorld(SkeletalMeshComponent sk, Mesh mesh)
        {
            Matrix4 rootWorld = GetPickWorldMatrix(sk);

            // CPU BoneMatrices match skinning.comp. GPU pick readback is bind-pose or a
            // frame behind (editor clicks do not wait on the in-flight copy).
            if (MeshPickDebug.TraceActive)
                MeshPickDebug.Line("Pick mesh source: CPU BoneMatrices (posed, model-root → world)");

            Vector3[] posedRoot = BuildPosedVertices(sk, mesh);
            var posedWorld = new Vector3[posedRoot.Length];
            for (int i = 0; i < posedRoot.Length; i++)
                posedWorld[i] = Vector3.TransformPosition(posedRoot[i], rootWorld);

            LogPosedWorldAabbIfTracing(posedWorld);
            return posedWorld;
        }

        private static void LogPosedWorldAabbIfTracing(Vector3[] posedWorld)
        {
            if (!MeshPickDebug.TraceActive || posedWorld.Length == 0)
                return;

            Vector3 wMin = posedWorld[0], wMax = posedWorld[0];
            for (int i = 1; i < posedWorld.Length; i++)
            {
                wMin = Vector3.ComponentMin(wMin, posedWorld[i]);
                wMax = Vector3.ComponentMax(wMax, posedWorld[i]);
            }

            MeshPickDebug.Line($"Posed world AABB min=({wMin.X:F3},{wMin.Y:F3},{wMin.Z:F3}) max=({wMax.X:F3},{wMax.Y:F3},{wMax.Z:F3})");
        }

        /// <summary>
        /// When false (default), <see cref="IntersectComponent"/> returns miss — scene mesh
        /// picking must use OpenCL. Temporarily set true only for editor gizmo overlays.
        /// </summary>
        public static bool AllowCpuMeshPick { get; set; }

        public static RayCastHit IntersectComponent(
            NodeComponent comp,
            Vector3 worldStart,
            Vector3 worldDir,
            float maxDist)
        {
            var miss = new RayCastHit { Hit = false, Distance = float.MaxValue };
            if (!AllowCpuMeshPick)
                return miss;
            if (comp.Owner == null)
                return miss;

            Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh : comp is SkeletalMeshComponent skMesh ? skMesh.Mesh : null;
            if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return miss;

            GraphNode pickRoot = GetPickRoot(comp);
            Matrix4 world = pickRoot.WorldMatrix;
            if (!TryInvertWorld(world, out Matrix4 invWorld))
            {
                // Singular / degenerate TRS (bad scale) — test in world space instead of
                // transforming the ray into local space with a garbage inverse.
                return IntersectPosedTrianglesWorld(
                    comp, mesh, worldStart, worldDir, maxDist, TransformPositions(GetBindPositions(mesh), world));
            }
            Vector3 localStart = Vector3.TransformPosition(worldStart, invWorld);
            Vector3 localDir = Vector3.TransformVector(worldDir, invWorld);
            float localScale = localDir.Length;
            if (localScale <= 1e-6f)
                return miss;

            localDir /= localScale;
            float localMax = maxDist * localScale;

            if (comp is SkeletalMeshComponent skeletal)
            {
                MeshPickDebug.Line($"Owner='{skeletal.Owner?.Name}' pickRoot='{pickRoot.Name}' modelRoot='{skeletal.ModelRoot?.Name ?? "null"}'");
                MeshPickDebug.Line($"BoneNodes={skeletal.BoneNodes?.Count ?? 0} skeletonBones={skeletal.Skeleton?.Bones.Count ?? 0} verts={mesh.Vertices.Length} tris={mesh.Indices.Length / 3}");
                MeshPickDebug.Line("Skinning: CPU BoneMatrices → ModelRoot world matrix");

                // Live CPU skinning with bones updated in RayCast — matches skinning.comp math.
                Vector3[] posedWorld = BuildPosedVerticesWorld(skeletal, mesh);
                return IntersectPosedTrianglesWorld(comp, mesh, worldStart, worldDir, maxDist, posedWorld, logDetails: true);
            }

            mesh.EnsureBVH();
            if (mesh.BVH != null && mesh.BVH.RayCast(localStart, localDir, localMax, out float localT, out int localTri))
            {
                float worldT = localT / localScale;
                if (worldT > 0f && worldT <= maxDist)
                {
                    var bvhHit = new RayCastHit
                    {
                        Hit = true,
                        Distance = worldT,
                        HitNode = ResolveSelectionNode(comp),
                        HitComponent = comp,
                        Position = worldStart + worldDir * worldT,
                        TriangleIndex = localTri / 3
                    };
                    ApplyTriangleSurface(bvhHit, mesh, localTri, world, worldDir);
                    return bvhHit;
                }
            }

            return IntersectPosedTriangles(
                comp, mesh, localStart, localDir, localMax, localScale, worldStart, worldDir,
                GetBindPositions(mesh));
        }

        /// <summary>Fills in normal/facing for a hit reported by the mesh BVH as a triangle offset.</summary>
        private static void ApplyTriangleSurface(RayCastHit hit, Mesh mesh, int triBase, Matrix4 world, Vector3 worldDir)
        {
            if (triBase < 0 || mesh.Indices == null || triBase + 2 >= mesh.Indices.Length)
                return;

            Vector3 v0 = mesh.Vertices[mesh.Indices[triBase]].Position;
            Vector3 v1 = mesh.Vertices[mesh.Indices[triBase + 1]].Position;
            Vector3 v2 = mesh.Vertices[mesh.Indices[triBase + 2]].Position;

            Vector3 localN = Vector3.Cross(v1 - v0, v2 - v0);
            if (localN.LengthSquared <= 1e-12f)
                return;

            Vector3 worldN = Vector3.TransformNormal(localN.Normalized(), world);
            if (worldN.LengthSquared <= 1e-12f)
                return;

            worldN.Normalize();
            hit.BackFacing = Vector3.Dot(worldN, worldDir) > 0f;
            hit.Normal = hit.BackFacing ? -worldN : worldN;
        }

        public static bool TryInvertWorld(Matrix4 world, out Matrix4 invWorld)
        {
            invWorld = Matrix4.Invert(world);
            return IsUsableInverse(world, invWorld);
        }

        private static bool IsUsableInverse(Matrix4 world, Matrix4 invWorld)
        {
            if (MathF.Abs(world.Determinant) < 1e-8f)
                return false;
            return float.IsFinite(invWorld.M11) && float.IsFinite(invWorld.M22)
                && float.IsFinite(invWorld.M33) && float.IsFinite(invWorld.M41);
        }

        private static Vector3[] TransformPositions(Vector3[] local, Matrix4 world)
        {
            var worldPos = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++)
                worldPos[i] = Vector3.TransformPosition(local[i], world);
            return worldPos;
        }

        private static Vector3[] GetBindPositions(Mesh mesh)
        {
            var bind = new Vector3[mesh.Vertices.Length];
            for (int i = 0; i < mesh.Vertices.Length; i++)
                bind[i] = mesh.Vertices[i].Position;
            return bind;
        }

        private static RayCastHit IntersectPosedTrianglesWorld(
            NodeComponent comp,
            Mesh mesh,
            Vector3 worldStart,
            Vector3 worldDir,
            float maxDist,
            Vector3[] posedVertsWorld,
            bool logDetails = false)
        {
            var result = new RayCastHit { Hit = false, Distance = float.MaxValue };
            uint[] indices = mesh.Indices;
            int totalTris = indices.Length / 3;
            int intersectFail = 0;
            int behindOrBeyond = 0;
            int fartherThanBest = 0;
            int hitTris = 0;
            int bestTriIndex = -1;

            for (int tri = 0; tri < totalTris; tri++)
            {
                int i = tri * 3;
                Vector3 v0 = posedVertsWorld[indices[i]];
                Vector3 v1 = posedVertsWorld[indices[i + 1]];
                Vector3 v2 = posedVertsWorld[indices[i + 2]];

                if (!GameMaths.RayTriangleIntersectDoubleSided(worldStart, worldDir, v0, v1, v2, out float t))
                {
                    intersectFail++;
                    continue;
                }

                if (t <= 0f || t > maxDist)
                {
                    behindOrBeyond++;
                    continue;
                }

                hitTris++;
                if (t >= result.Distance)
                {
                    fartherThanBest++;
                    continue;
                }

                result.Hit = true;
                result.Distance = t;
                result.HitNode = ResolveSelectionNode(comp);
                result.HitComponent = comp;
                result.Position = worldStart + worldDir * t;
                result.TriangleIndex = tri;
                bestTriIndex = tri;
                Vector3 worldN = Vector3.Cross(v1 - v0, v2 - v0);
                if (worldN.LengthSquared > 1e-12f)
                {
                    worldN.Normalize();
                    result.BackFacing = Vector3.Dot(worldN, worldDir) > 0f;
                    if (result.BackFacing)
                        worldN = -worldN;
                    result.Normal = worldN;
                }
            }

            if (logDetails)
            {
                MeshPickDebug.Line($"Triangle test: checked={totalTris} rayMiss={intersectFail} behind/beyond={behindOrBeyond} hitAlongRay={hitTris} fartherThanBest={fartherThanBest}");
                if (result.Hit)
                {
                    MeshPickDebug.Line($"HIT triIndex={bestTriIndex} dist={result.Distance:F4} select='{result.HitNode?.Name}'");
                }
                else
                {
                    MeshPickDebug.Line("MISS (no triangle along ray within maxDist)");
                }
            }

            return result;
        }

        private static RayCastHit IntersectPosedTriangles(
            NodeComponent comp,
            Mesh mesh,
            Vector3 localStart,
            Vector3 localDir,
            float localMax,
            float localScale,
            Vector3 worldStart,
            Vector3 worldDir,
            Vector3[] posedVerts)
        {
            var result = new RayCastHit { Hit = false, Distance = float.MaxValue };
            uint[] indices = mesh.Indices;

            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 v0 = posedVerts[indices[i]];
                Vector3 v1 = posedVerts[indices[i + 1]];
                Vector3 v2 = posedVerts[indices[i + 2]];

                if (!GameMaths.RayTriangleIntersectDoubleSided(localStart, localDir, v0, v1, v2, out float t))
                    continue;

                if (t <= 0f || t > localMax)
                    continue;

                float worldT = t / localScale;
                if (worldT >= result.Distance)
                    continue;

                result.Hit = true;
                result.Distance = worldT;
                result.HitNode = ResolveSelectionNode(comp);
                result.HitComponent = comp;
                result.Position = worldStart + worldDir * worldT;
                result.TriangleIndex = i / 3;
                Vector3 localN = Vector3.Cross(v1 - v0, v2 - v0);
                if (localN.LengthSquared > 1e-12f)
                {
                    // Transform normal to world (inverse-transpose ≈ rotation when uniform scale).
                    var world = GetPickWorldMatrix(comp);
                    Vector3 worldN = Vector3.TransformNormal(localN.Normalized(), world);
                    if (worldN.LengthSquared > 1e-12f)
                    {
                        worldN.Normalize();
                        result.BackFacing = Vector3.Dot(worldN, worldDir) > 0f;
                        if (result.BackFacing)
                            worldN = -worldN;
                        result.Normal = worldN;
                    }
                }
            }

            return result;
        }

        public static BoundingBox ComputeStaticWorldBounds(StaticMeshComponent sm)
        {
            if (sm.Owner == null || sm.Mesh == null)
                return default;
            var aabb = sm.Mesh.LocalAABB.Transform(sm.Owner.WorldMatrix);
            aabb.Min -= new Vector3(BroadPhasePad);
            aabb.Max += new Vector3(BroadPhasePad);
            return aabb;
        }

        /// <summary>
        /// Ray vs oriented mesh bounds: transform the ray into the node's local space and
        /// test <paramref name="localAabb"/> (Bevy / OpenGL-tutorial OBB pattern). World-space
        /// AABB after rotation is too loose (open crate lid still covers the crate floor).
        /// </summary>
        public static bool RayOrientedLocalAabb(
            Vector3 worldOrigin,
            Vector3 worldDir,
            Matrix4 worldMatrix,
            BoundingBox localAabb,
            float maxDist,
            out float worldDistance,
            out Vector3 worldHit)
        {
            worldDistance = float.MaxValue;
            worldHit = Vector3.Zero;
            if (!TryInvertWorld(worldMatrix, out Matrix4 inv))
                return false;

            Vector3 localOrigin = Vector3.TransformPosition(worldOrigin, inv);
            Vector3 localDir = Vector3.TransformVector(worldDir, inv);
            float scale = localDir.Length;
            if (scale < 1e-12f)
                return false;
            localDir /= scale;

            if (!GameMaths.RayAABBIntersect(localOrigin, localDir, localAabb, out float tLocal)
                || tLocal < 0f)
                return false;

            float worldT = tLocal / scale;
            if (worldT > maxDist)
                return false;

            worldDistance = worldT;
            worldHit = worldOrigin + worldDir * worldT;
            return true;
        }

        public static BoundingBox ComputeWorldBounds(SkeletalMeshComponent sk, Mesh mesh)
        {
            Vector3[] posedWorld = BuildPosedVerticesWorld(sk, mesh);
            if (posedWorld.Length == 0)
                return mesh.LocalAABB.Transform(GetPickWorldMatrix(sk));

            Vector3 min = posedWorld[0];
            Vector3 max = posedWorld[0];
            for (int i = 1; i < posedWorld.Length; i++)
            {
                min = Vector3.ComponentMin(min, posedWorld[i]);
                max = Vector3.ComponentMax(max, posedWorld[i]);
            }

            min -= new Vector3(BroadPhasePad);
            max += new Vector3(BroadPhasePad);
            return new BoundingBox(min, max);
        }

        /// <summary>
        /// Cheap cull AABB from bone joint world positions + pad. Avoids posed-triangle
        /// skinning. Prefer this for frustum culling; use <see cref="ComputeWorldBounds"/> for picking.
        /// </summary>
        public static BoundingBox ComputeApproxWorldBoundsFromBones(SkeletalMeshComponent sk, Mesh? mesh = null)
        {
            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);
            bool any = false;

            foreach (var kvp in sk.BoneNodes)
            {
                GraphNode? bone = kvp.Value;
                if (bone == null) continue;
                Vector3 p = bone.WorldPosition;
                min = Vector3.ComponentMin(min, p);
                max = Vector3.ComponentMax(max, p);
                any = true;
            }

            if (!any)
            {
                Mesh? m = mesh ?? sk.Mesh;
                if (m != null)
                    return m.LocalAABB.Transform(GetPickWorldMatrix(sk));
                Vector3 origin = GetPickRoot(sk).WorldPosition;
                return new BoundingBox(origin - new Vector3(0.5f), origin + new Vector3(0.5f));
            }

            // Flesh / feet / hands extend past joint centers.
            Vector3 pad = new(0.4f + BroadPhasePad);
            return new BoundingBox(min - pad, max + pad);
        }

        public static bool IsPickable(NodeComponent comp)
        {
            if (!comp.IsEnabled || comp.Owner == null || !comp.Owner.IsActive)
                return false;

            Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
            return mesh?.Vertices != null && mesh.Indices != null && mesh.Indices.Length >= 3;
        }
    }
}
