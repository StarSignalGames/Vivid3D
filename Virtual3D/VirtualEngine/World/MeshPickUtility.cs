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

            // CPU BoneMatrices match skinning.comp. Prefer TryBuildGpuSkinnedWorldPositions when
            // the editor has refreshed the pick readback (same verts the raster path drew).

            Vector3[] posedRoot = BuildPosedVertices(sk, mesh);
            var posedWorld = new Vector3[posedRoot.Length];
            for (int i = 0; i < posedRoot.Length; i++)
                posedWorld[i] = Vector3.TransformPosition(posedRoot[i], rootWorld);

            return posedWorld;
        }

        /// <summary>
        /// World-space positions from the last GPU skinning pass (model-root SSBO × ModelRoot).
        /// Null when readback is disabled or the cache has not been filled yet.
        /// </summary>
        public static Vector3[]? TryBuildGpuSkinnedWorldPositions(SkeletalMeshComponent sk, Mesh mesh)
        {
            if (!VulkanRTManager.EnableSkeletalPickGpuReadback)
                return null;
            var rt = VulkanRTManager.Current;
            if (rt == null || mesh.Vertices == null)
                return null;
            if (!rt.TryGetSkeletalPickPositions(sk, out Vector3[]? rootPos)
                || rootPos == null
                || rootPos.Length != mesh.Vertices.Length)
                return null;

            Matrix4 rootWorld = GetPickWorldMatrix(sk);
            return TransformPositions(rootPos, rootWorld);
        }

        /// <summary>
        /// When false (default), <see cref="IntersectComponent"/> returns miss so scene
        /// picking stays on OpenCL / ScenePickSystem. Interaction / gizmo callers opt in.
        /// </summary>
        public static bool AllowCpuMeshPick { get; set; }

        /// <summary>
        /// CPU triangle intersect for mesh-edit tools only. Scene / play / gizmo picks
        /// must use <see cref="ScenePickSystem"/> via <see cref="GameGraph.RayCast"/>.
        /// </summary>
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
                // Prefer GPU-skinned model-root positions (same SSBO the draw uses). Bind-pose
                // verts on Tripo/Assimp assets are often crumpled near the origin (~1cm), so
                // LocalAABB/BVH triangle pick against bind data can never hit the drawn mesh.
                Vector3[] posedWorld = TryBuildGpuSkinnedWorldPositions(skeletal, mesh)
                    ?? BuildPosedVerticesWorld(skeletal, mesh);
                return IntersectPosedTrianglesWorld(comp, mesh, worldStart, worldDir, maxDist, posedWorld);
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
            Vector3[] posedVertsWorld)
        {
            var result = new RayCastHit { Hit = false, Distance = float.MaxValue };
            uint[] indices = mesh.Indices;
            int totalTris = indices.Length / 3;

            for (int tri = 0; tri < totalTris; tri++)
            {
                int i = tri * 3;
                Vector3 v0 = posedVertsWorld[indices[i]];
                Vector3 v1 = posedVertsWorld[indices[i + 1]];
                Vector3 v2 = posedVertsWorld[indices[i + 2]];

                if (!GameMaths.RayTriangleIntersectDoubleSided(worldStart, worldDir, v0, v1, v2, out float t))
                    continue;

                if (t <= 0f || t > maxDist)
                    continue;

                if (t >= result.Distance)
                    continue;

                result.Hit = true;
                result.Distance = t;
                result.HitNode = ResolveSelectionNode(comp);
                result.HitComponent = comp;
                result.Position = worldStart + worldDir * t;
                result.TriangleIndex = tri;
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
        /// World cull/pick AABB for skeletal meshes.
        /// Unions bind-pose <see cref="Mesh.LocalAABB"/>×ModelRoot with bone joint positions.
        /// Falls back to posed-vertex bounds when both are degenerate — Tripo/Assimp assets often
        /// crumple bind verts near the origin, and bone-only boxes then sit on the feet so frustum
        /// cull drops the whole character when the feet leave the screen.
        /// </summary>
        public static BoundingBox ComputeApproxWorldBoundsFromBones(SkeletalMeshComponent sk, Mesh? mesh = null)
        {
            long t0 = Virtual3D.Core.SkeletalSkinningProfiler.Begin();
            try
            {
                EnsurePickSetup(sk);
                mesh ??= sk.Mesh;
                Matrix4 rootWorld = GetPickWorldMatrix(sk);

                Vector3 min = new(float.MaxValue);
                Vector3 max = new(float.MinValue);
                bool any = false;

                void IncludePoint(Vector3 p)
                {
                    min = Vector3.ComponentMin(min, p);
                    max = Vector3.ComponentMax(max, p);
                    any = true;
                }

                void IncludeBox(BoundingBox box)
                {
                    // Reject empty / inverted boxes.
                    if (!(box.Max.X >= box.Min.X) || !(box.Max.Y >= box.Min.Y) || !(box.Max.Z >= box.Min.Z))
                        return;
                    Vector3 ext = box.Max - box.Min;
                    if (ext.LengthSquared < 1e-8f)
                        return;
                    IncludePoint(box.Min);
                    IncludePoint(box.Max);
                    // Corners matter under rotation — Transform already expanded; Min/Max merge is enough
                    // after LocalAABB.Transform. For safety include the other extremes.
                    IncludePoint(new Vector3(box.Min.X, box.Min.Y, box.Max.Z));
                    IncludePoint(new Vector3(box.Min.X, box.Max.Y, box.Min.Z));
                    IncludePoint(new Vector3(box.Max.X, box.Min.Y, box.Min.Z));
                    IncludePoint(new Vector3(box.Max.X, box.Max.Y, box.Min.Z));
                    IncludePoint(new Vector3(box.Max.X, box.Min.Y, box.Max.Z));
                    IncludePoint(new Vector3(box.Min.X, box.Max.Y, box.Max.Z));
                }

                // 1) Bind-pose mesh in ModelRoot space (same matrix as OnRender / skinning.comp).
                if (mesh != null)
                    IncludeBox(mesh.LocalAABB.Transform(rootWorld));

                // 2) Live bone joints (posed skeleton). Prefer direct-FK joint cache from
                // BlendSpace (GraphNode bone worlds are stale when ApplyClip is skipped).
                if (sk.JointWorldPositions != null
                    && sk.JointWorldPositionsFrame == Renderer.FrameCount)
                {
                    for (int j = 0; j < sk.JointWorldPositions.Length; j++)
                        IncludePoint(sk.JointWorldPositions[j]);
                }
                else if (sk.BoneNodes != null)
                {
                    foreach (var kvp in sk.BoneNodes)
                    {
                        GraphNode? bone = kvp.Value;
                        if (bone == null) continue;
                        IncludePoint(bone.WorldPosition);
                    }
                }

                if (!any)
                {
                    Vector3 origin = GetPickRoot(sk).WorldPosition;
                    return new BoundingBox(origin - new Vector3(1f), origin + new Vector3(1f));
                }

                BoundingBox merged = new(min, max);
                Vector3 mergedExt = merged.Max - merged.Min;
                // Never full-mesh CPU skin here — this runs from BakeToECS every frame. Tripo bind
                // AABBs are ~1cm; if bones are missing/collapsed, inflate a character-sized box.
                const float minUsefulExtent = 0.35f;
                if (mergedExt.LengthSquared < minUsefulExtent * minUsefulExtent)
                {
                    Vector3 origin = GetPickRoot(sk).WorldPosition;
                    const float humanPad = 1.1f;
                    return new BoundingBox(origin - new Vector3(humanPad), origin + new Vector3(humanPad));
                }

                // Flesh / hair / weapons extend past joint centers and bind AABB.
                Vector3 pad = new(0.55f + BroadPhasePad);
                return new BoundingBox(merged.Min - pad, merged.Max + pad);
            }
            finally
            {
                Virtual3D.Core.SkeletalSkinningProfiler.End(
                    Virtual3D.Core.SkeletalSkinningProfiler.Bucket.BakeSkeletalAabb, t0);
            }
        }

        /// <summary>
        /// Model-root-local AABB for GPU instance cull (<c>instance_cull.comp</c> transforms by Model).
        /// </summary>
        public static BoundingBox ComputeSkeletalLocalCullBounds(SkeletalMeshComponent sk, Mesh? mesh = null)
        {
            BoundingBox world = ComputeApproxWorldBoundsFromBones(sk, mesh);
            Matrix4 rootWorld = GetPickWorldMatrix(sk);
            if (!TryInvertWorld(rootWorld, out Matrix4 invRoot))
                return mesh?.LocalAABB ?? default;
            return world.Transform(invRoot);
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
