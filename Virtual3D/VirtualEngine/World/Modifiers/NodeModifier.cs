using System;

namespace Virtual3D.World.Modifiers
{
    /// <summary>
    /// Base for ordered modifiers on a <see cref="GraphNode"/>.
    /// Edited via Properties (Cancel / Apply). Saved with the scene.
    /// </summary>
    public abstract class NodeModifier
    {
        protected NodeModifier()
        {
        }

        protected NodeModifier(GraphNode source)
        {
            AttachTo(source);
        }

        public GraphNode Source { get; private set; } = null!;

        /// <summary>Shown in the Properties identity banner.</summary>
        public virtual string Name => DisplayName;

        public abstract string DisplayName { get; }

        /// <summary>True after Apply — outputs are committed scene objects.</summary>
        public bool IsApplied { get; set; }

        /// <summary>When true, <see cref="RebuildPreview"/> is a no-op (used during scene load).</summary>
        public bool SuspendRebuild { get; set; }

        public void AttachTo(GraphNode source)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>Live-regenerate this modifier's outputs from the source (and stack policy).</summary>
        public abstract void RebuildPreview();

        /// <summary>
        /// Called after the full scene graph is loaded. Default: rebuild if not applied.
        /// </summary>
        public virtual void OnAfterSceneLoad()
        {
            SuspendRebuild = false;
            if (!IsApplied)
                RebuildPreview();
        }

        /// <summary>Commit outputs as permanent scene objects; remain on the stack.</summary>
        public virtual void Apply()
        {
            IsApplied = true;
            OnApplied();
        }

        /// <summary>
        /// Discard this modifier's outputs, remove from the source stack,
        /// then rebuild later modifiers in order.
        /// </summary>
        public virtual void Cancel()
        {
            if (Source == null)
                return;

            int index = Source.IndexOfModifier(this);
            DiscardOutputs();
            if (index >= 0)
                Source.RemoveModifierAt(index, rebuildFrom: index);

            OnCancelled();
        }

        /// <summary>Destroy outputs owned by this modifier (previews and committed).</summary>
        public abstract void DiscardOutputs();

        protected virtual void OnApplied() { }
        protected virtual void OnCancelled() { }
    }
}
