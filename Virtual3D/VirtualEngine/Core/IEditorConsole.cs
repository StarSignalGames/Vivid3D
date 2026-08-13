namespace Virtual3D.Core
{
    /// <summary>
    /// Optional sink for editor UI console output. Not wired to System.Console.
    /// </summary>
    public interface IEditorConsole
    {
        void Write(string text, float r, float g, float b);
        void WriteLine(string text, float r, float g, float b);
        void Clear();
    }
}
