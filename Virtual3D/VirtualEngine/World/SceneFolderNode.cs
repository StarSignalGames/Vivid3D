using System.Collections.Generic;
using System.ComponentModel;

namespace Virtual3D.World
{
    /// <summary>
    /// Editor-only Scene Graph row that groups root nodes sharing a <see cref="GraphNode.FolderName"/>.
    /// Never parented into the live scene; not serialized.
    /// </summary>
    public sealed class SceneFolderNode : GraphNode
    {
        public string FolderKey { get; private set; }

        /// <summary>Root nodes currently displayed under this folder (rebuilt each frame).</summary>
        public List<GraphNode> Members { get; } = new List<GraphNode>();

        public SceneFolderNode(string folderKey)
        {
            FolderKey = (folderKey ?? "").Trim();
            Name = FolderKey;
            FolderName = FolderKey;
            IsEditorTransient = true;
        }

        public void SetFolderKey(string folderKey)
        {
            FolderKey = (folderKey ?? "").Trim();
            Name = FolderKey;
            FolderName = FolderKey;
        }
    }
}
