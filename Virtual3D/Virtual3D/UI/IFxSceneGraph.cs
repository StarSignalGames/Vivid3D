using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public sealed class FxSceneGraphProvider : ITreeProvider<ParticleEffectInstance>
    {
        private readonly HashSet<ParticleEffectInstance> _expanded = new();
        public string Filter { get; set; } = "";

        public string GetLabel(ParticleEffectInstance item)
        {
            if (item.IsGraphRoot)
                return string.IsNullOrWhiteSpace(item.TemplateName) ? "FX Root" : item.TemplateName;
            return string.IsNullOrWhiteSpace(item.TemplateName) ? item.TemplateId : item.TemplateName;
        }

        public IEnumerable<ParticleEffectInstance> GetChildren(ParticleEffectInstance item)
        {
            IEnumerable<ParticleEffectInstance> children = item.FxChildren;
            if (string.IsNullOrEmpty(Filter))
                return children;
            return children.Where(c => NodeMatchesFilter(c, Filter));
        }

        public bool IsExpanded(ParticleEffectInstance item) => _expanded.Contains(item);

        public void SetExpanded(ParticleEffectInstance item, bool expanded)
        {
            if (expanded) _expanded.Add(item);
            else _expanded.Remove(item);
        }

        public bool HasChildren(ParticleEffectInstance item) => GetChildren(item).Any();

        public Tex2D? GetIcon(ParticleEffectInstance item) =>
            item.IsGraphRoot ? ProceduralIcons.SceneGraph : ProceduralIcons.PFX32;

        public bool NodeMatchesFilter(ParticleEffectInstance node, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (GetLabel(node).Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(node.TemplateId) &&
                node.TemplateId.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var child in node.FxChildren)
            {
                if (NodeMatchesFilter(child, query))
                    return true;
            }
            return false;
        }

        public void AutoExpandMatching(ParticleEffectInstance node, string query)
        {
            if (string.IsNullOrEmpty(query) || node == null) return;
            if (NodeMatchesFilter(node, query))
            {
                _expanded.Add(node);
                foreach (var child in node.FxChildren)
                    AutoExpandMatching(child, query);
            }
        }

        public void EnsureExpanded(ParticleEffectInstance node) => _expanded.Add(node);
    }

    /// <summary>
    /// Left-dock hierarchy for the 3D Particle FX editor.
    /// One root per edited graph; placed effects are children (and can be nested via drag/drop).
    /// </summary>
    public sealed class IFxSceneGraph : IWindow
    {
        private readonly IGenericTreeView<ParticleEffectInstance> _treeView;
        private readonly FxSceneGraphProvider _provider;
        private TextInput? _searchBar;
        private ParticleFxGraph? _graph;

        public ParticleFxGraph? Graph
        {
            get => _graph;
            set
            {
                _graph = value;
                if (_graph != null)
                    _provider.EnsureExpanded(_graph.Root);
                RefreshRoots();
            }
        }

        public ParticleEffectInstance? SelectedEffect =>
            _treeView.SelectedItem is { IsGraphRoot: false } fx ? fx : null;

        public Action<ParticleEffectInstance?>? OnSelectionChanged { get; set; }

        public IFxSceneGraph()
        {
            Title = Loc.T("FX Scene Graph");
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            EnableScrollbar = true;
            GlassTitleBar = false;
            GlassContent = false;

            _provider = new FxSceneGraphProvider();
            _treeView = new IGenericTreeView<ParticleEffectInstance>
            {
                Provider = _provider,
                Position = Vector2.Zero
            };

            _treeView.OnItemSelected = (node) =>
            {
                if (_graph != null)
                    _graph.Selected = node;
                OnSelectionChanged?.Invoke(node);
            };

            _treeView.OnItemReparented = (dragged, target) =>
            {
                if (_graph == null || dragged.IsGraphRoot)
                    return false;

                // Dropping onto empty space / the root row parents under the graph root.
                ParticleEffectInstance? newParent = target;
                if (newParent == null || newParent.IsGraphRoot)
                    newParent = _graph.Root;

                if (!_graph.TryReparent(dragged, newParent))
                    return false;

                _provider.EnsureExpanded(newParent);
                return true;
            };

            AddChild(_treeView);

            var toolBar = new IToolBar
            {
                Size = new Vector2(200, 32),
                PaddingLeft = 4f,
                PaddingRight = 4f,
                AutoSizeTools = false
            };

            _searchBar = new TextInput
            {
                Placeholder = Loc.T("Search FX nodes..."),
                Size = new Vector2(220, 24),
                TextScale = 0.75f,
                Tooltip = Loc.T("Search FX hierarchy by name")
            };
            _searchBar.OnTextChanged = (text) =>
            {
                _provider.Filter = text;
                if (!string.IsNullOrEmpty(text) && _graph != null)
                    _provider.AutoExpandMatching(_graph.Root, text);
                RefreshRoots();
            };
            toolBar.AddTool(_searchBar);
            ToolBar = toolBar;
        }

        public void RefreshRoots()
        {
            if (_graph == null)
            {
                _treeView.SetRoots(Array.Empty<ParticleEffectInstance>());
                return;
            }

            if (string.IsNullOrEmpty(_provider.Filter))
            {
                _treeView.SetRoots(new[] { _graph.Root });
            }
            else if (_provider.NodeMatchesFilter(_graph.Root, _provider.Filter))
            {
                _treeView.SetRoots(new[] { _graph.Root });
            }
            else
            {
                _treeView.SetRoots(Array.Empty<ParticleEffectInstance>());
            }
        }

        public void Select(ParticleEffectInstance? node)
        {
            _treeView.SetSelected(node);
            if (_graph != null)
                _graph.Selected = node;
        }

        public void NotifyStructureChanged()
        {
            if (_graph != null)
                _provider.EnsureExpanded(_graph.Root);
            RefreshRoots();
        }

        public void EnsureExpanded(ParticleEffectInstance? node)
        {
            if (node != null)
                _provider.EnsureExpanded(node);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_searchBar != null && ToolBar != null)
            {
                float targetWidth = (Size.X - 2) - ToolBar.PaddingLeft - ToolBar.PaddingRight;
                if (Math.Abs(_searchBar.Size.X - targetWidth) > 0.5f)
                {
                    _searchBar.Size = new Vector2(targetWidth, _searchBar.Size.Y);
                    ToolBar.SetToolVerticalOffset(_searchBar, 0);
                }
            }

            if (ToolBar != null && Math.Abs(ToolBar.Size.X - (Size.X - 2)) > 0.5f)
                ToolBar.Size = new Vector2(Size.X - 2, ToolBar.Size.Y);

            float contentOffset = GetContentOffset();
            float viewportH = Math.Max(100f, Size.Y - contentOffset);
            float treeH = Math.Max(_treeView.GetContentHeight(), viewportH);
            float treeW = GetVisualContentWidth();
            if (Math.Abs(_treeView.Size.X - treeW) > 0.5f || Math.Abs(_treeView.Size.Y - treeH) > 0.5f)
                _treeView.Size = new Vector2(treeW, treeH);

            RefreshRoots();

            if (_graph?.Selected != null)
                _treeView.SetSelected(_graph.Selected);
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (data is ParticleEffectInstance dragged && _treeView.OnItemReparented != null)
                _treeView.TryReparentDroppedItem(dragged, _treeView.LocalMouseHit);
        }
    }
}
