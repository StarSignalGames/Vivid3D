using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Vivid3D.Core;
using Vivid3D.Scripting;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>Code tools: exec_csharp, recompile_scripts, script_status.</summary>
    public static partial class McpTools
    {
        private const string SnippetHeader = """
            using OpenTK.Mathematics;
            using Vivid3D.Core;
            using Vivid3D.World;
            using Vivid3D.UI;
            using VirtualEditor;
            #pragma warning disable CS0162, CS0168, CS0219, CS8321, CS1998, CS8600, CS8602, CS8603, CS8604
            public static class __McpSnippet
            {
                public static object? Run(VirtualEditor.Mcp.McpGlobals g)
                {
                    var Graph = g.Graph; var Selected = g.Selected; var Selection = g.Selection;
                    System.Func<string, GraphNode?> Find = g.Find; System.Action<object?> Log = g.Log;
            #line 1 "snippet"

            """;

        private const string SnippetFooter = """

            #line hidden
                    return null;
                }
            }
            """;

        private static void RegisterCode(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "exec_csharp",
                Description =
                    "Compile and run a C# snippet inside the editor (full engine/editor API access; use it when no dedicated tool exists). " +
                    "The code is a method BODY: statements ending with 'return <value>;', or a single expression without a semicolon. " +
                    "Locals provided: Graph (GameGraph), Selected, Selection, Find(nameOrIdOrPath), Log(obj), g (McpGlobals; g.Scripts = ScriptManager). " +
                    "Usings available: System, System.Linq/Collections/IO/Text, OpenTK.Mathematics, Vivid3D.Core/World/UI, VirtualEditor. Use fully qualified names otherwise; do not add 'using' lines. " +
                    "Runs on the editor main thread by default (required for scene/UI/GPU access): keep it short, a long loop freezes the editor. " +
                    "Prefer HistoryManager.Push(...) / EditorNodeCommands for edits so they are undoable. The returned value is serialized to JSON (nodes become summaries). " +
                    "Compile errors come back with line numbers relative to your code. Project game scripts' own types are not referenceable from snippets.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "code": { "type": "string", "description": "C# method body." },
                    "background": { "type": "boolean", "description": "Run on a thread-pool thread instead of the main thread. Only for pure computation/IO: touching the scene, UI or GPU from there is unsafe." },
                    "timeoutSeconds": { "type": "integer", "description": "Main-thread wait limit (default 30, max 300)." }
                  },
                  "required": ["code"]
                }
                """),
                Handler = ExecCSharp
            });

            server.Register(new McpTool
            {
                Name = "recompile_scripts",
                Description = "Force a full recompile of the project's game scripts now (the editor also hot-reloads every ~2s after file changes). " +
                              "Returns success and compiler errors. Call after writing/editing project .cs files, then check 'console'.",
                Handler = _ =>
                {
                    ScriptManager.Instance.Recompile();
                    return ScriptStatusResult();
                }
            });

            server.Register(new McpTool
            {
                Name = "script_status",
                Description = "Result of the last project script compile (errors, compiled file count, scripts directory) without recompiling.",
                MainThread = false,
                Handler = _ => ScriptStatusResult()
            });
        }

        private static McpToolResult ScriptStatusResult()
        {
            ScriptManager sm = ScriptManager.Instance;
            string err = sm.LastCompilationError ?? "";
            string root = sm.ScriptsDirectory ?? "";
            var files = new JsonArray();
            foreach (string f in sm.LastCompiledFiles.Take(100))
            {
                string rel = root.Length > 0 ? Path.GetRelativePath(root, f) : f;
                files.Add(rel.Replace('\\', '/'));
            }

            return McpToolResult.Json(new JsonObject
            {
                ["success"] = err.Length == 0,
                ["error"] = err.Length == 0 ? null : err,
                ["scriptsDirectory"] = root,
                ["compiledFileCount"] = sm.LastCompiledFiles.Count,
                ["compiledFiles"] = files
            });
        }

        private static McpToolResult ExecCSharp(JsonObject a)
        {
            string? code = a["code"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(code)) return McpToolResult.Error("Missing 'code'.");
            bool background = a["background"]?.GetValue<bool>() ?? false;
            int timeoutMs = Math.Clamp(a["timeoutSeconds"]?.GetValue<int>() ?? 30, 1, 300) * 1000;

            string body = code.Trim();
            // Single expression without a terminator -> return it.
            if (!body.Contains(';') && !body.Contains('{') && !body.Contains('\n') && !body.StartsWith("return ", StringComparison.Ordinal))
                body = $"return ({body});";

            string source = SnippetHeader + body + SnippetFooter;

            // Compile off the main thread so the editor keeps rendering while Roslyn works.
            var diags = new List<ScriptManager.SnippetDiagnostic>();
            byte[]? image;
            var sw = Stopwatch.StartNew();
            try
            {
                image = ScriptManager.Instance.CompileSnippetImage(source, "McpSnippet", diags);
            }
            catch (Exception ex)
            {
                return McpToolResult.Error($"Compiler failure: {ex.Message}");
            }

            long compileMs = sw.ElapsedMilliseconds;
            JsonArray diagJson = DiagnosticsJson(diags);
            if (image == null)
            {
                return McpToolResult.Error("Compilation failed:\n" + new JsonObject { ["diagnostics"] = diagJson }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }

            var globals = new McpGlobals();
            JsonNode? value = null;
            string? runError = null;

            // Collectible context: the snippet assembly is unloaded afterwards instead of leaking for the process lifetime.
            var alc = new AssemblyLoadContext("mcp-snippet", isCollectible: true);
            try
            {
                Assembly asm = alc.LoadFromStream(new MemoryStream(image));
                MethodInfo run = asm.GetType("__McpSnippet")!.GetMethod("Run")!;

                Func<JsonNode?> execute = () =>
                {
                    try
                    {
                        object? ret = run.Invoke(null, new object[] { globals });
                        return Serialize(ret, 4);
                    }
                    catch (TargetInvocationException tie) when (tie.InnerException != null)
                    {
                        ExceptionDispatchInfoThrow(tie.InnerException);
                        throw;
                    }
                };

                sw.Restart();
                value = background ? execute() : McpServer.RunOnMainAsync(execute, timeoutMs).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                runError = "Timed out waiting for the editor main thread. The snippet may still run when the editor becomes responsive.";
            }
            catch (Exception ex)
            {
                runError = $"{ex.GetType().Name}: {ex.Message}\n{TrimStack(ex.StackTrace)}";
            }
            finally
            {
                try { alc.Unload(); } catch { /* best effort */ }
            }

            var logArr = new JsonArray();
            foreach (string line in globals.Lines) logArr.Add(line);

            var o = new JsonObject
            {
                ["ok"] = runError == null,
                ["result"] = value,
                ["log"] = logArr,
                ["warnings"] = diagJson,
                ["compileMs"] = compileMs,
                ["runMs"] = sw.ElapsedMilliseconds
            };
            if (runError != null) o["error"] = runError;
            return runError == null ? McpToolResult.Json(o) : McpToolResult.Text(o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), isError: true);
        }

        private static void ExceptionDispatchInfoThrow(Exception ex) =>
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();

        private static string TrimStack(string? stack)
        {
            if (string.IsNullOrEmpty(stack)) return "";
            var lines = stack.Split('\n').Select(l => l.TrimEnd('\r')).Take(8);
            return string.Join("\n", lines);
        }

        private static JsonArray DiagnosticsJson(List<ScriptManager.SnippetDiagnostic> diags)
        {
            var arr = new JsonArray();
            foreach (var d in diags)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = d.Id,
                    ["severity"] = d.Severity,
                    ["message"] = d.Message,
                    ["line"] = d.Line,
                    ["column"] = d.Column
                });
            }

            return arr;
        }

        /// <summary>Serializes an arbitrary return value to JSON: simple values, nodes, collections and (depth-limited) public simple properties.</summary>
        private static JsonNode? Serialize(object? v, int depth)
        {
            switch (v)
            {
                case null: return null;
                case JsonNode jn: return jn.DeepClone();
                case GraphNode gn: return NodeBrief(gn, 0, 0);
            }

            if (IsSimple(v.GetType())) return ToJson(v);

            if (v is IEnumerable en && v is not string)
            {
                var arr = new JsonArray();
                int n = 0;
                foreach (object? item in en)
                {
                    if (n++ >= 200) { arr.Add("...truncated"); break; }
                    arr.Add(depth > 0 ? Serialize(item, depth - 1) : JsonValue.Create(item?.ToString()));
                }

                return arr;
            }

            if (depth <= 0) return JsonValue.Create(v.ToString());

            var o = new JsonObject { ["$type"] = v.GetType().Name };
            int count = 0;
            bool anonymous = v.GetType().Name.StartsWith("<>", StringComparison.Ordinal);
            foreach (PropertyInfo p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                bool simple = IsSimple(p.PropertyType);
                // Anonymous result objects (return new { list, total }) carry arrays/lists/nested objects the caller wants to see.
                bool wanted = simple || (anonymous && p.PropertyType != typeof(string));
                if (!wanted) continue;
                if (count++ >= 60) break;
                try
                {
                    object? pv = p.GetValue(v);
                    o[p.Name] = simple ? ToJson(pv) : Serialize(pv, depth - 1);
                }
                catch { /* skip throwing getters */ }
            }

            return o;
        }
    }
}
