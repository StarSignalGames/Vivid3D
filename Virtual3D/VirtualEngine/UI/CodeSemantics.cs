using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Virtual3D.UI
{
    // ── Completion item kinds ────────────────────────────────────────────────
    public enum CodeCompletionKind
    {
        Keyword, Namespace, Class, Struct, Interface, Enum, EnumMember,
        Method, Constructor, Property, Field, Variable, Event, Snippet
    }

    // ── A single completion row ──────────────────────────────────────────────
    public class CodeCompletionItem
    {
        public string Name       { get; init; } = "";
        public string InsertText { get; init; } = "";   // what gets pasted
        public string Detail     { get; init; } = "";   // shown faded on right
        public CodeCompletionKind Kind { get; init; }

        // Single-character label for the glyph cell (M / P / C / F / V / E …)
        public string KindGlyph => Kind switch
        {
            CodeCompletionKind.Method      or
            CodeCompletionKind.Constructor => "M",
            CodeCompletionKind.Property    => "P",
            CodeCompletionKind.Class       or
            CodeCompletionKind.Struct      or
            CodeCompletionKind.Interface   => "C",
            CodeCompletionKind.Field       => "F",
            CodeCompletionKind.Variable    => "v",
            CodeCompletionKind.Enum        or
            CodeCompletionKind.EnumMember  => "E",
            CodeCompletionKind.Namespace   => "N",
            CodeCompletionKind.Event       => "e",
            _                              => "·",
        };

        public OpenTK.Mathematics.Vector4 KindColor => Kind switch
        {
            CodeCompletionKind.Method or CodeCompletionKind.Constructor
                => new OpenTK.Mathematics.Vector4(0.55f, 0.80f, 1.00f, 1f),
            CodeCompletionKind.Property
                => new OpenTK.Mathematics.Vector4(0.60f, 1.00f, 0.75f, 1f),
            CodeCompletionKind.Class or CodeCompletionKind.Struct or CodeCompletionKind.Interface
                => new OpenTK.Mathematics.Vector4(0.90f, 0.75f, 0.30f, 1f),
            CodeCompletionKind.Field
                => new OpenTK.Mathematics.Vector4(0.90f, 0.60f, 0.90f, 1f),
            CodeCompletionKind.Enum or CodeCompletionKind.EnumMember
                => new OpenTK.Mathematics.Vector4(0.70f, 0.90f, 0.60f, 1f),
            CodeCompletionKind.Namespace
                => new OpenTK.Mathematics.Vector4(0.70f, 0.70f, 0.70f, 1f),
            _   => new OpenTK.Mathematics.Vector4(0.85f, 0.85f, 0.85f, 1f),
        };
    }

    // ── Background Roslyn analyzer ───────────────────────────────────────────
    public class CodeSemanticAnalyzer
    {
        // Thread-safe last good semantic model
        private volatile SemanticModel?   _lastGoodModel;
        private volatile SyntaxTree?      _lastGoodTree;
        private volatile CSharpCompilation? _lastGoodCompilation;
        private CancellationTokenSource?  _cts;

        // Cached metadata references — built once and reused
        private static List<MetadataReference>? _cachedRefs;
        private static readonly object _refLock = new object();

        // Project-wide syntax trees. The script compiler (ScriptManager) compiles ALL
        // .cs files under the project together, so a `global using` in a sibling file
        // (and types declared in other files) must be visible here too — otherwise
        // single-file compilation leaves engine types unresolved (e.g. `GraphNode?`
        // degrades to `Nullable<GraphNode>`). We mirror that by adding sibling trees.
        private static readonly object _projLock = new object();
        private static string[] _projFiles = Array.Empty<string>();
        private static DateTime _projFilesScanUtc = DateTime.MinValue;
        private static readonly Dictionary<string, (DateTime mtime, SyntaxTree tree)> _projTreeCache =
            new Dictionary<string, (DateTime, SyntaxTree)>(StringComparer.OrdinalIgnoreCase);

        // ── Public API ───────────────────────────────────────────────────────

        /// <summary>
        /// Kick off a background re-compile. If it succeeds, the new semantic
        /// model becomes available for completions. Errors are swallowed silently
        /// (previous good model stays in place).
        /// </summary>
        public void UpdateSourceAsync(List<string> lines, string? filePath = null)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var source = string.Join("\n", lines);
            Task.Run(() => DoCompile(source, filePath, token), token);
        }

        private (SemanticModel? model, SyntaxTree? tree) CompileCurrent(List<string> lines, string? filePath)
        {
            try
            {
                var source = string.Join("\n", lines);
                var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
                var syntaxTree = CSharpSyntaxTree.ParseText(
                    SourceText.From(source),
                    parseOpts,
                    filePath ?? "");

                var refs = GetMetadataReferences();
                var compOpts = new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable);

                var trees = new List<SyntaxTree> { syntaxTree };
                trees.AddRange(GetProjectTrees(filePath, parseOpts));
                trees.Add(BuildGlobalUsingsTree(trees, parseOpts));

                var compilation = CSharpCompilation.Create(
                    "__intellisense_current__",
                    trees,
                    refs,
                    compOpts);

                var semanticModel = compilation.GetSemanticModel(syntaxTree);
                return (semanticModel, syntaxTree);
            }
            catch
            {
                return (null, null);
            }
        }

        /// <summary>
        /// Compute completions synchronously from the last good semantic model.
        /// Returns an empty list if no model is available yet.
        /// </summary>
        public List<CodeCompletionItem> GetCompletions(
            int caretLine, int caretCol, List<string> lines, string? filePath = null)
        {
            var (model, tree) = CompileCurrent(lines, filePath);
            if (model == null || tree == null)
            {
                model = _lastGoodModel;
                tree  = _lastGoodTree;
            }
            if (model == null || tree == null) return GetKeywordCompletions("");

            string source = string.Join("\n", lines);
            int position  = GetCharPosition(lines, caretLine, caretCol);
            if (position < 0 || position > source.Length) return GetKeywordCompletions("");

            // Determine trigger context
            string partial   = GetPartialWord(lines, caretLine, caretCol);
            bool memberAccess = IsMemberAccess(lines, caretLine, caretCol, partial);

            try
            {
                if (memberAccess)
                    return GetMemberCompletions(model, tree, source, position - partial.Length - 1, partial);
                else
                    return GetScopeCompletions(model, tree, position, partial);
            }
            catch
            {
                return GetKeywordCompletions(partial);
            }
        }

        // ── Private: compilation ─────────────────────────────────────────────

        private void DoCompile(string source, string? filePath, CancellationToken token)
        {
            try
            {
                var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
                var syntaxTree = CSharpSyntaxTree.ParseText(
                    SourceText.From(source),
                    parseOpts,
                    filePath ?? "",
                    token);

                if (token.IsCancellationRequested) return;

                var refs = GetMetadataReferences();
                var compOpts = new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable);

                var trees = new List<SyntaxTree> { syntaxTree };
                trees.AddRange(GetProjectTrees(filePath, parseOpts, token));
                trees.Add(BuildGlobalUsingsTree(trees, parseOpts));

                var compilation = CSharpCompilation.Create(
                    "__intellisense__",
                    trees,
                    refs,
                    compOpts);

                if (token.IsCancellationRequested) return;

                var semanticModel = compilation.GetSemanticModel(syntaxTree);

                // Check for error-level diagnostics (warnings are fine)
                var errors = compilation.GetDiagnostics(token)
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .ToList();

                if (token.IsCancellationRequested) return;

                // Accept the model even if there are errors — partial completions
                // are still useful. Only reject on catastrophic failures.
                _lastGoodModel       = semanticModel;
                _lastGoodTree        = syntaxTree;
                _lastGoodCompilation = compilation;
            }
            catch (OperationCanceledException) { /* expected */ }
            catch { /* silently keep previous model */ }
        }

        // ── Private: reference collection ────────────────────────────────────

        private static List<MetadataReference> GetMetadataReferences()
        {
            lock (_refLock)
            {
                if (_cachedRefs != null) return _cachedRefs;

                var refs = new List<MetadataReference>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. All assemblies currently loaded in the process
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (asm.IsDynamic || string.IsNullOrEmpty(asm.Location)) continue;
                        if (seen.Add(asm.Location))
                            refs.Add(MetadataReference.CreateFromFile(asm.Location));
                    }
                    catch { }
                }

                // 2. .NET runtime reference assemblies (fills gaps for framework types)
                try
                {
                    string? runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
                    if (runtimeDir != null)
                    {
                        foreach (var dll in Directory.GetFiles(runtimeDir, "*.dll"))
                        {
                            try
                            {
                                if (seen.Add(dll))
                                    refs.Add(MetadataReference.CreateFromFile(dll));
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                _cachedRefs = refs;
                return refs;
            }
        }

        // Call this when the project changes so new assemblies are picked up
        public static void InvalidateReferenceCache()
        {
            _cachedRefs = null;
            lock (_projLock)
            {
                _projFiles = Array.Empty<string>();
                _projFilesScanUtc = DateTime.MinValue;
                _projTreeCache.Clear();
            }
        }

        // Core engine namespaces that gameplay scripts almost always need. Injected as
        // implicit (global) usings so engine types like GraphNode resolve even when the
        // file being edited has no explicit `using` (the project supplies them globally).
        private static readonly string[] CoreImplicitUsings =
        {
            "System",
            "System.Collections",
            "System.Collections.Generic",
            "System.IO",
            "System.Linq",
            "System.Text",
            "System.Threading",
            "System.Threading.Tasks",
            "OpenTK.Mathematics",
            "Virtual3D",
            "Virtual3D.World",
            "Virtual3D.Core",
            "Virtual3D.Scripting",
            "Virtual3D.Graphs",
        };

        /// <summary>
        /// Builds the implicit (global) using set for the throw-away compilation: the core
        /// engine namespaces plus every plain namespace `using` already used anywhere in the
        /// project. This mirrors how the script compiler sees all files together, so a type
        /// referenced without an explicit using (relying on project-wide usings) still binds.
        /// </summary>
        private static IEnumerable<string> CollectImplicitUsings(IEnumerable<SyntaxTree> trees)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var u in CoreImplicitUsings) set.Add(u);

            foreach (var tree in trees)
            {
                try
                {
                    if (tree.GetRoot() is CompilationUnitSyntax cu)
                    {
                        foreach (var u in cu.Usings)
                        {
                            if (u.Alias != null) continue;                 // skip `using X = ...;`
                            if (u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)) continue; // skip `using static`
                            var name = u.Name?.ToString();
                            if (!string.IsNullOrEmpty(name)) set.Add(name);
                        }
                    }
                }
                catch { /* ignore unparsable trees */ }
            }

            return set;
        }

        /// <summary>
        /// Produces a synthetic syntax tree of <c>global using</c> directives. Unlike the
        /// <c>CompilationOptions.Usings</c> option (which Roslyn only honours for script-mode
        /// parsing), C# 10 global usings declared in a real syntax tree apply across the whole
        /// compilation — so a file that omits an explicit <c>using</c> still binds engine types.
        /// </summary>
        private static SyntaxTree BuildGlobalUsingsTree(IEnumerable<SyntaxTree> trees, CSharpParseOptions parseOpts)
        {
            string src = string.Join("\n",
                CollectImplicitUsings(trees).Select(ns => "global using " + ns + ";"));
            return CSharpSyntaxTree.ParseText(SourceText.From(src), parseOpts, "__global_usings__.cs");
        }

        /// <summary>
        /// Returns parsed syntax trees for every other .cs file in the current project,
        /// mirroring how the script compiler builds one compilation from all files.
        /// The file currently being edited is excluded (its live content is supplied
        /// separately). Results are cached per-file by last-write-time and the directory
        /// scan is throttled to keep per-keystroke cost low.
        /// </summary>
        private static List<SyntaxTree> GetProjectTrees(
            string? currentFilePath, CSharpParseOptions parseOpts, CancellationToken token = default)
        {
            var trees = new List<SyntaxTree>();

            string root;
            try { root = Virtual3D.Core.ProjectInfo.CurrentProjectPath; }
            catch { return trees; }
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return trees;

            lock (_projLock)
            {
                if ((DateTime.UtcNow - _projFilesScanUtc).TotalSeconds > 2.0)
                {
                    try { _projFiles = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories); }
                    catch { _projFiles = Array.Empty<string>(); }
                    _projFilesScanUtc = DateTime.UtcNow;
                }

                string? curFull = null;
                try { if (!string.IsNullOrEmpty(currentFilePath)) curFull = Path.GetFullPath(currentFilePath); }
                catch { }

                foreach (var file in _projFiles)
                {
                    if (token.IsCancellationRequested) break;
                    try
                    {
                        // Skip the file under edit — its live, unsaved text is added by the caller.
                        if (curFull != null &&
                            string.Equals(Path.GetFullPath(file), curFull, StringComparison.OrdinalIgnoreCase))
                            continue;

                        DateTime mtime = File.GetLastWriteTimeUtc(file);
                        if (_projTreeCache.TryGetValue(file, out var cached) && cached.mtime == mtime)
                        {
                            trees.Add(cached.tree);
                            continue;
                        }

                        string text = File.ReadAllText(file);
                        var tree = CSharpSyntaxTree.ParseText(SourceText.From(text), parseOpts, file);
                        _projTreeCache[file] = (mtime, tree);
                        trees.Add(tree);
                    }
                    catch { /* skip unreadable/locked files */ }
                }
            }

            return trees;
        }

        // ── Private: member-access completions ───────────────────────────────

        private List<CodeCompletionItem> GetMemberCompletions(
            SemanticModel model, SyntaxTree tree,
            string source, int dotPosition, string partial)
        {
            if (dotPosition < 1) return new List<CodeCompletionItem>();

            var root = tree.GetRoot();
            
            // Try looking at dotPosition - 1 (the last character of the receiver expression)
            // since the tree may not contain the newly typed dot token yet.
            int lookupPos = Math.Min(dotPosition - 1, root.Span.End - 1);
            if (lookupPos < 0) lookupPos = 0;
            
            var token = root.FindToken(lookupPos);
            var node = token.Parent;

            ITypeSymbol? type = null;

            while (node != null)
            {
                if (node is ExpressionSyntax expr)
                {
                    if (expr.Span.End <= dotPosition + 1)
                    {
                        var info = model.GetTypeInfo(expr);
                        type = info.Type ?? info.ConvertedType;
                        if (type != null && type.Kind != SymbolKind.ErrorType)
                        {
                            break;
                        }
                    }
                }
                node = node.Parent;
            }

            if (type == null || type.Kind == SymbolKind.ErrorType)
            {
                // Fallback: search at dotPosition in case the tree is already updated
                node = root.FindToken(Math.Min(dotPosition, root.Span.End)).Parent;
                while (node != null)
                {
                    if (node is MemberAccessExpressionSyntax maes)
                    {
                        var info = model.GetTypeInfo(maes.Expression);
                        type = info.Type ?? info.ConvertedType;
                        break;
                    }
                    if (node is ExpressionSyntax expr && node.Parent is MemberAccessExpressionSyntax)
                    {
                        var info = model.GetTypeInfo(expr);
                        type = info.Type ?? info.ConvertedType;
                        break;
                    }
                    node = node.Parent;
                }
            }

            if (type == null || type.Kind == SymbolKind.ErrorType)
                return GetScopeCompletions(model, tree, dotPosition + 1, partial);

            return MembersOfType(type, partial, model, dotPosition + 1);
        }

        private static bool ShouldInclude(ISymbol sym)
        {
            if (CodeEditorGlobal.IntellisenseMode == IntellisenseMode.Verbose)
                return true;

            if (sym.IsImplicitlyDeclared)
                return false;

            if (sym is IMethodSymbol method)
            {
                if (method.MethodKind == MethodKind.PropertyGet ||
                    method.MethodKind == MethodKind.PropertySet ||
                    method.MethodKind == MethodKind.EventAdd ||
                    method.MethodKind == MethodKind.EventRemove)
                {
                    return false;
                }
                // Filter out constructors from member list dot access
                if (method.MethodKind == MethodKind.Constructor)
                {
                    return false;
                }
            }

            if (sym is IFieldSymbol field)
            {
                if (field.Name.Contains("k__BackingField") || field.Name.StartsWith("<"))
                {
                    return false;
                }
            }

            return true;
        }

        private List<CodeCompletionItem> MembersOfType(
            ITypeSymbol type, string partial,
            SemanticModel model, int position)
        {
            var results = new List<CodeCompletionItem>();
            var seen    = new HashSet<string>();

            var sym = type;
            while (sym != null)
            {
                foreach (var member in sym.GetMembers())
                {
                    if (member.DeclaredAccessibility == Accessibility.Private ||
                        member.DeclaredAccessibility == Accessibility.Protected)
                        continue;
                    if (!member.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
                    if (member.IsImplicitlyDeclared) continue;
                    if (!ShouldInclude(member)) continue;
                    if (!seen.Add(member.Name)) continue;

                    results.Add(SymbolToItem(member));
                }
                sym = sym.BaseType;
            }

            // Also add interface members
            foreach (var iface in type.AllInterfaces)
            {
                foreach (var member in iface.GetMembers())
                {
                    if (!member.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!ShouldInclude(member)) continue;
                    if (!seen.Add(member.Name)) continue;
                    results.Add(SymbolToItem(member));
                }
            }

            results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        // ── Private: scope completions ────────────────────────────────────────

        private List<CodeCompletionItem> GetScopeCompletions(
            SemanticModel model, SyntaxTree tree, int position, string partial)
        {
            var results = new List<CodeCompletionItem>();
            var seen    = new HashSet<string>();

            position = Math.Min(position, tree.GetRoot().Span.End);

            var symbols = model.LookupSymbols(position);
            foreach (var sym in symbols)
            {
                if (!sym.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ShouldInclude(sym)) continue;
                if (!seen.Add(sym.Name)) continue;
                results.Add(SymbolToItem(sym));
            }

            // Namespaces from compilation
            var nsSymbols = model.LookupNamespacesAndTypes(position);
            foreach (var sym in nsSymbols)
            {
                if (!sym.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ShouldInclude(sym)) continue;
                if (!seen.Add(sym.Name)) continue;
                results.Add(SymbolToItem(sym));
            }

            // C# keywords
            foreach (var kw in GetKeywordCompletions(partial))
            {
                if (seen.Add(kw.Name)) results.Add(kw);
            }

            results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        // ── Private: helpers ─────────────────────────────────────────────────

        private static CodeCompletionItem SymbolToItem(ISymbol sym)
        {
            var kind = sym switch
            {
                IMethodSymbol m when m.MethodKind == MethodKind.Constructor => CodeCompletionKind.Constructor,
                IMethodSymbol  => CodeCompletionKind.Method,
                IPropertySymbol => CodeCompletionKind.Property,
                IFieldSymbol f when f.ContainingType?.TypeKind == TypeKind.Enum => CodeCompletionKind.EnumMember,
                IFieldSymbol   => CodeCompletionKind.Field,
                ILocalSymbol   => CodeCompletionKind.Variable,
                IParameterSymbol => CodeCompletionKind.Variable,
                INamedTypeSymbol t when t.TypeKind == TypeKind.Class     => CodeCompletionKind.Class,
                INamedTypeSymbol t when t.TypeKind == TypeKind.Struct    => CodeCompletionKind.Struct,
                INamedTypeSymbol t when t.TypeKind == TypeKind.Interface => CodeCompletionKind.Interface,
                INamedTypeSymbol t when t.TypeKind == TypeKind.Enum      => CodeCompletionKind.Enum,
                INamespaceSymbol => CodeCompletionKind.Namespace,
                IEventSymbol     => CodeCompletionKind.Event,
                _                => CodeCompletionKind.Variable,
            };

            string detail = sym switch
            {
                IMethodSymbol m   => $"({string.Join(", ", m.Parameters.Select(p => $"{p.Type.Name} {p.Name}"))}) : {m.ReturnType.Name}",
                IPropertySymbol p => $": {p.Type.Name}",
                IFieldSymbol f    => $": {f.Type.Name}",
                ILocalSymbol l    => $": {l.Type.Name}",
                IParameterSymbol p => $": {p.Type.Name}",
                _                  => "",
            };

            return new CodeCompletionItem
            {
                Name       = sym.Name,
                InsertText = sym.Name,
                Detail     = detail,
                Kind       = kind
            };
        }

        private static readonly string[] CSharpKeywords =
        {
            "abstract","as","base","bool","break","byte","case","catch","char","checked",
            "class","const","continue","decimal","default","delegate","do","double","else",
            "enum","event","explicit","extern","false","finally","fixed","float","for",
            "foreach","goto","if","implicit","in","int","interface","internal","is","lock",
            "long","namespace","new","null","object","operator","out","override","params",
            "private","protected","public","readonly","ref","return","sbyte","sealed",
            "short","sizeof","stackalloc","static","string","struct","switch","this",
            "throw","true","try","typeof","uint","ulong","unchecked","unsafe","ushort",
            "using","virtual","void","volatile","while","var","async","await","partial",
            "yield","nameof","when","where","get","set","value","record","init","with"
        };

        private static List<CodeCompletionItem> GetKeywordCompletions(string partial)
        {
            return CSharpKeywords
                .Where(k => k.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Select(k => new CodeCompletionItem
                {
                    Name = k, InsertText = k, Detail = "keyword",
                    Kind = CodeCompletionKind.Keyword
                })
                .ToList();
        }

        /// <summary>Returns the partial word currently being typed (chars before caret on the same line).</summary>
        public static string GetPartialWord(List<string> lines, int line, int col)
        {
            if (line < 0 || line >= lines.Count) return "";
            string lineText = lines[line];
            col = Math.Clamp(col, 0, lineText.Length);
            int start = col;
            while (start > 0 && (char.IsLetterOrDigit(lineText[start - 1]) || lineText[start - 1] == '_'))
                start--;
            return lineText.Substring(start, col - start);
        }

        /// <summary>Returns true if the character immediately before the partial word is a dot.</summary>
        public static bool IsMemberAccess(List<string> lines, int line, int col, string partial)
        {
            if (line < 0 || line >= lines.Count) return false;
            string lineText = lines[line];
            int dotPos = col - partial.Length - 1;
            return dotPos >= 0 && lineText[dotPos] == '.';
        }

        private static int GetCharPosition(List<string> lines, int line, int col)
        {
            int pos = 0;
            for (int i = 0; i < line && i < lines.Count; i++)
                pos += lines[i].Length + 1; // +1 for '\n'
            return pos + Math.Clamp(col, 0, line < lines.Count ? lines[line].Length : 0);
        }
    }
}
