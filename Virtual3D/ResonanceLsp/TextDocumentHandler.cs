using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using ResonanceLang;
using Diagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace ResonanceLsp;

public sealed class TextDocumentHandler : TextDocumentSyncHandlerBase
{
    readonly WorkspaceService _workspace;
    readonly ILanguageServerFacade _server;
    readonly ILogger<TextDocumentHandler> _log;
    readonly Dictionary<string, CancellationTokenSource> _debounce = new(StringComparer.OrdinalIgnoreCase);

    public TextDocumentHandler(
        WorkspaceService workspace,
        ILanguageServerFacade server,
        ILogger<TextDocumentHandler> log)
    {
        _workspace = workspace;
        _server = server;
        _log = log;
    }

    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) =>
        new(uri, "resonance");

    protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(
        TextSynchronizationCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = DocumentSelector,
            Change = TextDocumentSyncKind.Full,
            Save = new SaveOptions { IncludeText = true }
        };

    public static TextDocumentSelector DocumentSelector { get; } =
        TextDocumentSelector.ForPattern("**/*.rl", "**/*.mod", "**/*.editormod");

    public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        _workspace.SetDocument(path, request.TextDocument.Text);
        PublishDiagnostics(path, request.TextDocument.Text);
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        var text = request.ContentChanges.LastOrDefault()?.Text ?? "";
        _workspace.SetDocument(path, text);

        if (_debounce.TryGetValue(path, out var prev))
        {
            prev.Cancel();
            prev.Dispose();
        }

        var cts = new CancellationTokenSource();
        _debounce[path] = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, token);
                if (!token.IsCancellationRequested)
                    PublishDiagnostics(path, text);
            }
            catch (TaskCanceledException) { }
        }, token);

        return Unit.Task;
    }

    public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        var text = request.Text ?? (_workspace.TryGetDocument(path, out var t) ? t : null);
        if (text != null)
        {
            _workspace.SetDocument(path, text);
            PublishDiagnostics(path, text);
        }
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken cancellationToken)
    {
        var path = WorkspaceService.UriToPath(request.TextDocument.Uri.ToString());
        _workspace.RemoveDocument(path);
        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = request.TextDocument.Uri,
            Diagnostics = new Container<Diagnostic>()
        });
        return Unit.Task;
    }

    void PublishDiagnostics(string path, string source)
    {
        try
        {
            _workspace.SoftLoadBuffer(path, source);
            var rt = _workspace.GetRuntime();
            var enclosing = LspHelpers.FindEnclosingClass(source, 0, 0);
            var hostClr = LspHelpers.HostClrForClass(rt, enclosing);
            var result = Resonance.Analyze(source, rt, path, enclosing, hostClr);

            var diags = result.Diagnostics.Select(d => new Diagnostic
            {
                Severity = LspHelpers.ToLspSeverity(d.Severity),
                Message = d.Message,
                Code = d.Code,
                Source = "resonance",
                Range = LspHelpers.ToRange(d.Span)
            }).ToArray();

            _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
            {
                Uri = DocumentUri.FromFileSystemPath(path),
                Diagnostics = diags
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Analyze failed for {Path}", path);
        }
    }
}
