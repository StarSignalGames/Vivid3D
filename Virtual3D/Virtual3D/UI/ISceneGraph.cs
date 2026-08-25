using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Core;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VirtualEditor.States;
using Virtual3D.Graphs;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class SceneGraphProvider : ITreeProvider<GraphNode>
    {
        private readonly HashSet<GraphNode> _expanded = new HashSet<GraphNode>();
        public string Filter { get; set; } = "";

        public string GetLabel(GraphNode item) => item.Name ?? "Node";

        public IEnumerable<GraphNode> GetChildren(GraphNode item)
        {
            var children = item.Children.OfType<GraphNode>();
            if (string.IsNullOrEmpty(Filter)) return children;
            return children.Where(c => NodeMatchesFilter(c, Filter));
        }

        public bool IsExpanded(GraphNode item) => _expanded.Contains(item);

        public void SetExpanded(GraphNode item, bool expanded)
        {
            if (expanded) _expanded.Add(item);
            else _expanded.Remove(item);
        }

        public bool HasChildren(GraphNode item)
        {
            if (string.IsNullOrEmpty(Filter))
                return item.Children.OfType<GraphNode>().Any();
            return GetChildren(item).Any();
        }
        public Tex2D? GetIcon(GraphNode item)
        {
            if (item is SoundNode) return ProceduralIcons.Audio;
            if (item.GetComponent<GameLight3D>() != null) return ProceduralIcons.Light;
            if (item.GetComponent<CameraComponent>() != null) return ProceduralIcons.SceneView;
            if (!string.IsNullOrWhiteSpace(item.LogicGraphPath) || item.LogicGraph != null)
                return ProceduralIcons.LogicGraph32;
            return ProceduralIcons.Node;
        }

        public void ExpandNode(GraphNode item, bool expanded = true) => SetExpanded(item, expanded);

        public bool NodeMatchesFilter(GraphNode node, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if ((node.Name ?? "Node").Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                if (NodeMatchesFilter(child, query))
                    return true;
            }
            return false;
        }

        public void AutoExpandMatching(IEnumerable<GraphNode> nodes, string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            foreach (var node in nodes)
            {
                if (NodeMatchesFilter(node, query))
                {
                    _expanded.Add(node);
                    AutoExpandMatching(node.Children.OfType<GraphNode>(), query);
                }
            }
        }
    }

    public class ISceneGraph : IWindow
    {
        private IGenericTreeView<GraphNode> _treeView;
        private SceneGraphProvider _provider;
        private TextInput? _searchBar;
        private IVerticalMenu? _contextMenu;
        private GraphNode? _lastRevealedSelection;

        public ISceneGraph()
        {
            Title = Loc.T("Scene Graph");
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            EnableScrollbar = true;

            _provider = new SceneGraphProvider();
            _treeView = new IGenericTreeView<GraphNode>
            {
                Provider = _provider,
                Position = Vector2.Zero
            };

            _treeView.OnItemSelected = (node) =>
            {
                EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                // Ensure interaction/component sections appear after re-selecting the same node.
                GlobalWindows.Properties?.ForceRefresh();
            };

            _treeView.OnItemDoubleClicked = (node) =>
            {
                EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
                GlobalWindows.SceneView?.FrameOnNode(node);
            };

            _treeView.OnRightClick = (node, screenPos) =>
            {
                EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
                ShowNodeContextMenu(node, screenPos);
            };

            AddChild(_treeView);

            // Setup ToolBar
            var toolBar = new IToolBar();
            toolBar.Size = new Vector2(toolBar.Size.X, 32);
            toolBar.PaddingLeft = 4f;
            toolBar.PaddingRight = 4f;
            toolBar.AutoSizeTools = false;

            _searchBar = new TextInput
            {
                Placeholder = Loc.T("Search scene nodes..."),
                Size = new Vector2(220, 24),
                TextScale = 0.75f,
                Tooltip = Loc.T("Search scene nodes by name")
            };
            _searchBar.OnTextChanged = (text) =>
            {
                _provider.Filter = text;
                if (!string.IsNullOrEmpty(text) && EditorGlobals.CurrentGraph != null)
                {
                    _provider.AutoExpandMatching(EditorGlobals.CurrentGraph.Roots, text);
                }
            };
            toolBar.AddTool(_searchBar);

            ToolBar = toolBar;
        }

        private void ShowNodeContextMenu(GraphNode node, Vector2 screenPos)
        {
            if (!EditorNodeCommands.CanDeleteNode(node))
                return;

            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();
            _contextMenu.AddItem(new IMenuItem(Loc.T("Delete Node"), () =>
            {
                EditorNodeCommands.DeleteNode(node);
                GameUI.ActiveContextMenu = null;
            }));

            if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu))
                OwnerUI.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        /// <summary>Expand a node row in the tree (used by tutorial docs capture).</summary>
        public void ExpandNode(GraphNode node, bool expanded = true)
        {
            _provider.ExpandNode(node, expanded);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!IsVisibleInHierarchy)
                return;

            // Keep search bar width in sync with toolbar size (with 4px padding on each side)
            if (_searchBar != null && ToolBar != null)
            {
                float targetWidth = (Size.X - 2) - ToolBar.PaddingLeft - ToolBar.PaddingRight;
                if (_searchBar.Size.X != targetWidth)
                {
                    _searchBar.Size = new Vector2(targetWidth, _searchBar.Size.Y);
                    ToolBar.SetToolVerticalOffset(_searchBar, 0); // Force layout tools update
                }
            }

            // Keep toolbar width in sync
            if (ToolBar != null && ToolBar.Size.X != Size.X - 2)
            {
                ToolBar.Size = new Vector2(Size.X - 2, ToolBar.Size.Y);
            }

            // Size tree to full content height so scrolled rows stay inside hit-test bounds.
            // Clamping to the window viewport broke selection below the initial view.
            float contentOffset = GetContentOffset();
            float viewportH = Math.Max(100f, Size.Y - contentOffset);
            float treeH = Math.Max(_treeView.GetContentHeight(), viewportH);
            float treeW = GetVisualContentWidth();
            if (Math.Abs(_treeView.Size.X - treeW) > 0.5f || Math.Abs(_treeView.Size.Y - treeH) > 0.5f)
                _treeView.Size = new Vector2(treeW, treeH);

            // Sync roots from the active 3D Editor (skip alloc when the root list is unchanged).
            if (EditorGlobals.CurrentGraph != null)
            {
                IEnumerable<GraphNode> roots = string.IsNullOrEmpty(_provider.Filter)
                    ? EditorGlobals.CurrentGraph.Roots.Where(r => r.Name != "Translation Gizmo")
                    : EditorGlobals.CurrentGraph.Roots.Where(r => r.Name != "Translation Gizmo" && _provider.NodeMatchesFilter(r, _provider.Filter));
                _treeView.SetRoots(roots);
            }

            // Sync selection from EditorGlobals and reveal nested picks in the tree.
            GraphNode? selected = EditorGlobals.SelectedNode
                ?? (EditorGlobals.SelectedObject as GraphNode);
            if (selected != null)
            {
                if (!ReferenceEquals(selected, _lastRevealedSelection))
                {
                    RevealNodeInTree(selected);
                    _lastRevealedSelection = selected;
                }
                _treeView.SetSelected(selected);
            }
            else
            {
                _lastRevealedSelection = null;
                _treeView.SetSelected(null);
            }
        }

        /// <summary>Expand all ancestors of <paramref name="node"/> and scroll it into view.</summary>
        public void RevealNodeInTree(GraphNode node)
        {
            if (node == null)
                return;

            // Expand from root down so parent rows are open before we measure Y.
            var chain = new List<GraphNode>();
            for (GraphNode? n = node.Parent as GraphNode; n != null; n = n.Parent as GraphNode)
                chain.Add(n);
            for (int i = chain.Count - 1; i >= 0; i--)
                _provider.ExpandNode(chain[i], expanded: true);

            _treeView.SetSelected(node);

            float y = _treeView.GetItemContentY(node);
            if (y >= 0f && _scrollContainer != null)
                _scrollContainer.ScrollToContentY(y, _treeView.RowHeight);
        }

        private bool _isDropTarget;

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is Virtual3D.UI.DragContent dragContent)
            {
                if (dragContent.Extension == ".fbx" || dragContent.Extension == ".v3d" || dragContent.Extension == ".cs" || dragContent.Extension == ".pk3"
                    || dragContent.Extension == ".node"
                    || ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase)
                    || SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3"
                    || LogicGraphSerializer.IsLogicGraphPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".lgraph", StringComparison.OrdinalIgnoreCase))
                {
                    _isDropTarget = true;
                }
            }
            else if (data is GraphNode)
            {
                _isDropTarget = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        private GameNode UpgradeToGameNode(GraphNode oldNode)
        {
            if (oldNode is GameNode gameNode) return gameNode;

            var newNode = new GameNode();
            newNode.Name = oldNode.Name;
            newNode.LocalPosition = oldNode.LocalPosition;
            newNode.LocalRotation = oldNode.LocalRotation;
            newNode.LocalScale = oldNode.LocalScale;
            newNode.RenderKind = oldNode.RenderKind;
            newNode.UseODO = oldNode.UseODO;
            newNode.EnvironmentMapping = oldNode.EnvironmentMapping;
            newNode.CastShadows = oldNode.CastShadows;
            newNode.Interaction = oldNode.Interaction;
            newNode.InteractionRange = oldNode.InteractionRange;
            newNode.InteractionCollision = oldNode.InteractionCollision;
            newNode.PhysicsType = oldNode.PhysicsType;
            newNode.IsStatic = oldNode.IsStatic;
            newNode.Friction = oldNode.Friction;
            newNode.Restitution = oldNode.Restitution;
            newNode.CollisionLayer = oldNode.CollisionLayer;
            newNode.LogicGraphPath = oldNode.LogicGraphPath;
            newNode.LogicGraph = oldNode.LogicGraph;

            // Move children
            foreach (var child in oldNode.Children.ToList())
            {
                oldNode.RemoveChild(child);
                newNode.AddChild(child);
            }

            // Move interactions (GraphNode-owned; keep them across GameNode upgrade)
            foreach (var ix in oldNode.Interactions.ToList())
            {
                oldNode.RemoveInteraction(ix);
                newNode.AddInteraction(ix);
            }

            // Replace in parent or roots
            var parent = oldNode.Parent as GraphNode;
            if (parent != null)
            {
                parent.RemoveChild(oldNode);
                parent.AddChild(newNode);
            }
            else if (EditorGlobals.CurrentGraph != null)
            {
                int index = EditorGlobals.CurrentGraph.Roots.ToList().IndexOf(oldNode);
                if (index != -1)
                {
                    EditorGlobals.CurrentGraph.Roots.Remove(oldNode);
                    EditorGlobals.CurrentGraph.Roots.Insert(index, newNode);
                }
            }

            // Sync selection if needed
            if (EditorGlobals.SelectedNode == oldNode)
            {
                EditorGlobals.SelectedNode = newNode;
                EditorGlobals.SelectedObject = newNode;
            }

            return newNode;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDropTarget = false;

            if (data is GraphNode draggedNode)
            {
                if (_treeView.TryReparentDroppedNode(draggedNode, _treeView.LocalMouseHit))
                {
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                }
                return;
            }

            if (data is Virtual3D.UI.DragContent dragContent && EditorGlobals.CurrentGraph != null)
            {
                if (LogicGraphSerializer.IsLogicGraphPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".lgraph", StringComparison.OrdinalIgnoreCase))
                {
                    GraphNode? targetNode = _treeView.GetNodeAtPosition(_treeView.LocalMouseHit);
                    if (targetNode == null)
                    {
                        GameNodeDropHelper.ShowError(OwnerUI,
                            "No scene node found under the drop location.\n\n" +
                            "Drop logic graphs directly onto a node in the scene tree.");
                        return;
                    }

                    targetNode.LogicGraphPath = ResourceManager.NormalizePath(dragContent.FilePath);
                    Console.WriteLine($"[SceneGraph] Assigned logic graph '{targetNode.LogicGraphPath}' to '{targetNode.Name}'");

                    EditorGlobals.PropertyTargetPinned = false;
                    EditorGlobals.SetSelection(targetNode, targetNode, pinPropertyTarget: false);
                    GlobalWindows.Properties?.ForceRefresh();
                    return;
                }

                if (dragContent.Extension == ".fbx")
                {
                    Console.WriteLine($"[SceneGraph] Loading model: {dragContent.FilePath}");
                    var model = ResourceManager.LoadModel(dragContent.FilePath);
                    if (model != null && model.RootNode != null)
                    {
                        Console.WriteLine($"[SceneGraph] Loaded model successfully: {dragContent.FilePath}");
                        string nameNoExt = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                        model.RootNode.Name = nameNoExt;

                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition + GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }
                        model.RootNode.LocalPosition = spawnPos;
                        model.RootNode.EnvironmentMapping = true;

                        EditorGlobals.CurrentGraph.AddRoot(model.RootNode);
                        EditorGlobals.SelectedNode = model.RootNode;
                        EditorGlobals.SelectedObject = model.RootNode;

                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load model: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".v3d")
                {
                    Console.WriteLine($"[SceneGraph] Loading V3D scene: {dragContent.FilePath}");
                    var scene = ResourceManager.LoadV3d(dragContent.FilePath);
                    if (scene != null && scene.Roots.Count > 0)
                    {
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition + GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        GraphNode? firstRoot = null;
                        foreach (var root in scene.Roots)
                        {
                            root.LocalPosition += spawnPos;
                            root.EnvironmentMapping = true;
                            EditorGlobals.CurrentGraph.AddRoot(root);
                            firstRoot ??= root;
                        }

                        EditorGlobals.SelectedNode = firstRoot;
                        EditorGlobals.SelectedObject = firstRoot;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load V3D scene: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".cs")
                {
                    GraphNode? targetNodeOld = _treeView.GetNodeAtPosition(_treeView.LocalMouseHit);
                    string? targetNodePath = targetNodeOld != null
                        ? SceneSerializer.GetNodePath(targetNodeOld)
                        : null;

                    string scriptName = Path.GetFileNameWithoutExtension(dragContent.FilePath);
                    var graphResult = GameNodeDropHelper.TryCreateGraphNodeFromScript(dragContent.FilePath);

                    if (graphResult.Success && graphResult.Node != null)
                    {
                        var nodeInstance = graphResult.Node;
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                       GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        nodeInstance.LocalPosition = spawnPos;
                        EditorGlobals.CurrentGraph.AddRoot(nodeInstance);
                        EditorGlobals.SelectedNode = nodeInstance;
                        EditorGlobals.SelectedObject = nodeInstance;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                        Console.WriteLine($"[SceneGraph] Successfully dropped GameNode script: {scriptName} at {spawnPos}");
                    }
                    else
                    {
                        var interactionResult = GameNodeDropHelper.TryCreateInteractionFromScript(dragContent.FilePath);
                        if (interactionResult.Success && interactionResult.Interaction != null)
                        {
                            GraphNode? targetNode = null;
                            if (targetNodePath != null && EditorGlobals.CurrentGraph != null)
                                targetNode = SceneSerializer.FindNodeByPath(EditorGlobals.CurrentGraph, targetNodePath);

                            if (targetNode == null)
                            {
                                GameNodeDropHelper.ShowError(OwnerUI,
                                    "No scene node found under the drop location.\n\n" +
                                    "Drop interaction scripts directly onto a node in the scene tree.");
                                return;
                            }

                            targetNode.AddInteraction(interactionResult.Interaction);
                            Console.WriteLine($"[SceneGraph] Added interaction {scriptName} to node {targetNode.Name} (interactions={targetNode.Interactions.Count})");

                            GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                            GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                            EditorGlobals.PropertyTargetPinned = false;
                            EditorGlobals.SetSelection((GraphNode)targetNode, targetNode, pinPropertyTarget: false);
                            GlobalWindows.Properties?.ForceRefresh();
                        }
                        else
                        {
                            var componentResult = GameNodeDropHelper.TryCreateComponentFromScript(dragContent.FilePath);
                            if (componentResult.Success && componentResult.Component != null)
                            {
                                GraphNode? targetNode = null;
                                if (targetNodePath != null && EditorGlobals.CurrentGraph != null)
                                    targetNode = SceneSerializer.FindNodeByPath(EditorGlobals.CurrentGraph, targetNodePath);

                                if (targetNode == null)
                                {
                                    GameNodeDropHelper.ShowError(OwnerUI,
                                        "No scene node found under the drop location.\n\n" +
                                        "Drop component scripts directly onto a node in the scene tree.");
                                    return;
                                }

                                if (targetNode is not GameNode)
                                    targetNode = UpgradeToGameNode(targetNode);

                                targetNode.AddComponent(componentResult.Component);
                                Console.WriteLine($"[SceneGraph] Added component {scriptName} to node {targetNode.Name}");

                                GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                                GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                                EditorGlobals.PropertyTargetPinned = false;
                                EditorGlobals.SetSelection(targetNode, targetNode, pinPropertyTarget: false);
                                GlobalWindows.Properties?.ForceRefresh();
                            }
                            else if (!graphResult.Success)
                            {
                                string msg =
                                    $"'{scriptName}' is not a GameNode, NodeComponent, or NodeInteraction.\n\n" +
                                    "Inherit GameNode to spawn a scene node, NodeComponent to attach a component, " +
                                    "or NodeInteraction to attach an interaction (drop onto any scene-tree GraphNode).";
                                if (!string.IsNullOrEmpty(graphResult.Error)
                                    && graphResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                    msg = graphResult.Error;
                                else if (!string.IsNullOrEmpty(interactionResult.Error)
                                    && interactionResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                    msg = interactionResult.Error;
                                else if (!string.IsNullOrEmpty(componentResult.Error)
                                    && componentResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                    msg = componentResult.Error;
                                else if (!string.IsNullOrEmpty(graphResult.Error)
                                    && graphResult.Error.Contains("Could not find class", StringComparison.Ordinal))
                                    msg = graphResult.Error;
                                GameNodeDropHelper.ShowError(OwnerUI, msg);
                            }
                            else if (!componentResult.Success)
                            {
                                GameNodeDropHelper.ShowError(OwnerUI, componentResult.Error);
                            }
                        }
                    }
                }
                else if (dragContent.Extension == ".node")
                {
                    Console.WriteLine($"[SceneGraph] Loading .node: {dragContent.FilePath}");
                    var node = SceneSerializer.LoadNodeFromFile(dragContent.FilePath);
                    if (node != null)
                    {
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                       GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        node.LocalPosition = spawnPos;
                        EditorGlobals.CurrentGraph.AddRoot(node);
                        EditorGlobals.SelectedNode = node;
                        EditorGlobals.SelectedObject = node;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                        var legacy = GameRendererRust.ResolveLegacy(GlobalWindows.SceneView?.GameRenderer);
                        ParticleFXNode.BindAllInGraph(EditorGlobals.CurrentGraph, legacy?.RasterManager?.ParticleSystem);
                        Console.WriteLine($"[SceneGraph] Instantiated node '{node.Name}' from {dragContent.FilePath}");
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load .node: {dragContent.FilePath}");
                    }
                }
                else if (ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[SceneGraph] Spawning ParticleFXNode from: {dragContent.FilePath}");
                    Vector3 spawnPos = Vector3.Zero;
                    if (GlobalWindows.SceneView?.EditorCameraNode != null)
                    {
                        spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                   GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                    }

                    var node = new ParticleFXNode
                    {
                        Name = ParticleFXNode.SuggestNodeName(dragContent.FilePath),
                        LocalPosition = spawnPos,
                        FxAssetPath = ResourceManager.NormalizePath(dragContent.FilePath)
                    };

                    var legacy = GameRendererRust.ResolveLegacy(GlobalWindows.SceneView?.GameRenderer);
                    node.BindParticleSystem(legacy?.RasterManager?.ParticleSystem);

                    EditorGlobals.CurrentGraph.AddRoot(node);
                    EditorGlobals.SelectedNode = node;
                    EditorGlobals.SelectedObject = node;
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    Console.WriteLine($"[SceneGraph] ParticleFXNode '{node.Name}' at {spawnPos}");
                }
                else if (SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3")
                {
                    Console.WriteLine($"[SceneGraph] Spawning SoundNode from: {dragContent.FilePath}");
                    Vector3 spawnPos = Vector3.Zero;
                    if (GlobalWindows.SceneView?.EditorCameraNode != null)
                    {
                        spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                   GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                    }

                    var node = new SoundNode
                    {
                        Name = SoundNode.SuggestNodeName(dragContent.FilePath),
                        LocalPosition = spawnPos,
                        AudioPath = ResourceManager.NormalizePath(dragContent.FilePath)
                    };

                    EditorGlobals.CurrentGraph.AddRoot(node);
                    EditorGlobals.SelectedNode = node;
                    EditorGlobals.SelectedObject = node;
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    Console.WriteLine($"[SceneGraph] SoundNode '{node.Name}' at {spawnPos}");
                }
                else if (dragContent.Extension == ".pk3")
                {
                    Console.WriteLine($"[SceneGraph] Loading map archive: {dragContent.FilePath}");
                    try
                    {
                        using (var zipFile = new ICSharpCode.SharpZipLib.Zip.ZipFile(dragContent.FilePath))
                        {
                            ICSharpCode.SharpZipLib.Zip.ZipEntry? bspEntry = null;
                            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                            {
                                if (entry.IsFile && entry.Name.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
                                {
                                    bspEntry = entry;
                                    break;
                                }
                            }

                            if (bspEntry != null)
                            {
                                Console.WriteLine($"[SceneGraph] Found BSP map: {bspEntry.Name}");
                                byte[] bspData;
                                using (var bspStream = zipFile.GetInputStream(bspEntry))
                                using (var ms = new MemoryStream())
                                {
                                    bspStream.CopyTo(ms);
                                    bspData = ms.ToArray();
                                }

                                Func<string, byte[]?> getFileBytes = (path) =>
                                {
                                    foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                                    {
                                        if (entry.IsFile && string.Equals(entry.Name, path, StringComparison.OrdinalIgnoreCase))
                                        {
                                            using (var s = zipFile.GetInputStream(entry))
                                            using (var ms = new MemoryStream())
                                            {
                                                s.CopyTo(ms);
                                                return ms.ToArray();
                                            }
                                        }
                                    }
                                    return null;
                                };

                                var mapNode = Virtual3D.IO.BSPLoader.LoadMap(bspData, getFileBytes, out var failedTextures, out var entityString);
                                mapNode.Name = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);

                                // Generate a file in the project root, <mapname>.txt containing every entity and its parameters/values
                                try
                                {
                                    string projectRoot = Directory.GetCurrentDirectory();
                                    while (projectRoot != null && !File.Exists(Path.Combine(projectRoot, "YGame.slnx")) && Directory.GetParent(projectRoot) != null)
                                    {
                                        projectRoot = Directory.GetParent(projectRoot).FullName;
                                    }
                                    if (string.IsNullOrEmpty(projectRoot) || !File.Exists(Path.Combine(projectRoot, "YGame.slnx")))
                                    {
                                        projectRoot = Directory.GetCurrentDirectory();
                                    }
                                    string outputFilePath = Path.Combine(projectRoot, $"{mapNode.Name}.txt");
                                    File.WriteAllText(outputFilePath, entityString);
                                    Console.WriteLine($"[SceneGraph] Generated entity export file: {outputFilePath}");
                                }
                                catch (Exception fileEx)
                                {
                                    Console.WriteLine($"[SceneGraph] Failed to write entity log: {fileEx.Message}");
                                }

                                EditorGlobals.CurrentGraph.AddRoot(mapNode);
                                EditorGlobals.SelectedNode = mapNode;
                                EditorGlobals.SelectedObject = mapNode;

                                GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                                Console.WriteLine($"[SceneGraph] Successfully loaded BSP Map: {mapNode.Name}");

                                if (failedTextures.Count > 0)
                                {
                                    string errMsg = "Failed to load the following textures from PK3:\n\n" + string.Join("\n", failedTextures.Take(25));
                                    if (failedTextures.Count > 25) errMsg += $"\n... and {failedTextures.Count - 25} more.";
                                    Virtual3D.UI.IMessageBox.Show(OwnerUI, "Texture Load Failures", errMsg);
                                }
                            }
                            else
                            {
                                Console.WriteLine("[SceneGraph] No .bsp file found in the archive.");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneGraph] Error loading pk3 file: {ex.Message}");
                    }
                }
            }
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            base.OnRender(renderer, font);
            if (_isDropTarget)
            {
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 0, 1), 3.0f);
            }
        }
    }
}
