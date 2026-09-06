namespace VirtualEditor.UI
{
    public enum FileBrowserMode
    {
        Open,
        Save
    }

    /// <summary>Configuration for <see cref="FileBrowser"/>.</summary>
    public sealed class FileBrowserOptions
    {
        public string Title { get; set; } = "Open File";
        public string? Description { get; set; }
        public FileBrowserMode Mode { get; set; } = FileBrowserMode.Open;

        /// <summary>
        /// Unique id for this dialog use site. When set, the last confirmed folder is
        /// restored on open and updated after a successful pick.
        /// </summary>
        public string? MemoryKey { get; set; }

        /// <summary>Starting folder, or a file path whose directory is used (fallback when no memory).</summary>
        public string? InitialDirectory { get; set; }

        /// <summary>
        /// When true (default), remembered paths outside the current project root are ignored
        /// and the browser opens at the project root / <see cref="InitialDirectory"/> instead.
        /// </summary>
        public bool ClampToProjectRoot { get; set; } = true;

        /// <summary>Initial value for the file name field.</summary>
        public string? InitialFileName { get; set; }

        /// <summary>Semicolon-separated patterns, e.g. <c>*.scene</c> or <c>*.scene;*.txt</c>.</summary>
        public string Filter { get; set; } = "*.*";

        public string FilterDisplayName { get; set; } = "All Files";
        public string SelectButtonText { get; set; } = "Open";
        public string CancelButtonText { get; set; } = "Cancel";
    }
}
