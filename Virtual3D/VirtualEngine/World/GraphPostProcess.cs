using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.UI;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;

namespace Virtual3D.World
{
    /// <summary>
    /// Executes a post-process chain defined in a Post-Process Designer graph.
    /// It traverses the graph from a source (SceneColor/Depth) to the output.
    /// </summary>
    public class GraphPostProcess : PostProcess
    {
        private EditorGraph _graph;
        private List<PPPassNode> _executionChain = new List<PPPassNode>();
        
        // Ping-pong targets for internal multi-pass chains
        private RenderTarget2D? _tempTarget1;
        private RenderTarget2D? _tempTarget2;

        public GraphPostProcess(EditorGraph graph)
        {
            _graph = graph;
            Enabled = true;
            RebuildChain();
        }

        public override string Name => "Graph Post-Process";

        /// <summary>
        /// Analyzes the graph to build a linear execution order of passes.
        /// </summary>
        public void RebuildChain()
        {
            _executionChain.Clear();
            Console.WriteLine($"[GraphPostProcess] Rebuilding execution chain for graph with {_graph.Nodes.Count} nodes...");

            // 1. Find the starting source node
            var startSource = _graph.Nodes.FirstOrDefault(n => n is SceneAlbedoNode || n is SceneDepthNode || n is SceneColorNode || n is SceneTextureNode);
            if (startSource == null)
            {
                Console.WriteLine("[GraphPostProcess] Warning: No scene source node (Albedo/Depth/Color) found in graph!");
                return;
            }

            Console.WriteLine($"[GraphPostProcess] Found start source: {startSource.GetType().Name} ({startSource.Name})");

            // 2. Find the first pass connected to this source
            EditorLink? currentLink = null;
            var sourceOutput = startSource.Outputs.FirstOrDefault();
            if (sourceOutput != null)
            {
                currentLink = _graph.Links.FirstOrDefault(l => l.Start == sourceOutput);
            }

            if (currentLink == null)
            {
                Console.WriteLine($"[GraphPostProcess] Warning: Source node '{startSource.Name}' is not connected to any pass.");
            }

            // 3. Chain traversal
            var visited = new HashSet<PPPassNode>();
            while (currentLink != null)
            {
                if (currentLink.End.Owner is PPPassNode nextPass)
                {
                    if (visited.Contains(nextPass))
                    {
                        Console.WriteLine($"[GraphPostProcess] Cycle detected at {nextPass.Name}. Breaking.");
                        break;
                    }

                    Console.WriteLine($"[GraphPostProcess] Adding pass to chain: {nextPass.Name} (Material: {nextPass.Material?.Name ?? "NULL"})");
                    
                    _executionChain.Add(nextPass);
                    visited.Add(nextPass);

                    // Find the 'Result' pin and its outgoing link
                    var resultPin = nextPass.Outputs.FirstOrDefault(p => p.Name == "Result");
                    if (resultPin == null)
                    {
                        Console.WriteLine($"[GraphPostProcess] Pass '{nextPass.Name}' has no 'Result' output. Chain ends here.");
                        break;
                    }

                    currentLink = _graph.Links.FirstOrDefault(l => l.Start == resultPin);
                }
                else
                {
                    Console.WriteLine($"[GraphPostProcess] Chain ends at non-pass node: {currentLink.End.Owner.Name}");
                    break;
                }
            }

            Console.WriteLine($"[GraphPostProcess] Chain rebuilt. Total passes: {_executionChain.Count}");
        }

        public override void Resize(int width, int height)
        {
            _tempTarget1?.Dispose();
            _tempTarget2?.Dispose();

            // Internal chain targets only need a single Rgba16f color attachment
            _tempTarget1 = new RenderTarget2D(width, height, PixelInternalFormat.Rgba16f);
            _tempTarget2 = new RenderTarget2D(width, height, PixelInternalFormat.Rgba16f);
            Console.WriteLine($"[GraphPostProcess] Internal RTs resized to {width}x{height}");
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_executionChain.Count == 0)
            {
                // Passthrough if nothing to do: use DirectDraw for a clean blit
                DirectDraw.Blit(source, destination!);
                return;
            }

            // Ensure temp targets are ready
            if (_tempTarget1 == null || _tempTarget1.Width != source.Width || _tempTarget1.Height != source.Height)
            {
                Resize(source.Width, source.Height);
            }

            // 1. Map each output pin to the texture result it currently holds.
            // Initially, all scene source nodes point to the 'source' RT.
            var pinTextures = new Dictionary<EditorPin, RenderTarget2D>();
            foreach (var node in _graph.Nodes)
            {
                if (node is SceneColorNode || node is SceneAlbedoNode || node is SceneDepthNode || node is SceneTextureNode)
                {
                    foreach (var output in node.Outputs) pinTextures[output] = source;
                }
            }

            RenderTarget2D currentSource = source;
            RenderTarget2D? currentDest = (_executionChain.Count == 1) ? destination : _tempTarget1;

            for (int i = 0; i < _executionChain.Count; i++)
            {
                var pass = _executionChain[i];
                if (pass.Material == null || pass.Material.Shader == null) continue;

                bool isLast = (i == _executionChain.Count - 1);
                var finalDest = isLast ? destination : currentDest;

                // 2. Map input pins to upstream pass results
                var drawTextures = new List<(int unit, int handle)>();
                
                // Standard Unit 0 binding for the 'main' chain input
                drawTextures.Add((0, currentSource.Handle));

                foreach (var pin in pass.Inputs.Where(p => p.Type == PinType.Tex2D))
                {
                    var link = _graph.Links.FirstOrDefault(l => l.End == pin);
                    if (link != null && pinTextures.TryGetValue(link.Start, out var linkedRT))
                    {
                        // Bind to a custom texture unit for the material
                        pass.Material.Textures[pin.Name] = linkedRT;
                    }
                    else if (pin.Name == "In")
                    {
                        // Legacy/Default fallback: if pin named 'In' is unconnected, use current chain source
                        pass.Material.Textures[pin.Name] = currentSource;
                    }
                }

                // 3. Render the pass
                pass.Material.Apply(Matrix4.Identity, Renderer.ViewMatrix, Renderer.ProjectionMatrix, Matrix4.Identity);
                DirectDraw.Blit(finalDest, pass.Material.Shader, drawTextures.ToArray());

                // 4. Register this pass's result so downstream nodes can sample it
                if (finalDest != null)
                {
                    var resultPin = pass.Outputs.FirstOrDefault(p => p.Name == "Result");
                    if (resultPin != null) pinTextures[resultPin] = finalDest;
                }

                // Ping-pong for the main chain
                if (!isLast)
                {
                    currentSource = currentDest!;
                    currentDest = (currentSource == _tempTarget1) ? _tempTarget2! : _tempTarget1!;
                }
            }
        }

        public override void Dispose()
        {
            _tempTarget1?.Dispose();
            _tempTarget2?.Dispose();
        }
    }
}
