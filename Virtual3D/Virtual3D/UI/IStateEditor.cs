using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.AI;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.Input;
using Virtual3D.Scripting;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Hierarchical state machine editor (.stm). Uses the shared <see cref="IGraphEditor"/>
    /// canvas (same as Logic Graph / Material Editor). Dockable for S3DEditor live testing
    /// or hosted fullscreen by <see cref="VirtualEditor.States.SStateEditor"/>.
    /// </summary>
    public class IStateEditor : IWindow
    {
        private StateMachineAsset _asset = StateMachineAsset.CreateEmpty();
        private string? _filePath;
        private string? _scopeParentId; // null = top-level (ParentId null)
        private string? _selectedNodeId;
        private string? _selectedTransitionId;
        private StateMachineInstance? _debugInstance;
        private bool _suppressGraphSync;
        private bool _subscribedNodeEvents;

        private IVBox _rootBox = null!;
        private IHBox _toolbar = null!;
        private ISplitter _splitter = null!;
        private IGraphEditor _graphEditor = null!;
        private EditorGraph _graph = null!;
        private IVBox _sidePane = null!;
        private IPropertiesEditor _propsEditor = null!;
        private IHBox _sideActions = null!;
        private TextLabel _breadcrumb = null!;
        private TextLabel _status = null!;
        private string? _propsBindKey;

        public override Vector2 DefaultSize => new Vector2(1100, 720);

        public string? FilePath => _filePath;
        public StateMachineAsset Asset => _asset;

        public IStateEditor()
        {
            Title = Loc.T("State Editor");
            Size = DefaultSize;
            MinSize = new Vector2(720, 480);
            ShowCloseButton = true;
            IsResizable = true;
            CanBeOSWindow = false;
            DisableScrollbar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);

            BuildChrome();
            ScriptManager.Instance.OnScriptsReloaded += OnScriptsReloaded;
            SubscribeNodeEvents();
            NewMachine();
        }

        public override void OnDestroy()
        {
            ScriptManager.Instance.OnScriptsReloaded -= OnScriptsReloaded;
            UnsubscribeNodeEvents();
            BindDebugInstance(null);
            base.OnDestroy();
        }

        private void OnScriptsReloaded() => GameSubStateRegistry.Invalidate();

        private void SubscribeNodeEvents()
        {
            if (_subscribedNodeEvents) return;
            INodeControl.OnNodeFocused += OnGraphNodeFocused;
            INodeControl.OnNodeDoubleClicked += OnGraphNodeDoubleClicked;
            _subscribedNodeEvents = true;
        }

        private void UnsubscribeNodeEvents()
        {
            if (!_subscribedNodeEvents) return;
            INodeControl.OnNodeFocused -= OnGraphNodeFocused;
            INodeControl.OnNodeDoubleClicked -= OnGraphNodeDoubleClicked;
            _subscribedNodeEvents = false;
        }

        /// <summary>Highlight the active chain while a component runs in play mode.</summary>
        public void BindDebugInstance(StateMachineInstance? instance)
        {
            if (_debugInstance != null)
                _debugInstance.ActiveChainChanged -= OnDebugChainChanged;
            _debugInstance = instance;
            if (_debugInstance != null)
                _debugInstance.ActiveChainChanged += OnDebugChainChanged;
            RefreshDebugHighlights();
        }

        private void OnDebugChainChanged() => RefreshDebugHighlights();

        public void LoadFromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            _asset = StateMachineAsset.Load(path);
            _filePath = path;
            var entry = _asset.FindNode(_asset.EntryNodeId);
            _scopeParentId = entry is { IsComposite: true } ? entry.Id : null;
            _selectedNodeId = null;
            _selectedTransitionId = null;
            Title = Loc.T("State Editor") + " — " + Path.GetFileName(path);
            RebuildGraph(fit: true);
            RefreshSide();
            _status.Text = Loc.T("Loaded") + " " + path;
        }

        public void NewMachine()
        {
            _asset = StateMachineAsset.CreateEmpty("Root");
            _filePath = null;
            // Start inside the root composite so new leaves are children of Root (not siblings).
            _scopeParentId = _asset.EntryNodeId;
            _selectedNodeId = null;
            _selectedTransitionId = null;
            Title = Loc.T("State Editor");
            RebuildGraph(fit: true);
            RefreshSide();
            _status.Text = Loc.T("New state machine");
        }

        private void BuildChrome()
        {
            _rootBox = new IVBox
            {
                Name = "StateEditorRoot",
                StretchWidth = true,
                AutoSizeChildren = false,
                Interval = 0,
                Padding = Vector4.Zero
            };
            AddChild(_rootBox);

            _toolbar = new IHBox
            {
                Size = new Vector2(1100, 40),
                Interval = 4,
                Padding = new Vector4(8, 5, 8, 5),
                AutoSizeChildren = false,
                BackgroundColor = new Vector4(0.14f, 0.145f, 0.17f, 1f)
            };
            _rootBox.AddChild(_toolbar);

            // Unity-style groups: file | authoring | navigate
            _toolbar.AddChild(MakeToolBar(Loc.T("New"), ProceduralIcons.New, NewMachine));
            _toolbar.AddChild(MakeToolBar(Loc.T("Open"), ProceduralIcons.Load, OpenMachine));
            _toolbar.AddChild(MakeToolBar(Loc.T("Save"), ProceduralIcons.Save, () => SaveMachine(false)));
            _toolbar.AddChild(MakeToolBar(Loc.T("Save As"), ProceduralIcons.SaveAs, () => SaveMachine(true)));
            _toolbar.AddChild(MakeToolbarSep());
            _toolbar.AddChild(MakeToolBar(Loc.T("Composite"), ProceduralIcons.StateComposite, AddComposite));
            _toolbar.AddChild(MakeToolBar(Loc.T("Leaf"), ProceduralIcons.StateLeaf, OpenLeafPalette));
            _toolbar.AddChild(MakeToolBar(Loc.T("More"), ProceduralIcons.StateMore, OpenAdvancedPalette));
            _toolbar.AddChild(MakeToolbarSep());
            _toolbar.AddChild(MakeToolBar(Loc.T("Up"), ProceduralIcons.StateUp, ScopeUp));
            _toolbar.AddChild(MakeToolBar(Loc.T("Delete"), ProceduralIcons.StateDelete, DeleteSelection));

            _breadcrumb = new TextLabel
            {
                Text = Loc.T("Root"),
                Size = new Vector2(260, 28),
                TextScale = 0.72f,
                TextColor = new Vector4(0.7f, 0.76f, 0.86f, 1f)
            };
            _toolbar.AddChild(_breadcrumb);

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.72f,
                MinChildSize = 180f,
                PaneColor = new Vector4(0.18f, 0.18f, 0.22f, 1f),
                Size = new Vector2(1100, 600)
            };
            _rootBox.AddChild(_splitter);

            _graph = new EditorGraph { AllowMultipleFlowInputs = true };
            _graphEditor = new IGraphEditor
            {
                Name = "StateGraph",
                EnableConnectionHelpers = false,
                ClipsContent = true
            };
            // Orthogonal H/V wires + state cards (Logic/Material keep DefaultGraphVisualStyle bezier)
            _graphEditor.SetVisualStyle(StateGraphVisualStyle.Instance);
            _graphEditor.WireParallelSpacing = 26f;
            _graphEditor.OnSelectionChanged = OnGraphSelectionChanged;
            _graphEditor.OnLinkSelected = OnGraphLinkSelected;
            _graphEditor.OnLinkConnected = OnGraphLinkConnected;
            _graphEditor.OnLinkDisconnected = OnGraphLinkDisconnected;
            _graphEditor.OnNodeDeleted = OnGraphNodeDeleted;
            _splitter.Control1 = _graphEditor;

            _sidePane = new IVBox
            {
                Name = "SidePane",
                Padding = new Vector4(0),
                Interval = 0,
                AutoSizeChildren = false,
                StretchWidth = true,
                ClipsContent = true,
                BackgroundColor = new Vector4(0.13f, 0.135f, 0.16f, 1f)
            };
            _splitter.Control2 = _sidePane;

            _status = new TextLabel
            {
                Text = "",
                Size = new Vector2(1100, 22),
                TextScale = 0.7f,
                TextColor = new Vector4(0.6f, 0.65f, 0.7f, 1f)
            };
            _rootBox.AddChild(_status);

            BuildSidePane();
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            if (_rootBox == null || _splitter == null || _toolbar == null || _status == null)
                return;

            float vw = Math.Max(1f, Size.X - 2);
            float vh = Math.Max(1f, Size.Y - GetContentOffset() - FooterHeight);
            _rootBox.Size = new Vector2(vw, vh);
            float midH = Math.Max(120f, vh - _toolbar.Size.Y - _status.Size.Y);
            _splitter.Size = new Vector2(vw, midH);
            _toolbar.Size = new Vector2(vw, _toolbar.Size.Y);
            _status.Size = new Vector2(vw, _status.Size.Y);
            _rootBox.RecalculateLayout();

            // Fill the inspector column (Unity/Blender density)
            if (_propsEditor != null && _sidePane != null && _sideActions != null)
            {
                float paneW = Math.Max(180f, _sidePane.Size.X);
                float actionsH = _sideActions.Size.Y;
                _sideActions.Size = new Vector2(paneW, actionsH);
                _propsEditor.Size = new Vector2(paneW, Math.Max(80f, _sidePane.Size.Y - actionsH));
            }
        }

        private void BuildSidePane()
        {
            _sidePane.ClearChildren();

            _propsEditor = new IPropertiesEditor
            {
                Name = "StateProps",
                Size = new Vector2(280, 400)
            };
            _sidePane.AddChild(_propsEditor);

            _sideActions = new IHBox
            {
                Size = new Vector2(280, 36),
                Interval = 6,
                Padding = new Vector4(8, 4, 8, 6),
                AutoSizeChildren = false,
                BackgroundColor = new Vector4(0.11f, 0.115f, 0.14f, 1f)
            };
            _sidePane.AddChild(_sideActions);

            RefreshSide();
        }

        private static IButton MakeToolBar(string text, Tex2D icon, Action onClick)
        {
            // Width ≈ icon + gap + label (Unity toolbar density)
            float approx = 28f + text.Length * 7.2f;
            return new IButton
            {
                Text = text,
                Icon = icon,
                IconBesideText = true,
                UseIconButtonStyle = true,
                TintIcon = true,
                Size = new Vector2(MathHelper.Clamp(approx, 72f, 118f), 28f),
                TextScale = 0.68f,
                OnClick = onClick
            };
        }

        private static UIControl MakeToolbarSep()
        {
            return new ToolbarSeparator { Size = new Vector2(10, 28) };
        }

        /// <summary>Quiet vertical rule between Unity-style toolbar groups.</summary>
        private sealed class ToolbarSeparator : UIControl
        {
            public override void OnRender(Virtual3D.Draw.Draw2D renderer, Virtual3D.Draw.Font? font)
            {
                float x = Size.X * 0.5f;
                renderer.DrawLine(new Vector2(x, 4), new Vector2(x, Size.Y - 4),
                    new Vector4(1f, 1f, 1f, 0.12f), 1f);
            }
        }

        // ---- Graph rebuild / sync ----

        private void RebuildGraph(bool fit)
        {
            SyncPositionsFromGraph();

            _suppressGraphSync = true;
            try
            {
                _graph = new EditorGraph { AllowMultipleFlowInputs = true };
                var byId = new Dictionary<string, StateMachineEditorNode>(StringComparer.Ordinal);

                foreach (var def in VisibleNodes())
                {
                    var node = new StateMachineEditorNode(def.Id, def.Name, def.Kind)
                    {
                        Position = new Vector2(def.X, def.Y),
                        TypeName = def.TypeName,
                        Description = def.Description,
                        IsEntryOrDefault = IsEntryOrDefault(def),
                        IsDebugActive = IsDebugActive(def.Id)
                    };
                    _graph.AddNode(node);
                    byId[def.Id] = node;
                }

                foreach (var tr in VisibleTransitions())
                {
                    if (!byId.TryGetValue(tr.FromId, out var from) || !byId.TryGetValue(tr.ToId, out var to))
                        continue;
                    var link = _graph.Connect(from.OutPin, to.InPin);
                    if (link == null) continue;
                    link.UserData = tr.Id;
                    ApplyWireStyle(link, tr, from, to);
                }

                _graphEditor.SetGraph(_graph);
            }
            finally
            {
                _suppressGraphSync = false;
            }

            if (fit)
                _graphEditor.ZoomToFitOrSelection();
        }

        private void SyncPositionsFromGraph()
        {
            if (_graphEditor?.Graph == null) return;
            foreach (var en in _graphEditor.Graph.Nodes.OfType<StateMachineEditorNode>())
            {
                var def = _asset.FindNode(en.AssetId);
                if (def == null) continue;
                def.X = en.Position.X;
                def.Y = en.Position.Y;
            }
            // Return vs forward depends on Y — refresh semantic stroke after moves
            RefreshAllWireStyles();
        }

        private void RefreshAllWireStyles()
        {
            if (_graphEditor.Graph == null) return;
            foreach (var link in _graphEditor.Graph.Links)
            {
                if (link.UserData is not string tid) continue;
                var tr = _asset.Transitions.FirstOrDefault(t => t.Id == tid);
                if (tr == null) continue;
                if (link.Start.Owner is StateMachineEditorNode from
                    && link.End.Owner is StateMachineEditorNode to)
                    ApplyWireStyle(link, tr, from, to);
            }
        }

        private bool IsEntryOrDefault(StateMachineNodeDef def)
        {
            if (_scopeParentId == null)
                return string.Equals(_asset.EntryNodeId, def.Id, StringComparison.Ordinal);
            var parent = _asset.FindNode(_scopeParentId);
            return parent != null && string.Equals(parent.DefaultChildId, def.Id, StringComparison.Ordinal);
        }

        private static string FormatTransitionLabel(StateMachineTransitionDef tr)
        {
            return tr.Trigger switch
            {
                StateTransitionTrigger.OnEvent =>
                    string.IsNullOrEmpty(tr.EventName) ? "event" : tr.EventName!,
                StateTransitionTrigger.AfterDelay =>
                    tr.DelaySeconds <= 0 ? "after" : $"after {tr.DelaySeconds:0.##}s",
                StateTransitionTrigger.Automatic => "auto",
                StateTransitionTrigger.Guard =>
                    string.IsNullOrEmpty(tr.GuardKey) ? "guard" : tr.GuardKey!,
                // Weighted complete — show chance story, not raw "w="
                StateTransitionTrigger.OnComplete when Math.Abs(tr.Weight - 1f) > 0.001f =>
                    tr.Weight >= 2f ? $"{tr.Weight:0}×" : $"×{tr.Weight:0.##}",
                _ => ""
            };
        }

        /// <summary>
        /// Semantic wire look: color = trigger role; dashed = return/feedback or guard (Stately/Walsh).
        /// </summary>
        private static void ApplyWireStyle(
            EditorLink link,
            StateMachineTransitionDef tr,
            StateMachineEditorNode from,
            StateMachineEditorNode to)
        {
            bool isReturn = StateWireSemantics.IsReturnFlow(from.Position.Y, to.Position.Y);
            link.Label = FormatTransitionLabel(tr);
            link.WireColor = StateWireSemantics.ColorFor(tr.Trigger, isReturn);
            link.WireDashed = StateWireSemantics.DashedFor(tr.Trigger, isReturn);
        }

        private void UpdateLinkLabel(StateMachineTransitionDef tr)
        {
            if (_graphEditor.Graph == null) return;
            foreach (var link in _graphEditor.Graph.Links)
            {
                if (link.UserData as string != tr.Id) continue;
                if (link.Start.Owner is StateMachineEditorNode from
                    && link.End.Owner is StateMachineEditorNode to)
                    ApplyWireStyle(link, tr, from, to);
                else
                    link.Label = FormatTransitionLabel(tr);
                break;
            }
        }

        private StateMachineEditorNode? FindEditorNode(string assetId)
            => _graphEditor.Graph?.Nodes.OfType<StateMachineEditorNode>()
                .FirstOrDefault(n => n.AssetId == assetId);

        private void RefreshNodeControl(EditorNode node)
        {
            var ctrl = _graphEditor.Children.OfType<INodeControl>().FirstOrDefault(c => c.Node == node);
            ctrl?.RefreshInlineControls();
        }

        private void RefreshDebugHighlights()
        {
            if (_graphEditor.Graph == null) return;
            foreach (var en in _graphEditor.Graph.Nodes.OfType<StateMachineEditorNode>())
                en.IsDebugActive = IsDebugActive(en.AssetId);
        }

        // ---- Graph event handlers ----

        private void OnGraphNodeFocused(EditorNode node)
        {
            if (node is not StateMachineEditorNode sn) return;
            // Only react when this editor's graph owns the node.
            if (sn.OwnerGraph != _graphEditor.Graph) return;
            _selectedNodeId = sn.AssetId;
            _selectedTransitionId = null;
            RefreshSide();
        }

        private void OnGraphNodeDoubleClicked(EditorNode node)
        {
            if (node is not StateMachineEditorNode sn) return;
            if (sn.OwnerGraph != _graphEditor.Graph) return;
            if (sn.IsComposite)
                DrillInto(sn.AssetId);
        }

        private void OnGraphSelectionChanged(IEnumerable<EditorNode> nodes)
        {
            var list = nodes.OfType<StateMachineEditorNode>().ToList();
            if (list.Count == 0)
                return; // link selection / clear handled by OnLinkSelected

            _selectedNodeId = list[0].AssetId;
            _selectedTransitionId = null;
            RefreshSide();
        }

        private void OnGraphLinkSelected(EditorLink? link)
        {
            if (link?.UserData is string tid)
            {
                _selectedTransitionId = tid;
                _selectedNodeId = null;
            }
            else if (link == null)
            {
                _selectedTransitionId = null;
            }
            RefreshSide();
        }

        private void OnGraphLinkConnected(EditorLink link)
        {
            if (_suppressGraphSync) return;
            if (link.Start.Owner is not StateMachineEditorNode from
                || link.End.Owner is not StateMachineEditorNode to)
                return;

            // Preserve an existing transition if reconnecting the same pair.
            var existing = _asset.Transitions.FirstOrDefault(t =>
                t.FromId == from.AssetId && t.ToId == to.AssetId);
            if (existing != null)
            {
                link.UserData = existing.Id;
                ApplyWireStyle(link, existing, from, to);
                SelectTransition(existing.Id);
                return;
            }

            var trigger = from.Kind switch
            {
                StateNodeKind.Entry => StateTransitionTrigger.Automatic,
                StateNodeKind.Any => StateTransitionTrigger.OnEvent,
                StateNodeKind.Conduit => StateTransitionTrigger.Automatic,
                _ => StateTransitionTrigger.OnComplete
            };
            var tr = new StateMachineTransitionDef
            {
                FromId = from.AssetId,
                ToId = to.AssetId,
                Trigger = trigger,
                EventName = trigger == StateTransitionTrigger.OnEvent ? "Event" : null,
                Weight = 1f
            };
            _asset.Transitions.Add(tr);
            link.UserData = tr.Id;
            ApplyWireStyle(link, tr, from, to);
            SelectTransition(tr.Id);
            _status.Text = Loc.T("Connected") + $" {from.Name} → {to.Name}";
        }

        private void OnGraphLinkDisconnected(EditorLink link)
        {
            if (_suppressGraphSync) return;
            if (link.UserData is not string tid) return;
            _asset.Transitions.RemoveAll(t => t.Id == tid);
            if (_selectedTransitionId == tid)
                _selectedTransitionId = null;
            RefreshSide();
        }

        private void OnGraphNodeDeleted(EditorNode node)
        {
            if (_suppressGraphSync) return;
            if (node is not StateMachineEditorNode sn) return;
            RemoveAssetNodeSubtree(sn.AssetId);
            if (_selectedNodeId == sn.AssetId)
                _selectedNodeId = null;
            RefreshSide();
        }

        // ---- Selection / scope ----

        private void RefreshSide()
        {
            UpdateBreadcrumb();
            var node = SelectedNode();
            var tr = SelectedTransition();
            string key = tr != null ? "tr:" + tr.Id
                : node != null ? "node:" + node.Id
                : "machine";
            if (key != _propsBindKey)
            {
                _propsBindKey = key;
                RebuildInspector(node, tr);
            }
            RebuildSideActions(node, tr);
        }

        private void RebuildInspector(StateMachineNodeDef? node, StateMachineTransitionDef? tr)
        {
            var props = new List<CustomProperty>();
            string groupTitle;
            string? groupFilter = null;

            if (tr != null)
            {
                groupTitle = Loc.T("Transition");
                groupFilter = string.IsNullOrEmpty(FormatTransitionLabel(tr)) ? Loc.T("Wire") : FormatTransitionLabel(tr);
                props.Add(new CustomProperty
                {
                    Name = "Trigger",
                    Category = "Transition",
                    Description = "What fires this edge",
                    PropertyType = typeof(StateTransitionTrigger),
                    Getter = () => SelectedTransition()?.Trigger ?? StateTransitionTrigger.OnComplete,
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t == null || v is not StateTransitionTrigger trig) return;
                        t.Trigger = trig;
                        UpdateLinkLabel(t);
                        _propsBindKey = null;
                        RefreshSide();
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Event Name",
                    Category = "Transition",
                    Description = "OnEvent name from the machine event list",
                    PropertyType = typeof(string),
                    Getter = () => SelectedTransition()?.EventName ?? "",
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t == null) return;
                        t.EventName = string.IsNullOrWhiteSpace(v as string) ? null : ((string)v!).Trim();
                        UpdateLinkLabel(t);
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Guard Key",
                    Category = "Transition",
                    Description = "Blackboard bool — prefix ! to invert",
                    PropertyType = typeof(string),
                    Getter = () => SelectedTransition()?.GuardKey ?? "",
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t == null) return;
                        t.GuardKey = string.IsNullOrWhiteSpace(v as string) ? null : ((string)v!).Trim();
                        UpdateLinkLabel(t);
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Delay Seconds",
                    Category = "Transition",
                    Description = "AfterDelay wait time",
                    PropertyType = typeof(float),
                    Getter = () => SelectedTransition()?.DelaySeconds ?? 0f,
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t == null) return;
                        t.DelaySeconds = Math.Max(0f, Convert.ToSingle(v ?? 0));
                        UpdateLinkLabel(t);
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Priority",
                    Category = "Transition",
                    Description = "Higher wins when multiple transitions compete",
                    PropertyType = typeof(int),
                    Getter = () => SelectedTransition()?.Priority ?? 0,
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t != null) t.Priority = Convert.ToInt32(v ?? 0);
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Weight",
                    Category = "Transition",
                    Description = "OnComplete random weight among siblings",
                    PropertyType = typeof(float),
                    Getter = () => SelectedTransition()?.Weight ?? 1f,
                    Setter = v =>
                    {
                        var t = SelectedTransition();
                        if (t == null) return;
                        t.Weight = Math.Max(0.01f, Convert.ToSingle(v ?? 1));
                        UpdateLinkLabel(t);
                    }
                });
            }
            else if (node != null)
            {
                groupTitle = node.Name;
                groupFilter = node.Kind.ToString();
                props.Add(new CustomProperty
                {
                    Name = "Name",
                    Category = "State",
                    PropertyType = typeof(string),
                    Getter = () => SelectedNode()?.Name ?? "",
                    Setter = v =>
                    {
                        var n = SelectedNode();
                        if (n == null) return;
                        n.Name = (v as string)?.Trim() ?? n.Name;
                        if (FindEditorNode(n.Id) is { } en)
                        {
                            en.Name = n.Name;
                            RefreshNodeControl(en);
                        }
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Kind",
                    Category = "State",
                    Description = "Node role in the HFSM",
                    PropertyType = typeof(string),
                    Getter = () => SelectedNode()?.Kind.ToString() ?? ""
                });
                props.Add(new CustomProperty
                {
                    Name = "Type Name",
                    Category = "State",
                    Description = "GameSubState class for leaf / final",
                    PropertyType = typeof(string),
                    Getter = () => SelectedNode()?.TypeName ?? "",
                    Setter = v =>
                    {
                        var n = SelectedNode();
                        if (n == null || n.IsComposite) return;
                        n.TypeName = string.IsNullOrWhiteSpace(v as string) ? null : ((string)v!).Trim();
                        if (FindEditorNode(n.Id) is StateMachineEditorNode en)
                        {
                            en.TypeName = n.TypeName;
                            RefreshNodeControl(en);
                        }
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Description",
                    Category = "State",
                    PropertyType = typeof(string),
                    Getter = () => SelectedNode()?.Description ?? "",
                    Setter = v =>
                    {
                        var n = SelectedNode();
                        if (n != null) n.Description = v as string;
                    }
                });
                props.Add(new CustomProperty
                {
                    Name = "Is Default Entry",
                    Category = "State",
                    Description = "Scope entry / default child of parent composite",
                    PropertyType = typeof(bool),
                    Getter = () =>
                    {
                        var n = SelectedNode();
                        return n != null && IsEntryOrDefault(n);
                    },
                    Setter = v =>
                    {
                        if (v is true) MakeSelectedDefault();
                    }
                });
            }
            else
            {
                groupTitle = Loc.T("State Machine");
                groupFilter = string.IsNullOrEmpty(_filePath) ? Loc.T("Untitled") : Path.GetFileName(_filePath);
                props.Add(new CustomProperty
                {
                    Name = "Tip",
                    Category = "Machine",
                    PropertyType = typeof(string),
                    Getter = () => Loc.T("Top-down Flow · F frames · More adds Conduit/Alias/History")
                });
            }

            props.Add(new CustomProperty
            {
                Name = "Add Event",
                Category = "Events",
                Description = "Type a name and commit the field to register",
                PropertyType = typeof(string),
                Getter = () => "",
                Setter = v =>
                {
                    string name = (v as string)?.Trim() ?? "";
                    if (string.IsNullOrEmpty(name)) return;
                    if (!_asset.Events.Contains(name, StringComparer.Ordinal))
                        _asset.Events.Add(name);
                    _propsBindKey = null;
                    RefreshSide();
                }
            });
            for (int i = 0; i < _asset.Events.Count; i++)
            {
                string evName = _asset.Events[i];
                props.Add(new CustomProperty
                {
                    Name = $"Event {i + 1}",
                    Category = "Events",
                    PropertyType = typeof(string),
                    Getter = () =>
                    {
                        int idx = i;
                        return idx < _asset.Events.Count ? _asset.Events[idx] : evName;
                    },
                    Setter = v =>
                    {
                        string next = (v as string)?.Trim() ?? "";
                        int idx = _asset.Events.IndexOf(evName);
                        if (idx < 0) idx = i;
                        if (string.IsNullOrEmpty(next))
                        {
                            if (idx >= 0 && idx < _asset.Events.Count)
                                _asset.Events.RemoveAt(idx);
                            _propsBindKey = null;
                            RefreshSide();
                        }
                        else if (idx >= 0 && idx < _asset.Events.Count)
                        {
                            _asset.Events[idx] = next;
                        }
                    }
                });
            }

            // GroupTitle + eyebrow = Unity/Blender inspector identity strip
            _propsEditor.CategoryFilter = null;
            _propsEditor.BannerEyebrow = groupFilter;
            _propsEditor.GroupTitle = groupTitle;
            _propsEditor.ManualProperties = props;
        }

        private void RebuildSideActions(StateMachineNodeDef? node, StateMachineTransitionDef? tr)
        {
            _sideActions.ClearChildren();
            if (node != null)
            {
                _sideActions.AddChild(MakeToolBar(Loc.T("Make Entry"), ProceduralIcons.StateLeaf, MakeSelectedDefault));
                if (node.IsComposite)
                    _sideActions.AddChild(MakeToolBar(Loc.T("Open"), ProceduralIcons.StateComposite, () => DrillInto(node.Id)));
            }
            else if (tr == null)
            {
                _sideActions.AddChild(new TextLabel
                {
                    Text = Loc.T("Select a state or wire"),
                    Size = new Vector2(200, 24),
                    TextScale = 0.65f,
                    TextColor = new Vector4(0.55f, 0.6f, 0.68f, 1f)
                });
            }
        }

        private void UpdateBreadcrumb()
        {
            if (_scopeParentId == null)
            {
                _breadcrumb.Text = Loc.T("Scope") + ": " + Loc.T("Root");
                return;
            }
            var parts = new List<string>();
            string? id = _scopeParentId;
            while (!string.IsNullOrEmpty(id))
            {
                var n = _asset.FindNode(id);
                if (n == null) break;
                parts.Add(n.Name);
                id = n.ParentId;
            }
            parts.Reverse();
            _breadcrumb.Text = Loc.T("Scope") + ": " + string.Join(" / ", parts);
        }

        private StateMachineNodeDef? SelectedNode()
            => _selectedNodeId == null ? null : _asset.FindNode(_selectedNodeId);

        private StateMachineTransitionDef? SelectedTransition()
        {
            if (_selectedTransitionId == null) return null;
            return _asset.Transitions.FirstOrDefault(t => t.Id == _selectedTransitionId);
        }

        private IEnumerable<StateMachineNodeDef> VisibleNodes()
            => _asset.Nodes.Where(n => string.Equals(n.ParentId, _scopeParentId, StringComparison.Ordinal));

        private IEnumerable<StateMachineTransitionDef> VisibleTransitions()
        {
            var vis = new HashSet<string>(VisibleNodes().Select(n => n.Id));
            foreach (var t in _asset.Transitions)
            {
                if (vis.Contains(t.FromId) && vis.Contains(t.ToId))
                    yield return t;
            }
        }

        private bool IsDebugActive(string nodeId)
            => _debugInstance != null && _debugInstance.IsNodeActive(nodeId);

        private void SelectNode(string? id)
        {
            _selectedNodeId = id;
            _selectedTransitionId = null;
            RefreshSide();
        }

        private void SelectTransition(string? id)
        {
            _selectedTransitionId = id;
            _selectedNodeId = null;
            if (id != null && _graphEditor.Graph != null)
            {
                var link = _graphEditor.Graph.Links.FirstOrDefault(l => l.UserData as string == id);
                if (link != null)
                    _graphEditor.SelectLink(link);
            }
            RefreshSide();
        }

        private void DrillInto(string compositeId)
        {
            var n = _asset.FindNode(compositeId);
            if (n == null || !n.IsComposite) return;
            SyncPositionsFromGraph();
            _scopeParentId = compositeId;
            _selectedNodeId = null;
            _selectedTransitionId = null;
            RebuildGraph(fit: true);
            RefreshSide();
        }

        private void ScopeUp()
        {
            if (_scopeParentId == null) return;
            SyncPositionsFromGraph();
            var n = _asset.FindNode(_scopeParentId);
            _scopeParentId = n?.ParentId;
            _selectedNodeId = null;
            _selectedTransitionId = null;
            RebuildGraph(fit: true);
            RefreshSide();
        }

        private void AddComposite()
        {
            SyncPositionsFromGraph();
            int n = VisibleNodes().Count();
            var node = new StateMachineNodeDef
            {
                Name = "Composite",
                Kind = StateNodeKind.Composite,
                ParentId = _scopeParentId,
                X = 120 + n * 24,
                Y = 200 + n * 80
            };
            _asset.Nodes.Add(node);
            _asset.EnsureScopeChrome(node.Id);
            if (_scopeParentId == null && string.IsNullOrEmpty(_asset.EntryNodeId))
                _asset.EntryNodeId = node.Id;
            RebuildGraph(fit: false);
            SelectNode(node.Id);
            FocusEditorNode(node.Id);
        }

        private void OpenAdvancedPalette()
        {
            var menu = new IVerticalMenu();
            void AddKind(string label, StateNodeKind kind) =>
                menu.AddItem(new IMenuItem { Text = label, OnClick = () => AddSpecialNode(kind, label) });

            AddKind("Parallel", StateNodeKind.Parallel);
            AddKind("Conduit", StateNodeKind.Conduit);
            AddKind("State Alias", StateNodeKind.Alias);
            AddKind("History", StateNodeKind.History);
            AddKind("Final", StateNodeKind.Final);
            menu.AddItem(new IMenuItem
            {
                Text = Loc.T("Ensure Entry/Any/Exit"),
                OnClick = () =>
                {
                    if (_scopeParentId != null)
                        _asset.EnsureScopeChrome(_scopeParentId);
                    else if (_asset.EntryNodeId != null)
                        _asset.EnsureScopeChrome(_asset.EntryNodeId);
                    RebuildGraph(fit: false);
                }
            });

            if (OwnerUI != null)
            {
                if (!OwnerUI.Roots.Contains(menu))
                    OwnerUI.AddControl(menu);
                menu.Open(GameInput.MousePosition);
                menu.Focus();
            }
        }

        private void AddSpecialNode(StateNodeKind kind, string name)
        {
            SyncPositionsFromGraph();
            int n = VisibleNodes().Count();
            var node = new StateMachineNodeDef
            {
                Name = name,
                Kind = kind,
                ParentId = _scopeParentId,
                X = 140 + n * 24,
                Y = 200 + n * 90
            };
            _asset.Nodes.Add(node);
            if (kind is StateNodeKind.Parallel or StateNodeKind.Composite)
                _asset.EnsureScopeChrome(node.Id);
            RebuildGraph(fit: false);
            SelectNode(node.Id);
            FocusEditorNode(node.Id);
        }

        private void OpenLeafPalette()
        {
            GameSubStateRegistry.EnsureInitialized();
            var menu = new IVerticalMenu();
            menu.AddItem(new IMenuItem
            {
                Text = Loc.T("Empty leaf (assign TypeName)"),
                OnClick = () => AddLeaf(null, "Leaf")
            });
            string? lastCat = null;
            foreach (var info in GameSubStateRegistry.All)
            {
                if (info.Category != lastCat)
                {
                    lastCat = info.Category;
                    menu.AddItem(new IMenuItem { Text = "— " + lastCat + " —", IsEnabled = false });
                }
                var capture = info;
                menu.AddItem(new IMenuItem
                {
                    Text = capture.DisplayName,
                    Tooltip = capture.TypeName,
                    OnClick = () => AddLeaf(capture.TypeName, capture.DisplayName)
                });
            }
            if (OwnerUI != null)
            {
                if (!OwnerUI.Roots.Contains(menu))
                    OwnerUI.AddControl(menu);
                menu.Open(GameInput.MousePosition);
                menu.Focus();
            }
        }

        private void AddLeaf(string? typeName, string displayName)
        {
            SyncPositionsFromGraph();
            int n = VisibleNodes().Count();
            var node = new StateMachineNodeDef
            {
                Name = displayName,
                Kind = StateNodeKind.Leaf,
                TypeName = typeName,
                ParentId = _scopeParentId,
                X = 140 + (n % 3) * 200,
                Y = 220 + (n / 3) * 120
            };
            _asset.Nodes.Add(node);

            if (_scopeParentId != null)
            {
                var parent = _asset.FindNode(_scopeParentId);
                if (parent != null && string.IsNullOrEmpty(parent.DefaultChildId))
                    parent.DefaultChildId = node.Id;
            }

            RebuildGraph(fit: false);
            SelectNode(node.Id);
            FocusEditorNode(node.Id);
        }

        private void FocusEditorNode(string assetId)
        {
            var ctrl = _graphEditor.Children.OfType<INodeControl>()
                .FirstOrDefault(c => c.Node is StateMachineEditorNode sn && sn.AssetId == assetId);
            if (ctrl != null)
                _graphEditor.SelectNode(ctrl, false);
        }

        private void MakeSelectedDefault()
        {
            var n = SelectedNode();
            if (n == null) return;
            if (_scopeParentId == null)
            {
                _asset.EntryNodeId = n.Id;
                _status.Text = Loc.T("Entry set to") + " " + n.Name;
            }
            else
            {
                var parent = _asset.FindNode(_scopeParentId);
                if (parent != null)
                {
                    parent.DefaultChildId = n.Id;
                    _status.Text = Loc.T("Default child") + ": " + n.Name;
                }
            }

            if (_graphEditor.Graph != null)
            {
                foreach (var en in _graphEditor.Graph.Nodes.OfType<StateMachineEditorNode>())
                {
                    var def = _asset.FindNode(en.AssetId);
                    en.IsEntryOrDefault = def != null && IsEntryOrDefault(def);
                }
            }
        }

        private void DeleteSelection()
        {
            // Prefer graph selection (wires / nodes) so Delete matches IGraphEditor behaviour.
            // OnNodeDeleted / OnLinkDisconnected keep the .stm asset in sync.
            if (_graphEditor.SelectedLink != null)
            {
                _graphEditor.DeleteLink(_graphEditor.SelectedLink);
                return;
            }

            var selected = _graphEditor.SelectedNodes.ToList();
            if (selected.Count > 0)
            {
                foreach (var ctrl in selected)
                    _graphEditor.DeleteNode(ctrl);
                _selectedNodeId = null;
                RefreshSide();
                return;
            }

            if (_selectedTransitionId != null)
            {
                string tid = _selectedTransitionId;
                var link = _graphEditor.Graph?.Links.FirstOrDefault(l => l.UserData as string == tid);
                if (link != null)
                    _graphEditor.DeleteLink(link);
                else
                {
                    _asset.Transitions.RemoveAll(t => t.Id == tid);
                    _selectedTransitionId = null;
                    RebuildGraph(fit: false);
                    RefreshSide();
                }
                return;
            }

            if (_selectedNodeId != null)
            {
                var ctrl = _graphEditor.Children.OfType<INodeControl>()
                    .FirstOrDefault(c => c.Node is StateMachineEditorNode sn && sn.AssetId == _selectedNodeId);
                if (ctrl != null)
                    _graphEditor.DeleteNode(ctrl);
                else
                {
                    RemoveAssetNodeSubtree(_selectedNodeId);
                    _selectedNodeId = null;
                    RebuildGraph(fit: false);
                    RefreshSide();
                }
            }
        }

        private void RemoveAssetNodeSubtree(string id)
        {
            var remove = new HashSet<string> { id };
            bool grew;
            do
            {
                grew = false;
                foreach (var n in _asset.Nodes)
                {
                    if (n.ParentId != null && remove.Contains(n.ParentId) && remove.Add(n.Id))
                        grew = true;
                }
            } while (grew);

            _asset.Nodes.RemoveAll(n => remove.Contains(n.Id));
            _asset.Transitions.RemoveAll(t => remove.Contains(t.FromId) || remove.Contains(t.ToId));
            if (_asset.EntryNodeId != null && remove.Contains(_asset.EntryNodeId))
                _asset.EntryNodeId = _asset.Nodes.FirstOrDefault()?.Id;

            foreach (var n in _asset.Nodes)
            {
                if (n.DefaultChildId != null && remove.Contains(n.DefaultChildId))
                    n.DefaultChildId = null;
            }
        }

        private void OpenMachine()
        {
            if (OwnerUI == null) return;
            string dir = Path.Combine(ProjectInfo.CurrentProjectPath ?? "", "Assets", "StateMachines");
            Directory.CreateDirectory(dir);
            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IStateEditor.Load",
                Title = Loc.T("Open State Machine"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = dir,
                Filter = "*.stm",
                FilterDisplayName = "State Machines",
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    LoadFromPath(path);
            });
        }

        private void SaveMachine(bool saveAs)
        {
            if (OwnerUI == null) return;
            SyncPositionsFromGraph();

            if (!saveAs && !string.IsNullOrEmpty(_filePath))
            {
                _asset.Save(_filePath);
                _status.Text = Loc.T("Saved") + " " + _filePath;
                return;
            }

            string dir = Path.Combine(ProjectInfo.CurrentProjectPath ?? "", "Assets", "StateMachines");
            Directory.CreateDirectory(dir);
            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IStateEditor.Save",
                Title = Loc.T("Save State Machine"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = dir,
                Filter = "*.stm",
                FilterDisplayName = "State Machines",
                SelectButtonText = Loc.T("Save"),
                InitialFileName = Path.GetFileName(_filePath) ?? "Guard.stm"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                SyncPositionsFromGraph();
                path = StateMachineAsset.EnsureExtension(path);
                _asset.Save(path);
                _filePath = path;
                Title = Loc.T("State Editor") + " — " + Path.GetFileName(path);
                _status.Text = Loc.T("Saved") + " " + path;
            });
        }

        public override void Update(float dt)
        {
            base.Update(dt);
            // IGraphEditor handles Delete when focused; keep a window-level fallback for the side pane.
            if (!IsMouseOver()) return;
            if (_graphEditor.IsFocused || _graphEditor.Children.OfType<INodeControl>().Any(c => c.IsFocused))
                return;
            if (GameInput.IsKeyPressed(Keys.Delete) || GameInput.IsKeyPressed(Keys.Backspace))
                DeleteSelection();
        }
    }
}
