using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ResonanceLang;
using ResonanceLang.Ast;
using ResonanceLang.Reflection;
using ResonanceLang.Syntax;
using Virtual3D.Core;
using VirtualEngine.Resonance;

namespace Virtual3D.UI
{
    /// <summary>
    /// Resonance IntelliSense for <see cref="ICodeView"/>: RL members, host bridge catalogs,
    /// and chained access (<c>myNode.myOtherNode.Field</c>).
    /// </summary>
    public sealed class RlCodeSemanticAnalyzer : ICodeCompletionProvider
    {
        static readonly Regex LocalDecl = new(
            @"\b(?<type>[A-Za-z_][A-Za-z0-9_]*)\s+(?:mut\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled);

        CancellationTokenSource? _cts;
        volatile string? _lastSource;
        volatile string? _enclosingClassHint;

        public void UpdateSourceAsync(List<string> lines, string? filePath)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var source = string.Join("\n", lines);
            _lastSource = source;

            Task.Run(() =>
            {
                try
                {
                    if (token.IsCancellationRequested) return;
                    EnsureProjectScripts();
                    SoftLoadBuffer(source, filePath, token);
                    _enclosingClassHint = FindEnclosingClass(source, lines.Count > 0 ? lines.Count - 1 : 0, 0);
                }
                catch
                {
                    // Keep prior session state
                }
            }, token);
        }

        public List<CodeCompletionItem> GetCompletions(
            int caretLine, int caretCol, List<string> lines, string? filePath)
        {
            try
            {
                EnsureProjectScripts();
                string source = string.Join("\n", lines);
                SoftLoadBuffer(source, filePath, CancellationToken.None);

                var reflect = ResonanceSession.Current.Runtime.Reflect;
                string partial = CodeSemanticAnalyzer.GetPartialWord(lines, caretLine, caretCol);
                bool afterDot = CodeSemanticAnalyzer.IsMemberAccess(lines, caretLine, caretCol, partial);
                string? enclosing = FindEnclosingClass(source, caretLine, caretCol)
                                    ?? _enclosingClassHint;

                IReadOnlyList<RlSymbolInfo> symbols;
                if (afterDot)
                {
                    var chain = GetMemberChain(lines, caretLine, caretCol, partial);
                    var locals = CollectLocals(lines, caretLine, enclosing);
                    reflect.TryResolveMemberChain(enclosing, chain, locals, out var typeName, out var hostClr);
                    symbols = reflect.GetCompletions(
                        enclosingClass: enclosing,
                        prefix: partial,
                        afterDot: true,
                        receiverTypeHint: typeName ?? enclosing,
                        hostClrType: hostClr);
                }
                else
                {
                    symbols = reflect.GetCompletions(
                        enclosingClass: enclosing,
                        prefix: partial,
                        afterDot: false,
                        hostClrType: null);

                    // Locals / params in current method
                    foreach (var (name, type) in CollectLocals(lines, caretLine, enclosing))
                    {
                        if (!string.IsNullOrEmpty(partial) &&
                            !name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (symbols.Any(s => string.Equals(s.Name, name, StringComparison.Ordinal)))
                            continue;
                        symbols = symbols.Concat(new[]
                        {
                            new RlSymbolInfo(name, RlSymbolKind.Local, RlSymbolSource.Script, typeName: type)
                        }).ToList();
                    }
                }

                return symbols
                    .GroupBy(s => s.Name, StringComparer.Ordinal)
                    .Select(g => ToItem(g.First()))
                    .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return KeywordFallback(
                    CodeSemanticAnalyzer.GetPartialWord(lines, caretLine, caretCol));
            }
        }

        static void EnsureProjectScripts()
        {
            try
            {
                var session = ResonanceSession.Current;
                string project = ProjectInfo.CurrentProjectPath ?? "";
                if (!string.IsNullOrEmpty(project))
                    session.BindProject(project);
                session.EnsureAllProjectScriptsLoaded();
            }
            catch
            {
                // IntelliSense remains best-effort
            }
        }

        static void SoftLoadBuffer(string source, string? filePath, CancellationToken token)
        {
            if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(source))
                return;
            try
            {
                // Load buffer as a virtual path so types in the open file feed the catalog.
                string path = string.IsNullOrWhiteSpace(filePath)
                    ? "__buffer__.rl"
                    : filePath;
                var rt = ResonanceSession.Current.Runtime;
                rt.LoadSource(source, path);
            }
            catch
            {
                // Parse errors are fine — previous types remain
            }
        }

        /// <summary>
        /// Identifiers between dots before the caret, excluding the partial word.
        /// <c>myNode.myOtherNode.Thi|</c> → ["myNode","myOtherNode"].
        /// </summary>
        public static List<string> GetMemberChain(
            List<string> lines, int line, int col, string partial)
        {
            var chain = new List<string>();
            if (line < 0 || line >= lines.Count) return chain;

            string text = lines[line];
            int i = Math.Clamp(col - partial.Length, 0, text.Length) - 1;

            // Walk left across .ident segments
            while (i >= 0)
            {
                if (text[i] != '.') break;
                i--;
                int end = i + 1;
                while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i--;
                int start = i + 1;
                if (start < end)
                    chain.Insert(0, text.Substring(start, end - start));
                else
                    break;
            }

            return chain;
        }

        public static string? FindEnclosingClass(string source, int caretLine, int caretCol)
        {
            var parse = Resonance.Parse(source, null);
            if (parse.Module == null) return GuessClassFromText(source);

            int abs = 0;
            var lines = source.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < caretLine && i < lines.Length; i++)
                abs += lines[i].Length + 1;
            abs += Math.Clamp(caretCol, 0, caretLine < lines.Length ? lines[caretLine].Length : 0);

            string? best = null;
            int bestSpan = int.MaxValue;
            foreach (var decl in parse.Module.Declarations.OfType<ClassDecl>())
            {
                if (decl.Span.IsNone) continue;
                // Prefer class whose span covers caret; else last class starting before caret.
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
            var m = Regex.Match(source, @"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)");
            return m.Success ? m.Groups[1].Value : null;
        }

        static Dictionary<string, string> CollectLocals(
            List<string> lines, int caretLine, string? enclosingClass)
        {
            var locals = new Dictionary<string, string>(StringComparer.Ordinal);
            int start = Math.Max(0, caretLine - 80);
            for (int i = start; i <= caretLine && i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                foreach (Match m in LocalDecl.Matches(line))
                {
                    string type = m.Groups["type"].Value;
                    string name = m.Groups["name"].Value;
                    if (IsReserved(type) || IsReserved(name)) continue;
                    if (string.Equals(type, "func", StringComparison.Ordinal) ||
                        string.Equals(type, "class", StringComparison.Ordinal) ||
                        string.Equals(type, "override", StringComparison.Ordinal) ||
                        string.Equals(type, "virtual", StringComparison.Ordinal))
                        continue;
                    // Skip `class Foo` / `func OnUpdate`
                    if (line.Contains("class " + name, StringComparison.Ordinal) ||
                        line.Contains("func " + name, StringComparison.Ordinal))
                        continue;
                    locals[name] = type;
                }
            }

            // Class fields also usable unqualified
            if (!string.IsNullOrEmpty(enclosingClass))
            {
                try
                {
                    foreach (var m in ResonanceSession.Current.Runtime.Reflect.GetMembers(enclosingClass))
                    {
                        if (m.Kind is RlSymbolKind.Field or RlSymbolKind.Property or
                            RlSymbolKind.HostProperty)
                        {
                            if (!string.IsNullOrEmpty(m.TypeName))
                                locals[m.Name] = m.TypeName!;
                        }
                    }
                }
                catch { /* ignore */ }
            }

            return locals;
        }

        static bool IsReserved(string w) =>
            w is "if" or "else" or "elif" or "end" or "for" or "foreach" or "while" or "return"
                or "mut" or "new" or "true" or "false" or "null" or "self" or "this" or "base"
                or "import" or "module" or "as" or "in" or "and" or "or" or "not" or "print";

        static CodeCompletionItem ToItem(RlSymbolInfo s)
        {
            var kind = s.Kind switch
            {
                RlSymbolKind.Method or RlSymbolKind.HostMethod or RlSymbolKind.Function
                    => CodeCompletionKind.Method,
                RlSymbolKind.Property or RlSymbolKind.HostProperty
                    => CodeCompletionKind.Property,
                RlSymbolKind.Field => CodeCompletionKind.Field,
                RlSymbolKind.Type => CodeCompletionKind.Class,
                RlSymbolKind.Enum => CodeCompletionKind.Enum,
                RlSymbolKind.EnumMember => CodeCompletionKind.EnumMember,
                RlSymbolKind.Module => CodeCompletionKind.Namespace,
                RlSymbolKind.Keyword => CodeCompletionKind.Keyword,
                RlSymbolKind.Local or RlSymbolKind.Parameter => CodeCompletionKind.Variable,
                _ => CodeCompletionKind.Variable
            };

            string detail = s.Detail ?? "";
            if (string.IsNullOrEmpty(detail) && !string.IsNullOrEmpty(s.TypeName))
                detail = ": " + s.TypeName;
            if (s.Source == RlSymbolSource.Host && !detail.Contains("host", StringComparison.OrdinalIgnoreCase))
                detail = string.IsNullOrEmpty(detail) ? "host" : detail + " · host";

            return new CodeCompletionItem
            {
                Name = s.Name,
                InsertText = s.InsertText,
                Detail = detail,
                Kind = kind
            };
        }

        static List<CodeCompletionItem> KeywordFallback(string partial)
        {
            return ResonanceSession.Current.Runtime.Reflect.GetKeywords(partial)
                .Select(ToItem)
                .ToList();
        }
    }

    /// <summary>Lightweight Resonance syntax highlighter (keyword / string / comment).</summary>
    public static class ResonanceHighlighter
    {
        static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
        {
            "module", "import", "as", "class", "enum", "func", "end", "mut", "virtual", "override",
            "if", "else", "elif", "foreach", "match", "when", "return", "throw", "try", "catch", "finally",
            "await", "get", "set", "property", "new", "self", "this", "base", "and", "or", "not",
            "is", "in", "of", "operator", "ui", "true", "false", "null", "print", "List", "Array",
            "float", "int", "bool", "string"
        };

        static string FormatColor(OpenTK.Mathematics.Vector4 color)
            => $"[Color=({color.X:0.000},{color.Y:0.000},{color.Z:0.000})]";

        public static List<string> Highlight(List<string> lines, CodeTheme theme)
        {
            var formatted = new List<string>();
            string kwTag = FormatColor(theme.KeywordColor);
            string numTag = FormatColor(theme.NumberColor);
            string classTag = FormatColor(theme.ClassColor);
            string varTag = FormatColor(theme.VariableColor);
            string strTag = FormatColor(theme.StringColor);
            string cmtTag = FormatColor(theme.CommentColor);
            string normal = "[Normal]";

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) { formatted.Add(""); continue; }

                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    formatted.Add(cmtTag + line + normal);
                    continue;
                }

                var sb = new System.Text.StringBuilder();
                int i = 0;
                while (i < line.Length)
                {
                    char c = line[i];

                    if (c == '#')
                    {
                        sb.Append(cmtTag).Append(line.Substring(i)).Append(normal);
                        break;
                    }

                    if (c == '"' || c == '\'')
                    {
                        char q = c;
                        sb.Append(strTag).Append(c); i++;
                        while (i < line.Length)
                        {
                            sb.Append(line[i]);
                            if (line[i] == q && (i == 0 || line[i - 1] != '\\')) { i++; break; }
                            i++;
                        }
                        sb.Append(normal);
                        continue;
                    }

                    if (char.IsDigit(c) || (c == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                    {
                        sb.Append(numTag);
                        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.'))
                        { sb.Append(line[i]); i++; }
                        sb.Append(normal);
                        continue;
                    }

                    if (char.IsLetter(c) || c == '_')
                    {
                        var id = new System.Text.StringBuilder();
                        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                        { id.Append(line[i]); i++; }
                        string word = id.ToString();
                        if (Keywords.Contains(word))
                            sb.Append(kwTag).Append(word).Append(normal);
                        else if (char.IsUpper(word[0]))
                            sb.Append(classTag).Append(word).Append(normal);
                        else
                            sb.Append(varTag).Append(word).Append(normal);
                        continue;
                    }

                    sb.Append(c); i++;
                }
                formatted.Add(sb.ToString());
            }
            return formatted;
        }
    }
}
