using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Pluggable IntelliSense backend for <see cref="ICodeView"/> (C# Roslyn or Resonance).
    /// </summary>
    public interface ICodeCompletionProvider
    {
        void UpdateSourceAsync(List<string> lines, string? filePath);

        List<CodeCompletionItem> GetCompletions(
            int caretLine, int caretCol, List<string> lines, string? filePath);
    }
}
