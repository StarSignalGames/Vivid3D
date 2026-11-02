using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ResonanceLang.Reflection;

namespace ResonanceLsp;

public sealed class HoverHandler : HoverHandlerBase
{
    readonly WorkspaceService _workspace;

    public HoverHandler(WorkspaceService workspace) => _workspace = workspace;

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentHandler.DocumentSelector };

    public override Task<Hover?> Handle(HoverParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        if (!_workspace.TryGetDocument(path, out var source))
            return Task.FromResult<Hover?>(null);

        var word = LspHelpers.WordAt(source, request.Position.Line, request.Position.Character);
        if (string.IsNullOrEmpty(word))
            return Task.FromResult<Hover?>(null);

        try
        {
            _workspace.SoftLoadBuffer(path, source);
            var rt = _workspace.GetRuntime();
            var reflect = rt.Reflect;
            var enclosing = LspHelpers.FindEnclosingClass(source, request.Position.Line, request.Position.Character);

            string? markdown = null;
            if (reflect.TryGetClass(word, out var cls))
            {
                var baseName = cls.BaseType?.Name ?? cls.ClrBaseName;
                markdown = baseName != null
                    ? $"```resonance\nclass {cls.Name} < {baseName}\n```"
                    : $"```resonance\nclass {cls.Name}\n```";
            }
            else if (reflect.TryGetEnum(word, out var en))
            {
                markdown = $"```resonance\nenum {en.Name}\n```";
            }
            else if (!string.IsNullOrEmpty(enclosing))
            {
                var member = reflect.GetMembers(enclosing!).FirstOrDefault(m =>
                    string.Equals(m.Name, word, StringComparison.Ordinal));
                if (member != null)
                    markdown = FormatSymbol(member);
            }

            if (markdown == null)
            {
                var outline = reflect.OutlineSymbols(ResonanceLang.Resonance.Parse(source, path).Module);
                var hit = outline.FirstOrDefault(s =>
                    string.Equals(s.Name, word, StringComparison.Ordinal));
                if (hit != null)
                    markdown = FormatSymbol(hit);
            }

            if (markdown == null)
                return Task.FromResult<Hover?>(null);

            return Task.FromResult<Hover?>(new Hover
            {
                Contents = new MarkedStringsOrMarkupContent(new MarkupContent
                {
                    Kind = MarkupKind.Markdown,
                    Value = markdown
                })
            });
        }
        catch
        {
            return Task.FromResult<Hover?>(null);
        }
    }

    static string FormatSymbol(RlSymbolInfo s)
    {
        var type = s.TypeName != null ? $": {s.TypeName}" : "";
        var detail = s.Detail != null ? s.Detail : "";
        var decl = s.DeclaringType != null ? $" in `{s.DeclaringType}`" : "";
        return $"**{s.Kind}** `{s.Name}`{type}{detail}{decl}";
    }
}
