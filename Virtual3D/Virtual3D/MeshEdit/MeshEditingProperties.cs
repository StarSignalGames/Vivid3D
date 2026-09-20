using System.ComponentModel;
using Virtual3D.UI;
using VirtualEditor.Localization;

namespace VirtualEditor
{
    /// <summary>
    /// Properties-sheet target while Mesh Edit Mode is active.
    /// Bound as <see cref="EditorGlobals.PropertyTarget"/> so the existing Properties window inspects it.
    /// </summary>
    public sealed class MeshEditingProperties
    {
        public static readonly MeshEditingProperties Instance = new();

        private MeshEditingProperties()
        {
        }

        public static void Pin()
        {
            EditorGlobals.PropertyTargetPinned = true;
            EditorGlobals.PropertyTarget = Instance;
        }

        public static void Unpin()
        {
            if (!ReferenceEquals(EditorGlobals.PropertyTarget, Instance))
                return;
            EditorGlobals.PropertyTargetPinned = false;
            EditorGlobals.PropertyTarget = EditorGlobals.SelectedNode;
        }

        /// <summary>Shown in the Properties banner next to the type name.</summary>
        [Browsable(false)]
        public string Name => MeshEditSession.TargetNode?.Name ?? Loc.T("(none)");

        [ShowInEditor]
        [Category("Mesh Edit")]
        [DisplayName("Component")]
        public MeshEditComponentMode Component
        {
            get => MeshEditSession.ComponentMode;
            set
            {
                if (value == MeshEditSession.ComponentMode)
                    return;
                MeshEditSession.ComponentMode = value;
                MeshEditSession.ClearSelection();
            }
        }

        [ShowInEditor]
        [Category("Mesh Edit")]
        [DisplayName("Select All Vertices in Selection")]
        [Description("Also select vertices, edges, and faces that occupy the same location.")]
        public bool SelectAllVerticesInSelection
        {
            get => MeshEditSession.SelectCoincident;
            set => MeshEditSession.SelectCoincident = value;
        }

        [ShowInEditor]
        [Category("Mesh Edit")]
        [DisplayName("Selected")]
        public int SelectedCount => MeshEditSession.SelectionCount;
    }
}
