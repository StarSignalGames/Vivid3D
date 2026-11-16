using System;
using System.Collections;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Vivid3D.World
{
    /// <summary>A round obstacle on the XZ plane (centre and radius in world units).</summary>
    public readonly struct PathCircle
    {
        public readonly float X;
        public readonly float Z;
        public readonly float Radius;

        public PathCircle(float x, float z, float radius)
        {
            X = x;
            Z = z;
            Radius = radius;
        }
    }

    /// <summary>
    /// Open-space path finding for top-down games (spaceships, boats): no nav mesh, no agent. Give it a start, a goal
    /// and the things in the way; it returns the list of points to fly through (the goal is always last).
    ///
    /// Method: every obstacle becomes a circle on the XZ plane, grown by the mover's radius plus a clearance. A
    /// visibility graph is built over the start, the goal and a ring of points around each grown circle, and A*
    /// finds the shortest route through it (the standard exact method for any-angle paths among round obstacles).
    /// A straight line is checked first: with nothing in the way the result is just the goal.
    ///
    /// Usage (works from Resonance scripts too):
    ///   var points = PathFinder.FindPath(from, to, radius, nodes);        // nodes: any list of GraphNodes
    ///   var points = PathFinder.FindPathAroundCircles(from, to, radius, circles);
    /// An obstacle that contains the goal is ignored (a goal on a planet). One that contains the start only in its
    /// clearance band is kept (shrunk to the start), so re-planning from beside a planet still goes round it; one
    /// whose real body holds the start (a ship's own bounds) is ignored. No route = an empty list, never a straight
    /// line through an obstacle. <see cref="PathBlocked"/> checks a finished path against the real bodies.
    /// </summary>
    public static class PathFinder
    {
        /// <summary>Extra gap kept between the mover's edge and an obstacle's edge, world units.</summary>
        public static float Clearance { get; set; } = 4f;

        /// <summary>Points per obstacle ring. More = rounder detours, slower search.</summary>
        public static int RingPoints { get; set; } = 12;

        /// <summary>Obstacles considered per search (nearest to the straight line first).</summary>
        public static int MaxObstacles { get; set; } = 40;

        /// <summary>
        /// Path from <paramref name="start"/> to <paramref name="goal"/> around <paramref name="obstacles"/>
        /// (a list of GraphNodes; anything else in it is skipped). <paramref name="moverRadius"/> is the mover's own
        /// radius. Heights: intermediate points use the start's Y, the last point is the goal as given.
        /// </summary>
        public static List<Vector3> FindPath(Vector3 start, Vector3 goal, float moverRadius, IEnumerable? obstacles)
        {
            return Solve(start, goal, moverRadius, CirclesFrom(obstacles));
        }

        private static List<PathCircle> CirclesFrom(IEnumerable? obstacles)
        {
            var circles = new List<PathCircle>();
            if (obstacles != null)
            {
                foreach (object? o in obstacles)
                {
                    if (o is not GraphNode node)
                        continue;
                    // Top-down radius (X/Z half-extent): the 3D bounding sphere is far too big for a planet seen from above.
                    // Body radius: a planet's own mesh (what its Jolt sphere is built from), not its glow corona child.
                    float r = CurrentScene.NodeBodyRadiusXZ(node);
                    if (r <= 0f)
                        continue;
                    Vector3 c = CurrentScene.NodeWorldCenter(node);
                    circles.Add(new PathCircle(c.X, c.Z, r));
                }
            }
            return circles;
        }

        /// <summary>
        /// True when <paramref name="point"/> lies inside any obstacle's real radius plus <paramref name="margin"/>
        /// (the mover's radius, so a mover going there would touch the body). Use it to refuse a goal that is
        /// on or in a planet.
        /// </summary>
        public static bool PointInsideObstacle(Vector3 point, float margin, IEnumerable? obstacles)
        {
            float m = Math.Max(0f, margin);
            foreach (var c in CirclesFrom(obstacles))
                if (Dist(point.X, point.Z, c.X, c.Z) < c.Radius + m)
                    return true;
            return false;
        }

        /// <summary>
        /// Jolt check of a finished path: true when flying start -> points[0] -> points[1] ... would hit any physics
        /// body. Each segment is raycast down the middle and along both sides, <paramref name="moverRadius"/> out,
        /// so the mover's width counts. <paramref name="ignoreNodes"/> (the mover itself) are not hit. Needs Play
        /// (bodies exist); without a physics system it reports false.
        /// </summary>
        public static bool PathBlockedByPhysics(Vector3 start, IEnumerable? points, float moverRadius, IEnumerable? ignoreNodes)
        {
            if (points == null)
                return false;
            var ignore = new List<GraphNode>();
            if (ignoreNodes != null)
            {
                foreach (object? o in ignoreNodes)
                {
                    if (o is not GraphNode g)
                        continue;
                    ignore.Add(g);
                    // A script's `this` is not guaranteed to be the very object the physics filter compares
                    // against (it matches by reference), so also add the scene node with the same StableId.
                    string id = g.StableId;
                    if (!string.IsNullOrEmpty(id))
                        foreach (GameNode n in CurrentScene.AllGameNodes())
                            if (n.StableId == id && !ReferenceEquals(n, g))
                                ignore.Add(n);
                }
            }

            float side = Math.Max(0f, moverRadius);
            Vector3 a = start;
            foreach (object? o in points)
            {
                if (o is not Vector3 p)
                    continue;
                Vector3 b = new Vector3(p.X, start.Y, p.Z);
                Vector3 d = b - a;
                float len = d.Length;
                if (len > 1e-3f)
                {
                    Vector3 perp = new Vector3(-d.Z, 0f, d.X) / len * side;
                    if (CurrentScene.RayCast(a, b, ignore).Hit
                        || CurrentScene.RayCast(a + perp, b + perp, ignore).Hit
                        || CurrentScene.RayCast(a - perp, b - perp, ignore).Hit)
                        return true;
                }
                a = b;
            }
            return false;
        }

        /// <summary>
        /// True when flying start -> points[0] -> points[1] ... cuts through the body of any obstacle (its real
        /// radius, not the grown one). A body that already holds the start (the mover's own bounds, or a mover
        /// sitting in it) or the goal (the last point) is not counted. Use it to reject a freshly planned path.
        /// <paramref name="points"/> are the waypoints (Vector3s; anything else in the list is skipped).
        /// </summary>
        public static bool PathBlocked(Vector3 start, IEnumerable? points, IEnumerable? obstacles)
        {
            if (points == null)
                return false;
            var pts = new List<Vector3>();
            foreach (object? o in points)
                if (o is Vector3 v)
                    pts.Add(v);
            if (pts.Count == 0)
                return false;

            Vector3 goal = pts[pts.Count - 1];
            float ax = start.X, az = start.Z;
            var circles = CirclesFrom(obstacles);
            foreach (Vector3 p in pts)
            {
                foreach (var c in circles)
                {
                    if (Dist(start.X, start.Z, c.X, c.Z) <= c.Radius || Dist(goal.X, goal.Z, c.X, c.Z) <= c.Radius)
                        continue;
                    if (DistToSegment(c.X, c.Z, ax, az, p.X, p.Z) < c.Radius * 0.98f)
                        return true;
                }
                ax = p.X;
                az = p.Z;
            }
            return false;
        }

        /// <summary>Same as <see cref="FindPath"/> for plain circles (x, z, radius) instead of scene nodes.</summary>
        public static List<Vector3> FindPathAroundCircles(Vector3 start, Vector3 goal, float moverRadius, IList<PathCircle> circles) =>
            Solve(start, goal, moverRadius, circles);

        // ------------------------------------------------------------------ solver

        private static List<Vector3> Solve(Vector3 start, Vector3 goal, float moverRadius, IList<PathCircle> input)
        {
            var result = new List<Vector3>();
            float sx = start.X, sz = start.Z, gx = goal.X, gz = goal.Z;

            // Grow each obstacle. One that holds the goal is dropped (a goal on a planet). One that holds the start
            // only inside its clearance band (the mover drifted close while flying round it, as happens on every
            // re-plan) is KEPT with its ring shrunk to the start's distance, so the plan still goes round it instead
            // of straight through. Only a start inside the body itself drops the obstacle.
            float grow = Math.Max(0f, moverRadius) + Math.Max(0f, Clearance);
            var rings = new List<PathCircle>();
            foreach (var c in input)
            {
                float r = c.Radius + grow;
                if (Dist(gx, gz, c.X, c.Z) < r)
                    continue;
                float ds = Dist(sx, sz, c.X, c.Z);
                if (ds < r)
                {
                    if (ds <= c.Radius)
                        continue;
                    r = Math.Max(c.Radius, ds * 0.995f);
                }
                rings.Add(new PathCircle(c.X, c.Z, r));
            }

            if (rings.Count == 0 || Clear(sx, sz, gx, gz, rings))
            {
                result.Add(goal);
                return result;
            }

            // Keep the obstacles nearest to the straight line (a long list would make the graph huge).
            if (rings.Count > MaxObstacles)
            {
                rings.Sort((a, b) => DistToSegment(a.X, a.Z, sx, sz, gx, gz).CompareTo(DistToSegment(b.X, b.Z, sx, sz, gx, gz)));
                rings.RemoveRange(MaxObstacles, rings.Count - MaxObstacles);
            }

            // Graph nodes: 0 = start, 1 = goal, then RingPoints per obstacle on a polygon that circumscribes the
            // circle, so every polygon edge touches the circle from outside (edge hugging is never "inside").
            int n = Math.Max(6, RingPoints);
            float cosHalf = MathF.Cos(MathF.PI / n);
            var px = new List<float> { sx, gx };
            var pz = new List<float> { sz, gz };
            for (int k = 0; k < rings.Count; k++)
            {
                var c = rings[k];
                float rr = c.Radius / cosHalf * 1.002f;
                for (int i = 0; i < n; i++)
                {
                    float a = MathF.PI * 2f * i / n;
                    float x = c.X + MathF.Cos(a) * rr;
                    float z = c.Z + MathF.Sin(a) * rr;
                    if (InsideAny(x, z, rings, k))
                        continue;   // this point lies inside a neighbouring (overlapping) obstacle
                    px.Add(x);
                    pz.Add(z);
                }
            }

            int count = px.Count;
            var g = new float[count];
            var from = new int[count];
            var closed = new bool[count];
            for (int i = 0; i < count; i++)
            {
                g[i] = float.MaxValue;
                from[i] = -1;
            }
            g[0] = 0f;

            var open = new PriorityQueue<int, float>();
            open.Enqueue(0, Dist(sx, sz, gx, gz));

            bool found = false;
            while (open.TryDequeue(out int u, out _))
            {
                if (closed[u])
                    continue;
                closed[u] = true;
                if (u == 1)
                {
                    found = true;
                    break;
                }

                // Edges are tested lazily: only nodes the search actually reaches pay for visibility checks.
                for (int v = 0; v < count; v++)
                {
                    if (v == u || closed[v] || v == 0)
                        continue;
                    float d = Dist(px[u], pz[u], px[v], pz[v]);
                    float ng = g[u] + d;
                    if (ng >= g[v])
                        continue;
                    if (!Clear(px[u], pz[u], px[v], pz[v], rings))
                        continue;
                    g[v] = ng;
                    from[v] = u;
                    open.Enqueue(v, ng + Dist(px[v], pz[v], gx, gz));
                }
            }

            if (!found)
            {
                // No route (e.g. fully walled in): return nothing. The straight line would cut through an obstacle,
                // which is never a valid path; callers treat an empty result as "no path".
                return result;
            }

            var chain = new List<int>();
            for (int at = 1; at != -1; at = from[at])
                chain.Add(at);
            chain.Reverse();   // start ... goal

            // String pulling: drop any point the previous kept point can already see past.
            var kept = new List<int> { chain[0] };
            int anchor = 0;
            for (int i = 2; i < chain.Count; i++)
            {
                if (!Clear(px[chain[anchor]], pz[chain[anchor]], px[chain[i]], pz[chain[i]], rings))
                {
                    kept.Add(chain[i - 1]);
                    anchor = i - 1;
                }
            }
            kept.Add(chain[^1]);

            for (int i = 1; i < kept.Count; i++)
            {
                int id = kept[i];
                result.Add(id == 1 ? goal : new Vector3(px[id], start.Y, pz[id]));
            }
            return result;
        }

        // ------------------------------------------------------------------ geometry

        private static float Dist(float ax, float az, float bx, float bz)
        {
            float dx = ax - bx, dz = az - bz;
            return MathF.Sqrt(dx * dx + dz * dz);
        }

        private static bool InsideAny(float x, float z, List<PathCircle> rings, int skip)
        {
            for (int i = 0; i < rings.Count; i++)
            {
                if (i == skip)
                    continue;
                if (Dist(x, z, rings[i].X, rings[i].Z) < rings[i].Radius * 0.999f)
                    return true;
            }
            return false;
        }

        private static float DistToSegment(float cx, float cz, float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az;
            float len2 = dx * dx + dz * dz;
            float t = len2 < 1e-9f ? 0f : Math.Clamp(((cx - ax) * dx + (cz - az) * dz) / len2, 0f, 1f);
            return Dist(cx, cz, ax + dx * t, az + dz * t);
        }

        /// <summary>True when the segment A-B stays outside every ring (touching the edge is allowed).</summary>
        private static bool Clear(float ax, float az, float bx, float bz, List<PathCircle> rings)
        {
            for (int i = 0; i < rings.Count; i++)
            {
                var c = rings[i];
                if (DistToSegment(c.X, c.Z, ax, az, bx, bz) < c.Radius * 0.995f)
                    return false;
            }
            return true;
        }
    }
}
