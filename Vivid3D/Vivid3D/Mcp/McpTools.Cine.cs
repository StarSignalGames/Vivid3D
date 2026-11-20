using System.Text.Json.Nodes;
using Vivid3D.Core;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>cinematic_frames: scrub a .cine to fixed time steps in play mode and return a screenshot of each (for visual QA).</summary>
    public static partial class McpTools
    {
        private static McpServer? _cineServer;

        private static void RegisterCine(McpServer server)
        {
            _cineServer = server;
            server.Register(new McpTool
            {
                Name = "cinematic_frames",
                Description =
                    "Visual check of a cinematic: starts play mode if needed, loads the .cine, then for every time step (default 0.5 s, from 0 to the end) seeks the cinematic to that time " +
                    "(tracks applied: camera, node poses, text, screen colour, post-process) and captures the editor window. Returns one labelled image per step; study every one. " +
                    "Use right after creating or changing a cinematic. Frames are small by default (maxWidth 640); use start/end/step to zoom in on a section. " +
                    "Stop play afterwards (play stop) so scene edits are allowed again.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Project-relative .cine path." },
                    "step": { "type": "number", "description": "Seconds between frames (default 0.5, min 0.1)." },
                    "start": { "type": "number", "description": "First time in seconds (default 0)." },
                    "end": { "type": "number", "description": "Last time in seconds (default the cinematic's duration)." },
                    "maxWidth": { "type": "integer", "description": "Image width in px (default 640)." },
                    "target": { "type": "string", "description": "What to capture: 'Scene View' (default, just the 3D view) or 'window' (whole editor)." },
                    "maxFrames": { "type": "integer", "description": "Safety cap (default 60)." }
                  },
                  "required": ["path"]
                }
                """),
                Handler = CinematicFrames
            });
        }

        private static McpToolResult CinematicFrames(JsonObject a)
        {
            McpServer? server = _cineServer;
            if (server == null) return McpToolResult.Error("Server not ready.");
            string? path = a["path"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(path)) return McpToolResult.Error("Missing 'path'.");
            string norm = path.Replace('\\', '/').TrimStart('/');
            float step = Math.Max(0.1f, a["step"]?.GetValue<float>() ?? 0.5f);
            int maxWidth = a["maxWidth"]?.GetValue<int>() ?? 640;
            string target = a["target"]?.GetValue<string>() ?? "Scene View";
            int maxFrames = Math.Clamp(a["maxFrames"]?.GetValue<int>() ?? 60, 1, 200);

            McpToolResult CallMain(string tool, JsonObject args) =>
                McpServer.RunOnMainAsync(() => server.GetTool(tool)!.Handler(args), 60000).GetAwaiter().GetResult();

            if (McpServer.RunOnMainAsync(() => ProjectInfo.CurrentRunMode != RunMode.Playing).GetAwaiter().GetResult())
            {
                McpToolResult ps = CallMain("play", new JsonObject { ["action"] = "start" });
                if (ps.IsError) return ps;
                Thread.Sleep(2500);
            }

            // Entering play runs the scene's StartEvent, which may already be playing ANOTHER cinematic (text, camera, fades) on top of the one being checked.
            // Stop every running event and any active cinematic first so the frames show only the cinematic under test.
            int stopped = McpServer.RunOnMainAsync(() =>
            {
                int n = 0;
                foreach (EventRunnerSnapshot snap in EventRunner.ExportActiveSnapshots())
                    n += EventRunner.StopByPath(snap.EventPath);
                GameCine? running = GameManager.ActiveCinematic;
                if (running != null) { try { running.Stop(); } catch { } n++; }
                return n;
            }).GetAwaiter().GetResult();

            GameCine? cine = null;
            string? err = null;
            float duration = 0f;
            McpServer.RunOnMainAsync(() =>
            {
                try
                {
                    cine = EventPrecache.GetOrLoadCinematic(norm);
                    if (cine == null) { err = $"Could not load cinematic '{norm}' (missing file, BOM or invalid JSON: run asset_validate)."; return 0; }
                    var graph = CurrentScene.Graph;
                    cine.PlaybackContext = new CinePlaybackContext(GameManager.CurrentMap, GameManager.Camera, graph)
                    {
                        GetHostActiveCamera3D = () => CinePlaybackContext.HostGetActiveCamera3D?.Invoke() ?? CurrentScene.ActiveCamera,
                        SetHostActiveCamera3D = cam =>
                        {
                            CurrentScene.SetActiveCamera(cam);
                            CinePlaybackContext.HostSetActiveCamera3D?.Invoke(cam);
                        }
                    };
                    cine.Play();
                    cine.Pause();
                    duration = cine.GetEffectiveDuration();
                }
                catch (Exception ex) { err = ex.Message; }
                return 0;
            }).GetAwaiter().GetResult();
            if (cine == null || err != null) return McpToolResult.Error(err ?? "Cinematic did not start.");

            float start = Math.Clamp(a["start"]?.GetValue<float>() ?? 0f, 0f, duration);
            float end = Math.Clamp(a["end"]?.GetValue<float>() ?? duration, start, duration);

            var result = new McpToolResult();
            result.Content.Add(new JsonObject { ["type"] = "text", ["text"] = $"{(stopped > 0 ? $"(Stopped {stopped} event(s)/cinematic(s) that were already running so only this cinematic shows.) " : "")}Cinematic '{norm}' duration {duration:0.##}s; frames {start:0.##}..{end:0.##}s every {step:0.##}s. Study every image: colours, text visibility/contrast, framing, anything missing or popping." });
            int n = 0;
            for (float t = start; t <= end + 0.001f && n < maxFrames; t += step, n++)
            {
                float tt = Math.Min(t, end);
                McpServer.RunOnMainAsync(() => { cine!.Seek(tt, cine.PlaybackContext, applyTracks: true); return 0; }).GetAwaiter().GetResult();
                Thread.Sleep(350); // let a few frames render with the sought state (text fades, post-process)
                McpServer.RunOnMainAsync(() => { cine!.Seek(tt, cine.PlaybackContext, applyTracks: true); return 0; }).GetAwaiter().GetResult();
                Thread.Sleep(120);
                McpToolResult shot = CallMain("screenshot", new JsonObject { ["target"] = target, ["maxWidth"] = maxWidth });
                if (shot.IsError && !target.Equals("window", StringComparison.OrdinalIgnoreCase))
                {
                    target = "window";
                    shot = CallMain("screenshot", new JsonObject { ["target"] = target, ["maxWidth"] = maxWidth });
                }
                result.Content.Add(new JsonObject { ["type"] = "text", ["text"] = $"t = {tt:0.00}s" });
                foreach (JsonObject c in shot.Content)
                    if ((string?)c["type"] == "image" || shot.IsError) result.Content.Add((JsonObject)c.DeepClone());
            }

            McpServer.RunOnMainAsync(() => { try { cine!.Stop(); } catch { } return 0; }).GetAwaiter().GetResult();
            return result;
        }
    }
}
