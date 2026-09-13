using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Virtual3D.Documents;

namespace Virtual3D.Core
{
    public static partial class ProjectAuditWriter
    {
        public static void WriteMxToFile(string outputPath, string? projectRoot = null, AuditExportOptions? options = null)
        {
            Report(options, 0.01f, "Collecting project audit...");
            var audit = Collect(projectRoot, options);
            Report(options, 0.93f, "Writing MX document...");
            var mx = BuildMx(audit);
            mx.Save(outputPath);
            Report(options, 1f, "Done");
        }

        private static MX BuildMx(AuditDocument doc)
        {
            var mx = new MX
            {
                Title = "Virtual3D Project Audit",
                Author = "Virtual3D",
                Created = doc.GeneratedLocal,
                Modified = DateTime.Now,
                Summary = $"Project audit of {doc.ProjectRoot} ({doc.Scenes.Count} scene file(s))."
            };
            mx.Properties["project"] = doc.ProjectRoot;
            mx.Properties["engineMode"] = doc.EngineMode;
            mx.Properties["sceneCount"] = doc.Scenes.Count.ToString(CultureInfo.InvariantCulture);

            var overview = mx.AddPage("overview", "Overview");
            mx.AddIndex("overview", "Overview", overview.Id);
            var scenesFolder = mx.AddIndex("scenes", "Scenes");

            BuildOverviewPage(mx, overview, doc);

            if (doc.Scenes.Count == 0)
            {
                mx.AddParagraph(overview, "(No .scene files found under the project root.)");
            }
            else
            {
                foreach (var scene in doc.Scenes)
                {
                    string pageId = ScenePageId(scene.Index);
                    var page = mx.AddPage(pageId, $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath}");
                    string indexTitle = string.IsNullOrEmpty(scene.LoadError)
                        ? $"{scene.Index}. {scene.RelativePath} ({scene.NodeCount} nodes)"
                        : $"{scene.Index}. {scene.RelativePath} (load failed)";
                    var sceneIndex = mx.AddIndex($"scene-{scene.Index}", indexTitle, pageId, parent: scenesFolder);
                    AppendSceneMx(mx, page, scene, sceneIndex);
                }
            }

            var bottlenecks = mx.AddPage("bottlenecks", "Bottlenecks");
            mx.AddIndex("bottlenecks", "Bottlenecks", bottlenecks.Id);
            AppendBottlenecksMx(mx, bottlenecks, doc);

            return mx;
        }

        private static void BuildOverviewPage(MX mx, MxPage page, AuditDocument doc)
        {
            mx.AddHeading(page, 1, "Virtual3D Project Audit", "title");
            mx.AddParagraph(page, $"Generated: {doc.GeneratedLocal:yyyy-MM-dd HH:mm:ss} (UTC {doc.GeneratedUtc:yyyy-MM-dd HH:mm:ss}Z)");
            mx.AddParagraph(page, $"Project: {doc.ProjectRoot}");
            mx.AddParagraph(page, $"Scene files: {doc.Scenes.Count}");
            mx.AddParagraph(page, $"Mode: {doc.EngineMode}");
            mx.AddParagraph(page,
                "Every .scene under the project is listed with settings, node tree, components, interactions, GameNode mesh paths, mesh attachments, and children. Static/skeletal meshes include an offscreen rendered preview when available; SceneImage / albedo files are embedded when they resolve on disk.");

            mx.AddHeading(page, 2, "Index", "index");
            mx.AddParagraph(page, "Use the left outline, or click a link below, to jump to that section.");

            if (doc.Scenes.Count == 0)
            {
                mx.AddParagraph(page, "(No scenes to index.)");
            }
            else
            {
                mx.AddList(page, doc.Scenes.Select(scene =>
                {
                    string label = string.IsNullOrEmpty(scene.LoadError)
                        ? $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath} ({scene.NodeCount} nodes)"
                        : $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath} (load failed)";
                    return (label, (string?)MX.PageHref(ScenePageId(scene.Index)));
                }), ordered: true);
            }

            mx.AddLink(page, "Bottlenecks", MX.PageHref("bottlenecks"));
        }

        private static void AppendBottlenecksMx(MX mx, MxPage page, AuditDocument doc)
        {
            mx.AddHeading(page, 1, "Bottlenecks", "bottlenecks");
            mx.AddLink(page, "Back to Overview", MX.PageHref("overview"));
            mx.AddParagraph(page,
                "Heuristic flags from the collected audit: high-triangle meshes, 4K/8K (or very large) textures, oversized scenes, and heavy shadow-light counts. Thresholds: meshes ≥100k / 500k / 1M tris; textures ≥4096 / 8192 px or ≥16 MB on disk; scenes ≥2k / 5k nodes; ≥8 shadow lights.");

            if (doc.Bottlenecks.Count == 0)
            {
                mx.AddParagraph(page, "No trace of bottlenecks");
                return;
            }

            mx.AddParagraph(page, $"{doc.Bottlenecks.Count} finding(s)", bold: true);
            mx.AddTable(page,
                new[] { "Severity", "Category", "Summary", "Detail" },
                doc.Bottlenecks.Select(b => (System.Collections.Generic.IReadOnlyList<string>)new[]
                {
                    b.Severity,
                    b.Category,
                    b.Summary,
                    b.Detail
                }));
        }

        private static void AppendSceneMx(MX mx, MxPage page, AuditScene scene, MxIndexNode sceneIndex)
        {
            mx.AddHeading(page, 1, $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath}", "title");
            mx.AddLink(page, "Back to Overview", MX.PageHref("overview"));
            mx.AddParagraph(page, $"Absolute: {scene.AbsolutePath}");

            if (!string.IsNullOrEmpty(scene.LoadError))
            {
                mx.AddCallout(page, "warning", $"LOAD FAILED: {scene.LoadError}");
                return;
            }

            if (!string.IsNullOrEmpty(scene.SceneImagePath))
            {
                mx.AddParagraph(page, "Scene preview:", bold: true);
                mx.AddImageFromFile(page, scene.SceneImagePath, Path.GetFileName(scene.SceneImagePath));
            }

            mx.AddHeading(page, 2, "Scene Settings", "settings");
            if (scene.Settings.Count > 0)
                mx.AddKeyValueTable(page, scene.Settings);

            mx.AddHeading(page, 2, "Scene Graph", "graph");
            if (scene.Roots.Count == 0)
            {
                mx.AddParagraph(page, "(empty — no serializable root nodes)");
                return;
            }

            mx.AddParagraph(page, $"Root nodes: {scene.Roots.Count}");
            mx.AddList(page, scene.Roots.Select(root =>
                ($"[{root.Ordinal}] {root.Name} ({root.TypeName})", (string?)MX.PageHref(page.Id, NodeBlockId(scene.Index, root.Ordinal)))),
                ordered: true);

            foreach (var root in scene.Roots)
            {
                mx.AddIndex(
                    $"s{scene.Index}-n{root.Ordinal}",
                    $"[{root.Ordinal}] {root.Name}",
                    page.Id,
                    NodeBlockId(scene.Index, root.Ordinal),
                    sceneIndex);
                AppendNodeMx(mx, page, scene, root);
            }

            mx.AddParagraph(page, $"Nodes audited in this scene: {scene.NodeCount}");
        }

        private static void AppendNodeMx(MX mx, MxPage page, AuditScene scene, AuditNode node)
        {
            int headingLevel = Math.Clamp(2 + node.Depth, 2, 6);
            mx.AddHeading(page, headingLevel, $"[{node.Ordinal}] {node.Name} ({node.TypeName})", NodeBlockId(scene.Index, node.Ordinal));
            mx.AddParagraph(page, $"CLR: {node.FullTypeName}");
            mx.AddParagraph(page, $"StableId: {node.StableId}");
            mx.AddParagraph(page, $"Path: {node.Path}");

            if (node.Properties.Count > 0)
                mx.AddKeyValueTable(page, node.Properties);

            foreach (var img in node.PreviewImagePaths.Take(3))
                mx.AddImageFromFile(page, img);

            mx.AddParagraph(page, $"Components ({node.Components.Count})", bold: true);
            if (node.Components.Count == 0)
            {
                mx.AddParagraph(page, "(none)");
            }
            else
            {
                mx.AddTable(page,
                    new[] { "#", "Type", "Name", "Enabled", "Summary" },
                    node.Components.Select(c => (System.Collections.Generic.IReadOnlyList<string>)new[]
                    {
                        c.Index.ToString(CultureInfo.InvariantCulture),
                        c.TypeName,
                        c.Name,
                        c.EnabledOrActive ? "Yes" : "No",
                        c.Summary
                    }));

                foreach (var c in node.Components)
                {
                    if (c.Properties.Count == 0 && c.PreviewImagePaths.Count == 0)
                        continue;
                    mx.AddParagraph(page, $"Component detail: {c.TypeName} '{c.Name}'", bold: true);
                    if (c.Properties.Count > 0)
                        mx.AddKeyValueTable(page, c.Properties);
                    foreach (var img in c.PreviewImagePaths.Take(2))
                        mx.AddImageFromFile(page, img);
                }
            }

            mx.AddParagraph(page, $"Interactions ({node.Interactions.Count})", bold: true);
            if (node.Interactions.Count == 0)
            {
                mx.AddParagraph(page, "(none)");
            }
            else
            {
                mx.AddTable(page,
                    new[] { "#", "Type", "Name", "Active", "Summary" },
                    node.Interactions.Select(ix => (System.Collections.Generic.IReadOnlyList<string>)new[]
                    {
                        ix.Index.ToString(CultureInfo.InvariantCulture),
                        ix.TypeName,
                        ix.Name,
                        ix.EnabledOrActive ? "Yes" : "No",
                        ix.Summary
                    }));

                foreach (var ix in node.Interactions.Where(i => i.Properties.Count > 0))
                {
                    mx.AddParagraph(page, $"Interaction detail: {ix.TypeName} '{ix.Name}'", bold: true);
                    mx.AddKeyValueTable(page, ix.Properties);
                }
            }

            if (node.MeshAttachments.Count > 0)
            {
                mx.AddParagraph(page, $"Mesh attachments ({node.MeshAttachments.Count})", bold: true);
                foreach (var (parentPath, att) in node.MeshAttachments)
                {
                    mx.AddParagraph(page, $"Under mesh: {parentPath}");
                    AppendNodeMx(mx, page, scene, att);
                }
            }

            foreach (var child in node.Children)
                AppendNodeMx(mx, page, scene, child);
        }

        private static string ScenePageId(int sceneIndex) => $"scene-{sceneIndex}";

        private static string NodeBlockId(int sceneIndex, int ordinal) => $"s{sceneIndex}-n{ordinal}";
    }
}
