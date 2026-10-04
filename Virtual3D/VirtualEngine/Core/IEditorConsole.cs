namespace Virtual3D.Core
{
    /// <summary>Severity for editor console lines (filter toggles + color).</summary>
    public enum ConsoleMessageKind
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>
    /// Optional sink for editor UI console output. Not wired to System.Console.
    /// </summary>
    public interface IEditorConsole
    {
        void Write(string text, float r, float g, float b);
        void WriteLine(string text, float r, float g, float b);

        /// <summary>Normal / info line (white).</summary>
        void Print(string text);

        /// <summary>Error line (red). Hidden when the Errors filter is off.</summary>
        void PrintError(string text);

        /// <summary>Warning line (blue). Hidden when the Warnings filter is off.</summary>
        void PrintWarning(string text);

        void Clear();
    }
}
