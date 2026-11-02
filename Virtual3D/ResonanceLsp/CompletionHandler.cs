using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace ResonanceLsp;

public sealed class CompletionHandler : CompletionHandlerBase
{
    readonly WorkspaceService _workspace;

    public CompletionHandler(WorkspaceService workspace) => _workspace = workspace;

    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentHandler.DocumentSelector,
            TriggerCharacters = new[] { ".", " " },
            ResolveProvider = false
        };

    public override Task<CompletionList> Handle(CompletionParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        if (!_workspace.TryGetDocument(path, out var source))
            return Task.FromResult(new CompletionList(Array.Empty<CompletionItem>()));

        var line = request.Position.Line;
        var col = request.Position.Character;
        var (partial, afterDot, chain) = LspHelpers.GetCompletionContext(source, line, col);
        var enclosing = LspHelpers.FindEnclosingClass(source, line, col);

        try
        {
            _workspace.SoftLoadBuffer(path, source);
            var rt = _workspace.GetRuntime();
            var reflect = rt.Reflect;
            string? receiver = enclosing;
            Type? hostClr = LspHelpers.HostClrForClass(rt, enclosing);

            if (afterDot && chain.Count > 0)
            {
                // Best-effort: first segment as local/type name
                receiver = chain[^1];
                if (reflect.TryGetClass(chain[0], out _))
                    receiver = chain[^1];
            }

            var symbols = reflect.GetCompletions(
                enclosingClass: enclosing,
                prefix: partial,
                afterDot: afterDot,
                receiverTypeHint: afterDot ? receiver : null,
                hostClrType: hostClr);

            var items = symbols.Select(s => new CompletionItem
            {
                Label = s.Name,
                Kind = LspHelpers.ToCompletionKind(s.Kind),
                Detail = s.Detail ?? s.TypeName,
                Documentation = s.DeclaringType != null
                    ? new StringOrMarkupContent($"*{s.Kind}* — `{s.DeclaringType}`")
                    : null,
                InsertText = s.Name
            }).ToList();

            return Task.FromResult(new CompletionList(items, isIncomplete: false));
        }
        catch
        {
            return Task.FromResult(new CompletionList(Array.Empty<CompletionItem>()));
        }
    }

    public override Task<CompletionItem> Handle(CompletionItem request, CancellationToken cancellationToken) =>
        Task.FromResult(request);
}
