namespace VirtualReader
{
    /// <summary>CLI / shell-open options captured before the window starts.</summary>
    internal static class StartupOptions
    {
        /// <summary>Absolute path to an <c>.mx</c> document passed on the command line (Explorer double-click).</summary>
        public static string? DocumentPath { get; set; }
    }
}
