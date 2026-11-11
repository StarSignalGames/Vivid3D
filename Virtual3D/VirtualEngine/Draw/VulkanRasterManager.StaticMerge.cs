using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.VSM;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private sealed class StaticMergeGroup
        {
            public Mesh Mesh = null!;
            public int RepresentativeEntity;
            public bool CastShadows;
            public readonly List<int> Members = new();
        }

        private readonly List<StaticMergeGroup> _staticMergeGroups = new();
        private readonly HashSet<int> _staticMergeBatched = new();
        private readonly HashSet<int> _staticMergeShadowIds = new();
        private Mesh? _staticMergeShadowMesh;
        private readonly Dictionary<int, Matrix4> _staticMergeBaked = new();
        private readonly Dictionary<int, Matrix4> _staticMergeEjectedPose = new();
        private readonly Dictionary<int, int> _staticMergeEjectFrames = new();
        private readonly List<int> _staticMergeScratch = new();
        private int _staticMergeCandidateCount = -1;
        private int _staticMergeMeshStamp = int.MinValue;
        const int StaticMergeRejoinFrames = 8;

        private bool IsStaticallyMergedEntity(int entity) => _staticMergeBatched.Contains(entity);
        private bool IsStaticallyMergedShadow(int entity) => _staticMergeShadowIds.Contains(entity);

        /// <summary>
        /// Bake static meshes that share a material into one world-space mesh.
        /// A member whose pose changes is drawn on its own until it settles, then rejoins.
        /// Returns true when the draw list must be rebuilt.
        /// </summary>
        private bool SyncStaticMergeGroups(ECSRegistry registry)
        {
            if (_globalVertexBuffer == null)
                return false;

            int count = 0;
            int stamp = 17;
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!TryStaticMergeCandidate(registry, e))
                    continue;
                count++;
                stamp = unchecked(stamp * 31 + e);
                stamp = unchecked(stamp * 31 + registry.Renderables[e].Mesh!.MeshId);
            }

            bool rebuild = false;
            if (count != _staticMergeCandidateCount || stamp != _staticMergeMeshStamp)
            {
                _staticMergeCandidateCount = count;
                _staticMergeMeshStamp = stamp;
                _staticMergeBaked.Clear();
                _staticMergeEjectedPose.Clear();
                _staticMergeEjectFrames.Clear();
                rebuild = true;
            }
            else
            {
                _staticMergeScratch.Clear();
                foreach (var kv in _staticMergeBaked)
                {
                    int e = kv.Key;
                    if (!TryStaticMergeCandidate(registry, e))
                    {
                        _staticMergeScratch.Add(e);
                        continue;
                    }

                    Matrix4 now = registry.Transforms[e].WorldMatrix;
                    // Bake noise moves static matrices by fractions of a millimetre every
                    // frame. Ejecting on that rebuilt the whole arena mesh forever and
                    // left every caster on its own. Only a real edit leaves the group.
                    if (!StaticMergePoseMatches(now, kv.Value))
                    {
                        _staticMergeEjectedPose[e] = now;
                        _staticMergeEjectFrames[e] = 0;
                        _staticMergeScratch.Add(e);
                    }
                }

                for (int i = 0; i < _staticMergeScratch.Count; i++)
                    _staticMergeBaked.Remove(_staticMergeScratch[i]);
                if (_staticMergeScratch.Count > 0)
                    rebuild = true;

                _staticMergeScratch.Clear();
                foreach (var kv in _staticMergeEjectedPose)
                {
                    int e = kv.Key;
                    if (!TryStaticMergeCandidate(registry, e) || !registry.EntityActive[e])
                    {
                        _staticMergeScratch.Add(e);
                        continue;
                    }

                    Matrix4 now = registry.Transforms[e].WorldMatrix;
                    if (!StaticMergePoseMatches(now, kv.Value))
                    {
                        _staticMergeEjectedPose[e] = now;
                        _staticMergeEjectFrames[e] = 0;
                        continue;
                    }

                    int frames = _staticMergeEjectFrames.TryGetValue(e, out int f) ? f + 1 : 1;
                    _staticMergeEjectFrames[e] = frames;
                    if (frames >= StaticMergeRejoinFrames)
                        _staticMergeScratch.Add(e);
                }

                for (int i = 0; i < _staticMergeScratch.Count; i++)
                {
                    int e = _staticMergeScratch[i];
                    _staticMergeEjectedPose.Remove(e);
                    _staticMergeEjectFrames.Remove(e);
                    rebuild = true;
                }
            }

            if (!rebuild)
                return false;

            RebuildStaticMergeGroups(registry);
            return true;
        }

        private void RebuildStaticMergeGroups(ECSRegistry registry)
        {
            var buckets = new Dictionary<string, List<int>>(64, StringComparer.Ordinal);
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!TryStaticMergeCandidate(registry, e) || _staticMergeEjectedPose.ContainsKey(e))
                    continue;
                ref var renderable = ref registry.Renderables[e];
                string key = StaticMergeMaterialKey(in renderable);
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    buckets[key] = list;
                }
                list.Add(e);
            }

            _staticMergeGroups.Clear();
            _staticMergeBatched.Clear();
            _staticMergeBaked.Clear();
            _staticMergeShadowIds.Clear();
            _staticMergeShadowMesh = null;
            int sources = 0;
            foreach (var bucket in buckets.Values)
            {
                if (bucket.Count < 2)
                    continue;
                Mesh? merged = BakeStaticMergeMesh(registry, bucket);
                if (merged == null)
                    continue;
                uint meshIdx = GetOrRegisterMeshGlobal(merged);
                if (meshIdx == 0 || !_globalMeshToIndex.ContainsKey(merged))
                    continue;

                bool cast = false;
                for (int i = 0; i < bucket.Count; i++)
                {
                    int e = bucket[i];
                    cast |= registry.Renderables[e].CastShadows;
                    _staticMergeBatched.Add(e);
                    _staticMergeBaked[e] = registry.Transforms[e].WorldMatrix;
                }

                var group = new StaticMergeGroup
                {
                    Mesh = merged,
                    RepresentativeEntity = bucket[0],
                    CastShadows = cast
                };
                group.Members.AddRange(bucket);
                _staticMergeGroups.Add(group);
                sources += bucket.Count;
            }

            var shadowIds = new List<int>();
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!TryStaticMergeCandidate(registry, e) || _staticMergeEjectedPose.ContainsKey(e))
                    continue;
                if (!registry.Renderables[e].CastShadows)
                    continue;
                shadowIds.Add(e);
            }
            if (shadowIds.Count >= 2)
            {
                Mesh? shadowMesh = BakeStaticMergeMesh(registry, shadowIds);
                if (shadowMesh != null)
                {
                    uint shadowIdx = GetOrRegisterMeshGlobal(shadowMesh);
                    if (shadowIdx != 0 && _globalMeshToIndex.ContainsKey(shadowMesh))
                    {
                        _staticMergeShadowMesh = shadowMesh;
                        for (int i = 0; i < shadowIds.Count; i++)
                            _staticMergeShadowIds.Add(shadowIds[i]);
                    }
                }
            }

            Console.WriteLine(
                $"[StaticMerge] {sources} static meshes -> {_staticMergeGroups.Count} visible groups, " +
                $"{_staticMergeShadowIds.Count} shadow casters in one mesh " +
                $"({_staticMergeEjectedPose.Count} moving separately).");
        }

        private bool TryStaticMergeCandidate(ECSRegistry registry, int entity)
        {
            if ((uint)entity >= (uint)registry.EntityCount)
                return false;
            if (!registry.EntityActive[entity] || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                return false;

            ref var renderable = ref registry.Renderables[entity];
            if (renderable.Mesh == null || renderable.IsSkeletal || renderable.SkeletalComp != null)
                return false;
            if (renderable.MovementType != MovementType.Static)
                return false;
            if (renderable.GpuInstanceGridCount > 1 || renderable.UseODO || renderable.Mesh.OdoAsset != null)
                return false;
            if (renderable.Mesh.ExcludeFromShadows)
                return false;
            if (renderable.Mesh.Vertices == null || renderable.Mesh.Vertices.Length == 0
                || renderable.Mesh.Indices == null || renderable.Mesh.Indices.Length < 3)
                return false;
            if (renderable.Material is MaterialTerrain)
                return false;
            if (renderable.Material is MaterialPBR pbr && (pbr.Transparent || pbr.DisableCulling))
                return false;
            if (renderable.Material is UserMaterial user && !user.CullBackface)
                return false;
            return IsRasterVisibleKind(renderable.RenderKind);
        }

        private static bool StaticMergePoseMatches(in Matrix4 a, in Matrix4 b)
        {
            const float translation = 0.02f;
            const float basis = 0.02f;
            if (MathF.Abs(a.M41 - b.M41) > translation
                || MathF.Abs(a.M42 - b.M42) > translation
                || MathF.Abs(a.M43 - b.M43) > translation)
                return false;
            return MathF.Abs(a.M11 - b.M11) <= basis && MathF.Abs(a.M12 - b.M12) <= basis && MathF.Abs(a.M13 - b.M13) <= basis
                && MathF.Abs(a.M21 - b.M21) <= basis && MathF.Abs(a.M22 - b.M22) <= basis && MathF.Abs(a.M23 - b.M23) <= basis
                && MathF.Abs(a.M31 - b.M31) <= basis && MathF.Abs(a.M32 - b.M32) <= basis && MathF.Abs(a.M33 - b.M33) <= basis;
        }

        private static string StaticMergeMaterialKey(in ERenderable renderable)
        {
            var sb = new StringBuilder(256);
            sb.Append((int)renderable.RenderKind);
            sb.Append(renderable.CastShadows ? "|s1" : "|s0");
            Material? mat = renderable.Material;
            if (mat == null)
            {
                sb.Append("|null");
                return sb.ToString();
            }

            // Copies of the same PBR material often carry different file paths.
            // Grouping on the path left every prop in its own batch.
            if (mat is MaterialPBR pbr && !ProceduralMaterialPersistence.IsScriptMaterial(mat))
            {
                sb.Append("|pbr");
                AppendMergeFloat(sb, pbr.AlbedoColor.X);
                AppendMergeFloat(sb, pbr.AlbedoColor.Y);
                AppendMergeFloat(sb, pbr.AlbedoColor.Z);
                AppendMergeFloat(sb, pbr.AlbedoColor.W);
                AppendMergeFloat(sb, pbr.Metallic);
                AppendMergeFloat(sb, pbr.Roughness);
                AppendMergeFloat(sb, pbr.AO);
                AppendMergeFloat(sb, pbr.EmissiveColor.X);
                AppendMergeFloat(sb, pbr.EmissiveColor.Y);
                AppendMergeFloat(sb, pbr.EmissiveColor.Z);
                sb.Append(pbr.UsePOM ? "|p1" : "|p0");
                AppendMergeFloat(sb, pbr.HeightScale);
                AppendMergePath(sb, pbr.AlbedoMap);
                AppendMergePath(sb, pbr.NormalMap);
                AppendMergePath(sb, pbr.MetallicMap);
                AppendMergePath(sb, pbr.RoughnessMap);
                AppendMergePath(sb, pbr.AOMap);
                AppendMergePath(sb, pbr.EmissiveMap);
                AppendMergePath(sb, pbr.HeightMap);
                AppendMergePath(sb, pbr.LightmapMap);
                return sb.ToString();
            }

            if (ProceduralMaterialPersistence.IsScriptMaterial(mat) || !string.IsNullOrEmpty(mat.FilePath))
            {
                sb.Append("|script:").Append(mat.FilePath ?? mat.GetType().FullName);
                return sb.ToString();
            }

            sb.Append("|mat:").Append(mat.GetType().FullName).Append(':').Append(mat.Name ?? "");
            return sb.ToString();
        }

        private static void AppendMergeFloat(StringBuilder sb, float v)
            => sb.Append('|').Append(v.ToString("0.###", CultureInfo.InvariantCulture));

        private static void AppendMergePath(StringBuilder sb, Tex2D? tex)
            => sb.Append('|').Append(ResourceManager.NormalizePath(tex?.Path ?? ""));

        private static Mesh? BakeStaticMergeMesh(ECSRegistry registry, List<int> entities)
        {
            int totalVerts = 0;
            int totalIndices = 0;
            for (int i = 0; i < entities.Count; i++)
            {
                Mesh mesh = registry.Renderables[entities[i]].Mesh!;
                totalVerts += mesh.Vertices.Length;
                totalIndices += mesh.Indices.Length;
            }

            if (totalVerts == 0 || totalIndices < 3)
                return null;

            var verts = new Vertex[totalVerts];
            var indices = new uint[totalIndices];
            int vOff = 0;
            int iOff = 0;
            for (int s = 0; s < entities.Count; s++)
            {
                int entity = entities[s];
                Mesh mesh = registry.Renderables[entity].Mesh!;
                Matrix4 bake = registry.Transforms[entity].WorldMatrix;
                Matrix4 normalMatrix = bake;
                normalMatrix.Invert();
                normalMatrix.Transpose();
                Vertex[] srcVerts = mesh.Vertices;
                for (int i = 0; i < srcVerts.Length; i++)
                {
                    Vertex sv = srcVerts[i];
                    Vector3 p = Vector3.TransformPosition(sv.Position, bake);
                    Vector3 n = Vector3.TransformNormal(Vertex.UnpackNormal(sv.PackedNormal), normalMatrix);
                    if (n.LengthSquared > 1e-12f)
                        n.Normalize();
                    else
                        n = Vector3.UnitZ;
                    Vector3 t = Vector3.TransformNormal(Vertex.UnpackNormal(sv.PackedTangent), normalMatrix);
                    if (t.LengthSquared > 1e-12f)
                        t.Normalize();
                    else
                        t = Vector3.UnitX;
                    verts[vOff + i] = new Vertex(p, n, sv.UV, t, Vector4.One)
                    {
                        PackedColor = sv.PackedColor
                    };
                }

                uint[] srcIdx = mesh.Indices;
                for (int i = 0; i < srcIdx.Length; i++)
                    indices[iOff + i] = srcIdx[i] + (uint)vOff;
                vOff += srcVerts.Length;
                iOff += srcIdx.Length;
            }

            return new Mesh(verts, indices);
        }

        private void AppendStaticMergeGroupInstances(ECSRegistry registry, Matrix4 view)
        {
            for (int g = 0; g < _staticMergeGroups.Count; g++)
            {
                StaticMergeGroup group = _staticMergeGroups[g];
                if (!_globalMeshToIndex.TryGetValue(group.Mesh, out uint meshIdx))
                    continue;
                ref var renderable = ref registry.Renderables[group.RepresentativeEntity];
                if (!TryEnsureMergeMaterial(renderable.Material, out uint matIdx))
                    continue;
                if (!TryResolveVertexAddresses(renderable, group.Mesh, out ulong vertexAddr, out ulong prevVertexAddr))
                    continue;

                var model = Matrix4.Identity;
                ulong flags = PackInstanceFlags(in renderable) | InstanceFlagMergedBatch | InstanceFlagStatic;
                flags &= ~InstanceFlagMoving;
                if (!group.CastShadows)
                    flags &= ~InstanceFlagShadowCaster;

                _instanceDataList.Add(new InstanceData
                {
                    Model = model,
                    NormalMatrix = model,
                    PrevModel = model,
                    MeshIndex = meshIdx,
                    MaterialIndex = matIdx,
                    VertexAddress = vertexAddr,
                    PrevVertexAddress = prevVertexAddr,
                    Flags = flags
                });
                _instanceEntityIds.Add(group.RepresentativeEntity);
                _instanceWorldCullAabb.Add(group.Mesh.LocalAABB);
                _instanceGridIndices.Add(0);
                _instanceVertexList.Add(new InstanceVertexData
                {
                    ModelView = model * view,
                    PrevModel = model,
                    InstanceID = 0
                });
                LastActiveTriangleCount += group.Mesh.TriangleCount;
            }
        }

        private void AppendStaticMergeShadowObjects()
        {
            if (_globalVertexBuffer == null || _staticMergeShadowMesh == null)
                return;
            if (!TryGetGlobalMeshEntry(_staticMergeShadowMesh, out _, out var meshData, out uint indexCount))
                return;
            _vsmObjects.Add(new VSM.VSMSceneObject
            {
                Model = Matrix4.Identity,
                BoundsMin = _staticMergeShadowMesh.LocalAABB.Min,
                BoundsMax = _staticMergeShadowMesh.LocalAABB.Max,
                IsStatic = true,
                IsDynamic = false,
                VertexAddress = _globalVertexBuffer.DeviceAddress + (ulong)meshData.VertexOffset * (ulong)sizeof(RTVertex),
                IndexCount = indexCount,
                FirstIndex = meshData.IndexOffset,
                SourceMesh = _staticMergeShadowMesh
            });
        }

        private bool TryEnsureMergeMaterial(Material? mat, out uint matIdx)
        {
            matIdx = 0;
            if (mat is MaterialPBR pbr)
            {
                if (!SceneHasEmissive && MaterialHasEmissive(pbr))
                    SceneHasEmissive = true;
                if (_materialToIndex.TryGetValue(pbr, out matIdx))
                    return true;

                int pbrFlags = 0;
                if (pbr.LightmapMap != null)
                    pbrFlags |= MaterialFlags.HasLightmap;
                if (pbr.RoughnessMap?.Path?.IndexOf("gloss", StringComparison.OrdinalIgnoreCase) >= 0)
                    pbrFlags |= MaterialFlags.InvertRoughness;

                matIdx = (uint)_resolveMaterialList.Count;
                _resolveMaterialList.Add(new RTMaterialData
                {
                    AlbedoColor = pbr.AlbedoColor,
                    EmissiveColor = EffectiveEmissiveColor(pbr),
                    AlbedoMapIdx = _rt.GetOrImportTextureIfReady(pbr.AlbedoMap),
                    NormalMapIdx = _rt.GetOrImportTextureIfReady(pbr.NormalMap),
                    MetallicMapIdx = _rt.GetOrImportTextureIfReady(pbr.MetallicMap),
                    RoughnessMapIdx = _rt.GetOrImportTextureIfReady(pbr.RoughnessMap),
                    AOMapIdx = _rt.GetOrImportTextureIfReady(pbr.AOMap),
                    EmissiveMapIdx = _rt.GetOrImportTextureIfReady(pbr.EmissiveMap),
                    HeightMapIdx = _rt.GetOrImportTextureIfReady(pbr.HeightMap),
                    LightmapMapIdx = _rt.GetOrImportTextureIfReady(pbr.LightmapMap),
                    Metallic = pbr.Metallic,
                    Roughness = pbr.Roughness,
                    AO = pbr.AO,
                    HeightScale = pbr.HeightScale,
                    Flags = pbrFlags
                });
                ShadePackedResolveMaterial((int)matIdx);
                _materialToIndex[pbr] = matIdx;
                return true;
            }

            if (mat is UserMaterial userMat)
            {
                var umProps = GetUserMaterialProps(userMat);
                if (!SceneHasEmissive && UserMaterialHasEmissive(umProps))
                    SceneHasEmissive = true;
                if (_materialToIndex.TryGetValue(userMat, out matIdx))
                    return true;

                matIdx = (uint)_resolveMaterialList.Count;
                _resolveMaterialList.Add(new RTMaterialData
                {
                    AlbedoColor = umProps.AlbedoColor,
                    EmissiveColor = umProps.EmissiveColor,
                    AlbedoMapIdx = umProps.AlbedoMapIdx,
                    NormalMapIdx = -1,
                    MetallicMapIdx = -1,
                    RoughnessMapIdx = -1,
                    AOMapIdx = -1,
                    EmissiveMapIdx = -1,
                    HeightMapIdx = -1,
                    Metallic = umProps.Metallic,
                    Roughness = umProps.Roughness,
                    AO = umProps.AO,
                    HeightScale = 0.05f,
                    Flags = MaterialFlags.CustomGraph
                });
                ShadePackedResolveMaterial((int)matIdx);
                _materialToIndex[userMat] = matIdx;
                bool alreadyAdded = false;
                for (int i = 0; i < _activeUserMaterials.Count; i++)
                {
                    if (_activeUserMaterials[i].mat == userMat && _activeUserMaterials[i].index == matIdx)
                    {
                        alreadyAdded = true;
                        break;
                    }
                }
                if (!alreadyAdded)
                {
                    _activeUserMaterials.Add((userMat, matIdx));
                    QueueUserMaterialPipelineBuild(userMat);
                }
                return true;
            }

            return false;
        }
    }
}
