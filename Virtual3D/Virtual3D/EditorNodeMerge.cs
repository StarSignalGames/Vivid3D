using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;
using VirtualEditor.UI;

namespace VirtualEditor
{
    /// <summary>
    /// Merges selected scene nodes into one node with static meshes combined by alike materials,
    /// writing <c>merged/mergedNNN.lfm</c> + <c>merged/mergedNNN.node</c> under the project root.
    /// </summary>
    public static class EditorNodeMerge
    {
        private sealed class MeshSource
        {
            public StaticMeshComponent Component = null!;
            public GraphNode Owner = null!;
        }

        private sealed class MaterialGroup
        {
            public string Key = "";
            public List<MeshSource> Sources = new();
            public Material? Material;
            public Material? RaytracedMaterial;
            public bool HasCustomMaterial;
            public bool CastShadows = true;
        }

        public static bool CanMergeSelected()
        {
            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                return false;
            var targets = GetMergeTargets();
            if (targets.Count < 1)
                return false;
            return CollectMeshSources(targets).Count >= 2;
        }

        public static bool MergeSelectedNodes()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
            {
                Notify("Merge Nodes", "No scene graph is open.");
                return false;
            }

            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                Notify("Merge Nodes", "Open a project before merging nodes.");
                return false;
            }

            var targets = GetMergeTargets();
            if (targets.Count < 1)
            {
                Notify("Merge Nodes", "Select one or more scene nodes to merge.");
                return false;
            }

            var meshSources = CollectMeshSources(targets);
            if (meshSources.Count < 2)
            {
                Notify("Merge Nodes", "Need at least two static meshes under the selection to merge.");
                return false;
            }

            try
            {
                string baseName = AllocateMergedBaseName(ProjectInfo.CurrentProjectPath);
                // ModelPath must be the cooked .lfm itself — there is no FBX/OBJ source.
                // Extensionless paths fail GetPath (file missing) and never find the sidecar.
                string relativeModelPath = ResourceManager.NormalizePath(Path.Combine("merged", baseName + ".lfm"));
                string mergedDir = Path.Combine(ProjectInfo.CurrentProjectPath, "merged");
                Directory.CreateDirectory(mergedDir);
                string lfmPath = Path.Combine(mergedDir, baseName + ".lfm");
                string nodePath = Path.Combine(mergedDir, baseName + ".node");

                Vector3 pivotWorld = ComputePivotWorld(targets);
                Matrix4 pivotWorldMatrix = Matrix4.CreateTranslation(pivotWorld);
                Matrix4 invPivot = Matrix4.Invert(pivotWorldMatrix);

                var groups = GroupByMaterial(meshSources);
                var imported = new ImportedModel
                {
                    RootNode = new GraphNode { Name = baseName }
                };

                var sceneNode = new GraphNode
                {
                    Name = baseName,
                    RenderKind = ResolveRenderKind(targets),
                    CastShadows = targets.Any(t => t.CastShadows),
                    MovementType = MovementType.Static,
                    UseODO = false
                };

                int meshIndex = 0;
                foreach (var group in groups)
                {
                    var mergedMesh = BakeAndCombine(group.Sources, invPivot);
                    if (mergedMesh == null)
                        continue;

                    mergedMesh.EnsureBVH();
                    imported.Meshes.Add(mergedMesh);

                    Material? matForCache = CloneMaterialForCache(group.Material);
                    if (matForCache != null)
                        imported.Materials.Add(matForCache);

                    var cacheSmc = imported.RootNode.AddComponent<StaticMeshComponent>();
                    cacheSmc.Mesh = mergedMesh;
                    cacheSmc.Material = matForCache ?? group.Material;
                    cacheSmc.MeshIndex = meshIndex;

                    var sceneMat = CloneMaterialForScene(group.Material) ?? group.Material ?? new MaterialPBR();
                    var sceneSmc = sceneNode.AddComponent<StaticMeshComponent>();
                    sceneSmc.Mesh = mergedMesh;
                    sceneSmc.Material = sceneMat;
                    sceneSmc.ModelPath = relativeModelPath;
                    sceneSmc.MeshIndex = meshIndex;
                    sceneSmc.HasCustomMaterial = group.HasCustomMaterial;
                    sceneSmc.RaytracedMaterial = group.RaytracedMaterial;
                    sceneSmc.CastShadows = group.CastShadows;

                    meshIndex++;
                }

                if (imported.Meshes.Count == 0)
                {
                    Notify("Merge Nodes", "Merge produced no meshes.");
                    return false;
                }

                NativeModelCache.Save(imported, lfmPath);
                PlaceMergedNode(sceneNode, targets, pivotWorld);
                SceneSerializer.SaveNodeToFile(sceneNode, nodePath);

                GraphNode? sharedParent = ResolveSharedParent(targets);
                var cmd = new MergeNodesCommand(graph, sceneNode, sharedParent, targets);
                HistoryManager.Push(cmd);

                EditorGlobals.SetSelection(sceneNode, sceneNode, pinPropertyTarget: false);
                EditorNodeCommands.RefreshScene(graph);
                GlobalWindows.SceneGraph?.NotifyGraphStructureChanged();

                Console.WriteLine(
                    $"[EditorNodeMerge] Wrote {relativeModelPath} + merged/{baseName}.node " +
                    $"({imported.Meshes.Count} mesh group(s) from {meshSources.Count} sources).");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorNodeMerge] Failed: {ex}");
                Notify("Merge Nodes", "Merge failed: " + ex.Message);
                return false;
            }
        }

        private static List<GraphNode> GetMergeTargets()
        {
            var targets = EditorGlobals.GetGizmoTransformTargets()
                .Where(n => n != null && EditorNodeCommands.CanDeleteNode(n))
                .ToList();
            return targets;
        }

        private static List<MeshSource> CollectMeshSources(IReadOnlyList<GraphNode> roots)
        {
            var list = new List<MeshSource>();
            var seen = new HashSet<StaticMeshComponent>();
            foreach (var root in roots)
                CollectMeshSourcesRecursive(root, list, seen);
            return list;
        }

        private static void CollectMeshSourcesRecursive(
            GraphNode node,
            List<MeshSource> list,
            HashSet<StaticMeshComponent> seen)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent smc
                    && smc.IsEnabled
                    && smc.Mesh?.Vertices != null
                    && smc.Mesh.Indices != null
                    && smc.Mesh.VertexCount > 0
                    && seen.Add(smc))
                {
                    list.Add(new MeshSource { Component = smc, Owner = node });
                }
            }

            foreach (var child in node.GraphChildren)
                CollectMeshSourcesRecursive(child, list, seen);
        }

        private static List<MaterialGroup> GroupByMaterial(List<MeshSource> sources)
        {
            var map = new Dictionary<string, MaterialGroup>(StringComparer.Ordinal);
            foreach (var src in sources)
            {
                string key = BuildMaterialKey(src.Component);
                if (!map.TryGetValue(key, out var group))
                {
                    group = new MaterialGroup
                    {
                        Key = key,
                        Material = src.Component.Material,
                        RaytracedMaterial = src.Component.RaytracedMaterial,
                        HasCustomMaterial = src.Component.HasCustomMaterial,
                        CastShadows = src.Component.CastShadows
                    };
                    map[key] = group;
                }
                group.Sources.Add(src);
                group.CastShadows |= src.Component.CastShadows;
            }
            return map.Values.ToList();
        }

        private static string BuildMaterialKey(StaticMeshComponent smc)
        {
            var sb = new StringBuilder(256);
            var mat = smc.Material;
            sb.Append("rt:").Append(smc.RaytracedMaterial?.FilePath ?? smc.RaytracedMaterial?.Name ?? "");
            sb.Append("|custom:").Append(smc.HasCustomMaterial ? '1' : '0');

            if (mat == null)
            {
                sb.Append("|null");
                return sb.ToString();
            }

            if (ProceduralMaterialPersistence.IsScriptMaterial(mat) || !string.IsNullOrEmpty(mat.FilePath))
            {
                sb.Append("|script:").Append(mat.FilePath ?? mat.GetType().FullName);
                return sb.ToString();
            }

            if (mat is MaterialPBR pbr)
            {
                sb.Append("|pbr");
                AppendVec4(sb, pbr.AlbedoColor);
                AppendF(sb, pbr.Metallic);
                AppendF(sb, pbr.Roughness);
                AppendF(sb, pbr.AO);
                AppendVec3(sb, pbr.EmissiveColor);
                sb.Append('|').Append(pbr.Transparent ? '1' : '0');
                AppendF(sb, pbr.Opacity);
                sb.Append('|').Append(pbr.UsePOM ? '1' : '0');
                sb.Append('|').Append(pbr.DisableCulling ? '1' : '0');
                AppendF(sb, pbr.HeightScale);
                AppendPath(sb, pbr.AlbedoMap);
                AppendPath(sb, pbr.NormalMap);
                AppendPath(sb, pbr.MetallicMap);
                AppendPath(sb, pbr.RoughnessMap);
                AppendPath(sb, pbr.AOMap);
                AppendPath(sb, pbr.EmissiveMap);
                AppendPath(sb, pbr.HeightMap);
                AppendPath(sb, pbr.LightmapMap);
                return sb.ToString();
            }

            sb.Append("|mat:").Append(mat.GetType().FullName).Append(':').Append(mat.Name ?? "");
            return sb.ToString();
        }

        private static void AppendF(StringBuilder sb, float v)
            => sb.Append('|').Append(v.ToString("R", CultureInfo.InvariantCulture));

        private static void AppendVec3(StringBuilder sb, Vector3 v)
        {
            AppendF(sb, v.X);
            AppendF(sb, v.Y);
            AppendF(sb, v.Z);
        }

        private static void AppendVec4(StringBuilder sb, Vector4 v)
        {
            AppendF(sb, v.X);
            AppendF(sb, v.Y);
            AppendF(sb, v.Z);
            AppendF(sb, v.W);
        }

        private static void AppendPath(StringBuilder sb, Tex2D? tex)
            => sb.Append('|').Append(ResourceManager.NormalizePath(tex?.Path ?? ""));

        private static Mesh? BakeAndCombine(List<MeshSource> sources, Matrix4 invPivot)
        {
            int totalVerts = 0;
            int totalIndices = 0;
            foreach (var src in sources)
            {
                totalVerts += src.Component.Mesh!.VertexCount;
                totalIndices += src.Component.Mesh.IndexCount;
            }

            if (totalVerts == 0 || totalIndices < 3)
                return null;

            var verts = new Vertex[totalVerts];
            var indices = new uint[totalIndices];
            int vOff = 0;
            int iOff = 0;

            foreach (var src in sources)
            {
                var mesh = src.Component.Mesh!;
                Matrix4 bake = src.Owner.WorldMatrix * invPivot;
                Matrix4 normalMatrix = bake;
                normalMatrix.Invert();
                normalMatrix.Transpose();

                var srcVerts = mesh.Vertices;
                for (int i = 0; i < srcVerts.Length; i++)
                {
                    var sv = srcVerts[i];
                    Vector3 p = Vector3.TransformPosition(sv.Position, bake);
                    Vector3 n = Vertex.UnpackNormal(sv.PackedNormal);
                    n = Vector3.TransformNormal(n, normalMatrix);
                    if (n.LengthSquared > 1e-12f)
                        n.Normalize();
                    else
                        n = Vector3.UnitZ;

                    Vector3 t = Vertex.UnpackNormal(sv.PackedTangent);
                    t = Vector3.TransformNormal(t, normalMatrix);
                    if (t.LengthSquared > 1e-12f)
                        t.Normalize();
                    else
                        t = Vector3.UnitX;

                    verts[vOff + i] = new Vertex(p, n, sv.UV, t, Vector4.One)
                    {
                        PackedColor = sv.PackedColor,
                        BoneIndices = Vector4i.Zero,
                        BoneWeights = Vector4.Zero
                    };
                }

                var srcIdx = mesh.Indices;
                for (int i = 0; i < srcIdx.Length; i++)
                    indices[iOff + i] = srcIdx[i] + (uint)vOff;

                vOff += srcVerts.Length;
                iOff += srcIdx.Length;
            }

            return new Mesh(verts, indices);
        }

        private static Material? CloneMaterialForCache(Material? source)
        {
            if (source is MaterialPBR pbr)
                return ClonePbr(pbr);
            return source;
        }

        private static Material? CloneMaterialForScene(Material? source)
        {
            if (source is MaterialPBR pbr)
                return ClonePbr(pbr);
            return source;
        }

        private static MaterialPBR ClonePbr(MaterialPBR src)
        {
            return new MaterialPBR
            {
                Name = src.Name,
                FilePath = src.FilePath,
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
                LightmapMap = src.LightmapMap,
                LightmapMaps = src.LightmapMaps,
                HeightScale = src.HeightScale,
                DisableCulling = src.DisableCulling,
                IsSkeletal = false
            };
        }

        private static Vector3 ComputePivotWorld(IReadOnlyList<GraphNode> targets)
        {
            Vector3 sum = Vector3.Zero;
            int count = 0;
            foreach (var t in targets)
            {
                sum += t.WorldPosition;
                count++;
            }
            return count > 0 ? sum / count : Vector3.Zero;
        }

        private static RenderKind ResolveRenderKind(IReadOnlyList<GraphNode> targets)
        {
            foreach (var t in targets)
            {
                if (t.RenderKind == RenderKind.Raytraced || t.RenderKind == RenderKind.RasterizerRT)
                    return t.RenderKind;
            }
            return targets[0].RenderKind;
        }

        private static GraphNode? ResolveSharedParent(IReadOnlyList<GraphNode> targets)
        {
            if (targets.Count == 0)
                return null;
            var parent = targets[0].Parent as GraphNode;
            for (int i = 1; i < targets.Count; i++)
            {
                if (!ReferenceEquals(targets[i].Parent, parent))
                    return null;
            }
            return parent;
        }

        private static void PlaceMergedNode(GraphNode sceneNode, IReadOnlyList<GraphNode> targets, Vector3 pivotWorld)
        {
            var parent = ResolveSharedParent(targets);
            sceneNode.LocalScale = Vector3.One;
            sceneNode.LocalRotation = Matrix4.Identity;

            if (parent != null)
            {
                Matrix4 invParent = Matrix4.Invert(parent.WorldMatrix);
                sceneNode.LocalPosition = Vector3.TransformPosition(pivotWorld, invParent);
            }
            else
            {
                sceneNode.LocalPosition = pivotWorld;
            }

            sceneNode.UpdateWorldTransform(Matrix4.Identity);
        }

        private static string AllocateMergedBaseName(string projectPath)
        {
            string dir = Path.Combine(projectPath, "merged");
            int next = 1;
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "merged*.node"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.Length >= 7
                        && name.StartsWith("merged", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(name.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                        && n >= next)
                    {
                        next = n + 1;
                    }
                }

                foreach (var file in Directory.EnumerateFiles(dir, "merged*.lfm"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.Length >= 7
                        && name.StartsWith("merged", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(name.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                        && n >= next)
                    {
                        next = n + 1;
                    }
                }
            }

            return "merged" + next.ToString("D3", CultureInfo.InvariantCulture);
        }

        private static void Notify(string title, string body)
        {
            Console.WriteLine($"[EditorNodeMerge] {title}: {body}");
            var ui = GlobalWindows.SceneView?.OwnerUI;
            if (ui != null)
                IMessageBox.Show(ui, Loc.T(title), Loc.T(body));
        }
    }
}
