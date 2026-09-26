using System;
using System.ComponentModel;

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

        /// <summary>True while the modifier is still in preview/edit. Hidden — use Apply to finalize.</summary>
        [Browsable(false)]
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

        /// <summary>
        /// Finalize outputs as permanent scene objects, then remove this modifier from the
        /// source node (effect is done — it must not keep regenerating on reload).
        /// </summary>
        public virtual void Apply()
        {
            IsApplied = true;
            CommitAndDetachFromSource();
        }

        /// <summary>
        /// Keep committed outputs in the scene and remove this modifier from the source stack
        /// without calling <see cref="DiscardOutputs"/>.
        /// </summary>
        protected void CommitAndDetachFromSource()
        {
            var source = Source;
            if (source != null)
            {
                int index = source.IndexOfModifier(this);
                if (index >= 0)
                {
                    // Remove before OnApplied/UI refresh so the stack is already clean.
                    source.RemoveModifierAt(index, rebuildFrom: index);
                    Console.WriteLine($"[Modifier] Detached {DisplayName} from '{source.Name}' (finalized).");
                }
                else
                {
                    Console.WriteLine($"[Modifier] Warning: {DisplayName} was not on '{source.Name}' stack when finalizing.");
                }
            }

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
