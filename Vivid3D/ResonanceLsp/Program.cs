using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Server;
using ResonanceLsp;

// Avoid polluting the LSP JSON-RPC stream on stdout
Console.SetOut(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });

var server = await LanguageServer.From(options =>
    options
        .WithInput(Console.OpenStandardInput())
        .WithOutput(Console.OpenStandardOutput())
        .ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddProvider(new StderrLoggerProvider());
            logging.SetMinimumLevel(LogLevel.Information);
        })
        .WithServices(services =>
        {
            services.AddSingleton<WorkspaceService>();
        })
        .WithHandler<TextDocumentHandler>()
        .WithHandler<CompletionHandler>()
        .WithHandler<HoverHandler>()
        .WithHandler<DocumentSymbolHandler>()
        .WithHandler<DefinitionHandler>()
        .OnInitialize((languageServer, request, token) =>
        {
            var ws = languageServer.Services.GetRequiredService<WorkspaceService>();
            var folders = new List<string>();
            if (request.WorkspaceFolders != null)
            {
                foreach (var f in request.WorkspaceFolders)
                {
                    try
                    {
                        folders.Add(WorkspaceService.UriToPath(f.Uri.ToString()));
                    }
                    catch { /* skip bad uri */ }
                }
            }
            else if (request.RootUri != null)
            {
                try { folders.Add(WorkspaceService.UriToPath(request.RootUri.ToString()!)); }
                catch { /* skip */ }
            }
            else if (!string.IsNullOrEmpty(request.RootPath))
            {
                folders.Add(request.RootPath!);
            }

            // Extra mods from init options: { "extraMods": ["C:/.../mods"] }
            List<string>? extras = null;
            if (request.InitializationOptions is Newtonsoft.Json.Linq.JObject jo &&
                jo["extraMods"] is Newtonsoft.Json.Linq.JArray arr)
            {
                extras = arr.Select(x => x.ToString()).Where(Directory.Exists).ToList();
            }

            ws.Configure(folders, extras);
            return Task.CompletedTask;
        })
);

await server.WaitForExit;

file sealed class StderrLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new StderrLogger(categoryName);
    public void Dispose() { }

    sealed class StderrLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            Console.Error.WriteLine($"[{logLevel}] {category}: {formatter(state, exception)}");
            if (exception != null)
                Console.Error.WriteLine(exception);
        }
    }
}
