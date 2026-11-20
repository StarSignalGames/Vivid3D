namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Command-line options for the editor MCP bridge.
    /// The bridge is ON by default in every editor session (hub and all editors share one process and one server).
    /// <c>--no-mcp</c> (or env <c>VIVID_MCP=0</c>) disables it; <c>--mcp-port=N</c> (default 8765) and
    /// <c>--mcp-token=T</c> (default: persisted random token) tune it. <c>--mcp</c> still forces it on.
    /// Both <c>--mcp-port=N</c> and <c>--mcp-port N</c> are accepted.
    /// </summary>
    public sealed class McpOptions
    {
        public const int DefaultPort = 8765;

        public int Port { get; init; } = DefaultPort;

        /// <summary>Fixed bearer token, or null to generate a random one at startup.</summary>
        public string? Token { get; init; }

        /// <summary>Returns null when the bridge is disabled (<c>--no-mcp</c> / <c>VIVID_MCP=0</c>).</summary>
        public static McpOptions? Parse(string[] args)
        {
            // On by default in every editor session; opt out with --no-mcp or VIVID_MCP=0.
            bool enabled = Environment.GetEnvironmentVariable("VIVID_MCP") != "0";
            int port = DefaultPort;
            string? token = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--no-mcp", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                }
                else if (a.Equals("--mcp", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                }
                else if (TryValue(args, ref i, "--mcp-port", out string? p))
                {
                    if (int.TryParse(p, out int n) && n is > 0 and < 65536)
                        port = n;
                    else
                        Console.WriteLine($"[Mcp] Ignoring invalid --mcp-port '{p}'.");
                }
                else if (TryValue(args, ref i, "--mcp-token", out string? t))
                {
                    if (!string.IsNullOrWhiteSpace(t))
                        token = t;
                }
            }

            return enabled ? new McpOptions { Port = port, Token = token } : null;
        }

        private static bool TryValue(string[] args, ref int i, string name, out string? value)
        {
            string a = args[i];
            if (a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = a.Substring(name.Length + 1);
                return true;
            }

            if (a.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = i + 1 < args.Length ? args[++i] : null;
                return true;
            }

            value = null;
            return false;
        }
    }
}
