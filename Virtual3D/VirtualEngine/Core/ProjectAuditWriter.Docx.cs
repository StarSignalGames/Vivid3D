using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Virtual3D.Core
{
    public static partial class ProjectAuditWriter
    {
        /// <summary>Word (.docx) image width in EMUs (English Metric Units). 5 inches.</summary>
        private const long ImageWidthEmu = 5L * 914400L;

        private const string BookmarkBottlenecks = "audit_bottlenecks";

        public static void WriteDocxToFile(string outputPath, string? projectRoot = null, AuditExportOptions? options = null)
        {
            Report(options, 0.01f, "Collecting project audit...");
            var doc = Collect(projectRoot, options);
            Report(options, 0.93f, "Writing Word document...");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

            if (File.Exists(outputPath))
                File.Delete(outputPath);

            using var word = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
            var main = word.AddMainDocumentPart();
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            int nextBookmarkId = 1;

            body.AppendChild(MakeHeading($"Virtual3D Project Audit", 0));
            body.AppendChild(MakeParagraph($"Generated: {doc.GeneratedLocal:yyyy-MM-dd HH:mm:ss} (UTC {doc.GeneratedUtc:yyyy-MM-dd HH:mm:ss}Z)"));
            body.AppendChild(MakeParagraph($"Project: {doc.ProjectRoot}"));
            body.AppendChild(MakeParagraph($"Scene files: {doc.Scenes.Count}"));
            body.AppendChild(MakeParagraph($"Mode: {doc.EngineMode}"));
            body.AppendChild(MakeParagraph(
                "Every .scene under the project is listed with settings, node tree, components, interactions, GameNode mesh paths, mesh attachments, and children. Static/skeletal meshes include an offscreen rendered preview when available; SceneImage / albedo files are embedded when they resolve on disk."));

            AppendIndexDocx(body, doc);

            if (doc.Scenes.Count == 0)
            {
                body.AppendChild(MakeParagraph("(No .scene files found under the project root.)"));
            }
            else
            {
                foreach (var scene in doc.Scenes)
                    AppendSceneDocx(main, body, scene, ref nextBookmarkId);
            }

            AppendBottlenecksDocx(body, doc, ref nextBookmarkId);

            body.AppendChild(MakeHeading("End of Project Audit", 1));
            main.Document.Save();
            Report(options, 1f, "Done");
        }

        /// <summary>
        /// Clickable index of later sections: one entry per scene, then Bottlenecks last.
        /// </summary>
        private static void AppendIndexDocx(Body body, AuditDocument doc)
        {
            body.AppendChild(MakeHeading("Index", 1));
            body.AppendChild(MakeParagraph("Click an entry to jump to that section."));

            if (doc.Scenes.Count == 0)
            {
                body.AppendChild(MakeParagraph("(No scenes to index.)"));
            }
            else
            {
                foreach (var scene in doc.Scenes)
                {
                    string label = string.IsNullOrEmpty(scene.LoadError)
                        ? $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath} ({scene.NodeCount} nodes)"
                        : $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath} (load failed)";
                    body.AppendChild(MakeInternalLinkParagraph(SceneBookmarkName(scene.Index), label));
                }
            }

            body.AppendChild(MakeInternalLinkParagraph(BookmarkBottlenecks, "Bottlenecks"));
        }

        private static void AppendBottlenecksDocx(Body body, AuditDocument doc, ref int nextBookmarkId)
        {
            body.AppendChild(MakeBookmarkedHeading("Bottlenecks", 1, BookmarkBottlenecks, ref nextBookmarkId));
            body.AppendChild(MakeParagraph(
                "Heuristic flags from the collected audit: high-triangle meshes, 4K/8K (or very large) textures, oversized scenes, and heavy shadow-light counts. Thresholds: meshes ≥100k / 500k / 1M tris; textures ≥4096 / 8192 px or ≥16 MB on disk; scenes ≥2k / 5k nodes; ≥8 shadow lights."));

            if (doc.Bottlenecks.Count == 0)
            {
                body.AppendChild(MakeParagraph("No trace of bottlenecks"));
                return;
            }

            body.AppendChild(MakeParagraph($"{doc.Bottlenecks.Count} finding(s)"));
            body.AppendChild(MakeAttachmentTable(
                new[] { "Severity", "Category", "Summary", "Detail" },
                doc.Bottlenecks.Select(b => new[]
                {
                    b.Severity,
                    b.Category,
                    b.Summary,
                    b.Detail
                })));
        }

        private static void AppendSceneDocx(MainDocumentPart main, Body body, AuditScene scene, ref int nextBookmarkId)
        {
            string title = $"Scene {scene.Index}/{scene.Total}: {scene.RelativePath}";
            body.AppendChild(MakeBookmarkedHeading(title, 1, SceneBookmarkName(scene.Index), ref nextBookmarkId));
            body.AppendChild(MakeParagraph($"Absolute: {scene.AbsolutePath}"));

            if (!string.IsNullOrEmpty(scene.LoadError))
            {
                body.AppendChild(MakeParagraph($"LOAD FAILED: {scene.LoadError}", bold: true));
                return;
            }

            if (!string.IsNullOrEmpty(scene.SceneImagePath))
            {
                body.AppendChild(MakeParagraph("Scene preview:"));
                TryAppendImage(main, body, scene.SceneImagePath!);
            }

            body.AppendChild(MakeHeading("Scene Settings", 2));
            body.AppendChild(MakeKeyValueTable(scene.Settings));

            body.AppendChild(MakeHeading("Scene Graph", 2));
            if (scene.Roots.Count == 0)
            {
                body.AppendChild(MakeParagraph("(empty — no serializable root nodes)"));
                return;
            }

            body.AppendChild(MakeParagraph($"Root nodes: {scene.Roots.Count}"));
            foreach (var root in scene.Roots)
                AppendNodeDocx(main, body, root);

            body.AppendChild(MakeParagraph($"Nodes audited in this scene: {scene.NodeCount}"));
        }

        private static void AppendNodeDocx(MainDocumentPart main, Body body, AuditNode node)
        {
            int headingLevel = Math.Clamp(2 + node.Depth, 2, 6);
            body.AppendChild(MakeHeading($"[{node.Ordinal}] {node.Name} ({node.TypeName})", headingLevel));
            body.AppendChild(MakeParagraph($"CLR: {node.FullTypeName}"));
            body.AppendChild(MakeParagraph($"StableId: {node.StableId}"));
            body.AppendChild(MakeParagraph($"Path: {node.Path}"));

            if (node.Properties.Count > 0)
                body.AppendChild(MakeKeyValueTable(node.Properties));

            foreach (var img in node.PreviewImagePaths.Take(3))
                TryAppendImage(main, body, img);

            // Components table
            body.AppendChild(MakeParagraph($"Components ({node.Components.Count})", bold: true));
            if (node.Components.Count == 0)
            {
                body.AppendChild(MakeParagraph("(none)"));
            }
            else
            {
                body.AppendChild(MakeAttachmentTable(
                    new[] { "#", "Type", "Name", "Enabled", "Summary" },
                    node.Components.Select(c => new[]
                    {
                        c.Index.ToString(),
                        c.TypeName,
                        c.Name,
                        c.EnabledOrActive ? "Yes" : "No",
                        c.Summary
                    })));

                foreach (var c in node.Components)
                {
                    if (c.Properties.Count == 0 && c.PreviewImagePaths.Count == 0)
                        continue;
                    body.AppendChild(MakeParagraph($"Component detail: {c.TypeName} '{c.Name}'", bold: true));
                    if (c.Properties.Count > 0)
                        body.AppendChild(MakeKeyValueTable(c.Properties));
                    foreach (var img in c.PreviewImagePaths.Take(2))
                        TryAppendImage(main, body, img);
                }
            }

            // Interactions table
            body.AppendChild(MakeParagraph($"Interactions ({node.Interactions.Count})", bold: true));
            if (node.Interactions.Count == 0)
            {
                body.AppendChild(MakeParagraph("(none)"));
            }
            else
            {
                body.AppendChild(MakeAttachmentTable(
                    new[] { "#", "Type", "Name", "Active", "Summary" },
                    node.Interactions.Select(ix => new[]
                    {
                        ix.Index.ToString(),
                        ix.TypeName,
                        ix.Name,
                        ix.EnabledOrActive ? "Yes" : "No",
                        ix.Summary
                    })));

                foreach (var ix in node.Interactions.Where(i => i.Properties.Count > 0))
                {
                    body.AppendChild(MakeParagraph($"Interaction detail: {ix.TypeName} '{ix.Name}'", bold: true));
                    body.AppendChild(MakeKeyValueTable(ix.Properties));
                }
            }

            if (node.MeshAttachments.Count > 0)
            {
                body.AppendChild(MakeParagraph($"Mesh attachments ({node.MeshAttachments.Count})", bold: true));
                foreach (var (parentPath, att) in node.MeshAttachments)
                {
                    body.AppendChild(MakeParagraph($"Under mesh: {parentPath}"));
                    AppendNodeDocx(main, body, att);
                }
            }

            foreach (var child in node.Children)
                AppendNodeDocx(main, body, child);
        }

        private static string SceneBookmarkName(int sceneIndex)
            => $"audit_scene_{sceneIndex}";

        private static Paragraph MakeBookmarkedHeading(string text, int level, string bookmarkName, ref int nextBookmarkId)
        {
            string styleId = level <= 0 ? "Title" : $"Heading{Math.Clamp(level, 1, 6)}";
            string id = nextBookmarkId.ToString(CultureInfo.InvariantCulture);
            nextBookmarkId++;

            var paragraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = styleId }));
            paragraph.AppendChild(new BookmarkStart { Id = id, Name = bookmarkName });
            paragraph.AppendChild(new Run(new Text(text)));
            paragraph.AppendChild(new BookmarkEnd { Id = id });
            return paragraph;
        }

        private static Paragraph MakeInternalLinkParagraph(string bookmarkName, string label)
        {
            var link = new Hyperlink { Anchor = bookmarkName, History = true };
            link.AppendChild(new Run(
                new RunProperties(
                    new Color { Val = "0563C1" },
                    new Underline { Val = UnderlineValues.Single }),
                new Text(label)));
            return new Paragraph(link);
        }

        private static Paragraph MakeHeading(string text, int level)
        {
            // Word built-in styles: Title / Heading1..Heading6
            string styleId = level <= 0 ? "Title" : $"Heading{Math.Clamp(level, 1, 6)}";
            return new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
                new Run(new Text(text)));
        }

        private static Paragraph MakeParagraph(string text, bool bold = false)
        {
            var runProps = bold ? new RunProperties(new Bold()) : null;
            var run = runProps == null
                ? new Run(new Text(text))
                : new Run(runProps, new Text(text));
            return new Paragraph(run);
        }

        private static Table MakeKeyValueTable(IReadOnlyList<(string Key, string Value)> rows)
        {
            var table = NewStyledTable();
            table.AppendChild(MakeHeaderRow("Property", "Value"));
            foreach (var (key, value) in rows)
                table.AppendChild(MakeDataRow(key, value));
            return table;
        }

        private static Table MakeAttachmentTable(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
        {
            var table = NewStyledTable();
            table.AppendChild(MakeHeaderRow(headers.ToArray()));
            foreach (var row in rows)
                table.AppendChild(MakeDataRow(row));
            return table;
        }

        private static Table NewStyledTable()
        {
            var table = new Table();
            table.AppendChild(new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4 },
                    new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 },
                    new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 })));
            return table;
        }

        private static TableRow MakeHeaderRow(params string[] cells)
        {
            var row = new TableRow();
            foreach (string cell in cells)
            {
                row.AppendChild(new TableCell(
                    new TableCellProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = "D9E2F3" }),
                    new Paragraph(new Run(new RunProperties(new Bold()), new Text(cell ?? "")))));
            }
            return row;
        }

        private static TableRow MakeDataRow(params string[] cells)
        {
            var row = new TableRow();
            foreach (string cell in cells)
                row.AppendChild(new TableCell(new Paragraph(new Run(new Text(cell ?? "")))));
            return row;
        }

        private static void TryAppendImage(MainDocumentPart main, Body body, string imagePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                    return;

                PartTypeInfo? partType = ExtToImagePartType(Path.GetExtension(imagePath));
                if (partType == null)
                    return;

                // Cap huge assets: skip files over ~12 MB to keep audits usable.
                var info = new FileInfo(imagePath);
                if (info.Length > 12L * 1024 * 1024)
                {
                    body.AppendChild(MakeParagraph($"(Skipped large image {Path.GetFileName(imagePath)}, {info.Length / (1024 * 1024)} MB)"));
                    return;
                }

                var imagePart = main.AddImagePart(partType.Value);
                using (var stream = File.OpenRead(imagePath))
                    imagePart.FeedData(stream);

                string relId = main.GetIdOfPart(imagePart);
                long cx = ImageWidthEmu;
                long cy = ImageWidthEmu; // square placeholder; Word will letterbox visually for non-square
                // Prefer preserving aspect if we can read pixels cheaply — use StbImageSharp if available.
                TryGetImageSizeEmu(imagePath, out cx, out cy);

                body.AppendChild(new Paragraph(
                    new Run(new Drawing(
                        new DW.Inline(
                            new DW.Extent { Cx = cx, Cy = cy },
                            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                            new DW.DocProperties { Id = (UInt32Value)1U, Name = Path.GetFileName(imagePath) },
                            new DW.NonVisualGraphicFrameDrawingProperties(
                                new A.GraphicFrameLocks { NoChangeAspect = true }),
                            new A.Graphic(
                                new A.GraphicData(
                                    new PIC.Picture(
                                        new PIC.NonVisualPictureProperties(
                                            new PIC.NonVisualDrawingProperties { Id = 0U, Name = Path.GetFileName(imagePath) },
                                            new PIC.NonVisualPictureDrawingProperties()),
                                        new PIC.BlipFill(
                                            new A.Blip { Embed = relId },
                                            new A.Stretch(new A.FillRectangle())),
                                        new PIC.ShapeProperties(
                                            new A.Transform2D(
                                                new A.Offset { X = 0L, Y = 0L },
                                                new A.Extents { Cx = cx, Cy = cy }),
                                            new A.PresetGeometry(new A.AdjustValueList())
                                            { Preset = A.ShapeTypeValues.Rectangle }))
                                )
                                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
                        {
                            DistanceFromTop = 0U,
                            DistanceFromBottom = 0U,
                            DistanceFromLeft = 0U,
                            DistanceFromRight = 0U
                        }))));

                body.AppendChild(MakeParagraph(Path.GetFileName(imagePath)));
            }
            catch (Exception ex)
            {
                body.AppendChild(MakeParagraph($"(Could not embed image '{imagePath}': {ex.Message})"));
            }
        }

        private static void TryGetImageSizeEmu(string path, out long cx, out long cy)
        {
            cx = ImageWidthEmu;
            cy = ImageWidthEmu;
            try
            {
                using var stream = File.OpenRead(path);
                var result = StbImageSharp.ImageInfo.FromStream(stream);
                if (result == null || result.Value.Width <= 0 || result.Value.Height <= 0)
                    return;

                int w = result.Value.Width;
                int h = result.Value.Height;
                cx = ImageWidthEmu;
                cy = ImageWidthEmu * h / w;
                if (cy < 1) cy = ImageWidthEmu / 4;
            }
            catch
            {
                // keep square fallback
            }
        }

        private static PartTypeInfo? ExtToImagePartType(string ext) => ext.ToLowerInvariant() switch
        {
            ".png" => ImagePartType.Png,
            ".jpg" or ".jpeg" => ImagePartType.Jpeg,
            ".gif" => ImagePartType.Gif,
            ".bmp" => ImagePartType.Bmp,
            ".tif" or ".tiff" => ImagePartType.Tiff,
            _ => null
        };
    }
}
