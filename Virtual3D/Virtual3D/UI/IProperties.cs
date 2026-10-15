using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw.Particles;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System.Linq;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IProperties : IWindow
    {
        private IPropertiesEditor _editor;
        private object? _lastTarget;
        private int _lastTargetsHash;
        private List<CustomProperty>? _lastManualProps;
        private int _lastAttachStamp;
        private bool _mouseInsideBounds;

        public static List<CustomProperty>? GlobalProperties { get; set; }

        /// <summary>
        /// Fired when the mouse enters this properties window's screen bounds
        /// (including over child controls). Fired once on edge transitions.
        /// </summary>
        public event Action? MouseEntered;

        /// <summary>
        /// Fired when the mouse leaves this properties window's screen bounds.
        /// </summary>
        public event Action? MouseLeft;

        public IProperties()
        {
            Title = Loc.T("Properties");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            SmartResize = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            EnableScrollbar = false;

            _editor = new IPropertiesEditor { Position = new Vector2(0, 0) };
            _editor.EmptyTargetCaption = Loc.T("No selection");
            _editor.MultiSelectSuffixFormat = Loc.T(" (+{0})");
            _editor.CancelModifierCaption = Loc.T("Cancel");
            _editor.ApplyModifierCaption = Loc.T("Apply");
            _editor.ModifierApplyOverride = () =>
                VirtualEditor.Modifiers.ModifierSession.ApplyActiveOrTarget(_editor.TargetObject);
            _editor.ModifierCancelOverride = () =>
            {
                var mod = VirtualEditor.Modifiers.ModifierSession.Active
                    ?? _editor.TargetObject as Virtual3D.World.Modifiers.NodeModifier
                    ?? EditorGlobals.PropertyTarget as Virtual3D.World.Modifiers.NodeModifier;
                mod?.Cancel();
            };
            IPropertiesEditor.OnMeshMaterialAssigned = (_) =>
            {
                EditorGlobals.PropertyTargetPinned = true;
            };
            _editor.IsSubjectLocked = () => EditorGlobals.PropertyTargetPinned;
            _editor.ToggleSubjectLock = ToggleSubjectLock;
            _editor.SubjectParentName = SubjectParentName;
            _editor.OpenSubjectParent = OpenSubjectParent;
            AddChild(_editor);
        }

        public override Vector2? GetSmartContentSize()
        {
            float contentH = _editor.GetDesiredContentHeight();
            if (contentH <= 0) return null;
            float w = Math.Max(240f, Size.X);
            float h = Math.Clamp(contentH + TitleBarHeight, 180f, 1200f);
            return new Vector2(w, h);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            _editor.Size = Size;

            // Bounds-based enter/leave: UIControl hover clears when children consume input,
            // so OnMouseEnter/Leave alone are unreliable for "mouse over this panel".
            bool inside = IsVisible && IsEnabled && IsMouseWithinBounds();
            if (inside != _mouseInsideBounds)
            {
                _mouseInsideBounds = inside;
                if (inside) MouseEntered?.Invoke();
                else MouseLeft?.Invoke();
            }

            var selected = EditorGlobals.PropertyTarget;
            if (selected != null)
            {
                int attachStamp = GetAttachStamp(selected);
                int targetsHash = GetTargetsHash(EditorGlobals.PropertyTargets);
                if (selected != _lastTarget || attachStamp != _lastAttachStamp || targetsHash != _lastTargetsHash)
                {
                    _lastTarget = selected;
                    _lastAttachStamp = attachStamp;
                    _lastTargetsHash = targetsHash;
                    _lastManualProps = null;
                    BindTarget(selected);
                }
            }
            else
            {
                if (GlobalProperties != _lastManualProps)
                {
                    _lastManualProps = GlobalProperties;
                    _lastTarget = null;
                    _lastAttachStamp = 0;
                    _lastTargetsHash = 0;
                    // FX editor drives the panel via GlobalProperties with PropertyTarget cleared;
                    // still show the selected FX name in the banner (not "No selection").
                    _editor.BannerSource = GlobalProperties != null && GlobalProperties.Count > 0
                        ? EditorGlobals.SelectedObject ?? EditorGlobals.SelectedNode
                        : null;
                    _editor.ManualProperties = GlobalProperties;
                }
            }
        }

        /// <summary>
        /// Rebind and rebuild even when the selected object reference is unchanged
        /// (e.g. after attaching a NodeInteraction / component to the current node).
        /// </summary>
        public void ForceRefresh()
        {
            var selected = EditorGlobals.PropertyTarget;
            _lastTarget = selected;
            _lastAttachStamp = GetAttachStamp(selected);
            _lastTargetsHash = GetTargetsHash(EditorGlobals.PropertyTargets);
            _lastManualProps = null;
            if (selected != null)
                BindTarget(selected);
            else
            {
                _editor.BannerSource = null;
                _editor.RebuildUI();
            }
        }

        private static void ToggleSubjectLock()
        {
            EditorGlobals.PropertyTargetPinned = !EditorGlobals.PropertyTargetPinned;
            if (!EditorGlobals.PropertyTargetPinned && EditorGlobals.SelectedNode != null)
                EditorGlobals.PropertyTarget = EditorGlobals.SelectedNode;
        }

        private static string? SubjectParentName()
        {
            GraphNode? node = EditorGlobals.PropertyTarget as GraphNode ?? EditorGlobals.SelectedNode;
            return (node?.Parent as GraphNode)?.Name;
        }

        private static void OpenSubjectParent()
        {
            GraphNode? node = EditorGlobals.PropertyTarget as GraphNode ?? EditorGlobals.SelectedNode;
            if (node?.Parent is GraphNode parent)
                EditorGlobals.SetSelection(parent, parent, EditorGlobals.PropertyTargetPinned);
        }

        private void BindTarget(object selected)
        {
            _editor.BannerSource = selected;

            // Particle FX placed in the scene: show emitter/layer controls (not only FxAssetPath).
            // Multi-edit is not supported for manual particle property builders.
            if (EditorGlobals.PropertyTargets.Count <= 1)
            {
                if (selected is ParticleFXNode pfxNode)
                {
                    _editor.ManualProperties = pfxNode.BuildEditorProperties();
                    return;
                }

                if (selected is ParticleEffectInstance fxInstance && !fxInstance.IsGraphRoot)
                {
                    _editor.ManualProperties = ParticleFxPropertyBuilder.Build(fxInstance);
                    return;
                }
            }

            var extras = EditorGlobals.PropertyTargets
                .Where(t => t != null && !ReferenceEquals(t, selected))
                .Cast<object>()
                .ToList();

            if (extras.Count == 0)
            {
                // Bypass TargetObject's equality short-circuit by clearing first.
                _editor.TargetObject = null;
                _editor.BannerSource = selected;
                _editor.TargetObject = selected;
            }
            else
            {
                _editor.SetTargets(selected, extras);
            }
        }

        private static int GetTargetsHash(IReadOnlyList<object> targets)
        {
            int hash = targets.Count;
            foreach (var t in targets)
                hash = unchecked(hash * 397) ^ (t?.GetHashCode() ?? 0);
            return hash;
        }

        /// <summary>
        /// Changes when components/interactions are added/removed so Properties rebuilds
        /// even if <see cref="EditorGlobals.PropertyTarget"/> is the same object reference.
        /// </summary>
        private static int GetAttachStamp(object? target)
        {
            if (target == null) return 0;

            GraphNode? node = target as GraphNode;
            if (target is NodeComponent comp)
                node = comp.Owner;

            if (node == null) return 0;

            int stamp = 0;
            foreach (var c in node.Components)
                stamp = unchecked(stamp * 397) ^ (c?.GetHashCode() ?? 0);

            stamp = unchecked(stamp * 397) ^ node.Interactions.Count;
            foreach (var ix in node.Interactions)
                stamp = unchecked(stamp * 397) ^ (ix?.GetHashCode() ?? 0);

            stamp = unchecked(stamp * 397) ^ node.Logics.Count;
            foreach (var logic in node.Logics)
                stamp = unchecked(stamp * 397) ^ (logic?.GetHashCode() ?? 0);

            if (node is ParticleFXNode pfx)
                stamp = unchecked(stamp * 397) ^ pfx.Effects.Count;

            return stamp;
        }
    }
}
