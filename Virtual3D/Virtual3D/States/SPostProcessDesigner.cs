using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using Virtual3D.Input;
using Virtual3D.World;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Virtual3D.Scripting;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Graphs;

namespace VirtualEditor.States
{
    public class SPostProcessDesigner : State
    {
        private Draw2D? _renderer;
        private IWindow? _bgWindow;
        private ISplitter? _rootSplitter;
        private ISplitter? _mainSplitter;
        private ISplitter? _sidebarSplitter;

        private IMaterialPreview? _preview;
        private IPostProcessGraph? _postProcessGraph;
        private IProperties? _propertiesEditor;
        private IContent? _contentBrowser;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;
        private EditorGraph? _currentGraph;
        private IMaterialNodeSelector? _activeNodeSelector;

        public override void InitState()
        {
            base.InitState();
            
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // Background Window
            _bgWindow = new IWindow
            {
                Title = "Post Process Designer",
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = true,
                ShowCloseButton = true,
                DragsOSWindow = true,
                IsDraggable = true,
                IsResizable = false
            };

            // â”€â”€ File Menu â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem("New Pass",    () => NewGraph()));
            fileMenu.AddItem(new IMenuItem("Load Pass...", () => LoadGraph()));
            fileMenu.AddItem(new IMenuItem("",            null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem("Save Pass",   () => SaveGraph()));
            fileMenu.AddItem(new IMenuItem("",            null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem("Back To Main Editor",
                () => { Window.PopState(); Window.PushState(new SEditorMain()); }));

            var fileItem = new IMenuItem("File", null) { SubMenu = fileMenu };
            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 30),
                Position = Vector2.Zero
            };
            _mainMenu.AddItem(fileItem);
            _bgWindow.MainMenu = _mainMenu;
            UI.LayoutShellContent(_bgWindow, Window.ClientSize.X, Window.ClientSize.Y);

            // â”€â”€ Toolbar â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
            _toolBar = new IToolBar
            {
                Size = new Vector2(_bgWindow.Size.X, 32)
            };

            var compileBtn = new IButton
            {
                Text = "âš™ Compile",
                Size = new Vector2(90, 24),
                Color      = new Vector4(0.18f, 0.38f, 0.18f, 1.0f),
                HoverColor = new Vector4(0.25f, 0.55f, 0.25f, 1.0f),
                OnClick = () => CompileGraph()
            };
            _toolBar.AddTool(compileBtn);

            var cleanBtn = new IButton
            {
                Text = "ðŸ§¹ Auto Clean",
                Size = new Vector2(110, 24),
                Color      = new Vector4(0.28f, 0.28f, 0.35f, 1.0f),
                HoverColor = new Vector4(0.38f, 0.38f, 0.45f, 1.0f),
                OnClick = () => AutoCleanGraph()
            };
            _toolBar.AddTool(cleanBtn);

            _bgWindow.ToolBar = _toolBar;

            // Initialize Components
            _preview = new IMaterialPreview { Title = Loc.T("Post Process Preview"), GlassTitleBar = false, GlassContent = false, BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f) };
            _propertiesEditor = new IProperties { GlassTitleBar = false, GlassContent = false };
            _postProcessGraph = new IPostProcessGraph { GlassTitleBar = false, GlassContent = false, BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f) };
            _contentBrowser = new IContent { GlassTitleBar = false, GlassContent = false };

            _postProcessGraph.Editor.OnSelectionChanged = (nodes) =>
            {
                var list = nodes.ToList();
                if (list.Count == 1)
                {
                    var selected = list[0];
                    if (selected is PPPassNode passNode && passNode.Material != null)
                    {
                        EditorGlobals.PropertyTarget = passNode.Material;
                    }
                    else
                    {
                        EditorGlobals.PropertyTarget = selected;
                    }
                }
                else
                {
                    EditorGlobals.PropertyTarget = null;
                }
            };
            
            _postProcessGraph.Editor.OnRightClick = () => OpenNodeSelector();

            // Layout setup
            float contentOffset = _bgWindow.GetContentOffset();
            float availableHeight = _bgWindow.Size.Y - contentOffset;

            // Sidebar Splitter: Preview (Top) / Properties (Bottom)
            _sidebarSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = availableHeight * 0.4f // 40% for preview
            };
            _sidebarSplitter.Control1 = _preview;
            _sidebarSplitter.Control2 = _propertiesEditor;

            // Main Splitter: Sidebar (Left) / Graph (Right)
            _mainSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 300 // 300px sidebar
            };
            _mainSplitter.Control1 = _sidebarSplitter;
            _mainSplitter.Control2 = _postProcessGraph;

            // Initialize Scripting/Compilation system for Pass discovery
            string materialsPath = Path.Combine(ProjectInfo.CurrentProjectPath, "assets", "Materials");
            if (!Directory.Exists(materialsPath)) Directory.CreateDirectory(materialsPath);
            ScriptManager.Instance.Init(materialsPath);

            // Ensure PP path exists
            string ppPath = Path.Combine(ProjectInfo.CurrentProjectPath, "assets", "pp");
            if (!Directory.Exists(ppPath)) Directory.CreateDirectory(ppPath);

            // Root Splitter: Main (Top) / Content Browser (Bottom)
            _rootSplitter = new ISplitter
            {
                Size = new Vector2(_bgWindow.Size.X, availableHeight),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = availableHeight - 250 // 250px for content browser
            };
            _rootSplitter.Control1 = _mainSplitter;
            _rootSplitter.Control2 = _contentBrowser;

            _bgWindow.AddChild(_rootSplitter);
            UI.AddControl(_bgWindow);

            // Selection sync
            INodeControl.OnNodeFocused = (node) => {
                EditorGlobals.PropertyTarget = node;
            };

            NewGraph();
        }

        private void NewGraph()
        {
            var graph = new EditorGraph();
            
            var albedo = new SceneAlbedoNode { Position = new Vector2(100, 150) };
            var depth = new SceneDepthNode { Position = new Vector2(100, 350) };
            
            graph.AddNode(albedo);
            graph.AddNode(depth);
            
            SetCurrentGraph(graph);
            _postProcessGraph?.SetGraphAnimated(_currentGraph!);
            Console.WriteLine("[SPostProcessDesigner] Created a new post-process graph with Scene Albedo and Depth.");
        }

        private void LoadGraph()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SPostProcessDesigner.Load",
                Title = "Load PostProcess Graph",
                Mode = FileBrowserMode.Open,
                InitialDirectory = Path.Combine(ProjectInfo.CurrentProjectPath, "assets", "pp"),
                Filter = "*.json",
                FilterDisplayName = "PostProcess Graph",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                try
                {
                    string json = File.ReadAllText(path);
                    var graph = DeserializeGraph(json);
                    SetCurrentGraph(graph);
                    _postProcessGraph?.SetGraphAnimated(_currentGraph!);
                    Console.WriteLine($"[SPostProcessDesigner] Loaded graph from {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SPostProcessDesigner] Failed to load graph: {ex.Message}");
                }
            });
        }

        private void SaveGraph()
        {
            if (_currentGraph == null) return;

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SPostProcessDesigner.Save",
                Title = "Save PostProcess Graph",
                Mode = FileBrowserMode.Save,
                InitialDirectory = Path.Combine(ProjectInfo.CurrentProjectPath, "assets", "pp"),
                Filter = "*.json",
                FilterDisplayName = "PostProcess Graph",
                SelectButtonText = "Save"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || _currentGraph == null)
                    return;
                try
                {
                    string json = SerializeGraph(_currentGraph);
                    File.WriteAllText(path, json);
                    Console.WriteLine($"[SPostProcessDesigner] Saved graph to {path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SPostProcessDesigner] Failed to save graph: {ex.Message}");
                }
            });
        }

        private void CompileGraph()
        {
            if (_currentGraph == null) return;

            Console.WriteLine("[SPostProcessDesigner] Compiling post-process graph chain...");

            try
            {
                // Ensure all pass nodes have their material instances ready.
                // This is crucial for reloaded graphs where scripts might have been lagging.
                foreach (var node in _currentGraph.Nodes.OfType<PPPassNode>())
                {
                    node.EnsureMaterialInstance();
                }

                // Remove existing graph post-process if present
                Renderer.PostProcesses.RemoveAll(pp => pp is GraphPostProcess);

                // Create and inject the new one at the start of the stack.
                var graphPP = new GraphPostProcess(_currentGraph);
                graphPP.Enabled = true;

                Renderer.PostProcesses.Insert(0, graphPP);
                Console.WriteLine("[SPostProcessDesigner] GraphPostProcess injected into Renderer.PostProcesses[0]");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SPostProcessDesigner] Error injecting GraphPostProcess: {ex.Message}");
            }
        }

        private void OpenNodeSelector()
        {
            if (_postProcessGraph == null) return;

            if (_activeNodeSelector != null)
            {
                UI.RemoveOverlay(_activeNodeSelector);
                _activeNodeSelector = null;
            }

            _activeNodeSelector = new IMaterialNodeSelector(typeof(PostProcessNode));
            _activeNodeSelector.Graph = _currentGraph;
            Vector2 mousePos = UI.LocalMousePosition;
            _activeNodeSelector.Position = mousePos;
            
            // Avoid opening off-screen
            Vector2 pos = _activeNodeSelector.Position;
            if (pos.X + _activeNodeSelector.Size.X > Window.ClientSize.X)
                pos.X -= _activeNodeSelector.Size.X;
            if (pos.Y + _activeNodeSelector.Size.Y > Window.ClientSize.Y)
                pos.Y -= _activeNodeSelector.Size.Y;
            _activeNodeSelector.Position = pos;

            var currentSelector = _activeNodeSelector;
            currentSelector.OnNodeSelected = (type, varName) =>
            {
                if (currentSelector == null || _postProcessGraph == null) return;
                
                EditorNode? node = null;
                
                if (type == typeof(PPPassNode) && varName != null)
                {
                    var passType = ScriptManager.Instance.GetScriptType(varName);
                    if (passType != null)
                    {
                        node = new PPPassNode(passType);
                    }
                }
                else
                {
                    node = Activator.CreateInstance(type) as EditorNode;
                }

                if (node != null)
                {
                    if (node is MaterialGetVariableNode varNode && varName != null)
                    {
                        varNode.VariableName = varName;
                        if (_currentGraph != null) varNode.SyncType(_currentGraph);
                    }
                    
                    Vector2 activationScreenPos = currentSelector.Position;
                    Vector2 graphEditorScreenPos = _postProcessGraph.Editor.GetAbsolutePosition();
                    Vector2 localToEditor = activationScreenPos - graphEditorScreenPos;
                    
                    node.Position = _postProcessGraph.Editor.ScreenToGraph(localToEditor);
                    _postProcessGraph.Editor.AddNodeToView(node);
                    
                    UI.RemoveOverlay(currentSelector);
                    if (_activeNodeSelector == currentSelector) _activeNodeSelector = null;
                }
            };

            UI.AddOverlay(_activeNodeSelector);
            GameUI.FocusedControl = _activeNodeSelector;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (GameInput.IsKeyPressed(Keys.Space) && !GameUI.ShortcutHandled)
            {
                bool canOpen = GameUI.FocusedControl == null 
                            || GameUI.FocusedControl is IGraphEditor 
                            || GameUI.FocusedControl is INodeControl;

                if (canOpen)
                {
                    OpenNodeSelector();
                }
            }
        }


        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer != null)
            {
                _renderer.Begin();
                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _renderer?.Resize(e.Width, e.Height);
            
            if (_bgWindow != null)
            {
                UI.LayoutShellContent(_bgWindow, e.Width, e.Height);
                if (_rootSplitter != null)
                {
                    float offset = _bgWindow.GetContentOffset();
                    _rootSplitter.Size = new Vector2(_bgWindow.Size.X, _bgWindow.Size.Y - offset);
                }
            }
        }

        private void AutoCleanGraph()
        {
            if (_currentGraph == null || _postProcessGraph == null) return;

            Console.WriteLine("[SPostProcessDesigner] Tier 2 Auto-cleaning graph layout...");

            var editor = _postProcessGraph.Editor;
            var selectedControls = editor.SelectedNodes.ToList();
            var nodesToClean = selectedControls.Count > 0 
                ? selectedControls.Select(c => c.Node).ToList() 
                : _currentGraph.Nodes.ToList();

            // Filter out isolated nodes
            int totalBefore = nodesToClean.Count;
            nodesToClean = nodesToClean.Where(n => n.Inputs.Any(i => i.Links.Count > 0) || n.Outputs.Any(o => o.Links.Count > 0)).ToList();
            int isolatedCount = totalBefore - nodesToClean.Count;
            if (isolatedCount > 0)
                Console.WriteLine($"[SPostProcessDesigner] Auto-Clean: Ignoring {isolatedCount} isolated nodes.");

            if (nodesToClean.Count == 0) return;

            // Capture old positions for animation
            var oldPositions = new Dictionary<EditorNode, Vector2>();
            foreach (var node in _currentGraph.Nodes)
                oldPositions[node] = node.Position;

            // 1. Identify "Anchors" (Fixed nodes that influence the cleaned set)
            var anchors = new List<EditorNode>();
            bool fullClean = selectedControls.Count == 0;

            EditorNode? primaryAnchor = null;
            if (fullClean)
            {
                var candidates = nodesToClean.Where(n => n.Outputs.Count == 0 || n.Outputs.All(o => o.Links.Count == 0)).ToList();
                if (candidates.Count == 0) candidates.Add(nodesToClean.OrderByDescending(n => n.Position.X).First());
                anchors = candidates;
                
                primaryAnchor = anchors.OrderByDescending(a => a.Position.X).First();
                float outX = editor.Size.X - 100 - primaryAnchor.Size.X;
                float outY = editor.Size.Y / 2 - primaryAnchor.Size.Y / 2;
                primaryAnchor.Position = editor.ScreenToGraph(new Vector2(outX, outY));
            }
            else
            {
                // For selection only: any fixed node that is a consumer of our selection is an anchor
                foreach (var node in nodesToClean)
                {
                    foreach (var output in node.Outputs)
                    {
                        foreach (var link in output.Links)
                        {
                            var consumer = link.End.Owner;
                            if (!nodesToClean.Contains(consumer) && !anchors.Contains(consumer))
                                anchors.Add(consumer);
                        }
                    }
                }
                if (anchors.Count == 0)
                {
                    var rightmost = nodesToClean.OrderByDescending(n => n.Position.X).First();
                    anchors.Add(rightmost);
                }
                primaryAnchor = anchors.OrderByDescending(a => a.Position.X).FirstOrDefault();
            }
            
            // Snapshot old score for verification
            double oldScore = HelperActions.CalculateLayoutScore(_currentGraph);

            // 3. Move cleaned nodes to "purgatory"
            foreach (var node in nodesToClean)
            {
                if (!anchors.Contains(node))
                    node.Position = new Vector2(-20000, -20000);
            }

            // 4. Position anchors if full clean
            if (fullClean && anchors.Count > 0)
            {
                // For PP we don't force a single anchor position, but we keep them roughly where they are
                // or center them. Let's maintain their current positions for now as anchors.
            }

            // 5. Calculate Depths and Group into Layers
            var nodeDepths = HelperActions.CalculateNodeDepths(nodesToClean, anchors);
            var layers = new Dictionary<int, List<EditorNode>>();
            foreach (var kv in nodeDepths)
            {
                if (kv.Value < 0) continue; 
                if (!layers.ContainsKey(kv.Value)) layers[kv.Value] = new List<EditorNode>();
                layers[kv.Value].Add(kv.Key);
            }

            // 6. Placement Pass (Layer by Layer)
            var nodesToKeepActive = _currentGraph.Nodes.Except(nodesToClean).ToList();
            HashSet<EditorNode> placed = new HashSet<EditorNode>(nodesToKeepActive);
            foreach(var a in anchors) placed.Add(a);

            var hotMap = new HotMap();
            foreach (var p in placed) hotMap.Mark(p.Position, p.Size);

            // Populate the spatial link map for anchors (start wires)
            RegisterCleanWiresForAnchors(anchors, hotMap);

            var layerIndices = layers.Keys.OrderBy(k => k).ToList();
            float lastX = anchors.Min(a => a.Position.X);

            foreach (int layerIdx in layerIndices)
            {
                var layerNodes = layers[layerIdx];
                if (layerNodes.Count == 0) continue;

                // Dynamic column width
                float padding = 80f;
                float maxWidth = layerNodes.Max(n => n.Size.X > 0 ? n.Size.X : 240);
                
                float currentX = lastX - maxWidth - padding;
                lastX = currentX;

                // Sort by Barycenter
                var barycenters = new Dictionary<EditorNode, float>();
                foreach (var node in layerNodes)
                {
                    float sumY = 0; int count = 0;
                    foreach (var outPin in node.Outputs)
                    {
                        foreach (var link in outPin.Links)
                        {
                            var consumer = link.End.Owner;
                            if (placed.Contains(consumer))
                            {
                                sumY += consumer.Position.Y + HelperActions.GetPinOffset(consumer, link.End).Y;
                                count++;
                            }
                        }
                    }
                    float fallbackY = oldPositions.ContainsKey(node) ? oldPositions[node].Y : (anchors.Count > 0 ? anchors[0].Position.Y : 0f);
                    barycenters[node] = count > 0 ? (sumY / count) : fallbackY;
                }
                layerNodes.Sort((a, b) => barycenters[a].CompareTo(barycenters[b]));

                foreach (var node in layerNodes)
                {
                    if (anchors.Contains(node)) continue; // NEVER move an anchor

                    // Tier 3: Pin-Perfect Alignment
                    float idealY;
                    var outgoingLinks = node.Outputs.SelectMany(o => o.Links).Where(l => placed.Contains(l.End.Owner)).ToList();
                    
                    if (outgoingLinks.Count == 1)
                    {
                        var link = outgoingLinks[0];
                        var consumer = link.End.Owner;
                        float pinY_Target = consumer.Position.Y + HelperActions.GetPinOffset(consumer, link.End).Y;
                        float pinY_OffsetSelf = HelperActions.GetPinOffset(node, link.Start).Y;
                        idealY = pinY_Target - pinY_OffsetSelf;
                    }
                    else
                    {
                        idealY = barycenters[node] - (node.Size.Y * 0.5f);
                    }

                    Vector2 idealPos = new Vector2(currentX, idealY);

                    node.Position = HelperActions.FindOptimalSpace(_currentGraph, idealPos, node.Size, idealPos, hotMap, placed, node, primaryAnchor?.Position.X);
                    hotMap.Mark(node.Position, node.Size);
                    placed.Add(node);
                    RegisterCleanWires(node, placed, hotMap);
                }
            }

            // 7. Orphans
            int orphanCount = 0;
            float orphanBaseX = fullClean ? anchors[0].Position.X - 800 : nodesToClean[0].Position.X;
            float orphanBaseY = fullClean ? anchors[0].Position.Y + 600 : nodesToClean[0].Position.Y + 400;

            foreach (var node in nodesToClean)
            {
                if (!placed.Contains(node))
                {
                    Vector2 idealTarget = (fullClean || !oldPositions.ContainsKey(node)) 
                        ? new Vector2(orphanBaseX + (orphanCount % 3) * 300, orphanBaseY + (orphanCount / 3) * 200)
                        : oldPositions[node];

                    node.Position = HelperActions.FindOptimalSpace(_currentGraph, idealTarget, node.Size, null, hotMap, placed, node, primaryAnchor?.Position.X);
                    hotMap.Mark(node.Position, node.Size);
                    placed.Add(node);
                    RegisterCleanWires(node, placed, hotMap);
                    orphanCount++;
                }
            }

            // 7.5 Tier 3: Crossing Reduction Sweep
            if (!fullClean && nodesToClean.Count > 1)
            {
                var cleanNodes = nodesToClean.Where(n => !anchors.Contains(n)).ToList();
                for (int it = 0; it < 2; it++) // 2 iterations
                {
                    bool layerChanged = false;
                    for (int i = 0; i < cleanNodes.Count - 1; i++)
                    {
                        var n1 = cleanNodes[i];
                        var n2 = cleanNodes[i + 1];
                        if (Math.Abs(n1.Position.X - n2.Position.X) > 50) continue; // Not in same column

                        double s1 = HelperActions.CalculateLayoutScore(_currentGraph);
                        Vector2 p1 = n1.Position;
                        Vector2 p2 = n2.Position;

                        n1.Position = p2;
                        n2.Position = p1;

                        double s2 = HelperActions.CalculateLayoutScore(_currentGraph);
                        if (s2 >= s1) // Worse or no change
                        {
                            n1.Position = p1;
                            n2.Position = p2;
                        }
                        else layerChanged = true;
                    }
                    if (!layerChanged) break;
                }
            }

            // 8. Vertical Compaction
            CompactVertically(nodesToClean, fullClean);

            // 8.5 Score Verification (Safety Check)
            // Only apply the new layout if it is strictly better (lower score)
            double newScore = HelperActions.CalculateLayoutScore(_currentGraph);
            if (newScore >= oldScore)
            {
                Console.WriteLine($"[SPostProcessDesigner] Auto-Clean discarded: New score {newScore:F0} is not better than old score {oldScore:F0}.");
                foreach (var node in nodesToClean)
                    if (oldPositions.ContainsKey(node)) node.Position = oldPositions[node];
                return;
            }

            // 9. Animate 
            editor.BeginLayoutAnimation(oldPositions, fullClean);
        }

        private void CompactVertically(List<EditorNode> nodes, bool isFullClean)
        {
            if (!isFullClean) return;

            var sorted = nodes.OrderBy(n => n.Position.Y).ToList();
            bool changed = true;
            int maxPasses = 1;

            while (changed && maxPasses > 0)
            {
                changed = false;
                maxPasses--;

                foreach (var node in sorted)
                {
                    if (!nodes.Contains(node)) continue;

                    float step = 20f;
                    Vector2 currentPos = node.Position;
                    Vector2 bestYPos = currentPos;

                    for (float offset = step; offset < 100; offset += step)
                    {
                        Vector2 testPos = new Vector2(currentPos.X, currentPos.Y - offset);
                        if (!IsCollidingWithAny(testPos, node.Size, node))
                        {
                            bestYPos = testPos;
                        }
                        else break;
                    }

                    if (bestYPos.Y < currentPos.Y)
                    {
                        node.Position = bestYPos;
                        changed = true;
                    }
                }
            }
        }

        private bool IsCollidingWithAny(Vector2 pos, Vector2 size, EditorNode ignore)
        {
            float margin = 20.0f;
            float L1 = pos.X - margin;
            float R1 = pos.X + size.X + margin;
            float T1 = pos.Y - margin;
            float B1 = pos.Y + size.Y + margin;

            foreach (var other in _currentGraph.Nodes)
            {
                if (other == ignore) continue;
                Vector2 oSize = other.Size;
                if (oSize.X <= 0) oSize = new Vector2(200, 150);

                float L2 = other.Position.X;
                float R2 = other.Position.X + oSize.X;
                float T2 = other.Position.Y;
                float B2 = other.Position.Y + oSize.Y;

                if (L1 < R2 && R1 > L2 && T1 < B2 && B1 > T2) return true;
            }
            return false;
        }

        private void RegisterCleanWires(EditorNode node, HashSet<EditorNode> placed, HotMap hotMap)
        {
            foreach (var pin in node.Inputs)
            {
                foreach (var link in pin.Links)
                    if (placed.Contains(link.Start.Owner))
                        hotMap.AddLink(link, link.Start.Owner.Position + HelperActions.GetPinOffset(link.Start.Owner, link.Start), node.Position + HelperActions.GetPinOffset(node, pin));
            }
            foreach (var pin in node.Outputs)
            {
                foreach (var link in pin.Links)
                    if (placed.Contains(link.End.Owner))
                        hotMap.AddLink(link, node.Position + HelperActions.GetPinOffset(node, pin), link.End.Owner.Position + HelperActions.GetPinOffset(link.End.Owner, link.End));
            }
        }

        private void RegisterCleanWiresForAnchors(List<EditorNode> anchors, HotMap hotMap)
        {
            foreach (var anchor in anchors)
            {
                foreach (var pin in anchor.Inputs)
                {
                    foreach (var link in pin.Links)
                    {
                        var prod = link.Start.Owner;
                        // Anchors are fixed, we don't know where producer is yet if it's being cleaned,
                        // but if producer is FIXED, we can mark it.
                        if (_currentGraph.Nodes.Contains(prod) && !IsBeingCleaned(prod))
                        {
                            hotMap.AddLink(link, prod.Position + HelperActions.GetPinOffset(prod, link.Start), anchor.Position + HelperActions.GetPinOffset(anchor, pin));
                        }
                    }
                }
            }
        }

        private bool IsBeingCleaned(EditorNode node)
        {
             var selected = _postProcessGraph?.Editor.SelectedNodes.ToList();
             if (selected == null || selected.Count == 0) return true; // Full clean
             return selected.Any(c => c.Node == node);
        }

        private void SetCurrentGraph(EditorGraph? graph)
        {
            if (_currentGraph != null)
            {
                _currentGraph.OnGraphChanged -= UpdateGlobalProperties;
            }

            _currentGraph = graph;

            if (_currentGraph != null)
            {
                _currentGraph.OnGraphChanged += UpdateGlobalProperties;
                UpdateGlobalProperties();
            }
        }

        private void UpdateGlobalProperties()
        {
            if (_currentGraph == null)
            {
                IProperties.GlobalProperties = null;
                return;
            }

            var globalProps = new List<CustomProperty>();
            foreach (var node in _currentGraph.Nodes.OfType<PPPassNode>())
            {
                if (node.Material == null) continue;

                var type = node.Material.GetType();
                var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (Attribute.IsDefined(prop, typeof(GraphVariableAttribute)))
                    {
                        if (prop.PropertyType.Name == "Tex2D") continue;

                        var mvAttr = prop.GetCustomAttribute<GraphVariableAttribute>();
                        string displayName = $"[{node.Name}] {prop.Name}";
                        
                        var customProp = new CustomProperty
                        {
                            Name = displayName,
                            PropertyType = prop.PropertyType,
                            Getter = () => prop.GetValue(node.Material),
                            Setter = (val) => prop.SetValue(node.Material, val),
                            Category = node.Name,
                            Description = prop.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description
                        };
                        
                        // Copy Range if exists
                        var rangeAttr = prop.GetCustomAttribute<RangeAttribute>();
                        if (rangeAttr != null)
                        {
                            customProp.Range = (rangeAttr.Min, rangeAttr.Max);
                        }

                        globalProps.Add(customProp);
                    }
                }
            }

            IProperties.GlobalProperties = globalProps;
            Console.WriteLine($"[SPostProcessDesigner] Scanned graph. Found {globalProps.Count} global properties across {_currentGraph.Nodes.OfType<PPPassNode>().Count()} pass nodes.");
        }

        // --- Serialization ---
        private static string SerializeGraph(EditorGraph graph)
        {
            return GraphSerializer.Serialize(graph);
        }

        private static EditorGraph DeserializeGraph(string json)
        {
            return GraphSerializer.Deserialize(json);
        }

        public override void DestroyState()
        {
            _renderer?.Dispose();
            _renderer = null;

            if (_bgWindow != null)
            {
                UI.RemoveControl(_bgWindow);
                _bgWindow = null;
            }

            base.DestroyState();
        }
    }
}
