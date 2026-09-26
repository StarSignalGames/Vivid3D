using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Scene-graph optimizer: audits nodes/meshes/lights/colliders and applies safe fixes
    /// without touching renderer/global settings or protected gameplay/camera nodes.
    /// </summary>
    public class ISceneOptimizerDialog : IWindow
    {
        private const float ContentWidth = 520f;
        private const float SmallPropRadius = 0.85f;
        private const int HighPolyTris = 50_000;
        private const int HeavyTriMeshTris = 500;
        private const float LightOverlapEpsilon = 0.05f;

        public Action? OnSceneOptimized { get; set; }

        private readonly IVBox _root;
        private readonly TextLabel _lblHealth;
        private readonly TextLabel _lblSummary;
        private readonly IVBox _issuesPanel;
        private readonly TextLabel _lblStatus;

        private SceneReport? _report;
        private HashSet<string>? _referencedIds;

        private static readonly PropertyInfo PropSmcCastShadows =
            typeof(StaticMeshComponent).GetProperty(nameof(StaticMeshComponent.CastShadows))!;
        private static readonly PropertyInfo PropLightCastShadows =
            typeof(GameLight3D).GetProperty(nameof(GameLight3D.CastShadows))!;
        private static readonly PropertyInfo PropLightShadowRes =
            typeof(GameLight3D).GetProperty(nameof(GameLight3D.ShadowResolution))!;
        private static readonly PropertyInfo PropNodeActive =
            typeof(GraphNode).GetProperty(nameof(GraphNode.IsActive))!;

        public ISceneOptimizerDialog()
        {
            Title = Loc.T("Scene Optimizer");
            Size = new Vector2(ContentWidth + 36, 640);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = true;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);

            _root = new IVBox
            {
                Padding = new Vector4(14, 14, 14, 14),
                Interval = 8,
                AutoSizeChildren = true,
                Size = new Vector2(ContentWidth, 200)
            };

            _root.AddChild(new TextLabel
            {
                Text = Loc.T("Analyzes the scene graph (nodes, meshes, lights, colliders) and applies safe fixes that do not break cameras or gameplay."),
                Size = new Vector2(ContentWidth, 40),
                TextScale = 0.62f,
                LabelTextStyle = LabelTextStyle.Hint
            });

            var btnRow = new IHBox { Size = new Vector2(ContentWidth, 28), Interval = 8, AutoSizeChildren = false };
            var btnAnalyze = new IButton { Text = Loc.T("Analyze"), Size = new Vector2(100, 28) };
            btnAnalyze.OnClick = Analyze;
            var btnFixAll = new IButton
            {
                Text = Loc.T("Fix All Safe"),
                Size = new Vector2(120, 28),
                Color = new Vector4(0.2f, 0.45f, 0.35f, 1.0f)
            };
            btnFixAll.OnClick = FixAllSafe;
            var btnClose = new IButton { Text = Loc.T("Close"), Size = new Vector2(90, 28) };
            btnClose.OnClick = CloseWindow;
            btnRow.AddChild(btnAnalyze);
            btnRow.AddChild(btnFixAll);
            btnRow.AddChild(new UIControl { Size = new Vector2(1, 1) });
            btnRow.AddChild(btnClose);
            _root.AddChild(btnRow);

            _lblHealth = new TextLabel
            {
                Text = Loc.T("Health: —"),
                Size = new Vector2(ContentWidth, 22),
                TextScale = 0.85f,
                LabelTextStyle = LabelTextStyle.SectionHeader
            };
            _root.AddChild(_lblHealth);

            _lblSummary = new TextLabel
            {
                Text = Loc.T("Click Analyze to scan the current scene."),
                Size = new Vector2(ContentWidth, 72),
                TextScale = 0.62f
            };
            _root.AddChild(_lblSummary);

            _root.AddChild(new TextLabel
            {
                Text = Loc.T("Issues"),
                Size = new Vector2(ContentWidth, 20),
                TextScale = 0.75f,
                LabelTextStyle = LabelTextStyle.SectionHeader
            });

            _issuesPanel = new IVBox
            {
                Padding = Vector4.Zero,
                Interval = 10,
                AutoSizeChildren = true,
                Size = new Vector2(ContentWidth, 40)
            };
            _root.AddChild(_issuesPanel);

            _lblStatus = new TextLabel
            {
                Text = "",
                Size = new Vector2(ContentWidth, 24),
                TextScale = 0.62f,
                LabelTextStyle = LabelTextStyle.Hint
            };
            _root.AddChild(_lblStatus);

            AddChild(_root);
            Analyze();
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }

        private void Analyze()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
            {
                _report = null;
                _lblHealth.Text = Loc.T("Health: —");
                _lblSummary.Text = Loc.T("No scene loaded.");
                RebuildIssuesUi();
                _lblStatus.Text = Loc.T("Nothing to analyze.");
                return;
            }

            _referencedIds = BuildReferenceSet();
            _report = SceneAnalyzer.Analyze(graph, _referencedIds, SmallPropRadius, HighPolyTris, HeavyTriMeshTris, LightOverlapEpsilon);
            _lblHealth.Text = Loc.Tf("Health: {0}/100", _report.HealthScore);
            _lblSummary.Text = _report.SummaryText;
            RebuildIssuesUi();
            _lblStatus.Text = Loc.Tf("Scan complete — {0} issue group(s).", _report.Issues.Count);
        }

        private void RebuildIssuesUi()
        {
            _issuesPanel.ClearChildren();

            if (_report == null || _report.Issues.Count == 0)
            {
                _issuesPanel.AddChild(new TextLabel
                {
                    Text = Loc.T("No actionable scene-graph issues found."),
                    Size = new Vector2(ContentWidth, 24),
                    TextScale = 0.65f,
                    LabelTextStyle = LabelTextStyle.Hint
                });
                return;
            }

            foreach (var issue in _report.Issues)
            {
                var block = new IVBox
                {
                    Padding = new Vector4(8, 8, 8, 8),
                    Interval = 4,
                    AutoSizeChildren = true,
                    Size = new Vector2(ContentWidth, 60),
                    BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1f)
                };

                var header = new IHBox { Size = new Vector2(ContentWidth - 16, 24), Interval = 8, AutoSizeChildren = false };
                header.AddChild(new TextLabel
                {
                    Text = $"{issue.Title} ({issue.Items.Count})",
                    Size = new Vector2(ContentWidth - 130, 24),
                    TextScale = 0.7f,
                    LabelTextStyle = LabelTextStyle.SectionHeader
                });

                if (issue.CanFix)
                {
                    var captured = issue;
                    var fixBtn = new IButton
                    {
                        Text = Loc.T("Fix"),
                        Size = new Vector2(72, 24),
                        Color = new Vector4(0.25f, 0.4f, 0.55f, 1f)
                    };
                    fixBtn.OnClick = () => ApplyIssue(captured);
                    header.AddChild(fixBtn);
                }
                else
                {
                    header.AddChild(new TextLabel
                    {
                        Text = Loc.T("Report"),
                        Size = new Vector2(72, 24),
                        TextScale = 0.6f,
                        LabelTextStyle = LabelTextStyle.Hint
                    });
                }

                block.AddChild(header);
                block.AddChild(new TextLabel
                {
                    Text = issue.Description,
                    Size = new Vector2(ContentWidth - 16, 36),
                    TextScale = 0.58f,
                    LabelTextStyle = LabelTextStyle.Hint
                });

                int show = Math.Min(6, issue.Items.Count);
                var sample = new StringBuilder();
                for (int i = 0; i < show; i++)
                {
                    if (i > 0) sample.Append(", ");
                    sample.Append(issue.Items[i].DisplayName);
                }
                if (issue.Items.Count > show)
                    sample.Append(Loc.Tf(" … +{0} more", issue.Items.Count - show));

                block.AddChild(new TextLabel
                {
                    Text = sample.ToString(),
                    Size = new Vector2(ContentWidth - 16, 28),
                    TextScale = 0.58f
                });

                _issuesPanel.AddChild(block);
            }
        }

        private void FixAllSafe()
        {
            if (_report == null)
            {
                Analyze();
                if (_report == null) return;
            }

            var fixable = _report.Issues.Where(i => i.CanFix && i.Items.Count > 0).ToList();
            if (fixable.Count == 0)
            {
                _lblStatus.Text = Loc.T("No safe auto-fixes available.");
                return;
            }

            int total = 0;
            var propEntries = new List<MultiPropertyChangeCommand.Entry>();
            var deleteCmds = new List<ICommand>();

            foreach (var issue in fixable)
                CollectFixCommands(issue, propEntries, deleteCmds, ref total);

            CommitFixes(propEntries, deleteCmds, Loc.T("Scene Optimizer: Fix All Safe"), total);
        }

        private void ApplyIssue(IssueGroup issue)
        {
            if (!issue.CanFix || issue.Items.Count == 0)
            {
                _lblStatus.Text = Loc.T("This issue is report-only.");
                return;
            }

            int total = 0;
            var propEntries = new List<MultiPropertyChangeCommand.Entry>();
            var deleteCmds = new List<ICommand>();
            CollectFixCommands(issue, propEntries, deleteCmds, ref total);
            CommitFixes(propEntries, deleteCmds, Loc.Tf("Scene Optimizer: {0}", issue.Title), total);
        }

        private void CollectFixCommands(
            IssueGroup issue,
            List<MultiPropertyChangeCommand.Entry> propEntries,
            List<ICommand> deleteCmds,
            ref int total)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null) return;

            switch (issue.Kind)
            {
                case IssueKind.SmallShadowCasters:
                    foreach (var item in issue.Items)
                    {
                        if (item.Target is not StaticMeshComponent smc || !smc.CastShadows) continue;
                        propEntries.Add(new MultiPropertyChangeCommand.Entry(smc, PropSmcCastShadows, true, false));
                        total++;
                    }
                    break;

                case IssueKind.OversizedShadowMaps:
                    foreach (var item in issue.Items)
                    {
                        if (item.Target is not GameLight3D light) continue;
                        int desired = DesiredShadowResolution(light);
                        if (light.ShadowResolution <= desired) continue;
                        propEntries.Add(new MultiPropertyChangeCommand.Entry(
                            light, PropLightShadowRes, light.ShadowResolution, desired));
                        total++;
                    }
                    break;

                case IssueKind.DeadLights:
                    foreach (var item in issue.Items)
                    {
                        if (item.Target is not GameLight3D light) continue;
                        var owner = light.Owner;
                        if (owner == null) continue;
                        if (light.CastShadows)
                        {
                            propEntries.Add(new MultiPropertyChangeCommand.Entry(
                                light, PropLightCastShadows, true, false));
                            total++;
                        }
                        if (owner.IsActive)
                        {
                            propEntries.Add(new MultiPropertyChangeCommand.Entry(
                                owner, PropNodeActive, true, false));
                            total++;
                        }
                    }
                    break;

                case IssueKind.EmptyLeaves:
                    foreach (var item in issue.Items)
                    {
                        if (item.Target is not GraphNode node) continue;
                        if (node.Graph == null) continue;
                        deleteCmds.Add(new NodeDeleteCommand(graph, node));
                        total++;
                    }
                    break;
            }
        }

        private void CommitFixes(
            List<MultiPropertyChangeCommand.Entry> propEntries,
            List<ICommand> deleteCmds,
            string description,
            int total)
        {
            if (total == 0)
            {
                _lblStatus.Text = Loc.T("Nothing to change (already optimized).");
                return;
            }

            var cmds = new List<ICommand>();
            if (propEntries.Count > 0)
                cmds.Add(new MultiPropertyChangeCommand(propEntries, description));
            cmds.AddRange(deleteCmds);

            if (cmds.Count == 1)
                HistoryManager.Push(cmds[0]);
            else
                HistoryManager.Push(new CompositeCommand(description, cmds));

            if (EditorGlobals.CurrentGraph != null)
            {
                EditorGlobals.CurrentGraph.IsDirty = true;
                EditorGlobals.CurrentGraph.StructureDirty = true;
            }

            GameRenderer.InvalidateAllCaches();
            OnSceneOptimized?.Invoke();
            Analyze();
            _lblStatus.Text = Loc.Tf("Applied {0} change(s). Undo via Ctrl+Z.", total);
        }

        internal static int DesiredShadowResolution(GameLight3D light)
        {
            if (light.Type == Light3DType.Directional)
                return Math.Min(light.ShadowResolution, 2048);

            float range = light.Range;
            if (range < 5f) return 512;
            if (range < 15f) return 1024;
            return 2048;
        }

        private static HashSet<string> BuildReferenceSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string root = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return set;

            string[] patterns = { "*.cine", "*.event", "*.cs", "*.json", "*.scene" };
            foreach (var pattern in patterns)
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    // Skip huge binaries / bin outputs.
                    string name = file.Replace('\\', '/');
                    if (name.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("/.git/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string text;
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length > 4_000_000) continue;
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }

                    // Tokenize lightly: quoted strings + bare identifiers in JSON-ish payloads.
                    ExtractQuoted(text, set);
                }
            }

            return set;
        }

        private static void ExtractQuoted(string text, HashSet<string> set)
        {
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '"' || c == '\'')
                {
                    char q = c;
                    int start = ++i;
                    while (i < text.Length && text[i] != q)
                    {
                        if (text[i] == '\\' && i + 1 < text.Length) i += 2;
                        else i++;
                    }
                    if (i > start)
                    {
                        string token = text.Substring(start, i - start);
                        if (token.Length >= 2 && token.Length < 128)
                            set.Add(token);
                    }
                }
                i++;
            }
        }

        private sealed class CompositeCommand : ICommand
        {
            private readonly List<ICommand> _commands;
            public string Description { get; }

            public CompositeCommand(string description, List<ICommand> commands)
            {
                Description = description;
                _commands = commands;
            }

            public void Execute()
            {
                foreach (var c in _commands)
                    c.Execute();
            }

            public void Undo()
            {
                for (int i = _commands.Count - 1; i >= 0; i--)
                    _commands[i].Undo();
            }
        }

        internal enum IssueKind
        {
            SmallShadowCasters,
            OversizedShadowMaps,
            DeadLights,
            OverlappingLights,
            HighPolyMeshes,
            DuplicateMeshes,
            HeavyTriMeshes,
            DynamicTriMeshes,
            BadScale,
            EmptyLeaves
        }

        internal sealed class IssueItem
        {
            public object Target { get; init; } = null!;
            public string DisplayName { get; init; } = "";
        }

        internal sealed class IssueGroup
        {
            public IssueKind Kind { get; init; }
            public string Title { get; init; } = "";
            public string Description { get; init; } = "";
            public bool CanFix { get; init; }
            public List<IssueItem> Items { get; } = new();
        }

        internal sealed class SceneReport
        {
            public int HealthScore { get; set; } = 100;
            public string SummaryText { get; set; } = "";
            public List<IssueGroup> Issues { get; } = new();
        }

        internal static class SceneAnalyzer
        {
            public static SceneReport Analyze(
                GameGraph graph,
                HashSet<string> referenced,
                float smallPropRadius,
                int highPolyTris,
                int heavyTriMeshTris,
                float lightOverlapEps)
            {
                var report = new SceneReport();
                var nodes = new List<GraphNode>();
                foreach (var root in graph.Roots)
                    CollectNodes(root, nodes);

                int active = 0, inactive = 0, meshNodes = 0, tris = 0;
                var uniqueMeshes = new HashSet<int>();
                var uniqueMaterials = new HashSet<int>();
                var meshKeys = new Dictionary<string, List<StaticMeshComponent>>(StringComparer.OrdinalIgnoreCase);
                int lightsPoint = 0, lightsDir = 0, lightsSpot = 0, shadowLights = 0;
                int colNone = 0, colBox = 0, colSphere = 0, colCapsule = 0, colTri = 0, colConvex = 0, colTerrain = 0;

                var smallShadows = new IssueGroup
                {
                    Kind = IssueKind.SmallShadowCasters,
                    Title = Loc.T("Small shadow-casting props"),
                    Description = Loc.T("Tiny static meshes still cast shadows. Disabling their mesh shadow flag is a common win."),
                    CanFix = true
                };
                var oversizedMaps = new IssueGroup
                {
                    Kind = IssueKind.OversizedShadowMaps,
                    Title = Loc.T("Oversized light shadow maps"),
                    Description = Loc.T("Point/spot shadow resolution scaled down to match light range (directional capped at 2048)."),
                    CanFix = true
                };
                var deadLights = new IssueGroup
                {
                    Kind = IssueKind.DeadLights,
                    Title = Loc.T("Dead / zero lights"),
                    Description = Loc.T("Lights with zero intensity, colour, or range still cost setup. Shadows off + deactivate."),
                    CanFix = true
                };
                var overlapLights = new IssueGroup
                {
                    Kind = IssueKind.OverlappingLights,
                    Title = Loc.T("Overlapping duplicate lights"),
                    Description = Loc.T("Near-identical lights at the same position. Review manually — not auto-removed."),
                    CanFix = false
                };
                var highPoly = new IssueGroup
                {
                    Kind = IssueKind.HighPolyMeshes,
                    Title = Loc.T("High-poly meshes without LOD"),
                    Description = Loc.T("Meshes over 50k triangles with no LodGroup. Author LODs or simplify offline."),
                    CanFix = false
                };
                var dupMeshes = new IssueGroup
                {
                    Kind = IssueKind.DuplicateMeshes,
                    Title = Loc.T("Duplicate mesh instances"),
                    Description = Loc.T("Same ModelPath+MeshIndex used many times — good GPU-instancing candidates (report only)."),
                    CanFix = false
                };
                var heavyTri = new IssueGroup
                {
                    Kind = IssueKind.HeavyTriMeshes,
                    Title = Loc.T("Heavy TriMesh colliders"),
                    Description = Loc.T("TriMesh colliders with >500 triangles. Prefer Convex/Cube for static props when possible."),
                    CanFix = false
                };
                var dynTri = new IssueGroup
                {
                    Kind = IssueKind.DynamicTriMeshes,
                    Title = Loc.T("Dynamic TriMesh bodies"),
                    Description = Loc.T("Non-static bodies using TriMesh are expensive. Use Convex/primitive colliders."),
                    CanFix = false
                };
                var badScale = new IssueGroup
                {
                    Kind = IssueKind.BadScale,
                    Title = Loc.T("Zero / negative scale"),
                    Description = Loc.T("Nodes with non-positive scale axes can break lighting, culling, and physics."),
                    CanFix = false
                };
                var emptyLeaves = new IssueGroup
                {
                    Kind = IssueKind.EmptyLeaves,
                    Title = Loc.T("Empty unused leaf nodes"),
                    Description = Loc.T("Leaf nodes with no mesh/light/logic/interaction. Safe to delete when unreferenced."),
                    CanFix = true
                };

                var lights = new List<(GameLight3D light, Vector3 pos)>();

                foreach (var node in nodes)
                {
                    if (node.IsActive) active++; else inactive++;

                    var scale = node.LocalScale;
                    if (scale.X <= 0f || scale.Y <= 0f || scale.Z <= 0f)
                    {
                        badScale.Items.Add(new IssueItem
                        {
                            Target = node,
                            DisplayName = NodeLabel(node)
                        });
                    }

                    switch (node.PhysicsType)
                    {
                        case PhysicsType.None: colNone++; break;
                        case PhysicsType.Cube: colBox++; break;
                        case PhysicsType.Sphere: colSphere++; break;
                        case PhysicsType.Capsule: colCapsule++; break;
                        case PhysicsType.TriMesh: colTri++; break;
                        case PhysicsType.Convex: colConvex++; break;
                        case PhysicsType.Terrain: colTerrain++; break;
                    }

                    bool protectedNode = IsProtected(node, referenced);

                    if (node.PhysicsType == PhysicsType.TriMesh && node.PhysicsEnabled)
                    {
                        int triEstimate = EstimateColliderTris(node);
                        if (triEstimate > heavyTriMeshTris)
                        {
                            heavyTri.Items.Add(new IssueItem
                            {
                                Target = node,
                                DisplayName = $"{NodeLabel(node)} (~{triEstimate} tris)"
                            });
                        }
                        if (!node.IsStatic)
                        {
                            dynTri.Items.Add(new IssueItem
                            {
                                Target = node,
                                DisplayName = NodeLabel(node)
                            });
                        }
                    }

                    foreach (var smc in node.Components.OfType<StaticMeshComponent>())
                    {
                        if (smc.Mesh == null) continue;
                        meshNodes++;
                        int t = smc.Mesh.TriangleCount;
                        tris += t;
                        uniqueMeshes.Add(smc.Mesh.MeshId);
                        if (smc.Material != null)
                            uniqueMaterials.Add(smc.Material.GetHashCode());

                        string key = $"{smc.ModelPath ?? ""}|{smc.MeshIndex}";
                        if (!string.IsNullOrWhiteSpace(smc.ModelPath))
                        {
                            if (!meshKeys.TryGetValue(key, out var list))
                            {
                                list = new List<StaticMeshComponent>();
                                meshKeys[key] = list;
                            }
                            list.Add(smc);
                        }

                        if (t >= highPolyTris && smc.Mesh.LodGroup == null)
                        {
                            highPoly.Items.Add(new IssueItem
                            {
                                Target = smc,
                                DisplayName = $"{NodeLabel(node)} ({t:N0} tris)"
                            });
                        }

                        if (!protectedNode &&
                            smc.CastShadows &&
                            node.CastShadows &&
                            node.IsStatic &&
                            !smc.Mesh.IsSkeletal)
                        {
                            float radius = WorldRadius(smc);
                            if (radius > 0f && radius < smallPropRadius)
                            {
                                smallShadows.Items.Add(new IssueItem
                                {
                                    Target = smc,
                                    DisplayName = $"{NodeLabel(node)} (r={radius:F2})"
                                });
                            }
                        }
                    }

                    foreach (var light in node.Components.OfType<GameLight3D>())
                    {
                        switch (light.Type)
                        {
                            case Light3DType.Point: lightsPoint++; break;
                            case Light3DType.Directional: lightsDir++; break;
                            case Light3DType.Spot: lightsSpot++; break;
                        }
                        if (light.CastShadows) shadowLights++;

                        Vector3 pos = node.WorldPosition;
                        lights.Add((light, pos));

                        if (!protectedNode && IsDeadLight(light))
                        {
                            deadLights.Items.Add(new IssueItem
                            {
                                Target = light,
                                DisplayName = NodeLabel(node)
                            });
                        }
                        else if (!protectedNode)
                        {
                            int desired = DesiredShadowResolution(light);
                            if (light.CastShadows && light.ShadowResolution > desired)
                            {
                                oversizedMaps.Items.Add(new IssueItem
                                {
                                    Target = light,
                                    DisplayName = $"{NodeLabel(node)} ({light.ShadowResolution}→{desired})"
                                });
                            }
                        }
                    }

                    if (!protectedNode && IsEmptyLeaf(node))
                    {
                        emptyLeaves.Items.Add(new IssueItem
                        {
                            Target = node,
                            DisplayName = NodeLabel(node)
                        });
                    }
                }

                // Duplicate mesh groups (3+)
                foreach (var kv in meshKeys)
                {
                    if (kv.Value.Count < 3) continue;
                    var first = kv.Value[0];
                    dupMeshes.Items.Add(new IssueItem
                    {
                        Target = first,
                        DisplayName = $"{kv.Key} ×{kv.Value.Count}"
                    });
                }

                // Overlapping lights
                for (int i = 0; i < lights.Count; i++)
                {
                    for (int j = i + 1; j < lights.Count; j++)
                    {
                        var a = lights[i];
                        var b = lights[j];
                        if (a.light.Type != b.light.Type) continue;
                        if ((a.pos - b.pos).LengthSquared > lightOverlapEps * lightOverlapEps) continue;
                        if (Math.Abs(a.light.Range - b.light.Range) > 0.25f) continue;
                        if (Math.Abs(a.light.Intensity - b.light.Intensity) > 0.05f) continue;
                        overlapLights.Items.Add(new IssueItem
                        {
                            Target = a.light,
                            DisplayName = $"{NodeLabel(a.light.Owner)} ≈ {NodeLabel(b.light.Owner)}"
                        });
                        break;
                    }
                }

                AddIfAny(report, smallShadows);
                AddIfAny(report, oversizedMaps);
                AddIfAny(report, deadLights);
                AddIfAny(report, overlapLights);
                AddIfAny(report, highPoly);
                AddIfAny(report, dupMeshes);
                AddIfAny(report, heavyTri);
                AddIfAny(report, dynTri);
                AddIfAny(report, badScale);
                AddIfAny(report, emptyLeaves);

                int score = 100;
                score -= Math.Min(15, smallShadows.Items.Count);
                score -= Math.Min(15, oversizedMaps.Items.Count * 2);
                score -= Math.Min(20, deadLights.Items.Count * 3);
                score -= Math.Min(10, overlapLights.Items.Count * 2);
                score -= Math.Min(15, highPoly.Items.Count * 3);
                score -= Math.Min(5, dupMeshes.Items.Count);
                score -= Math.Min(15, heavyTri.Items.Count * 2);
                score -= Math.Min(10, dynTri.Items.Count * 5);
                score -= Math.Min(5, badScale.Items.Count);
                score -= Math.Min(5, emptyLeaves.Items.Count);
                report.HealthScore = Math.Clamp(score, 0, 100);

                report.SummaryText =
                    Loc.Tf("Nodes {0} (active {1} / inactive {2})\n", nodes.Count, active, inactive) +
                    Loc.Tf("Meshes {0}  |  Tris {1:N0}  |  Unique meshes {2}  |  Materials ~{3}\n",
                        meshNodes, tris, uniqueMeshes.Count, uniqueMaterials.Count) +
                    Loc.Tf("Lights P/D/S {0}/{1}/{2}  |  Shadow lights {3}\n",
                        lightsPoint, lightsDir, lightsSpot, shadowLights) +
                    Loc.Tf("Colliders None/Box/Sph/Cap/Tri/Cvx/Ter {0}/{1}/{2}/{3}/{4}/{5}/{6}",
                        colNone, colBox, colSphere, colCapsule, colTri, colConvex, colTerrain);

                return report;
            }

            private static void AddIfAny(SceneReport report, IssueGroup group)
            {
                if (group.Items.Count > 0)
                    report.Issues.Add(group);
            }

            private static void CollectNodes(GraphNode node, List<GraphNode> list)
            {
                list.Add(node);
                foreach (var child in node.Children.OfType<GraphNode>())
                    CollectNodes(child, list);
            }

            private static string NodeLabel(GraphNode? node)
            {
                if (node == null) return "(null)";
                return string.IsNullOrWhiteSpace(node.Name) ? node.GetType().Name : node.Name;
            }

            private static float WorldRadius(StaticMeshComponent smc)
            {
                if (smc.Mesh == null || smc.Owner == null) return 0f;
                var aabb = smc.Mesh.LocalAABB.Transform(smc.Owner.WorldMatrix);
                Vector3 ext = (aabb.Max - aabb.Min) * 0.5f;
                return ext.Length;
            }

            private static int EstimateColliderTris(GraphNode node)
            {
                int max = 0;
                foreach (var smc in node.Components.OfType<StaticMeshComponent>())
                    if (smc.Mesh != null) max = Math.Max(max, smc.Mesh.TriangleCount);
                foreach (var sk in node.Components.OfType<SkeletalMeshComponent>())
                    if (sk.Mesh != null) max = Math.Max(max, sk.Mesh.TriangleCount);
                return max;
            }

            private static bool IsDeadLight(GameLight3D light)
            {
                if (light.Intensity <= 0.0001f) return true;
                if (light.Color.LengthSquared <= 0.0001f) return true;
                if (light.Type != Light3DType.Directional && light.Range <= 0.0001f) return true;
                return false;
            }

            private static bool IsEmptyLeaf(GraphNode node)
            {
                if (node.Children.OfType<GraphNode>().Any()) return false;
                if (node.Components.Any()) return false;
                if (node.Interactions.Count > 0) return false;
                if (node.LogicGraph != null) return false;
                if (node.Modifiers.Count > 0) return false;
                if (node.PhysicsType != PhysicsType.None) return false;
                if (node is FPSController) return false;
                if (node is ParticleFXNode) return false;
                return true;
            }

            private static bool IsProtected(GraphNode node, HashSet<string> referenced)
            {
                // Walk self + ancestors for FPS / player / camera hosts.
                for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
                {
                    if (n is FPSController) return true;
                    if (n is GameNode gn && gn.IsPlayer) return true;
                    if (n.GetComponent<CameraComponent>() != null) return true;
                }

                if (node.LogicGraph != null) return true;
                if (node.Interaction || node.Interactions.Count > 0) return true;
                if (node.PhysicsEnabled && node.PhysicsType != PhysicsType.None && !node.IsStatic)
                    return true;

                if (!string.IsNullOrWhiteSpace(node.StableId) && referenced.Contains(node.StableId))
                    return true;
                if (!string.IsNullOrWhiteSpace(node.Name) && referenced.Contains(node.Name))
                    return true;

                return false;
            }
        }
    }
}
