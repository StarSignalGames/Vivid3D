using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCvSharp;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.UI;

namespace VirtualEditor.Docs
{
    /// <summary>
    /// Stages per-lesson tutorial scenes from tutorial-shots.json and captures unique PNGs.
    /// </summary>
    public static class TutorialDocsCapture
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static bool HideSceneDebugOverlay { get; private set; }

        public static void Run(S3DEditorCaptureTargets t, string outDir)
        {
            HideSceneDebugOverlay = true;
            try
            {
                TutorialV3dWriter.EnsureTutorialMeshes();

                string? docsRoot = FindDocsRoot();
                if (docsRoot == null)
                {
                    Console.WriteLine("[TutorialShots] docs root not found");
                    return;
                }

                string shotsJson = Path.Combine(docsRoot, "assets", "tutorials", "tutorial-shots.json");
                if (!File.Exists(shotsJson))
                {
                    Console.WriteLine($"[TutorialShots] missing {shotsJson}");
                    return;
                }

                var catalog = JsonSerializer.Deserialize<TutorialShotCatalog>(File.ReadAllText(shotsJson), JsonOpts);
                if (catalog?.Shots == null || catalog.Shots.Count == 0)
                {
                    Console.WriteLine("[TutorialShots] empty shot catalog");
                    return;
                }

                Directory.CreateDirectory(outDir);
                var manifest = new List<object>();
                Console.WriteLine($"[TutorialShots] Capturing {catalog.Shots.Count} tutorial shots -> {outDir}");

                foreach (var shot in catalog.Shots)
                {
                    try
                    {
                        CaptureOne(t, outDir, shot, manifest);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[TutorialShots] fail {shot.Id}: {ex.Message}");
                    }
                }

                string manifestPath = Path.Combine(outDir, "manifest.json");
                File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"[TutorialShots] wrote manifest.json ({manifest.Count} entries)");
            }
            finally
            {
                HideSceneDebugOverlay = false;
            }
        }

        private static void CaptureOne(S3DEditorCaptureTargets t, string outDir, TutorialShotDef shot, List<object> manifest)
        {
            if (EditorGlobals.CurrentGraph == null)
            {
                Console.WriteLine($"[TutorialShots] skip {shot.Id} (no graph)");
                return;
            }

            string outName = string.IsNullOrWhiteSpace(shot.Out) ? shot.Id + ".png" : shot.Out;
            if (!outName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                outName += ".png";

            Console.WriteLine($"[TutorialShots] staging {shot.Id} -> {outName} ({shot.Capture})");
            ClearNonCameraRoots(EditorGlobals.CurrentGraph);
            var created = new Dictionary<string, GraphNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var nodeDef in shot.Nodes)
                SpawnNode(nodeDef, created);

            if (!string.IsNullOrWhiteSpace(shot.Select) && created.TryGetValue(shot.Select, out var selected))
            {
                EditorGlobals.PropertyTargetPinned = false;
                EditorGlobals.SetSelection(selected, selected, false);
            }
            else
            {
                EditorGlobals.ClearSelection();
            }

            FrameCamera(shot.Camera);
            Bake(t);

            string capture = (shot.Capture ?? "scene-view").Trim().ToLowerInvariant();
            if (capture == "scene-graph" && t.SceneGraph is ISceneGraph graphWin)
            {
                foreach (var n in created.Values)
                {
                    if (n.Children.OfType<GraphNode>().Any())
                        graphWin.ExpandNode(n);
                }
            }

            for (int i = 0; i < 6; i++)
            {
                t.Properties?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                t.SceneGraph?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                t.SceneView?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
            }

            // Ensure Scene View gets another bake after camera move.
            Bake(t);

            byte[]? bgra = null;
            int w = 0, h = 0;
            string source = capture;

            switch (capture)
            {
                case "overview":
                    if (t.UI != null)
                    {
                        var client = new Vector2(
                            Math.Max(800, t.UI.Size.X > 1 ? t.UI.Size.X : 1600),
                            Math.Max(600, t.UI.Size.Y > 1 ? t.UI.Size.Y : 900));
                        if (DocsUiCapture.TryCaptureGameUi(t.UI, client, out bgra, out w, out h))
                            source = "GameUI";
                    }
                    break;
                case "properties":
                    ActivateWindow(t.Properties);
                    if (t.Properties != null && DocsUiCapture.TryCaptureControl(t.Properties, out bgra, out w, out h))
                        source = t.Properties.GetType().Name;
                    break;
                case "scene-graph":
                    ActivateWindow(t.SceneGraph);
                    if (t.SceneGraph != null && DocsUiCapture.TryCaptureControl(t.SceneGraph, out bgra, out w, out h))
                        source = t.SceneGraph.GetType().Name;
                    break;
                case "content":
                    if (t.ContentBrowser != null && t.ContentBrowser.Parent is EditorTabGroup bottom)
                    {
                        int cIdx = bottom.Windows.IndexOf(t.ContentBrowser);
                        if (cIdx >= 0) bottom.ActiveTabIndex = cIdx;
                    }
                    if (t.ContentBrowser != null && DocsUiCapture.TryCaptureControl(t.ContentBrowser, out bgra, out w, out h))
                        source = t.ContentBrowser.GetType().Name;
                    break;
                default: // scene-view
                    if (t.SceneView != null && DocsUiCapture.TryCaptureControl(t.SceneView, out bgra, out w, out h))
                        source = t.SceneView.GetType().Name;
                    break;
            }

            if (bgra == null || w <= 0 || h <= 0)
            {
                Console.WriteLine($"[TutorialShots] fail capture {shot.Id}");
                return;
            }

            string path = Path.Combine(outDir, outName);
            SavePng(path, bgra, w, h);
            manifest.Add(new { id = shot.Id, file = outName, width = w, height = h, source, capture });
            Console.WriteLine($"[TutorialShots] wrote {outName} ({w}x{h})");
        }

        private static void ActivateWindow(IWindow? window)
        {
            if (window?.Parent is EditorTabGroup tabs)
            {
                int idx = tabs.Windows.IndexOf(window);
                if (idx >= 0) tabs.ActiveTabIndex = idx;
            }
        }

        private static void Bake(S3DEditorCaptureTargets t)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            if (t.SceneView is SceneView sv && sv.GameRenderer != null)
            {
                sv.GameRenderer.InvalidateCache();
                sv.GameRenderer.Bake(EditorGlobals.CurrentGraph);
            }
        }

        private static void ClearNonCameraRoots(GameGraph graph)
        {
            var keep = graph.Roots
                .Where(r =>
                    string.Equals(r.Name, "Editor Camera", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Name, "Translation Gizmo", StringComparison.OrdinalIgnoreCase))
                .ToList();
            graph.Roots.Clear();
            foreach (var k in keep)
                graph.Roots.Add(k);
            EditorGlobals.ClearSelection();
        }

        private static void SpawnNode(TutorialNodeDef def, Dictionary<string, GraphNode> created)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            string kind = (def.Kind ?? "cube").Trim().ToLowerInvariant();
            GraphNode? node = null;

            switch (kind)
            {
                case "plane":
                    // Thin cube slab: single-sided planes often vanish into IBL; a lit volume reads as a floor.
                    node = PrefabGen.CreateCube(1.0f);
                    break;
                case "cube":
                case "marker":
                    node = PrefabGen.CreateCube(kind == "marker" ? 0.25f : 1.0f);
                    break;
                case "sphere":
                    node = PrefabGen.CreateSphere(0.5f);
                    break;
                case "light":
                {
                    node = new GraphNode { Name = def.Name };
                    var light = node.AddComponent<GameLight3D>();
                    light.Type = Light3DType.Point;
                    light.Intensity = 7.0f;
                    light.Range = 30.0f;
                    light.CastShadows = false;
                    break;
                }
                case "v3d":
                {
                    if (string.IsNullOrWhiteSpace(def.Path))
                    {
                        Console.WriteLine($"[TutorialShots] v3d node '{def.Name}' missing path");
                        return;
                    }
                    var loaded = ResourceManager.LoadV3d(def.Path);
                    node = loaded?.PrimaryNode ?? loaded?.Roots.FirstOrDefault();
                    if (node == null)
                    {
                        Console.WriteLine($"[TutorialShots] failed LoadV3d {def.Path}");
                        return;
                    }
                    break;
                }
                default:
                    Console.WriteLine($"[TutorialShots] unknown kind {kind}");
                    return;
            }

            if (node == null) return;
            node.Name = def.Name;
            if (kind == "v3d")
                ForceSolidMaterials(node);
            else
                ApplyReadableMaterial(node, kind);

            if (kind == "plane")
            {
                float sx = def.Scale is { Length: >= 3 } ? MathF.Max(2f, def.Scale[0] * 2f) : 8f;
                float sz = def.Scale is { Length: >= 3 } ? MathF.Max(2f, def.Scale[2] * 2f) : 8f;
                node.LocalScale = new Vector3(sx, 0.14f, sz);
                if (def.Pos is { Length: >= 3 } p)
                    node.LocalPosition = new Vector3(p[0], p[1] - 0.07f, p[2]);
                else
                    node.LocalPosition = new Vector3(0f, -0.07f, 0f);
            }
            else if (def.Scale is { Length: >= 3 } s)
            {
                node.LocalScale = new Vector3(s[0], s[1], s[2]);
            }

            if (def.Tags != null)
            {
                foreach (var tag in def.Tags)
                    node.AddTag(tag);
            }

            if (!string.IsNullOrWhiteSpace(def.Parent) && created.TryGetValue(def.Parent, out var parent))
            {
                parent.AddChild(node, preserveWorldTransform: false);
                if (def.LocalPos is { Length: >= 3 } lp)
                    node.LocalPosition = new Vector3(lp[0], lp[1], lp[2]);
                else if (kind != "plane" && def.Pos is { Length: >= 3 } wp)
                    node.LocalPosition = new Vector3(wp[0], wp[1], wp[2]);
            }
            else
            {
                if (kind != "plane" && def.Pos is { Length: >= 3 } p)
                    node.LocalPosition = new Vector3(p[0], p[1], p[2]);
                if (!EditorGlobals.CurrentGraph.Roots.Contains(node))
                    EditorGlobals.CurrentGraph.AddRoot(node);
            }

            if (def.LookAt is { Length: >= 3 } la)
                OrientToward(node, new Vector3(la[0], la[1], la[2]));

            created[def.Name] = node;
        }

        // FlipMeshWinding removed: PrefabGen winding is correct for Scene View.

        private static void FrameCamera(TutorialCameraDef cam)
        {
            Vector3 eye = Vec(cam.Eye, new Vector3(5, 3, 5));
            Vector3 target = Vec(cam.Target, new Vector3(0, 0.5f, 0));
            Vector3 to = target - eye;
            if (to.LengthSquared < 1e-8f)
                to = new Vector3(0, -0.2f, -1f);

            // Match SceneView convention: LocalRotation = Rx(pitch) * Ry(yaw), looking along local -Z.
            // Calibrated against the known-good SeedDocsDemoScene eye/yaw/pitch pairing.
            float horizontal = MathF.Sqrt(to.X * to.X + to.Z * to.Z);
            float pitch = MathF.Atan2(to.Y, MathF.Max(1e-5f, horizontal));
            float yaw = MathF.Atan2(-to.X, -to.Z);
            EditorGlobals.EditorCameraYaw = yaw;
            EditorGlobals.EditorCameraPitch = pitch;

            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                EditorGlobals.EditorCamera.Owner.LocalPosition = eye;
                EditorGlobals.EditorCamera.Owner.LocalRotation =
                    Matrix4.CreateRotationX(pitch) * Matrix4.CreateRotationY(yaw);
            }

            Console.WriteLine($"[TutorialShots] camera eye=({eye.X:0.##},{eye.Y:0.##},{eye.Z:0.##}) yaw={MathHelper.RadiansToDegrees(yaw):0.#} pitch={MathHelper.RadiansToDegrees(pitch):0.#}");
        }

        private static void OrientToward(GraphNode node, Vector3 worldTarget)
        {
            Vector3 eye = node.WorldPosition;
            Vector3 to = worldTarget - eye;
            if (to.LengthSquared < 1e-8f) return;
            float horizontal = MathF.Sqrt(to.X * to.X + to.Z * to.Z);
            float pitch = MathF.Atan2(to.Y, MathF.Max(1e-5f, horizontal));
            float yaw = MathF.Atan2(-to.X, -to.Z);
            node.LocalRotation = Matrix4.CreateRotationX(pitch) * Matrix4.CreateRotationY(yaw);
        }

        /// <summary>
        /// Default PrefabGen PBR is chrome (high metallic) and vanishes into IBL for docs shots.
        /// Apply matte, slightly tinted materials so floors and primitives read clearly.
        /// </summary>
        private static void ApplyReadableMaterial(GraphNode node, string kind)
        {
            var mesh = node.GetComponent<StaticMeshComponent>();
            if (mesh?.Material is not MaterialPBR pbr) return;

            switch (kind)
            {
                case "plane":
                    pbr.AlbedoColor = new Vector4(0.58f, 0.52f, 0.44f, 1f);
                    pbr.Metallic = 0.02f;
                    pbr.Roughness = 0.92f;
                    break;
                case "marker":
                    pbr.AlbedoColor = new Vector4(0.95f, 0.72f, 0.18f, 1f);
                    pbr.Metallic = 0.05f;
                    pbr.Roughness = 0.45f;
                    break;
                case "sphere":
                    pbr.AlbedoColor = new Vector4(0.85f, 0.35f, 0.28f, 1f);
                    pbr.Metallic = 0.08f;
                    pbr.Roughness = 0.45f;
                    break;
                case "cube":
                default:
                    pbr.AlbedoColor = new Vector4(0.25f, 0.55f, 0.95f, 1f);
                    pbr.Metallic = 0.05f;
                    pbr.Roughness = 0.55f;
                    break;
            }
        }

        private static void ForceSolidMaterials(GraphNode node)
        {
            void Walk(GraphNode n)
            {
                var smc = n.GetComponent<StaticMeshComponent>();
                if (smc?.Material is MaterialPBR pbr)
                {
                    // Tutorial V3D export/reload can disagree with Scene View cull; draw both faces.
                    pbr.DisableCulling = true;
                    if (pbr.Metallic > 0.25f) pbr.Metallic = 0.12f;
                    if (pbr.Roughness < 0.2f) pbr.Roughness = 0.28f;
                }
                foreach (var child in n.Children.OfType<GraphNode>())
                    Walk(child);
            }
            Walk(node);
        }

        private static Vector3 Vec(float[]? arr, Vector3 fallback)
        {
            if (arr is { Length: >= 3 })
                return new Vector3(arr[0], arr[1], arr[2]);
            return fallback;
        }

        private static string? FindDocsRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "docs");
                if (File.Exists(Path.Combine(candidate, "assets", "tutorials", "tutorial-shots.json")))
                    return candidate;
                try
                {
                    string sibling = Path.GetFullPath(Path.Combine(dir.FullName, "..", "docs"));
                    if (File.Exists(Path.Combine(sibling, "assets", "tutorials", "tutorial-shots.json")))
                        return sibling;
                }
                catch { /* ignore */ }
                dir = dir.Parent;
            }
            const string fallback = @"C:\GameProjects\docs";
            return File.Exists(Path.Combine(fallback, "assets", "tutorials", "tutorial-shots.json")) ? fallback : null;
        }

        private static void SavePng(string path, byte[] bgra, int width, int height)
        {
            using var mat = Mat.FromPixelData(height, width, MatType.CV_8UC4, bgra);
            Cv2.ImWrite(path, mat);
        }
    }
}
