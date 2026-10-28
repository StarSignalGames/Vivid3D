using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.UI
{
    /// <summary>
    /// Code-built overlay shown while the game is in play.
    /// <see cref="GameManager.SetActiveUI(InGameUI?)"/> mounts <see cref="OnBuild"/> on the play UI
    /// and switches the mouse to GUI mode. <see cref="Remove"/>, or <c>SetActiveUI(null)</c>, takes it down.
    /// Place controls with <see cref="Place"/> so they keep their shape at any resolution.
    /// </summary>
    public abstract class InGameUI
    {
        private readonly List<PlacedControl> _placed = new();
        private Vector2 _viewport;
        private Vector2 _laidOutFor;
        private Vector2 _laidOutReference;
        private Vector2 _laidOutOrigin;

        /// <summary>True after this overlay has been mounted, until it is removed.</summary>
        public bool IsShown { get; private set; }

        /// <summary>Pixel size this screen was designed at. Offsets passed to <see cref="Place"/> are in this space.</summary>
        public Vector2 ReferenceResolution { get; set; } = new(1920f, 1080f);

        /// <summary>
        /// Uniform scale from <see cref="ReferenceResolution"/> to the play surface.
        /// 1 when the view matches the reference on its shorter axis.
        /// </summary>
        public float LayoutScale { get; private set; } = 1f;

        /// <summary>Fill <paramref name="ui"/> with the controls for this screen. <paramref name="viewport"/> is the play surface size.</summary>
        protected abstract void OnBuild(UICollection ui, Vector2 viewport);

        /// <summary>Called after the overlay is on the play surface.</summary>
        protected virtual void OnShown() { }

        /// <summary>Called just before the overlay controls are removed.</summary>
        protected virtual void OnRemoved() { }

        /// <summary>Stretch <paramref name="control"/> to its parent (the screen, for a root).</summary>
        protected void PlaceFill(UIControl control) => Place(control, UIPlacement.Fill);

        /// <summary>Pin the control's top-left to <paramref name="anchor"/> (0–1). <paramref name="size"/> is in reference pixels.</summary>
        protected void Place(UIControl control, Vector2 anchor, Vector2 size) =>
            Place(control, UIPlacement.TopLeft(anchor, size));

        /// <summary>Center the control on <paramref name="anchor"/> (0–1). <paramref name="size"/> is in reference pixels.</summary>
        protected void PlaceCentered(UIControl control, Vector2 anchor, Vector2 size) =>
            Place(control, UIPlacement.Centered(anchor, size));

        /// <summary>
        /// Place <paramref name="control"/> from parent anchors (0–1, Y down) and reference-pixel offsets.
        /// Same anchor on both corners keeps the size. Different anchors stretch between those edges.
        /// </summary>
        protected void Place(UIControl control, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax) =>
            Place(control, new UIPlacement
            {
                AnchorMin = anchorMin,
                AnchorMax = anchorMax,
                OffsetMin = offsetMin,
                OffsetMax = offsetMax
            });

        /// <summary>Mount this UI over the play surface.</summary>
        public void Show() => GameManager.SetActiveUI(this);

        /// <summary>Remove this UI if it is the active overlay.</summary>
        public void Remove()
        {
            if (ReferenceEquals(GameManager.ActiveInGameUI, this))
                GameManager.ClearActiveUI();
        }

        internal UICollection CreateControls(Vector2 viewport)
        {
            _placed.Clear();
            _laidOutFor = new Vector2(-1f, -1f);
            _viewport = viewport;
            var ui = new UICollection();
            try
            {
                OnBuild(ui, viewport);
                ApplyLayout(viewport);
                return ui;
            }
            catch
            {
                foreach (var control in ui)
                {
                    try { control.Dispose(); }
                    catch { /* build failed; best-effort cleanup */ }
                }
                throw;
            }
        }

        /// <param name="contentOrigin">
        /// Client offset for the layout space (e.g. editor shell title inset). Anchors stay
        /// relative to the playable area; roots are shifted by this after placement.
        /// </param>
        internal void ApplyLayout(Vector2 viewport, Vector2 contentOrigin = default)
        {
            if (viewport.X < 1f || viewport.Y < 1f)
                return;
            if (_laidOutFor == viewport
                && _laidOutReference == ReferenceResolution
                && _laidOutOrigin == contentOrigin)
                return;

            _viewport = viewport;
            _laidOutFor = viewport;
            _laidOutReference = ReferenceResolution;
            _laidOutOrigin = contentOrigin;
            LayoutScale = UILayout.UniformScale(viewport, ReferenceResolution);
            for (int i = 0; i < _placed.Count; i++)
            {
                UILayout.Apply(_placed[i].Control, _placed[i].Placement, viewport, LayoutScale);
                if (contentOrigin.X != 0f || contentOrigin.Y != 0f)
                    _placed[i].Control.Position += contentOrigin;
            }
            OnLayoutApplied();
        }

        /// <summary>Called after controls are placed for the current play size. Use to sync font scale, etc.</summary>
        protected virtual void OnLayoutApplied() { }

        internal void MarkShown()
        {
            IsShown = true;
            OnShown();
        }

        internal void MarkRemoved()
        {
            IsShown = false;
            OnRemoved();
            _placed.Clear();
            _laidOutFor = new Vector2(-1f, -1f);
        }

        private void Place(UIControl control, UIPlacement placement)
        {
            for (int i = 0; i < _placed.Count; i++)
            {
                if (!ReferenceEquals(_placed[i].Control, control))
                    continue;
                _placed[i] = new PlacedControl(control, placement);
                ApplyOne(control, placement);
                return;
            }

            _placed.Add(new PlacedControl(control, placement));
            ApplyOne(control, placement);
        }

        private void ApplyOne(UIControl control, UIPlacement placement)
        {
            if (_viewport.X < 1f || _viewport.Y < 1f)
                return;
            LayoutScale = UILayout.UniformScale(_viewport, ReferenceResolution);
            UILayout.Apply(control, placement, _viewport, LayoutScale);
            _laidOutFor = new Vector2(-1f, -1f);
        }

        private readonly struct PlacedControl
        {
            public PlacedControl(UIControl control, UIPlacement placement)
            {
                Control = control;
                Placement = placement;
            }

            public UIControl Control { get; }
            public UIPlacement Placement { get; }
        }
    }
}
