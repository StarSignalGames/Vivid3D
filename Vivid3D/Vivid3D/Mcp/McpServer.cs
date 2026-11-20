using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vivid3D.Core;

namespace VirtualEditor.Mcp
{
    public sealed class McpToolResult
    {
        public List<JsonObject> Content { get; } = new();
        public bool IsError { get; init; }

        public static McpToolResult Text(string text, bool isError = false)
        {
            var r = new McpToolResult { IsError = isError };
            r.Content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            return r;
        }

        public static McpToolResult Error(string text) => Text(text, true);

        public static McpToolResult Json(JsonNode node) =>
            Text(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        public static McpToolResult Image(byte[] png, string? caption = null)
        {
            var r = new McpToolResult();
            if (caption != null)
                r.Content.Add(new JsonObject { ["type"] = "text", ["text"] = caption });
            r.Content.Add(new JsonObject
            {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(png),
                ["mimeType"] = "image/png"
            });
            return r;
        }

        public JsonObject ToJson()
        {
            var arr = new JsonArray();
            foreach (JsonObject c in Content)
                arr.Add(c.DeepClone());
            return new JsonObject { ["content"] = arr, ["isError"] = IsError };
        }
    }

    public sealed class McpTool
    {
        public required string Name { get; init; }
        public required string Description { get; init; }

        /// <summary>JSON Schema for the arguments object.</summary>
        public JsonObject InputSchema { get; init; } = new() { ["type"] = "object", ["properties"] = new JsonObject() };

        /// <summary>When true (default) the handler runs on the editor main thread at the start of a frame.</summary>
        public bool MainThread { get; init; } = true;

        public required Func<JsonObject, McpToolResult> Handler { get; init; }
    }

    /// <summary>
    /// Minimal MCP server (Streamable HTTP, JSON responses only) hosted inside the editor.
    /// Loopback only, bearer-token protected. Tool handlers marshal onto the main thread via <see cref="FrameDefer"/>.
    /// </summary>
    public sealed class McpServer : IDisposable
    {
        private const string ProtocolFallback = "2025-03-26";
        private const int MainThreadTimeoutMs = 30_000;

        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Dictionary<string, McpTool> _tools = new(StringComparer.Ordinal);
        private readonly byte[] _tokenBytes;
        private bool _disposed;

        public static McpServer? Current { get; private set; }

        public int Port { get; }
        public string Token { get; }
        public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

        private McpServer(int port, string token)
        {
            Port = port;
            Token = token;
            _tokenBytes = Encoding.UTF8.GetBytes(token);
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        }

        public static string DataDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vivid3D");

        /// <summary>Starts the bridge. Returns null (and logs) if the port could not be bound.</summary>
        public static McpServer? Start(McpOptions options)
        {
            // Persistent token: reuse the one from the last run so a saved Claude config keeps working across editor restarts.
            string token = options.Token ?? ReadPersistedToken()
                           ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var server = new McpServer(options.Port, token);
            McpTools.RegisterAll(server);

            try
            {
                server._listener.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mcp] Could not listen on {server.Endpoint}: {ex.Message}");
                return null;
            }

            McpLogBuffer.Install();
            McpInput.Install();
            McpActivityOverlay.Install();
            server.WriteDiscoveryFiles();
            _ = Task.Run(server.AcceptLoopAsync);
            Current = server;
            Console.WriteLine($"[Mcp] Listening on {server.Endpoint} (token file: {Path.Combine(DataDirectory, "mcp.token")})");
            return server;
        }

        private static string? ReadPersistedToken()
        {
            try
            {
                string path = Path.Combine(DataDirectory, "mcp.token");
                if (!File.Exists(path)) return null;
                string t = File.ReadAllText(path).Trim();
                return t.Length >= 16 && t.All(Uri.IsHexDigit) ? t : null;
            }
            catch
            {
                return null;
            }
        }

        public DateTime StartedUtc { get; } = DateTime.UtcNow;

        public void Register(McpTool tool) => _tools[tool.Name] = tool;

        public McpTool? GetTool(string name) => _tools.TryGetValue(name, out McpTool? t) ? t : null;

        private void WriteDiscoveryFiles()
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.WriteAllText(Path.Combine(DataDirectory, "mcp.token"), Token);
                File.WriteAllText(Path.Combine(DataDirectory, "mcp.endpoint"), Endpoint);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mcp] Could not write discovery files: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ HTTP

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    break; // listener stopped
                }

                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;
                var res = ctx.Response;

                if (!IsLoopbackHost(req.UserHostName) || !IsAllowedOrigin(req.Headers["Origin"]))
                {
                    Respond(res, 403, "forbidden");
                    return;
                }

                if (!string.Equals(req.Url?.AbsolutePath.TrimEnd('/'), "/mcp", StringComparison.Ordinal))
                {
                    Respond(res, 404, "not found");
                    return;
                }

                if (!IsAuthorized(req.Headers["Authorization"]))
                {
                    res.AddHeader("WWW-Authenticate", "Bearer");
                    Respond(res, 401, "unauthorized");
                    return;
                }

                if (req.HttpMethod == "DELETE")
                {
                    Respond(res, 200, "");
                    return;
                }

                if (req.HttpMethod != "POST")
                {
                    res.AddHeader("Allow", "POST");
                    Respond(res, 405, "method not allowed");
                    return;
                }

                string body;
                using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = await reader.ReadToEndAsync().ConfigureAwait(false);

                JsonNode? root;
                try { root = JsonNode.Parse(body); }
                catch
                {
                    RespondJson(res, 400, ErrorResponse(null, -32700, "Parse error"));
                    return;
                }

                if (root is JsonArray batch)
                {
                    var outArr = new JsonArray();
                    foreach (JsonNode? item in batch)
                    {
                        if (item is JsonObject o && await DispatchAsync(o).ConfigureAwait(false) is { } r)
                            outArr.Add(r);
                    }

                    if (outArr.Count == 0) Respond(res, 202, "");
                    else RespondJson(res, 200, outArr);
                    return;
                }

                if (root is JsonObject single)
                {
                    JsonObject? r = await DispatchAsync(single).ConfigureAwait(false);
                    if (r == null) Respond(res, 202, "");
                    else RespondJson(res, 200, r);
                    return;
                }

                RespondJson(res, 400, ErrorResponse(null, -32600, "Invalid Request"));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mcp] Request failed: {ex.Message}");
                try { ctx.Response.Abort(); } catch { /* ignore */ }
            }
        }

        private bool IsAuthorized(string? header)
        {
            const string prefix = "Bearer ";
            if (header == null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;

            byte[] given = Encoding.UTF8.GetBytes(header.Substring(prefix.Length).Trim());
            return given.Length == _tokenBytes.Length && CryptographicOperations.FixedTimeEquals(given, _tokenBytes);
        }

        private static bool IsLoopbackHost(string? hostHeader)
        {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string host = hostHeader.StartsWith('[')
                ? hostHeader.Substring(0, hostHeader.IndexOf(']') + 1)
                : hostHeader.Split(':')[0];
            return host is "127.0.0.1" or "localhost" or "[::1]";
        }

        private static bool IsAllowedOrigin(string? origin)
        {
            if (string.IsNullOrEmpty(origin)) return true; // non-browser clients send none
            return Uri.TryCreate(origin, UriKind.Absolute, out Uri? u) && u.IsLoopback;
        }

        private static void Respond(HttpListenerResponse res, int status, string text)
        {
            res.StatusCode = status;
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            res.ContentType = "text/plain; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            if (bytes.Length > 0) res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        private static void RespondJson(HttpListenerResponse res, int status, JsonNode node)
        {
            res.StatusCode = status;
            byte[] bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        // ------------------------------------------------------------------ JSON-RPC

        private static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
        };

        private static JsonObject ResultResponse(JsonNode? id, JsonNode result) => new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = result
        };

        private async Task<JsonObject?> DispatchAsync(JsonObject msg)
        {
            JsonNode? id = msg["id"];
            string? method = msg["method"]?.GetValue<string>();
            if (method == null)
                return null; // a response from the client; nothing to do

            if (id == null)
                return null; // notification (e.g. notifications/initialized)

            switch (method)
            {
                case "initialize":
                    return ResultResponse(id, BuildInitializeResult(msg["params"] as JsonObject));
                case "ping":
                    return ResultResponse(id, new JsonObject());
                case "tools/list":
                    return ResultResponse(id, BuildToolList());
                case "tools/call":
                    return await CallToolAsync(id, msg["params"] as JsonObject).ConfigureAwait(false);
                default:
                    return ErrorResponse(id, -32601, $"Method not found: {method}");
            }
        }

        private static JsonObject BuildInitializeResult(JsonObject? p)
        {
            string version = p?["protocolVersion"]?.GetValue<string>() ?? ProtocolFallback;
            return new JsonObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = "vivid3d-editor", ["version"] = ProductInfo.VersionString },
                ["instructions"] = McpTools.BuildInstructions()
            };
        }

        private JsonObject BuildToolList()
        {
            var arr = new JsonArray();
            foreach (McpTool t in _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                arr.Add(new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["inputSchema"] = t.InputSchema.DeepClone()
                });
            }

            return new JsonObject { ["tools"] = arr };
        }

        private async Task<JsonObject> CallToolAsync(JsonNode id, JsonObject? p)
        {
            string? name = p?["name"]?.GetValue<string>();
            if (name == null || !_tools.TryGetValue(name, out McpTool? tool))
                return ErrorResponse(id, -32602, $"Unknown tool: {name}");

            JsonObject args = p?["arguments"] as JsonObject ?? new JsonObject();

            long activityId = McpActivity.Begin(tool.Name, args);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            McpToolResult result;
            try
            {
                result = tool.MainThread
                    ? await RunOnMainAsync(() => tool.Handler(args), MainThreadTimeoutMs).ConfigureAwait(false)
                    : await Task.Run(() => tool.Handler(args)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                result = McpToolResult.Error(
                    "Timed out waiting for the editor main thread (is the editor window minimized, blocked in a dialog, or busy loading?).");
            }
            catch (Exception ex)
            {
                Exception inner = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : ex;
                result = McpToolResult.Error($"{inner.GetType().Name}: {inner.Message}\n{inner.StackTrace}");
            }

            McpActivity.End(activityId, !result.IsError);
            result = McpStatus.Annotate(tool.Name, result, stopwatch.ElapsedMilliseconds);
            return ResultResponse(id, result.ToJson());
        }

        /// <summary>Runs <paramref name="work"/> on the main thread at the start of the next frame.</summary>
        public static async Task<T> RunOnMainAsync<T>(Func<T> work, int timeoutMs = MainThreadTimeoutMs)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            int abandoned = 0;

            FrameDefer.Once(FramePhase.BeforeUpdate, () =>
            {
                if (Volatile.Read(ref abandoned) != 0) return;
                try { tcs.SetResult(work()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });

            Task winner = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (winner != tcs.Task)
            {
                Volatile.Write(ref abandoned, 1);
                throw new TimeoutException();
            }

            return await tcs.Task.ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { /* ignore */ }
            McpLogBuffer.Uninstall();
            if (ReferenceEquals(Current, this)) Current = null;
        }
    }
}
