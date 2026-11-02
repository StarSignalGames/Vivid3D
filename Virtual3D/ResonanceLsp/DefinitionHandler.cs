using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ResonanceLang;
using ResonanceLang.Ast;
using ResonanceLang.Reflection;
using ResonanceLang.Syntax;

namespace ResonanceLsp;

public sealed class DefinitionHandler : DefinitionHandlerBase
{
    readonly WorkspaceService _workspace;

    public DefinitionHandler(WorkspaceService workspace) => _workspace = workspace;

    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentHandler.DocumentSelector };

    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request,
        CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        if (!_workspace.TryGetDocument(path, out var source))
            return Task.FromResult<LocationOrLocationLinks?>(null);

        var word = LspHelpers.WordAt(source, request.Position.Line, request.Position.Character);
        if (string.IsNullOrEmpty(word))
            return Task.FromResult<LocationOrLocationLinks?>(null);

        try
        {
            var parse = Resonance.Parse(source, path);
            var rt = _workspace.GetRuntime();
            var outline = rt.Reflect.OutlineSymbols(parse.Module);

            // Prefer declaration in this buffer
            var hit = outline.FirstOrDefault(s =>
                string.Equals(s.Name, word, StringComparison.Ordinal) && !s.Span.IsNone);

            if (hit != null && !hit.Span.IsNone)
            {
                var loc = new Location
                {
                    Uri = request.TextDocument.Uri,
                    Range = LspHelpers.ToRange(hit.Span)
                };
                return Task.FromResult<LocationOrLocationLinks?>(
                    new LocationOrLocationLinks(new LocationOrLocationLink(loc)));
            }

            // Class/enum from loaded packs — only if we know a file path for the buffer that declared it
            // Fall back: search open documents for `class Word` / `enum Word` / `func Word`
            foreach (var root in _workspace.WorkspaceFolders)
            {
                foreach (var pattern in new[] { "*.rl", "*.mod", "*.editormod" })
                {
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories); }
                    catch { continue; }

                    foreach (var file in files.Take(200))
                    {
                        if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                            file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string text;
                        try { text = File.ReadAllText(file); }
                        catch { continue; }

                        var p = Resonance.Parse(text, file);
                        if (p.Module == null) continue;
                        foreach (var decl in p.Module.Declarations)
                        {
                            SourceSpan? declSpan = decl switch
                            {
                                ClassDecl c when c.Name == word => c.Span,
                                EnumDecl e when e.Name == word => e.Span,
                                FuncDecl f when f.Name == word => f.Span,
                                _ => null
                            };
                            if (declSpan is { } ds && !ds.IsNone)
                            {
                                var loc = new Location
                                {
                                    Uri = DocumentUri.FromFileSystemPath(file),
                                    Range = LspHelpers.ToRange(ds)
                                };
                                return Task.FromResult<LocationOrLocationLinks?>(
                                    new LocationOrLocationLinks(new LocationOrLocationLink(loc)));
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // ignore
        }

        return Task.FromResult<LocationOrLocationLinks?>(null);
    }
}
