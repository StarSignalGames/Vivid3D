namespace VirtualEditor.UI
{
    /// <summary>Configuration for <see cref="FolderBrowser"/> — extensible for file dialogs later.</summary>
    public sealed class FolderBrowserOptions
    {
        public string Title { get; set; } = "Select Folder";
        public string? Description { get; set; }

        /// <summary>
        /// Unique id for this dialog use site. When set, the last confirmed folder is
        /// restored on open and updated after a successful pick.
        /// </summary>
        public string? MemoryKey { get; set; }

        public string? InitialPath { get; set; }

        /// <summary>
        /// When true (default), remembered paths outside the current project root are ignored
        /// and the browser opens at the project root / <see cref="InitialPath"/> instead.
        /// </summary>
        public bool ClampToProjectRoot { get; set; } = true;

        public string SelectButtonText { get; set; } = "Select Folder";
        public string CancelButtonText { get; set; } = "Cancel";

        /// <summary>When true, the Select action is blocked unless <c>project.info</c> exists in the chosen folder.</summary>
        public bool RequireProjectInfo { get; set; }

        /// <summary>Highlights folders that contain a Virtual3D <c>project.info</c>.</summary>
        public bool HighlightProjectRoots { get; set; } = true;

        /// <summary>
        /// When true, writes a missing <c>project.info</c> on Select so the chosen folder
        /// becomes a recognized project. Does not affect the project badge while browsing.
        /// </summary>
        public bool AutoCreateMissingProjectInfo { get; set; }

        /// <summary>Reserved — create-folder flow will plug in here.</summary>
        public bool ShowNewFolderButton { get; set; }
    }
}
