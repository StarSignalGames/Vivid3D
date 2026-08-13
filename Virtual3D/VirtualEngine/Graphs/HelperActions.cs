using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public class HotMap
    {
        private const float Resolution = 10.0f;
        private HashSet<(int, int)> _occupied = new HashSet<(int, int)>();

        // Spatial Partitioning for Links
        private const float CellSize = 250.0f;
        private Dictionary<(int, int), List<EditorLink>> _linkGrid = new Dictionary<(int, int), List<EditorLink>>();

        public void Mark(Vector2 pos, Vector2 size)
        {
            if (size.X <= 0 || size.Y <= 0) size = new Vector2(240, 150);

            float margin = 12.0f;
            int xStart = (int)Math.Floor((pos.X - margin) / Resolution);
            int xEnd   = (int)Math.Ceiling((pos.X + size.X + margin) / Resolution);
            int yStart = (int)Math.Floor((pos.Y - margin) / Resolution);
            int yEnd   = (int)Math.Ceiling((pos.Y + size.Y + margin) / Resolution);

            for (int x = xStart; x <= xEnd; x++)
            {
                for (int y = yStart; y <= yEnd; y++)
                {
                    _occupied.Add((x, y));
                }
            }
        }

        public void AddLink(EditorLink link, Vector2 start, Vector2 end)
        {
            float minX = Math.Min(start.X, end.X);
            float maxX = Math.Max(start.X, end.X);
            float minY = Math.Min(start.Y, end.Y);
            float maxY = Math.Max(start.Y, end.Y);

            int xStart = (int)Math.Floor(minX / CellSize);
            int xEnd = (int)Math.Floor(maxX / CellSize);
            int yStart = (int)Math.Floor(minY / CellSize);
            int yEnd = (int)Math.Floor(maxY / CellSize);

            for (int x = xStart; x <= xEnd; x++)
            {
                for (int y = yStart; y <= yEnd; y++)
                {
                    if (!_linkGrid.TryGetValue((x, y), out var list))
                    {
                        list = new List<EditorLink>();
                        _linkGrid[(x, y)] = list;
                    }
                    list.Add(link);
                }
            }
        }

        public List<EditorLink> GetRelevantLinks(Vector2 pos, Vector2 size)
        {
            var result = new HashSet<EditorLink>();
            int xStart = (int)Math.Floor(pos.X / CellSize) - 1;
            int xEnd = (int)Math.Floor((pos.X + size.X) / CellSize) + 1;
            int yStart = (int)Math.Floor(pos.Y / CellSize) - 1;
            int yEnd = (int)Math.Floor((pos.Y + size.Y) / CellSize) + 1;

            for (int x = xStart; x <= xEnd; x++)
            {
                for (int y = yStart; y <= yEnd; y++)
                {
                    if (_linkGrid.TryGetValue((x, y), out var list))
                    {
                        foreach (var l in list) result.Add(l);
                    }
                }
            }
            return result.ToList();
        }

        public bool IsOccupied(Vector2 pos, Vector2 size)
        {
            if (size.X <= 0 || size.Y <= 0) size = new Vector2(200, 140);

            float margin = 6.0f;
            int xStart = (int)Math.Floor((pos.X - margin) / Resolution);
            int xEnd   = (int)Math.Ceiling((pos.X + size.X + margin) / Resolution);
            int yStart = (int)Math.Floor((pos.Y - margin) / Resolution);
            int yEnd   = (int)Math.Ceiling((pos.Y + size.Y + margin) / Resolution);

            for (int x = xStart; x <= xEnd; x++)
            {
                for (int y = yStart; y <= yEnd; y++)
                {
                    if (_occupied.Contains((x, y))) return true;
                }
            }
            return false;
        }

        public void Clear()
        {
            _occupied.Clear();
            _linkGrid.Clear();
        }
    }

    public struct LinkPrediction
    {
        public Vector2 Start;
        public Vector2 End;
        public EditorNode Producer;
        public EditorNode Consumer;
    }

    public static class HelperActions
    {
        public static void InsertVec4ToVec3Conversion(EditorGraph graph, EditorPin source, EditorPin target, Action<EditorNode>? onNodeAdded = null)
        {
            if (graph == null) return;
            
            // 0. Calculate Smart Placement (One by one to update collision map)
            
            // Step 1: Split Node
            Vector2 posSplit = GetInsertionPosition(graph, source, target, 1, 2);
            var split = new SplitNode();
            split.Position = posSplit;
            graph.AddNode(split);
            onNodeAdded?.Invoke(split);

            // Step 2: MakeVec3 Node
            // This second call to GetInsertionPosition will now see the 'split' node 
            // because it has already been added to the graph.
            Vector2 posMake = GetInsertionPosition(graph, source, target, 2, 2);
            var make3 = new MakeVec3Node();
            make3.Position = posMake;
            graph.AddNode(make3);
            onNodeAdded?.Invoke(make3);

            // 3. Connect: Source -> Split
            graph.Connect(source, split.Inputs[0]);

            // 4. Connect: Split -> MakeVec3
            graph.Connect(split.Outputs[0], make3.Inputs[0]); // R -> X
            graph.Connect(split.Outputs[1], make3.Inputs[1]); // G -> Y
            graph.Connect(split.Outputs[2], make3.Inputs[2]); // B -> Z

            // 5. Connect: MakeVec3 -> Target
            graph.Connect(make3.Outputs[0], target);
        }

        public static Vector2 GetInsertionPosition(EditorGraph graph, EditorPin source, EditorPin target, int step, int totalSteps)
        {
            Vector2 p1 = source.Owner.Position;
            Vector2 p2 = target.Owner.Position;
            
            // Expected size (will be refined by UI sync, but we use a good default)
            Vector2 nodeSize = new Vector2(220, 160);
            
            Console.WriteLine($"[HelperActions] Planning insertion for {source.Owner.Name} -> {target.Owner.Name}");

            // 1. Calculate ideal horizontal placement base
            float startX = p1.X + 220 + 60; 
            float endX   = p2.X - 60;            
            
            Vector2 idealPos;
            bool isVerticalStack = (endX < startX + 150); 

            if (isVerticalStack)
            {
                idealPos = new Vector2(p1.X + 260 * step, p1.Y + (step * 20));
            }
            else
            {
                float gap = endX - startX;
                float stepSize = gap / (totalSteps + 1);
                float x = startX + stepSize * step - (nodeSize.X * 0.5f);
                float y = (p1.Y + p2.Y) * 0.5f;
                idealPos = new Vector2(x, y);
            }

            // 2. Resolve Collisions via Expansive Scored Grid Search
            Vector2 finalPos = FindOptimalSpace(graph, idealPos, nodeSize, null, null, null, null, p2.X);
            
            Console.WriteLine($"[HelperActions] Final smart position: {finalPos}");
            return finalPos;
        }

        public static bool IsHeaderPin(EditorNode node, EditorPin pin)
        {
            if (pin.Type != PinType.Flow) return false;
            if (pin.IsInput) return node.Inputs.FirstOrDefault(p => p.Type == PinType.Flow) == pin;
            return node.Outputs.FirstOrDefault(p => p.Type == PinType.Flow) == pin;
        }

        public static Vector2 GetPinOffset(EditorNode node, EditorPin pin)
        {
            if (IsHeaderPin(node, pin))
            {
                float px = pin.IsInput ? (PinRadius + PinXOffset) : (node.Size.X - PinRadius - PinXOffset);
                return new Vector2(px, HeaderHeight * 0.5f);
            }

            float y = HeaderHeight + Padding;
            if (pin.IsInput)
            {
                int idx = 0;
                foreach (var p in node.Inputs)
                {
                    if (p == pin) break;
                    if (!IsHeaderPin(node, p)) idx++;
                }
                y += idx * PinHeight + PinHeight * 0.5f;
                return new Vector2(PinRadius + PinXOffset, y);
            }
            else
            {
                int idx = 0;
                foreach (var p in node.Outputs)
                {
                    if (p == pin) break;
                    if (!IsHeaderPin(node, p)) idx++;
                }
                y += idx * PinHeight + PinHeight * 0.5f;
                return new Vector2(node.Size.X - PinRadius - PinXOffset, y);
            }
        }

        // Layout constants (Synced with INodeControl)
        private const float HeaderHeight = 24;
        private const float PinHeight = 20;
        private const float Padding = 10;
        private const float PinRadius = 5;
        private const float PinXOffset = 6.0f;

        public static bool LineIntersectsAABB(Vector2 lineStart, Vector2 lineEnd, Vector2 boxPos, Vector2 boxSize)
        {
            float margin = 5.0f; // Small buffer
            float minX = boxPos.X - margin;
            float maxX = boxPos.X + boxSize.X + margin;
            float minY = boxPos.Y - margin;
            float maxY = boxPos.Y + boxSize.Y + margin;

            // Simple Liang-Barsky / Parametric Line Clipping
            float tmin = 0, tmax = 1;
            Vector2 delta = lineEnd - lineStart;

            float[] p = { -delta.X, delta.X, -delta.Y, delta.Y };
            float[] q = { lineStart.X - minX, maxX - lineStart.X, lineStart.Y - minY, maxY - lineStart.Y };

            for (int i = 0; i < 4; i++)
            {
                if (p[i] == 0)
                {
                    if (q[i] < 0) return false;
                }
                else
                {
                    float t = q[i] / p[i];
                    if (p[i] < 0) { if (t > tmin) tmin = t; }
                    else { if (t < tmax) tmax = t; }
                }
            }

            return tmin <= tmax;
        }

        public static bool LineIntersectsLine(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float denominator = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
            if (Math.Abs(denominator) < 0.0001f) return false;

            float t = ((c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X)) / denominator;
            float u = ((c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X)) / denominator;

            // Inclusive segment intersection
            return (t >= 0 && t <= 1) && (u >= 0 && u <= 1);
        }

        private static void ExtendLine(ref Vector2 start, ref Vector2 end, float amount)
        {
            Vector2 dir = end - start;
            float length = dir.Length;
            if (length < 0.0001f) return;
            dir /= length;
            start -= dir * amount;
            end += dir * amount;
        }

        public static Vector2 FindOptimalSpace(EditorGraph graph, Vector2 searchOrigin, Vector2 nodeSize, Vector2? targetPos = null, HotMap? hotMap = null, HashSet<EditorNode>? placedNodes = null, EditorNode? nodeBeingPlaced = null, float? rightBoundaryX = null, List<LinkPrediction>? predictedLinks = null)
        {
            Vector2 target = targetPos ?? searchOrigin;
            float gridStep = 20.0f; 
            float searchRadius = 0;
            const float maxRadius = 2500; // Increased search distance for complex graphs

            // astronomical penalty for forbidden spots
            const float FORBIDDEN_PENALTY = 1000000000000.0f; // 1 Trillion

            // Pre-calculate hypothetical wire endpoints for Check B
            var connectedToPlaced = new List<(EditorPin ownPin, EditorNode targetNode, Vector2 targetWorld)>();
            if (nodeBeingPlaced != null && placedNodes != null)
            {
                foreach (var input in nodeBeingPlaced.Inputs)
                {
                    foreach (var link in input.Links)
                    {
                        var neighbor = link.Start.Owner;
                        if (placedNodes.Contains(neighbor))
                            connectedToPlaced.Add((input, neighbor, neighbor.Position + GetPinOffset(neighbor, link.Start)));
                    }
                }
                foreach (var output in nodeBeingPlaced.Outputs)
                {
                    foreach (var link in output.Links)
                    {
                        var neighbor = link.End.Owner;
                        if (placedNodes.Contains(neighbor))
                            connectedToPlaced.Add((output, neighbor, neighbor.Position + GetPinOffset(neighbor, link.End)));
                    }
                }
            }

            Vector2 lastBestClearPos = searchOrigin;
            float lastBestClearScore = float.MaxValue;
            bool foundAnyNonOverlapping = false;

            while (searchRadius <= maxRadius)
            {
                int steps = (int)(searchRadius / gridStep);
                for (int dy = -steps; dy <= steps; dy++)
                {
                    for (int dx = -steps; dx <= steps; dx++)
                    {
                        if (searchRadius > 0 && Math.Abs(dx) < steps && Math.Abs(dy) < steps) continue;

                        Vector2 candidate = searchOrigin + new Vector2(dx * gridStep, dy * gridStep);

                        float baseScore = Vector2.Distance(candidate, target);
                        
                        // Vertical Bias: Punish placement ABOVE the target location to maintain hierarchy
                        if (candidate.Y < target.Y)
                        {
                            baseScore += (target.Y - candidate.Y) * 5.0f;
                        }

                        float deltaY = Math.Abs(candidate.Y - target.Y);
                        baseScore += deltaY * 50.0f; // Aggressive linear reward for parallel alignment
                        baseScore += (deltaY * deltaY) * 0.5f; // Quadratic penalty to punish large deviations exponentially
                        
                        if (Math.Abs(candidate.X - target.X) > 1.0f) baseScore *= 50.0f; // Strongly lock to column (Increased from 20x)

                        // Constraint 1: Hard Physical Body Overlap
                        bool occupied = (hotMap != null) ? hotMap.IsOccupied(candidate, nodeSize) : IsPositionOccupied(graph, candidate, nodeSize);
                        if (occupied) continue;

                        foundAnyNonOverlapping = true;
                        float totalScore = baseScore;

                        // Constraint: Do not place past the right boundary
                        if (rightBoundaryX.HasValue)
                        {
                            if (candidate.X + nodeSize.X > rightBoundaryX.Value)
                            {
                                totalScore += 20000000;
                            }
                        }
                        // Constraint 2: Candidate Node overlaps Existing Wires
                        if (hotMap != null)
                        {
                            var relevantLinks = hotMap.GetRelevantLinks(candidate, nodeSize);
                            foreach (var link in relevantLinks)
                            {
                                if (link.Start.Owner == nodeBeingPlaced || link.End.Owner == nodeBeingPlaced) continue;

                                Vector2 l1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                                Vector2 l2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                                ExtendLine(ref l1, ref l2, 10.0f);

                                // Check with 10px vertical gutter inflation
                                if (LineIntersectsAABB(l1, l2, candidate - new Vector2(0, 10), nodeSize + new Vector2(0, 20)))
                                {
                                    totalScore += FORBIDDEN_PENALTY;
                                    break;
                                }
                            }
                        }

                        // Constraint 3: Hypothetical Wires vs Existing Setup
                        if (nodeBeingPlaced != null && placedNodes != null)
                        {
                            foreach (var (ownPin, targetNode, targetWorld) in connectedToPlaced)
                            {
                                Vector2 startWorld = candidate + GetPinOffset(nodeBeingPlaced, ownPin);
                                Vector2 targetWorldVal = targetWorld;
                                
                                ExtendLine(ref startWorld, ref targetWorldVal, 10.0f);

                                // Wire vs Existing Nodes (with gutter)
                                foreach (var other in placedNodes)
                                {
                                    if (other == nodeBeingPlaced || other == targetNode) continue;
                                    if (LineIntersectsAABB(startWorld, targetWorldVal, other.Position - new Vector2(0, 10), other.Size + new Vector2(0, 20)))
                                    {
                                        totalScore += FORBIDDEN_PENALTY;
                                        break;
                                    }
                                }

                                // Wire vs Existing Wires
                                foreach (var link in graph.Links)
                                {
                                    if (link.Start.Owner == nodeBeingPlaced || link.End.Owner == nodeBeingPlaced) continue;

                                    Vector2 l1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                                    Vector2 l2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                                    ExtendLine(ref l1, ref l2, 10.0f);

                                    if (LineIntersectsLine(startWorld, targetWorldVal, l1, l2))
                                    {
                                        totalScore += FORBIDDEN_PENALTY;
                                        break;
                                    }
                                }
                            }
                        }

                        // Constraint 4: Predictive Wire Avoidance
                        if (predictedLinks != null)
                        {
                            foreach (var pred in predictedLinks)
                            {
                                if (pred.Producer == nodeBeingPlaced || pred.Consumer == nodeBeingPlaced) continue;

                                // Check with 10px vertical gutter inflation
                                if (LineIntersectsAABB(pred.Start, pred.End, candidate - new Vector2(0, 10), nodeSize + new Vector2(0, 20)))
                                {
                                    totalScore += FORBIDDEN_PENALTY;
                                    break;
                                }
                            }
                        }

                        if (totalScore < lastBestClearScore)
                        {
                            lastBestClearScore = totalScore;
                            lastBestClearPos = candidate;
                        }
                    }
                }

                // If we found a "Perfect" spot in this radius (no intersections), return immediately
                if (foundAnyNonOverlapping && lastBestClearScore < 20000000)
                {
                    return lastBestClearPos;
                }

                // If we've searched far enough and have at least one valid (non-overlapping) spot,
                // even if it has an intersection, take it as a fallback.
                if (searchRadius > 1200 && foundAnyNonOverlapping)
                {
                    return lastBestClearPos;
                }

                searchRadius += gridStep; 
            }

            return lastBestClearPos;
        }

        public static double CalculateLayoutScore(EditorGraph graph)
        {
            if (graph == null) return 0;
            double score = 0;

            var nodes = graph.Nodes.ToList();
            var links = graph.Links.ToList();

            // 1. Crossings (+5000 per crossing)
            for (int i = 0; i < links.Count; i++)
            {
                var l1 = links[i];
                Vector2 a = l1.Start.Owner.Position + GetPinOffset(l1.Start.Owner, l1.Start);
                Vector2 b = l1.End.Owner.Position + GetPinOffset(l1.End.Owner, l1.End);

                for (int j = i + 1; j < links.Count; j++)
                {
                    var l2 = links[j];
                    // Skip links sharing a node (they usually "cross" at the node anyway, which is fine)
                    if (l1.Start.Owner == l2.Start.Owner || l1.Start.Owner == l2.End.Owner ||
                        l1.End.Owner == l2.Start.Owner || l1.End.Owner == l2.End.Owner) continue;

                    Vector2 c = l2.Start.Owner.Position + GetPinOffset(l2.Start.Owner, l2.Start);
                    Vector2 d = l2.End.Owner.Position + GetPinOffset(l2.End.Owner, l2.End);

                    if (LineIntersectsLine(a, b, c, d))
                    {
                        score += 500000000; // Forbidden Penalty (was 1M)
                    }
                }
            }

            // 2. Overlaps (+2000 per overlap)
            for (int i = 0; i < nodes.Count; i++)
            {
                var n1 = nodes[i];
                Vector2 s1 = n1.Size.X > 0 ? n1.Size : new Vector2(200, 140);
                for (int j = i + 1; j < nodes.Count; j++)
                {
                    var n2 = nodes[j];
                    Vector2 s2 = n2.Size.X > 0 ? n2.Size : new Vector2(200, 140);

                    // AABB Check
                    float margin = 20.0f;
                    if (n1.Position.X < n2.Position.X + s2.X + margin &&
                        n1.Position.X + s1.X + margin > n2.Position.X &&
                        n1.Position.Y < n2.Position.Y + s2.Y + margin &&
                        n1.Position.Y + s1.Y + margin > n2.Position.Y)
                    {
                        score += 2000;
                    }
                }
            }

            // 3. Wire Length (0.1 per pixel)
            foreach (var link in links)
            {
                Vector2 p1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                Vector2 p2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                score += (p2 - p1).Length * 0.1;
            }
            
            // 4. Node-Wire Intersections (+10000 per intersection)
            foreach (var node in nodes)
            {
                if (node.Position.X < -10000) continue;
                Vector2 nSize = node.Size.X > 0 ? node.Size : new Vector2(200, 140);
                
                foreach (var link in links)
                {
                    if (link.Start.Owner == node || link.End.Owner == node) continue;
                    
                    Vector2 l1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                    Vector2 l2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                    ExtendLine(ref l1, ref l2, 10.0f);

                    if (LineIntersectsAABB(l1, l2, node.Position - new Vector2(0, 10), nSize + new Vector2(0, 20)))
                    {
                        score += 10000;
                    }
                }
            }

            return score;
        }

        public static Dictionary<EditorNode, int> CalculateNodeDepths(IEnumerable<EditorNode> nodes, IEnumerable<EditorNode> startNodes)
        {
            var depths = new Dictionary<EditorNode, int>();
            var nodesSet = new HashSet<EditorNode>(nodes);
            
            // We need to track depths for both the target nodes and the start nodes to allow BFS propagation
            var searchSet = new HashSet<EditorNode>(nodesSet);
            foreach (var start in startNodes) searchSet.Add(start);
            
            foreach (var node in searchSet) depths[node] = -1;

            var queue = new Queue<EditorNode>();
            foreach (var start in startNodes)
            {
                depths[start] = 0;
                queue.Enqueue(start);
            }

            // Max iterations to prevent infinite loop on cycles
            int safetyCounter = 0;
            int maxIterations = searchSet.Count * searchSet.Count;

            while (queue.Count > 0 && safetyCounter < maxIterations)
            {
                safetyCounter++;
                var current = queue.Dequeue();
                int nextDepth = depths[current] + 1;

                foreach (var pin in current.Inputs)
                {
                    foreach (var link in pin.Links)
                    {
                        var producer = link.Start.Owner;
                        if (searchSet.Contains(producer))
                        {
                            if (depths[producer] < nextDepth)
                            {
                                depths[producer] = nextDepth;
                                queue.Enqueue(producer);
                            }
                        }
                    }
                }
            }
            
            // Return ONLY the depths for nodes that were in the original 'nodes' set
            return depths.Where(kv => nodesSet.Contains(kv.Key)).ToDictionary(k => k.Key, v => v.Value);
        }

        private static bool IsPositionOccupied(EditorGraph graph, Vector2 pos, Vector2 size)
        {
            // Safety margin (Gutter)
            float margin = 30.0f;
            
            float L1 = pos.X - margin;
            float R1 = pos.X + size.X + margin;
            float T1 = pos.Y - margin;
            float B1 = pos.Y + size.Y + margin;

            foreach (var node in graph.Nodes)
            {
                // Use ACTUAL node size if known, otherwise fallback to heuristic
                Vector2 nodeSize = node.Size;
                if (nodeSize.X <= 0 || nodeSize.Y <= 0)
                {
                    // Heuristic fallback
                    nodeSize = new Vector2(200, 140);
                }

                float L2 = node.Position.X;
                float R2 = node.Position.X + nodeSize.X;
                float T2 = node.Position.Y;
                float B2 = node.Position.Y + nodeSize.Y;

                // AABB Intersection
                bool overlap = L1 < R2 && R1 > L2 && T1 < B2 && B1 > T2;
                if (overlap) return true;
            }

            return false;
        }

        public static void AutoCompleteVector(EditorGraph graph, EditorPin existingStart, EditorPin existingEnd)
        {
            if (graph == null) return;

            var sourceNode = existingStart.Owner;
            var targetNode = existingEnd.Owner;

            // Simple name-based matching for Y->Y, Z->Z etc
            // Logic: For each empty input on target, see if source has a pin with matching semantic
            for (int i = 0; i < targetNode.Inputs.Count; i++)
            {
                var input = targetNode.Inputs[i];
                if (input.Links.Count > 0) continue; // Already connected

                // Look for matching output by name index (X/R = 0, Y/G = 1, Z/B = 2)
                if (i < sourceNode.Outputs.Count)
                {
                    graph.Connect(sourceNode.Outputs[i], input);
                }
            }
        }

        public static void ImportFullMaterial(EditorGraph graph, string albedoPath, Vector2 position, Action<EditorNode> onNodeAdded = null)
        {
            if (string.IsNullOrEmpty(albedoPath) || graph == null) return;

            string directory = Path.GetDirectoryName(albedoPath) ?? "";
            string fileName = Path.GetFileNameWithoutExtension(albedoPath);
            string ext = Path.GetExtension(albedoPath);
            string fullAlbedoPath = Path.GetFullPath(albedoPath);

            // 1. Identify Prefix (everything before the last underscore)
            int lastUnder = fileName.LastIndexOf('_');
            if (lastUnder == -1) return;
            string prefix = fileName.Substring(0, lastUnder).ToLower();

            // 2. Scan Directory
            if (!Directory.Exists(directory)) return;
            var files = Directory.GetFiles(directory, $"*{ext}");

            // 3. Find Material Output node to connect to
            var outputNode = graph.Nodes.OfType<MaterialOutputNode>().FirstOrDefault();

            // 4. Map and Create
            // Note: Standard Texture node height is approx 130px. 
            // We want 10px gap between them.
            float nodeHeight = 135; 
            float currentY = position.Y + nodeHeight + 10;

            foreach (var file in files)
            {
                string fName = Path.GetFileNameWithoutExtension(file);
                string lowerName = fName.ToLower();

                // 1. Handle the Anchor Node (the one already dropped)
                if (string.Equals(Path.GetFullPath(file), fullAlbedoPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Find the node that was just dropped for this path
                    var existingNode = graph.Nodes.OfType<Texture2DNode>().FirstOrDefault(n => string.Equals(Path.GetFullPath(n.TexturePath), fullAlbedoPath, StringComparison.OrdinalIgnoreCase));
                    if (existingNode != null && outputNode != null)
                    {
                        TrySmartConnect(graph, existingNode, outputNode, fName);
                    }
                    continue;
                }

                // 2. Filter for siblings of the same material
                if (!lowerName.StartsWith(prefix)) continue;

                MaterialNode? node = null;

                // 3. Specialized Node Selection for "The Rest" (Roughness, Metallic, Normal)
                if (lowerName.Contains("_normal") || lowerName.Contains("_norm") || lowerName.Contains("_n"))
                {
                    node = new NormalMapNode { TexturePath = file };
                }
                else if (lowerName.Contains("_rough") || lowerName.Contains("_metal") || lowerName.Contains("_metallic") || lowerName.Contains("_ao") || lowerName.Contains("_occlusion"))
                {
                    node = new Texture2DNode { TexturePath = file, IsSRGB = false }; // Data maps are linear
                }
                else
                {
                    // Skip unknown maps or additional albedos to avoid duplicates
                    continue;
                }

                if (node != null)
                {
                    node.Position = new Vector2(position.X, currentY);
                    graph.AddNode(node);
                    onNodeAdded?.Invoke(node);
                    currentY += nodeHeight + 10;

                    if (outputNode != null)
                    {
                        TrySmartConnect(graph, node as MaterialNode, outputNode, fName);
                    }
                }
            }
        }

        private static void TrySmartConnect(EditorGraph graph, MaterialNode? tex, MaterialOutputNode output, string fileName)
        {
            if (tex == null) return;
            string lowered = fileName.ToLower();
            
            // Heuristic matching
            if (lowered.Contains("_albedo") || lowered.Contains("_basecolor") || lowered.Contains("_color") || lowered.Contains("_diffuse"))
            {
                graph.Connect(tex.Outputs[0], output.Inputs[0]); // Albedo
            }
            else if (tex is NormalMapNode normal)
            {
                // NormalMapNode.Output[0] is Vec3 Normal
                graph.Connect(normal.Outputs[0], output.Inputs[3]); // Target Normal is index 3
            }
            else if (lowered.Contains("_normal") || lowered.Contains("_norm") || lowered.Contains("_n"))
            {
                // Fallback for standard Texture2DNode if used for normals
                graph.Connect(tex.Outputs[1], output.Inputs[3]); // Try to connect R (at least same type, though wrong logic)
            }
            else if (lowered.Contains("_rough"))
            {
                // Texture Node Output 1 = R, 2 = G, 3 = B
                graph.Connect(tex.Outputs[1], output.Inputs[2]); // R to Roughness (index 2)
            }
            else if (lowered.Contains("_metal"))
            {
                graph.Connect(tex.Outputs[1], output.Inputs[1]); // R to Metallic (index 1)
            }
            else if (lowered.Contains("_ao") || lowered.Contains("_occlusion"))
            {
                graph.Connect(tex.Outputs[0], output.Inputs[5]); // AO (index 5)
            }
        }
        public static Dictionary<EditorNode, Vector2> PerformAutoClean(EditorGraph graph, List<EditorNode> nodesToClean, bool fullClean)
        {
            if (graph == null || nodesToClean.Count == 0) return new Dictionary<EditorNode, Vector2>();

            // 0. Snapshot for animation
            var oldPositions = new Dictionary<EditorNode, Vector2>();
            foreach (var node in graph.Nodes) oldPositions[node] = node.Position;

            // 1. Identify Islands (Connected components)
            var islands = IdentifyIslands(nodesToClean);
            
            // 2. ENHANCEMENT: Sort Islands by complexity (total degree)
            // This ensures heavily connected groups are placed first, anchoring the layout.
            islands = islands.OrderByDescending(isl => isl.Sum(n => GetNodeDegree(n))).ToList();

            // 3. Initial Setup
            var worldHotMap = new HotMap();
            var fixedNodes = graph.Nodes.Except(nodesToClean).ToList();
            foreach (var fn in fixedNodes) worldHotMap.Mark(fn.Position, fn.Size);

            float currentIslandY = fullClean ? 100 : islands[0].Min(n => n.Position.Y);
            if (currentIslandY < -10000) currentIslandY = 100;

            // 4. Clear nodes to "purgatory"
            foreach (var node in nodesToClean) node.Position = new Vector2(-50000, -50000);

            // 5. Clean each Island
            foreach (var island in islands)
            {
                var islandAnchors = GetIslandAnchors(island);
                if (islandAnchors.Count == 0) islandAnchors.Add(island.OrderByDescending(n => n.Position.X).First());

                var nodeDepths = CalculateNodeDepths(island, islandAnchors);
                var layers = new Dictionary<int, List<EditorNode>>();
                foreach (var kv in nodeDepths)
                {
                    if (kv.Value < 0) continue;
                    if (!layers.ContainsKey(kv.Value)) layers[kv.Value] = new List<EditorNode>();
                    layers[kv.Value].Add(kv.Key);
                }

                var localHotMap = new HotMap();
                HashSet<EditorNode> placedInternal = new HashSet<EditorNode>();

                // Register external anchors that aren't being cleaned
                RegisterCleanWiresForAnchors(graph, islandAnchors, localHotMap);

                foreach (var a in islandAnchors)
                {
                    a.Position = new Vector2(0, islandAnchors.IndexOf(a) * 150);
                    localHotMap.Mark(a.Position, a.Size);
                    placedInternal.Add(a);
                }

                var layerIndices = layers.Keys.OrderBy(k => k).ToList();
                float localLastX = 0;

                foreach (int layerIdx in layerIndices)
                {
                    var layerNodes = layers[layerIdx];
                    if (layerNodes.Count == 0) continue;

                    // Step 0: Global Predictive Barycenters for the current island
                    // This propagates target Y positions backwards through all layers for slope-aware predictions.
                    var globalIslandBarycenters = new Dictionary<EditorNode, float>();
                    foreach (var a in islandAnchors) globalIslandBarycenters[a] = a.Position.Y + a.Size.Y * 0.5f;
                    
                    for (int propIdx = 0; propIdx < 5; propIdx++) // 5 iterations for deep propagation
                    {
                        foreach (var n in island)
                        {
                            if (islandAnchors.Contains(n)) continue;
                            float sumY = 0; int count = 0;
                            foreach (var op in n.Outputs)
                            {
                                foreach (var l in op.Links)
                                {
                                    if (globalIslandBarycenters.ContainsKey(l.End.Owner))
                                    {
                                        sumY += globalIslandBarycenters[l.End.Owner];
                                        count++;
                                    }
                                }
                            }
                            if (count > 0) globalIslandBarycenters[n] = sumY / count;
                        }
                    }

                    float padding = 140f;
                    float maxWidth = layerNodes.Max(n => n.Size.X > 0 ? n.Size.X : 240);
                    float currentX = localLastX - maxWidth - padding;
                    localLastX = currentX;

                    // Barycenter sort with Degree tie-breaker
                    var barycenters = new Dictionary<EditorNode, float>();
                    foreach (var node in layerNodes)
                    {
                        float sumY = 0; int count = 0;
                        foreach (var outPin in node.Outputs)
                        {
                            foreach (var link in outPin.Links)
                            {
                                var consumer = link.End.Owner;
                                if (placedInternal.Contains(consumer))
                                {
                                    sumY += consumer.Position.Y + GetPinOffset(consumer, link.End).Y;
                                    count++;
                                }
                            }
                        }
                        barycenters[node] = count > 0 ? (sumY / count) : 0;
                    }
                    
                    // Priority sorting within layer: Barycenter primary, Degree secondary (higher degree sits higher/first)
                    layerNodes.Sort((a, b) => 
                    {
                        int res = barycenters[a].CompareTo(barycenters[b]);
                        if (res == 0) res = GetNodeDegree(b).CompareTo(GetNodeDegree(a));
                        return res;
                    });

                    // Predictive Wires for this layer
                    var predictions = new List<LinkPrediction>();
                    foreach (var nextNode in nodesToClean) 
                    {
                        if (placedInternal.Contains(nextNode)) continue;
                        
                        foreach (var outPin in nextNode.Outputs)
                        {
                            foreach (var link in outPin.Links)
                            {
                                var consumer = link.End.Owner;
                                if (placedInternal.Contains(consumer))
                                {
                                    Vector2 endP = consumer.Position + GetPinOffset(consumer, link.End);
                                    // Angled Prediction: Start at far left, using projected barycenter Y for slope.
                                    float startY = globalIslandBarycenters.ContainsKey(nextNode) ? globalIslandBarycenters[nextNode] : endP.Y;
                                    Vector2 startP = new Vector2(-10000, startY); 
                                    predictions.Add(new LinkPrediction { Start = startP, End = endP, Producer = nextNode, Consumer = consumer });
                                }
                            }
                        }
                    }

                    foreach (var node in layerNodes)
                    {
                        if (islandAnchors.Contains(node)) continue;

                        float idealY;
                        var outgoingLinks = node.Outputs.SelectMany(o => o.Links).Where(l => placedInternal.Contains(l.End.Owner)).ToList();
                        if (outgoingLinks.Count == 1)
                        {
                            var link = outgoingLinks[0];
                            var consumer = link.End.Owner;
                            float pinY_Target = consumer.Position.Y + GetPinOffset(consumer, link.End).Y;
                            float pinY_OffsetSelf = GetPinOffset(node, link.Start).Y;
                            idealY = pinY_Target - pinY_OffsetSelf;
                        }
                        else
                        {
                            idealY = barycenters[node] - (node.Size.Y * 0.5f);
                        }

                        Vector2 idealPos = new Vector2(currentX, idealY);
                        node.Position = FindOptimalSpace(graph, idealPos, node.Size, idealPos, localHotMap, placedInternal, node, null, predictions);
                        localHotMap.Mark(node.Position, node.Size);
                        placedInternal.Add(node);
                        RegisterCleanWires(node, placedInternal, localHotMap);
                    }
                }

                // Global Meta-Layout
                float minX = island.Min(n => n.Position.X);
                float minY = island.Min(n => n.Position.Y);
                float maxX = island.Max(n => n.Position.X + n.Size.X);
                float maxY = island.Max(n => n.Position.Y + n.Size.Y);
                Vector2 boxSize = new Vector2(maxX - minX, maxY - minY);

                Vector2 worldPos = new Vector2(fullClean ? 200 : islandAnchors[0].Position.X, currentIslandY);
                while (worldHotMap.IsOccupied(worldPos, boxSize)) worldPos.Y += 20f;

                Vector2 delta = worldPos - new Vector2(minX, minY);
                foreach (var node in island) node.Position += delta;

                worldHotMap.Mark(worldPos, boxSize);
                currentIslandY = worldPos.Y + boxSize.Y + 40f; // Tighter inter-island padding (was 100f)
            }

            // 6. Final Polish: Squeeze and Align (Second Pass Optimization)
            ResolveIntersectionsPass(graph, nodesToClean);
            SqueezeAndAlign(graph, nodesToClean, fullClean);
            ResolveIntersectionsPass(graph, nodesToClean);

            return oldPositions;
        }

        public static void SqueezeAndAlign(EditorGraph graph, List<EditorNode> nodes, bool isFullClean)
        {
            if (!isFullClean || nodes.Count == 0) return;

            // Phase 1: Global Island Compression (Squeeze whole islands together)
            var islands = IdentifyIslands(nodes);
            islands = islands.OrderBy(isl => isl.Min(n => n.Position.Y)).ToList();

            foreach (var island in islands)
            {
                float step = 10f;
                int maxSqueezeSteps = 500; // Safety limit to prevent infinite loops
                while (maxSqueezeSteps-- > 0)
                {
                    bool collision = false;
                    foreach (var n in island)
                    {
                        // Stop if we hit a collision or reach a reasonable top boundary (e.g., Y=0)
                        if (n.Position.Y <= 10f || IsCollidingWithAny(graph, n.Position + new Vector2(0, -step), n.Size, n, island)) 
                        { 
                            collision = true; 
                            break; 
                        }
                    }
                    if (collision) break;
                    foreach (var n in island) n.Position += new Vector2(0, -step);
                }
            }

            // Phase 2: Local Node Settling (Drift nodes towards their pin centers)
            // Sort by degree descending so complex nodes anchor first, simpler ones follow.
            var sortedNodes = nodes.OrderByDescending(n => GetNodeDegree(n)).ToList();
            
            for (int iteration = 0; iteration < 3; iteration++)
            {
                foreach (var node in sortedNodes)
                {
                    float idealY = GetIdealConnectionCenterY(node);
                    if (float.IsNaN(idealY)) continue;

                    float currentY = node.Position.Y + node.Size.Y * 0.5f;
                    float diff = idealY - currentY;
                    if (Math.Abs(diff) < 5f) continue;

                    float stepSize = 5f;
                    float step = Math.Sign(diff) * stepSize;
                    int maxSteps = (int)(Math.Abs(diff) / stepSize);
                    if (maxSteps > 30) maxSteps = 30; // Don't drift too far

                    for (int s = 0; s < maxSteps; s++)
                    {
                        Vector2 nextPos = node.Position + new Vector2(0, step);
                        if (!IsCollidingWithAny(graph, nextPos, node.Size, node)) node.Position = nextPos;
                        else break;
                    }
                }
            }
        }

        private static float GetIdealConnectionCenterY(EditorNode node)
        {
            float sumY = 0;
            int count = 0;

            foreach (var pin in node.Inputs.Concat(node.Outputs))
            {
                foreach (var link in pin.Links)
                {
                    var neighbor = pin.IsInput ? link.Start.Owner : link.End.Owner;
                    if (neighbor.Position.X < -10000) continue; // Skip nodes in purgatory

                    var neighborPin = pin.IsInput ? link.Start : link.End;
                    Vector2 neighborPinPos = neighbor.Position + GetPinOffset(neighbor, neighborPin);
                    Vector2 ownPinOffset = GetPinOffset(node, pin);

                    // We want: node.Position.Y + ownPinOffset.Y == neighborPinPos.Y
                    // Which means: node.Position.Y == neighborPinPos.Y - ownPinOffset.Y
                    // And CenterY = node.Position.Y + node.Size.Y * 0.5
                    // So CenterY = neighborPinPos.Y - ownPinOffset.Y + node.Size.Y * 0.5
                    
                    sumY += (neighborPinPos.Y - ownPinOffset.Y + (node.Size.Y > 0 ? node.Size.Y : 150) * 0.5f);
                    count++;
                }
            }

            return count > 0 ? (sumY / count) : float.NaN;
        }

        public static int GetNodeDegree(EditorNode node)
        {
            return node.Inputs.Sum(p => p.Links.Count) + node.Outputs.Sum(p => p.Links.Count);
        }

        public static List<List<EditorNode>> IdentifyIslands(List<EditorNode> nodes)
        {
            var islands = new List<List<EditorNode>>();
            var visited = new HashSet<EditorNode>();
            var lookup = new HashSet<EditorNode>(nodes);

            foreach (var node in nodes)
            {
                if (visited.Contains(node)) continue;

                var island = new List<EditorNode>();
                var queue = new Queue<EditorNode>();
                queue.Enqueue(node);
                visited.Add(node);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    island.Add(current);

                    foreach (var pin in current.Inputs.Concat(current.Outputs))
                    {
                        foreach (var link in pin.Links)
                        {
                            var neighbor = pin.IsInput ? link.Start.Owner : link.End.Owner;
                            if (lookup.Contains(neighbor) && !visited.Contains(neighbor))
                            {
                                visited.Add(neighbor);
                                queue.Enqueue(neighbor);
                            }
                        }
                    }
                }
                islands.Add(island);
            }
            return islands;
        }

        public static List<EditorNode> GetIslandAnchors(List<EditorNode> island)
        {
            return island.Where(n => n.Outputs.Count == 0 || n.Outputs.All(o => o.Links.Count == 0)).ToList();
        }

        public static void RegisterCleanWires(EditorNode node, HashSet<EditorNode> placed, HotMap hotMap)
        {
            foreach (var pin in node.Inputs)
            {
                foreach (var link in pin.Links)
                    if (placed.Contains(link.Start.Owner))
                        hotMap.AddLink(link, link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start), node.Position + GetPinOffset(node, pin));
            }
            foreach (var pin in node.Outputs)
            {
                foreach (var link in pin.Links)
                    if (placed.Contains(link.End.Owner))
                        hotMap.AddLink(link, node.Position + GetPinOffset(node, pin), link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End));
            }
        }

        public static void RegisterCleanWiresForAnchors(EditorGraph graph, List<EditorNode> anchors, HotMap hotMap)
        {
            foreach (var anchor in anchors)
            {
                foreach (var pin in anchor.Inputs)
                {
                    foreach (var link in pin.Links)
                    {
                        var prod = link.Start.Owner;
                        if (graph != null && graph.Nodes.Contains(prod) && prod.Position.X > -10000)
                            hotMap.AddLink(link, prod.Position + GetPinOffset(prod, link.Start), anchor.Position + GetPinOffset(anchor, pin));
                    }
                }
            }
        }

        public static bool IsCollidingWithAny(EditorGraph graph, Vector2 pos, Vector2 size, EditorNode ignore, List<EditorNode>? ignoreList = null)
        {
            float margin = 10.0f;
            
            // 1. Check Node-Node Collisions
            foreach (var other in graph?.Nodes ?? Enumerable.Empty<EditorNode>())
            {
                if (other == ignore || (ignoreList != null && ignoreList.Contains(other)) || other.Position.X < -10000) continue;
                Vector2 oSize = other.Size;
                if (oSize.X <= 0) oSize = new Vector2(200, 150);
                if (pos.X - margin < other.Position.X + oSize.X && pos.X + size.X + margin > other.Position.X &&
                    pos.Y - margin < other.Position.Y + oSize.Y && pos.Y + size.Y + margin > other.Position.Y)
                    return true;
            }

            // 2. Check Node-Wire Collisions (Enforce Universal Wire Avoidance)
            if (graph != null)
            {
                foreach (var other in graph.Nodes)
                {
                    if (other.Position.X < -10000) continue;
                    foreach (var pin in other.Outputs)
                    {
                        foreach (var link in pin.Links)
                        {
                            var consumer = link.End.Owner;
                            if (consumer == null || consumer.Position.X < -10000) continue;

                            // Skip if this wire is connected to the node(s) we are ignoring (e.g., our own island)
                            if (other == ignore || consumer == ignore) continue;
                            if (ignoreList != null && (ignoreList.Contains(other) || ignoreList.Contains(consumer))) continue;

                            Vector2 l1 = other.Position + GetPinOffset(other, pin);
                            Vector2 l2 = consumer.Position + GetPinOffset(consumer, link.End);
                            ExtendLine(ref l1, ref l2, 10.0f);

                            // Intersection check with 10px consistent vertical safety gutter
                            if (LineIntersectsAABB(l1, l2, pos - new Vector2(0, 10), size + new Vector2(0, 20)))
                                return true;
                        }
                    }
                }
            }

            return false;
        }

        public static void ResolveIntersectionsPass(EditorGraph graph, List<EditorNode> nodesToClean)
        {
            if (graph == null || nodesToClean.Count == 0) return;

            var globalNodes = graph.Nodes.ToList();
            var globalLinks = graph.Links.ToList();
            
            bool changed = false;
            int maxIterations = 3; // Prevent oscillating forever

            for (int iter = 0; iter < maxIterations; iter++)
            {
                changed = false;
                foreach (var node in nodesToClean)
                {
                    if (node.Position.X < -10000) continue;

                    bool hasIntersection = false;
                    foreach (var link in globalLinks)
                    {
                        if (link.Start.Owner == node || link.End.Owner == node) continue;

                        Vector2 l1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                        Vector2 l2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                        ExtendLine(ref l1, ref l2, 10f);

                        if (LineIntersectsAABB(l1, l2, node.Position - new Vector2(0, 10), node.Size + new Vector2(0, 20)))
                        {
                            hasIntersection = true;
                            break;
                        }
                    }

                    if (hasIntersection)
                    {
                        // Build context HotMap
                        var tempHotMap = new HotMap();
                        var otherNodes = globalNodes.Where(n => n != node && n.Position.X > -10000).ToList();
                        foreach (var other in otherNodes) tempHotMap.Mark(other.Position, other.Size);

                        var otherLinks = globalLinks.Where(l => l.Start.Owner != node && l.End.Owner != node && l.Start.Owner.Position.X > -10000 && l.End.Owner.Position.X > -10000).ToList();
                        foreach (var link in otherLinks)
                        {
                            Vector2 l1 = link.Start.Owner.Position + GetPinOffset(link.Start.Owner, link.Start);
                            Vector2 l2 = link.End.Owner.Position + GetPinOffset(link.End.Owner, link.End);
                            tempHotMap.AddLink(link, l1, l2);
                        }

                        Vector2 oldPos = node.Position;
                        Vector2 idealPos = node.Position;
                        node.Position = FindOptimalSpace(graph, idealPos, node.Size, idealPos, tempHotMap, new HashSet<EditorNode>(otherNodes), node);
                        
                        if (Vector2.Distance(oldPos, node.Position) > 1.0f)
                            changed = true;
                    }
                }
                if (!changed) break;
            }
        }
    }
}
