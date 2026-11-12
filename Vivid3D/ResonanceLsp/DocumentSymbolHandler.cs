using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ResonanceLang;
using ResonanceLang.Reflection;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ResonanceLsp;

public sealed class DocumentSymbolHandler : DocumentSymbolHandlerBase
{
    readonly WorkspaceService _workspace;

    public DocumentSymbolHandler(WorkspaceService workspace) => _workspace = workspace;

    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentHandler.DocumentSelector };

    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request,
        CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        if (!_workspace.TryGetDocument(path, out var source))
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(null);

        try
        {
            var rt = _workspace.GetRuntime();
            var parse = Resonance.Parse(source, path);
            var symbols = rt.Reflect.OutlineSymbols(parse.Module);

            var byType = new Dictionary<string, List<DocumentSymbol>>(StringComparer.Ordinal);
            var typeRoots = new Dictionary<string, DocumentSymbol>(StringComparer.Ordinal);
            var free = new List<DocumentSymbol>();

            foreach (var s in symbols)
            {
                var range = !s.Span.IsNone
                    ? LspHelpers.ToRange(s.Span)
                    : new Range((0, 0), (0, 0));

                var ds = new DocumentSymbol
                {
                    Name = s.Name,
                    Detail = s.Detail ?? s.TypeName,
                    Kind = LspHelpers.ToSymbolKind(s.Kind),
                    Range = range,
                    SelectionRange = range
                };

                if (s.Kind is RlSymbolKind.Type or RlSymbolKind.Enum)
                {
                    typeRoots[s.Name] = ds;
                    byType[s.Name] = new List<DocumentSymbol>();
                }
                else if (!string.IsNullOrEmpty(s.DeclaringType))
                {
                    if (!byType.TryGetValue(s.DeclaringType!, out var kids))
                    {
                        kids = new List<DocumentSymbol>();
                        byType[s.DeclaringType!] = kids;
                    }
                    kids.Add(ds);
                }
                else
                {
                    free.Add(ds);
                }
            }

            var roots = new List<DocumentSymbol>();
            foreach (var (name, root) in typeRoots)
            {
                var kids = byType.TryGetValue(name, out var list) ? list : new List<DocumentSymbol>();
                roots.Add(new DocumentSymbol
                {
                    Name = root.Name,
                    Detail = root.Detail,
                    Kind = root.Kind,
                    Range = root.Range,
                    SelectionRange = root.SelectionRange,
                    Children = kids
                });
            }
            roots.AddRange(free);

            var container = new SymbolInformationOrDocumentSymbolContainer(
                roots.Select(r => new SymbolInformationOrDocumentSymbol(r)));
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(container);
        }
        catch
        {
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(null);
        }
    }
}
