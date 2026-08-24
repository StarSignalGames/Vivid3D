using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCvSharp;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.UI;
using VirtualEditor.UI;

namespace VirtualEditor.Docs
{
    public sealed class DocsCaptureOptions
    {
        public bool Enabled { get; init; }
        public string ToolId { get; init; } = "s3d-editor";
        public string OutDir { get; init; } = "";
        public string? ProjectPath { get; init; }
        public int SettleFrames { get; init; } = 120;
        public int ClientWidth { get; init; } = 1600;
        public int ClientHeight { get; init; } = 900;

        public static DocsCaptureOptions? Parse(string[] args)
        {
            if (args == null || args.Length == 0) return null;

            string? toolId = null;
            string? outDir = null;
            string? project = null;
            int settle = 120;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--docs-capture", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        toolId = args[++i];
                    }
                    else
                    {
                        toolId = "s3d-editor";
                    }
                }
                else if (string.Equals(a, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    outDir = args[++i];
                }
                else if (string.Equals(a, "--project", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    project = args[++i];
                }
                else if (string.Equals(a, "--settle-frames", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out settle);
                }
                else if (!a.StartsWith("--", StringComparison.Ordinal) && project == null && Directory.Exists(a))
                {
                    project = a;
                }
            }

            if (string.IsNullOrWhiteSpace(toolId))
                return null;

            if (string.IsNullOrWhiteSpace(outDir))
            {
                outDir = FindDefaultOutDir(toolId!);
            }

            return new DocsCaptureOptions
            {
                Enabled = true,
                ToolId = toolId.Trim().ToLowerInvariant(),
                OutDir = Path.GetFullPath(outDir),
                ProjectPath = string.IsNullOrWhiteSpace(project) ? null : Path.GetFullPath(project),
                SettleFrames = Math.Max(30, settle)
            };
        }

        private static string FindDefaultOutDir(string toolId)
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string docs = Path.Combine(dir.FullName, "docs");
                if (Directory.Exists(docs))
                    return Path.Combine(docs, "assets", "editor", toolId);
                // Also handle repo layout where docs sits next to Virtual3D/
                string sibling = Path.Combine(dir.FullName, "..", "docs");
                try
                {
                    sibling = Path.GetFullPath(sibling);
                    if (Directory.Exists(sibling))
                        return Path.Combine(sibling, "assets", "editor", toolId);
                }
                catch { /* ignore */ }
                dir = dir.Parent;
            }

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "docs-capture", toolId);
        }
    }

    public static class DocsCaptureSession
    {
        public static DocsCaptureOptions? Options { get; private set; }
        public static bool IsActive => Options?.Enabled == true;

        private static int _frames;
        private static bool _done;
        private static S3DEditorCaptureTargets? _targets;
        private static MaterialEditorCaptureTargets? _materialTargets;
        private static EditorHubCaptureTargets? _hubTargets;

        public static void Configure(DocsCaptureOptions options)
        {
            Options = options;
            _frames = 0;
            _done = false;
            _targets = null;
            _materialTargets = null;
            _hubTargets = null;
        }

        public static void RegisterTargets(S3DEditorCaptureTargets targets)
        {
            _targets = targets;
            Console.WriteLine("[DocsCapture] S3DEditor targets registered.");
        }

        public static void RegisterMaterialTargets(MaterialEditorCaptureTargets targets)
        {
            _materialTargets = targets;
            Console.WriteLine("[DocsCapture] MaterialEditor targets registered.");
        }

        public static void RegisterHubTargets(EditorHubCaptureTargets targets)
        {
            _hubTargets = targets;
            Console.WriteLine("[DocsCapture] EditorHub targets registered.");
        }

        public static void Tick(Action requestClose)
        {
            if (!IsActive || _done || Options == null)
                return;

            _frames++;
            if (_frames < Options.SettleFrames)
                return;

            bool waiting =
                (string.Equals(Options.ToolId, "s3d-editor", StringComparison.OrdinalIgnoreCase) && _targets == null) ||
                (string.Equals(Options.ToolId, "tutorials", StringComparison.OrdinalIgnoreCase) && _targets == null) ||
                (string.Equals(Options.ToolId, "material-editor", StringComparison.OrdinalIgnoreCase) && _materialTargets == null) ||
                (string.Equals(Options.ToolId, "editor-hub", StringComparison.OrdinalIgnoreCase) && _hubTargets == null);

            if (waiting)
            {
                Console.WriteLine("[DocsCapture] No targets registered yet; waiting...");
                if (_frames > Options.SettleFrames + 300)
                {
                    Console.WriteLine("[DocsCapture] Timed out waiting for targets.");
                    _done = true;
                    requestClose();
                }
                return;
            }

            _done = true;
            try
            {
                if (string.Equals(Options.ToolId, "tutorials", StringComparison.OrdinalIgnoreCase))
                    TutorialDocsCapture.Run(_targets!, Options.OutDir);
                else if (string.Equals(Options.ToolId, "s3d-editor", StringComparison.OrdinalIgnoreCase))
                    CaptureS3DEditor(_targets!, Options.OutDir);
                else if (string.Equals(Options.ToolId, "material-editor", StringComparison.OrdinalIgnoreCase))
                    CaptureMaterialEditor(_materialTargets!, Options.OutDir);
                else if (string.Equals(Options.ToolId, "editor-hub", StringComparison.OrdinalIgnoreCase))
                    CaptureEditorHub(_hubTargets!, Options.OutDir);
                else
                    Console.WriteLine($"[DocsCapture] Unknown tool id: {Options.ToolId}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DocsCapture] ERROR: {ex}");
            }
            finally
            {
                DocsUiCapture.Dispose();
                requestClose();
            }
        }

        private static void CaptureS3DEditor(S3DEditorCaptureTargets t, string outDir)
        {
            if (GameUI.CurrentFont == null)
                Console.WriteLine("[DocsCapture] WARNING: GameUI.CurrentFont is null — text will be missing from captures.");

            Directory.CreateDirectory(outDir);
            var manifest = new List<object>();
            Console.WriteLine($"[DocsCapture] Writing PNGs to {outDir}");

            void Save(string id, UIControl? control, bool prepareWindow = false)
            {
                if (control == null)
                {
                    Console.WriteLine($"[DocsCapture] skip {id} (null)");
                    return;
                }

                try
                {
                    if (prepareWindow && control is IWindow window)
                        window.PrepareForDocsCapture();
                    else
                        control.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));

                    if (!DocsUiCapture.TryCaptureControl(control, out var bgra, out int w, out int h))
                    {
                        Console.WriteLine($"[DocsCapture] fail {id}");
                        return;
                    }

                    string file = id + ".png";
                    string path = Path.Combine(outDir, file);
                    SavePng(path, bgra, w, h);
                    manifest.Add(new { id, file, width = w, height = h, source = control.GetType().Name });
                    Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] fail {id}: {ex.Message}");
                }
            }

            void SaveIcon(string id, Tex2D? icon, int size = 32)
            {
                if (icon == null) return;
                if (!DocsUiCapture.TryCapture(draw =>
                    {
                        draw.DrawRect(Vector2.Zero, new Vector2(size, size), Vector4.One, icon);
                    }, new Vector2(size, size), out var bgra, out int w, out int h,
                    clearColor: new Vector4(0.12f, 0.13f, 0.15f, 1f)))
                {
                    return;
                }

                string file = id + ".png";
                string path = Path.Combine(outDir, file);
                SavePng(path, bgra, w, h);
                manifest.Add(new { id, file, width = w, height = h, source = "ProceduralIcons" });
                Console.WriteLine($"[DocsCapture] wrote {file}");
            }

            try
            {
                t.PrepareSceneForDocs?.Invoke();
                // Let Properties / Scene Graph rebuild against the seeded selection.
                // Several frames: property editors often populate on the target-change frame.
                for (int i = 0; i < 4; i++)
                {
                    t.Properties?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                    t.SceneGraph?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                    t.SceneView?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DocsCapture] PrepareSceneForDocs failed: {ex.Message}");
            }

            if (t.UI != null)
            {
                try
                {
                    var client = new Vector2(
                        Math.Max(800, t.UI.Size.X > 1 ? t.UI.Size.X : 1600),
                        Math.Max(600, t.UI.Size.Y > 1 ? t.UI.Size.Y : 900));
                    if (DocsUiCapture.TryCaptureGameUi(t.UI, client, out var bgra, out int w, out int h))
                    {
                        string file = "overview.png";
                        SavePng(Path.Combine(outDir, file), bgra, w, h);
                        manifest.Add(new { id = "overview", file, width = w, height = h, source = "GameUI" });
                        Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] overview failed: {ex.Message}");
                }
            }

            // Capture Content Browser while it is the active bottom tab
            if (t.ContentBrowser != null && t.ContentBrowser.Parent is EditorTabGroup bottomForContent)
            {
                int cIdx = bottomForContent.Windows.IndexOf(t.ContentBrowser);
                if (cIdx >= 0) bottomForContent.ActiveTabIndex = cIdx;
            }

            Save("menu-bar", t.MainMenu);
            Save("toolbar", t.ToolBar);
            Save("toolbar-transform", t.TransformGroup);
            Save("toolbar-mode", t.ModeGroup);
            Save("toolbar-snap", t.SnapGroup);
            Save("toolbar-camera", t.CameraGroup);
            Save("toolbar-playback", t.PlaybackGroup);
            Save("panel-scene-view", t.SceneView);
            Save("panel-scene-graph", t.SceneGraph);
            Save("panel-properties", t.Properties);
            Save("panel-content", t.ContentBrowser);

            if (t.ContentBrowser?.ToolBar != null)
                Save("panel-content-toolbar", t.ContentBrowser.ToolBar);

            // Console as active bottom tab
            if (t.Console != null && t.Console.Parent is EditorTabGroup bottomTabs)
            {
                int idx = bottomTabs.Windows.IndexOf(t.Console);
                if (idx >= 0) bottomTabs.ActiveTabIndex = idx;
            }
            Save("panel-console", t.Console);

            foreach (var dialog in t.Dialogs)
            {
                try
                {
                    IWindow? win = dialog.EnsureVisible?.Invoke();
                    if (win == null)
                    {
                        Console.WriteLine($"[DocsCapture] skip {dialog.Id} (null)");
                        continue;
                    }
                    win.IsVisible = true;
                    win.IsEnabled = true;
                    Save(dialog.Id, win, prepareWindow: true);
                    dialog.AfterCapture?.Invoke();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] dialog {dialog.Id}: {ex.Message}");
                    try { dialog.AfterCapture?.Invoke(); } catch { /* ignore */ }
                }
            }

            SaveIcon("icon-omni", ProceduralIcons.Omni32);
            SaveIcon("icon-translate", ProceduralIcons.Translate32);
            SaveIcon("icon-rotate", ProceduralIcons.Rotate32);
            SaveIcon("icon-scale", ProceduralIcons.Scale32);
            SaveIcon("icon-align", ProceduralIcons.Align32);
            SaveIcon("icon-play", ProceduralIcons.Play32);
            SaveIcon("icon-stop", ProceduralIcons.Stop32);
            SaveIcon("icon-translate-step", ProceduralIcons.TranslateStep32);
            SaveIcon("icon-rotate-step", ProceduralIcons.RotateStep32);

            string manifestPath = Path.Combine(outDir, "manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"[DocsCapture] wrote manifest.json ({manifest.Count} entries)");
        }

        private static void CaptureMaterialEditor(MaterialEditorCaptureTargets t, string outDir)
        {
            if (GameUI.CurrentFont == null)
                Console.WriteLine("[DocsCapture] WARNING: GameUI.CurrentFont is null — text will be missing from captures.");

            Directory.CreateDirectory(outDir);
            var manifest = new List<object>();
            Console.WriteLine($"[DocsCapture] Writing Material Editor PNGs to {outDir}");

            void Save(string id, UIControl? control, bool prepareWindow = false)
            {
                if (control == null)
                {
                    Console.WriteLine($"[DocsCapture] skip {id} (null)");
                    return;
                }

                try
                {
                    if (prepareWindow && control is IWindow window)
                        window.PrepareForDocsCapture();
                    else
                        control.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));

                    if (!DocsUiCapture.TryCaptureControl(control, out var bgra, out int w, out int h))
                    {
                        Console.WriteLine($"[DocsCapture] fail {id}");
                        return;
                    }

                    string file = id + ".png";
                    string path = Path.Combine(outDir, file);
                    SavePng(path, bgra, w, h);
                    manifest.Add(new { id, file, width = w, height = h, source = control.GetType().Name });
                    Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] fail {id}: {ex.Message}");
                }
            }

            void SaveIcon(string id, Tex2D? icon, int size = 32)
            {
                if (icon == null) return;
                if (!DocsUiCapture.TryCapture(draw =>
                    {
                        draw.DrawRect(Vector2.Zero, new Vector2(size, size), Vector4.One, icon);
                    }, new Vector2(size, size), out var bgra, out int w, out int h,
                    clearColor: new Vector4(0.12f, 0.13f, 0.15f, 1f)))
                {
                    return;
                }

                string file = id + ".png";
                SavePng(Path.Combine(outDir, file), bgra, w, h);
                manifest.Add(new { id, file, width = w, height = h, source = "ProceduralIcons" });
                Console.WriteLine($"[DocsCapture] wrote {file}");
            }

            // Prefer Properties tab for overview chrome
            if (t.Properties != null && t.Properties.Parent is EditorTabGroup propsForOverview)
            {
                int pIdx = propsForOverview.Windows.IndexOf(t.Properties);
                if (pIdx >= 0) propsForOverview.ActiveTabIndex = pIdx;
            }

            // Rebuild Properties against the prepared PropertyTarget before screenshots.
            try
            {
                t.Properties?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                t.Variables?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                t.MaterialGraph?.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DocsCapture] material pre-refresh failed: {ex.Message}");
            }

            if (t.UI != null)
            {
                try
                {
                    var client = new Vector2(
                        Math.Max(800, t.UI.Size.X > 1 ? t.UI.Size.X : 1600),
                        Math.Max(600, t.UI.Size.Y > 1 ? t.UI.Size.Y : 900));
                    if (DocsUiCapture.TryCaptureGameUi(t.UI, client, out var bgra, out int w, out int h))
                    {
                        string file = "overview.png";
                        SavePng(Path.Combine(outDir, file), bgra, w, h);
                        manifest.Add(new { id = "overview", file, width = w, height = h, source = "GameUI" });
                        Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] overview failed: {ex.Message}");
                }
            }

            // Properties tab active
            if (t.Properties != null && t.Properties.Parent is EditorTabGroup propsTabs)
            {
                int pIdx = propsTabs.Windows.IndexOf(t.Properties);
                if (pIdx >= 0) propsTabs.ActiveTabIndex = pIdx;
            }

            Save("menu-bar", t.MainMenu);
            Save("toolbar", t.ToolBar);
            Save("panel-preview", t.MaterialPreview);
            Save("panel-properties", t.Properties);
            Save("panel-graph", t.MaterialGraph);
            Save("panel-content", t.ContentBrowser);

            if (t.ContentBrowser?.ToolBar != null)
                Save("panel-content-toolbar", t.ContentBrowser.ToolBar);

            // Variables tab
            if (t.Variables != null && t.Variables.Parent is EditorTabGroup varTabs)
            {
                int vIdx = varTabs.Windows.IndexOf(t.Variables);
                if (vIdx >= 0) varTabs.ActiveTabIndex = vIdx;
            }
            Save("panel-variables", t.Variables);

            foreach (var dialog in t.Dialogs)
            {
                try
                {
                    IWindow? win = dialog.EnsureVisible?.Invoke();
                    if (win == null)
                    {
                        Console.WriteLine($"[DocsCapture] skip {dialog.Id} (null)");
                        continue;
                    }
                    win.IsVisible = true;
                    win.IsEnabled = true;
                    Save(dialog.Id, win, prepareWindow: true);
                    dialog.AfterCapture?.Invoke();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] dialog {dialog.Id}: {ex.Message}");
                    try { dialog.AfterCapture?.Invoke(); } catch { /* ignore */ }
                }
            }

            foreach (var overlay in t.Overlays)
            {
                try
                {
                    UIControl? ctrl = overlay.EnsureVisible?.Invoke();
                    if (ctrl == null)
                    {
                        Console.WriteLine($"[DocsCapture] skip {overlay.Id} (null)");
                        continue;
                    }
                    ctrl.IsVisible = true;
                    Save(overlay.Id, ctrl);
                    overlay.AfterCapture?.Invoke();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] overlay {overlay.Id}: {ex.Message}");
                    try { overlay.AfterCapture?.Invoke(); } catch { /* ignore */ }
                }
            }

            SaveIcon("icon-compile", ProceduralIcons.Compile32);
            SaveIcon("icon-clean", ProceduralIcons.Clean32);
            SaveIcon("icon-export", ProceduralIcons.Export32);

            CaptureMaterialNodes(outDir, manifest);

            string manifestPath = Path.Combine(outDir, "manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"[DocsCapture] wrote manifest.json ({manifest.Count} entries)");
        }

        private static void CaptureMaterialNodes(string outDir, List<object> manifest)
        {
            string nodesDir = Path.Combine(outDir, "nodes");
            Directory.CreateDirectory(nodesDir);

            var catalog = MaterialNodeDocsCatalog.Build();
            Console.WriteLine($"[DocsCapture] Capturing {catalog.Count} material node UIs...");

            int ok = 0;
            foreach (var entry in catalog)
            {
                try
                {
                    Type? type = FindMaterialNodeType(entry.ClassName);
                    if (type == null || Activator.CreateInstance(type) is not EditorNode node)
                    {
                        Console.WriteLine($"[DocsCapture] skip node {entry.Id} (create failed)");
                        continue;
                    }

                    node.Position = Vector2.Zero;
                    var control = new INodeControl(node);
                    control.Position = Vector2.Zero;
                    control.IsSelected = true;
                    control.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                    control.RecalculateSize(GameUI.CurrentFont);

                    if (!DocsUiCapture.TryCaptureControl(control, out var bgra, out int w, out int h,
                            clearColor: new Vector4(0.10f, 0.10f, 0.12f, 1f)))
                    {
                        Console.WriteLine($"[DocsCapture] fail node {entry.Id}");
                        continue;
                    }

                    string file = entry.Id + ".png";
                    string path = Path.Combine(nodesDir, file);
                    SavePng(path, bgra, w, h);
                    entry.Image = "nodes/" + file;
                    manifest.Add(new { id = entry.Id, file = entry.Image, width = w, height = h, source = entry.ClassName, category = entry.Category });
                    ok++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] fail node {entry.Id}: {ex.Message}");
                }
            }

            string catalogPath = Path.Combine(outDir, "nodes-catalog.json");
            File.WriteAllText(catalogPath, JsonSerializer.Serialize(catalog, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"[DocsCapture] wrote nodes-catalog.json ({ok}/{catalog.Count} node images)");
        }

        private static Type? FindMaterialNodeType(string className)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var t = asm.GetTypes().FirstOrDefault(x => x.Name == className && typeof(MaterialNode).IsAssignableFrom(x));
                    if (t != null) return t;
                }
                catch
                {
                    // dynamic assemblies may throw
                }
            }
            return null;
        }

        private static void CaptureEditorHub(EditorHubCaptureTargets t, string outDir)
        {
            if (GameUI.CurrentFont == null)
                Console.WriteLine("[DocsCapture] WARNING: GameUI.CurrentFont is null — text will be missing from captures.");

            Directory.CreateDirectory(outDir);
            var manifest = new List<object>();
            Console.WriteLine($"[DocsCapture] Writing Editor Hub PNGs to {outDir}");

            // Prefer explicit docs window size (same as Virtual3DEditorWindow Create); GameUI.Size is Host.ClientSize.
            int docsW = Options?.ClientWidth ?? 1600;
            int docsH = Options?.ClientHeight ?? 900;
            Console.WriteLine(
                $"[DocsCapture] diagnose: UI.Size={t.UI?.Size} HubView.Size={t.HubView?.Size} MainWindow.Size={t.MainWindow?.Size} " +
                $"docsClient={docsW}x{docsH} ContextNull={Virtual3D.Vulkan.VulkanEngine.Context == null} " +
                $"RTNull={Virtual3D.Draw.VulkanRTManager.Current == null}");

            void Save(string id, UIControl? control)
            {
                if (control == null)
                {
                    Console.WriteLine($"[DocsCapture] skip {id} (null)");
                    return;
                }

                try
                {
                    control.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016));
                    if (!DocsUiCapture.TryCaptureControl(control, out var bgra, out int w, out int h))
                    {
                        Console.WriteLine(
                            $"[DocsCapture] fail {id} control.Size={control.Size} " +
                            $"ContextNull={Virtual3D.Vulkan.VulkanEngine.Context == null} " +
                            $"RTNull={Virtual3D.Draw.VulkanRTManager.Current == null}");
                        return;
                    }

                    string file = id + ".png";
                    SavePng(Path.Combine(outDir, file), bgra, w, h);
                    manifest.Add(new { id, file, width = w, height = h, source = control.GetType().Name });
                    Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] fail {id}: {ex.Message}");
                }
            }

            if (t.UI != null)
            {
                try
                {
                    // Prefer Window/docs client size when GameUI.Size is unset/tiny (matches S3D overview fallback pattern).
                    float uiW = t.UI.Size.X > 1 ? t.UI.Size.X : docsW;
                    float uiH = t.UI.Size.Y > 1 ? t.UI.Size.Y : docsH;
                    var client = new Vector2(Math.Max(800, uiW), Math.Max(600, uiH));
                    if (DocsUiCapture.TryCaptureGameUi(t.UI, client, out var bgra, out int w, out int h))
                    {
                        string file = "overview.png";
                        SavePng(Path.Combine(outDir, file), bgra, w, h);
                        manifest.Add(new { id = "overview", file, width = w, height = h, source = "GameUI" });
                        Console.WriteLine($"[DocsCapture] wrote {file} ({w}x{h})");
                    }
                    else
                    {
                        Console.WriteLine(
                            $"[DocsCapture] overview failed client={client} UI.Size={t.UI.Size} " +
                            $"ContextNull={Virtual3D.Vulkan.VulkanEngine.Context == null} " +
                            $"RTNull={Virtual3D.Draw.VulkanRTManager.Current == null}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DocsCapture] overview failed: {ex.Message}");
                }
            }

            Save("hub-view", t.HubView);
            Save("main-window", t.MainWindow);

            if (t.HubView != null)
            {
                t.HubView.SelectCategory(EditorHubCategory.Scene);
                Save("category-scene", t.HubView);
                t.HubView.SelectCategory(EditorHubCategory.Shading);
                Save("category-shading", t.HubView);
                t.HubView.SelectCategory(EditorHubCategory.UI);
                Save("category-ui", t.HubView);
                t.HubView.SelectCategory(EditorHubCategory.All);
            }

            string manifestPath = Path.Combine(outDir, "manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"[DocsCapture] Editor Hub complete. Manifest: {manifestPath}");
        }

        private static void SavePng(string path, byte[] bgra, int width, int height)
        {
            using var mat = Mat.FromPixelData(height, width, MatType.CV_8UC4, bgra);
            Cv2.ImEncode(".png", mat, out byte[] png);
            File.WriteAllBytes(path, png);
        }
    }
}
