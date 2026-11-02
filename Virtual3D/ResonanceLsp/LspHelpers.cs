using System.Text.RegularExpressions;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ResonanceLang.Ast;
using ResonanceLang.Reflection;
using ResonanceLang.Syntax;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ResonanceLsp;

static class LspHelpers
{
    static readonly Regex ClassDeclRx = new(@"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);

    public static Range ToRange(SourceSpan span)
    {
        if (span.IsNone)
            return new Range(new Position(0, 0), new Position(0, 0));

        // RL SourceLocation is 1-based line/column; LSP is 0-based.
        var startLine = Math.Max(0, span.StartLine - 1);
        var startCol = Math.Max(0, span.StartColumn - 1);
        var endLine = Math.Max(0, span.EndLine - 1);
        var endCol = Math.Max(0, span.EndColumn - 1);
        if (endLine < startLine || (endLine == startLine && endCol < startCol))
        {
            endLine = startLine;
            endCol = startCol + Math.Max(1, span.Length);
        }

        return new Range(new Position(startLine, startCol), new Position(endLine, endCol));
    }

    public static OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity ToLspSeverity(
        ResonanceLang.Syntax.DiagnosticSeverity s) =>
        s switch
        {
            ResonanceLang.Syntax.DiagnosticSeverity.Error =>
                OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
            ResonanceLang.Syntax.DiagnosticSeverity.Warning =>
                OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Warning,
            _ => OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Information
        };

    public static string? FindEnclosingClass(string source, int caretLine0, int caretCol0)
    {
        var parse = ResonanceLang.Resonance.Parse(source, null);
        if (parse.Module == null)
            return GuessClassFromText(source);

        int abs = 0;
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < caretLine0 && i < lines.Length; i++)
            abs += lines[i].Length + 1;
        abs += Math.Clamp(caretCol0, 0, caretLine0 < lines.Length ? lines[caretLine0].Length : 0);

        string? best = null;
        int bestSpan = int.MaxValue;
        foreach (var decl in parse.Module.Declarations.OfType<ClassDecl>())
        {
            if (decl.Span.IsNone) continue;
            int start = decl.Span.StartIndex;
            int end = decl.Span.EndIndex;
            if (abs >= start && abs <= end && (end - start) < bestSpan)
            {
                best = decl.Name;
                bestSpan = end - start;
            }
        }

        if (best != null) return best;

        ClassDecl? last = null;
        foreach (var decl in parse.Module.Declarations.OfType<ClassDecl>())
        {
            if (!decl.Span.IsNone && decl.Span.StartIndex <= abs)
                last = decl;
        }
        return last?.Name ?? GuessClassFromText(source);
    }

    static string? GuessClassFromText(string source)
    {
        var m = ClassDeclRx.Match(source);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static (string Partial, bool AfterDot, List<string> Chain) GetCompletionContext(
        string source, int line0, int col0)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        if (line0 < 0 || line0 >= lines.Length)
            return ("", false, new List<string>());

        var text = lines[line0];
        var col = Math.Clamp(col0, 0, text.Length);
        int i = col - 1;
        while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            i--;
        var partialStart = i + 1;
        var partial = text[partialStart..col];

        var chain = new List<string>();
        var j = partialStart - 1;
        while (j >= 0 && text[j] == '.')
        {
            j--;
            int end = j + 1;
            while (j >= 0 && (char.IsLetterOrDigit(text[j]) || text[j] == '_'))
                j--;
            int start = j + 1;
            if (start < end)
                chain.Insert(0, text[start..end]);
            else
                break;
        }

        bool afterDot = chain.Count > 0 || (partialStart > 0 && text[partialStart - 1] == '.');
        return (partial, afterDot, chain);
    }

    public static string WordAt(string source, int line0, int col0)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        if (line0 < 0 || line0 >= lines.Length) return "";
        var text = lines[line0];
        var col = Math.Clamp(col0, 0, text.Length);
        int start = col;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            start--;
        int end = col;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            end++;
        return start < end ? text[start..end] : "";
    }

    public static CompletionItemKind ToCompletionKind(RlSymbolKind kind) =>
        kind switch
        {
            RlSymbolKind.Keyword => CompletionItemKind.Keyword,
            RlSymbolKind.Type => CompletionItemKind.Class,
            RlSymbolKind.Enum => CompletionItemKind.Enum,
            RlSymbolKind.EnumMember => CompletionItemKind.EnumMember,
            RlSymbolKind.Field => CompletionItemKind.Field,
            RlSymbolKind.Property or RlSymbolKind.HostProperty => CompletionItemKind.Property,
            RlSymbolKind.Method or RlSymbolKind.HostMethod or RlSymbolKind.Function => CompletionItemKind.Method,
            RlSymbolKind.Module => CompletionItemKind.Module,
            RlSymbolKind.Local => CompletionItemKind.Variable,
            _ => CompletionItemKind.Text
        };

    public static SymbolKind ToSymbolKind(RlSymbolKind kind) =>
        kind switch
        {
            RlSymbolKind.Type => SymbolKind.Class,
            RlSymbolKind.Enum => SymbolKind.Enum,
            RlSymbolKind.EnumMember => SymbolKind.EnumMember,
            RlSymbolKind.Field => SymbolKind.Field,
            RlSymbolKind.Property or RlSymbolKind.HostProperty => SymbolKind.Property,
            RlSymbolKind.Method or RlSymbolKind.HostMethod => SymbolKind.Method,
            RlSymbolKind.Function => SymbolKind.Function,
            RlSymbolKind.Module => SymbolKind.Module,
            _ => SymbolKind.Variable
        };

    public static Type? HostClrForClass(ResonanceLang.ResonanceRT rt, string? className)
    {
        if (string.IsNullOrEmpty(className)) return typeof(Virtual3D.World.GameNode);
        var kind = rt.Reflect.ResolveRlHostKind(className);
        return kind switch
        {
            "FPSController" => typeof(Virtual3D.World.FPSController),
            "GameComponent" => typeof(Virtual3D.World.GameComponent),
            "NodeInteraction" => typeof(Virtual3D.World.NodeInteraction),
            _ => typeof(Virtual3D.World.GameNode)
        };
    }
}
