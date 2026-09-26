using Virtual3D.World;
using Virtual3D.World.Modifiers;

namespace VirtualEditor.Modifiers
{
    /// <summary>
    /// Tracks which modifier is open in Properties (does not exclusive-cancel other stack entries).
    /// </summary>
    public static class ModifierSession
    {
        public static NodeModifier? Active { get; private set; }

        /// <summary>Append modifier to the node stack, rebuild preview, pin Properties.</summary>
        public static void Begin(NodeModifier modifier)
        {
            if (modifier?.Source == null)
                return;

            if (!modifier.Source.Modifiers.Contains(modifier))
                modifier.Source.AddModifier(modifier);

            Active = modifier;
            if (!modifier.IsApplied)
                modifier.RebuildPreview();

            EditorGlobals.PropertyTargetPinned = true;
            EditorGlobals.PropertyTarget = modifier;
            GlobalWindows.Properties?.ForceRefresh();
        }

        /// <summary>Pin Properties to an existing stack modifier (tree click).</summary>
        public static void Edit(NodeModifier modifier)
        {
            if (modifier == null)
                return;

            Active = modifier;
            EditorGlobals.PropertyTargetPinned = true;
            EditorGlobals.PropertyTarget = modifier;
            if (modifier.Source != null)
            {
                EditorGlobals.SelectedNode = modifier.Source;
                EditorGlobals.SelectedObject = modifier.Source;
            }
            GlobalWindows.Properties?.ForceRefresh();
        }

        public static void ClearIfEditing(NodeModifier modifier, bool restoreSource)
        {
            // Only clear/restore when this modifier is the active Properties target.
            // (Do not poke PropertyTarget during scene-load finalize of non-active modifiers.)
            if (Active == null || !ReferenceEquals(Active, modifier))
                return;

            var src = modifier.Source;
            Active = null;
            EditorGlobals.PropertyTargetPinned = false;
            if (restoreSource && src != null)
            {
                EditorGlobals.PropertyTarget = src;
                EditorGlobals.SelectedNode = src;
                EditorGlobals.SelectedObject = src;
            }
            GlobalWindows.Properties?.ForceRefresh();
        }

        /// <summary>Finalize the modifier currently pinned in Properties (Apply button).</summary>
        public static bool ApplyActiveOrTarget(object? propertyTarget)
        {
            var mod = Active
                ?? propertyTarget as NodeModifier
                ?? EditorGlobals.PropertyTarget as NodeModifier;
            if (mod == null)
            {
                Console.WriteLine("[Modifier] Apply: no active modifier.");
                return false;
            }

            Console.WriteLine($"[Modifier] Apply '{mod.DisplayName}' on '{mod.Source?.Name ?? "?"}' (IsApplied={mod.IsApplied}).");
            mod.Apply();
            return true;
        }

        public static bool IsActiveModifier(object? target) =>
            Active != null && ReferenceEquals(Active, target);
    }
}
