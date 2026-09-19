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
            if (Active == null || !ReferenceEquals(Active, modifier))
            {
                if (restoreSource && modifier?.Source != null)
                {
                    EditorGlobals.PropertyTargetPinned = false;
                    EditorGlobals.PropertyTarget = modifier.Source;
                    GlobalWindows.Properties?.ForceRefresh();
                }
                return;
            }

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

        public static bool IsActiveModifier(object? target) =>
            Active != null && ReferenceEquals(Active, target);
    }
}
