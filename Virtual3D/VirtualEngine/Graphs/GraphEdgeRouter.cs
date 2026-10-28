using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Shared wire routing for <see cref="IGraphEditor"/> (logic, material, post, state).
    /// Forward edges keep a horizontal cubic; reverse edges (target left of source) use a
    /// compact vertical bow instead of a wide U-turn. Parallel links fan out; optional
    /// obstacle sway nudges curves off other node cards (thoughtdag-style candidates).
    /// </summary>
    public static class GraphEdgeRouter
    {
        public enum PinSide { Left, Right, Top, Bottom }

        public readonly struct Route
        {
            public readonly Vector2 P0, C1, C2, P3;

            public Route(Vector2 p0, Vector2 c1, Vector2 c2, Vector2 p3)
            {
                P0 = p0; C1 = c1; C2 = c2; P3 = p3;
            }

            public Vector2 PointAt(float t)
            {
                float u = 1f - t;
                float a = u * u * u, b = 3f * u * u * t, c = 3f * u * t * t, d = t * t * t;
                return a * P0 + b * C1 + c * C2 + d * P3;
            }

            public Vector2 LabelPos => PointAt(0.5f);
        }

        public static PinSide SideForPin(EditorPin pin)
            => pin.ResolvedSide switch
            {
                EditorPinSide.Left => PinSide.Left,
                EditorPinSide.Right => PinSide.Right,
                EditorPinSide.Top => PinSide.Top,
                EditorPinSide.Bottom => PinSide.Bottom,
                _ => pin.IsOutput ? PinSide.Right : PinSide.Left
            };

        public static Route Compute(
            Vector2 start,
            Vector2 end,
            PinSide startSide,
            PinSide endSide,
            int parallelIndex = 0,
            int parallelCount = 1,
            float parallelSpacing = 18f,
            float reverseStub = 36f,
            IReadOnlyList<(Vector2 Min, Vector2 Max)>? obstacles = null)
        {
            float dist = Vector2.Distance(start, end);
            if (dist < 1f) dist = 1f;

            float parallelSign = ParallelSign(parallelIndex, parallelCount);
            float parallelMag = parallelSpacing * Math.Abs(parallelSign);

            // Data-flow reverse: Out(Right) → In(Left) when target is to the left
            bool reverseHorizontal = startSide == PinSide.Right && endSide == PinSide.Left && end.X + 8f < start.X;
            // State-flow reverse: Out(Bottom) → In(Top) when target is above (return to Idle)
            bool reverseVertical = startSide == PinSide.Bottom && endSide == PinSide.Top && end.Y + 8f < start.Y;

            Vector2 c1, c2;
            if (reverseHorizontal)
            {
                float stub = reverseStub;
                float bow = Math.Max(48f, Math.Abs(end.Y - start.Y) * 0.25f + 40f) + parallelMag;
                float sign = parallelSign != 0f
                    ? Math.Sign(parallelSign)
                    : (end.Y >= start.Y ? 1f : -1f);
                c1 = start + new Vector2(stub, sign * bow);
                c2 = end + new Vector2(-stub, sign * bow);
            }
            else if (reverseVertical)
            {
                // Compact horizontal bow for return edges in top-down state graphs
                float stub = reverseStub;
                float bow = Math.Max(48f, Math.Abs(end.X - start.X) * 0.25f + 40f) + parallelMag;
                float sign = parallelSign != 0f
                    ? Math.Sign(parallelSign)
                    : (end.X >= start.X ? 1f : -1f);
                c1 = start + new Vector2(sign * bow, stub);
                c2 = end + new Vector2(sign * bow, -stub);
            }
            else
            {
                float offset = MathHelper.Clamp(dist * 0.45f, 40f, 180f);
                c1 = ControlAlong(start, startSide, offset);
                c2 = ControlAlong(end, endSide, offset);

                if (parallelMag > 0.5f)
                {
                    Vector2 n = PerpUnit(start, end);
                    c1 += n * (parallelSign * parallelMag);
                    c2 += n * (parallelSign * parallelMag);
                }
            }

            var route = new Route(start, c1, c2, end);
            if (obstacles != null && obstacles.Count > 0)
                route = AvoidObstacles(route, obstacles, dist);

            return route;
        }

        /// <summary>
        /// Assign a stable parallel index for each link among those sharing the same
        /// unordered endpoint pair (so A→B and B→A get opposite bows).
        /// </summary>
        public static Dictionary<EditorLink, (int Index, int Count)> BuildParallelMap(IReadOnlyList<EditorLink> links)
        {
            var groups = new Dictionary<string, List<EditorLink>>(StringComparer.Ordinal);
            foreach (var link in links)
            {
                string a = link.Start.Owner.Id.ToString("N");
                string b = link.End.Owner.Id.ToString("N");
                string key = string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<EditorLink>();
                    groups[key] = list;
                }
                list.Add(link);
            }

            var map = new Dictionary<EditorLink, (int, int)>();
            foreach (var list in groups.Values)
            {
                // Stable order: by start name then end name.
                list.Sort((x, y) =>
                {
                    int c = string.CompareOrdinal(x.Start.Owner.Name, y.Start.Owner.Name);
                    return c != 0 ? c : string.CompareOrdinal(x.End.Owner.Name, y.End.Owner.Name);
                });
                for (int i = 0; i < list.Count; i++)
                    map[list[i]] = (i, list.Count);
            }
            return map;
        }

        private static float ParallelSign(int index, int count)
        {
            if (count <= 1) return 0f;
            // +1, -1, +2, -2, ... so A→B and B→A bow opposite sides
            int n = index / 2 + 1;
            return (index % 2 == 0) ? n : -n;
        }

        private static Vector2 ControlAlong(Vector2 pin, PinSide side, float offset)
            => side switch
            {
                PinSide.Left => pin + new Vector2(-offset, 0),
                PinSide.Right => pin + new Vector2(offset, 0),
                PinSide.Top => pin + new Vector2(0, -offset),
                _ => pin + new Vector2(0, offset)
            };

        private static Vector2 PerpUnit(Vector2 a, Vector2 b)
        {
            Vector2 d = b - a;
            float len = d.Length;
            if (len < 1e-3f) return new Vector2(0, 1);
            return new Vector2(-d.Y / len, d.X / len);
        }

        private static readonly float[] BendFactors = { 0f, 0.18f, -0.18f, 0.36f, -0.36f, 0.55f, -0.55f };

        private static Route AvoidObstacles(Route baseRoute, IReadOnlyList<(Vector2 Min, Vector2 Max)> obstacles, float dist)
        {
            Vector2 n = PerpUnit(baseRoute.P0, baseRoute.P3);
            Route best = baseRoute;
            int bestHits = CountHits(baseRoute, obstacles);
            if (bestHits == 0) return best;

            foreach (float bend in BendFactors)
            {
                if (bend == 0f) continue;
                float sway = bend * dist;
                var candidate = new Route(
                    baseRoute.P0,
                    baseRoute.C1 + n * sway,
                    baseRoute.C2 + n * sway,
                    baseRoute.P3);
                int hits = CountHits(candidate, obstacles);
                if (hits < bestHits)
                {
                    bestHits = hits;
                    best = candidate;
                    if (hits == 0) break;
                }
            }
            return best;
        }

        private static int CountHits(Route route, IReadOnlyList<(Vector2 Min, Vector2 Max)> obstacles)
        {
            const int samples = 20;
            int hits = 0;
            for (int i = 1; i < samples; i++)
            {
                Vector2 p = route.PointAt(i / (float)samples);
                for (int o = 0; o < obstacles.Count; o++)
                {
                    var (min, max) = obstacles[o];
                    if (p.X > min.X && p.X < max.X && p.Y > min.Y && p.Y < max.Y)
                    {
                        hits++;
                        break;
                    }
                }
            }
            return hits;
        }
    }
}
