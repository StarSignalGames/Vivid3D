using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw.Particles;
using OpenTK.Mathematics;
using System.Collections.Generic;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IProperties : IWindow
    {
        private IPropertiesEditor _editor;
        private object? _lastTarget;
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
            IPropertiesEditor.OnMeshMaterialAssigned = (_) =>
            {
                EditorGlobals.PropertyTargetPinned = true;
            };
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
                if (selected != _lastTarget || attachStamp != _lastAttachStamp)
                {
                    _lastTarget = selected;
                    _lastAttachStamp = attachStamp;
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
            _lastManualProps = null;
            if (selected != null)
                BindTarget(selected);
            else
                _editor.RebuildUI();
        }

        private void BindTarget(object selected)
        {
            // Particle FX placed in the scene: show emitter/layer controls (not only FxAssetPath).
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

            // Bypass TargetObject's equality short-circuit by clearing first.
            _editor.TargetObject = null;
            _editor.TargetObject = selected;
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

            if (node is ParticleFXNode pfx)
                stamp = unchecked(stamp * 397) ^ pfx.Effects.Count;

            return stamp;
        }
    }
}
