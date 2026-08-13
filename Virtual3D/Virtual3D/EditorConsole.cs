using Virtual3D.Core;

namespace VirtualEditor
{
    /// <summary>
    /// Writes to the S3D editor console panel. Does not route through System.Console.
    /// </summary>
    public static class EditorConsole
    {
        public static void Write(string text) => Write(text, 1f, 1f, 1f);

        public static void Write(string text, float r, float g, float b)
            => EngineDiagnostics.EditorConsole?.Write(text, r, g, b);

        public static void WriteLine(string text) => WriteLine(text, 1f, 1f, 1f);

        public static void WriteLine(string text, float r, float g, float b)
            => EngineDiagnostics.EditorConsole?.WriteLine(text, r, g, b);

        public static void Clear()
            => EngineDiagnostics.EditorConsole?.Clear();
    }
}
