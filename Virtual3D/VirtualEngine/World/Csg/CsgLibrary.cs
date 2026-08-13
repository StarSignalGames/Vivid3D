using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace Virtual3D.World.Csg
{
    /// <summary>BSP-tree constructive solid geometry (Evan Wallace / CSG.Sharp algorithm).</summary>
    internal static class CsgLibrary
    {
        private const float Epsilon = 1e-5f;

        internal sealed class CsgVertex
        {
            public Vector3 Pos;
            public Vector3 Normal;

            public CsgVertex(Vector3 pos, Vector3 normal)
            {
                Pos = pos;
                Normal = normal;
            }

            public CsgVertex Clone() => new CsgVertex(Pos, Normal);

            public void Flip() => Normal = -Normal;

            public CsgVertex Interpolate(CsgVertex other, float t) =>
                new CsgVertex(
                    Pos + (other.Pos - Pos) * t,
                    (Normal + (other.Normal - Normal) * t).Normalized());
        }

        internal sealed class CsgPlane
        {
            public Vector3 Normal;
            public float W;

            public CsgPlane(Vector3 normal, float w)
            {
                Normal = normal;
                W = w;
            }

            public static CsgPlane FromPoints(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).Normalized();
                return new CsgPlane(n, Vector3.Dot(n, a));
            }

            public CsgPlane Clone() => new CsgPlane(Normal, W);

            public void Flip()
            {
                Normal = -Normal;
                W = -W;
            }

            public void SplitPolygon(
                CsgPolygon polygon,
                List<CsgPolygon> coplanarFront,
                List<CsgPolygon> coplanarBack,
                List<CsgPolygon> front,
                List<CsgPolygon> back)
            {
                const int Coplanar = 0;
                const int Front = 1;
                const int Back = 2;
                const int Spanning = 3;

                int polygonType = 0;
                var types = new int[polygon.Vertices.Length];
                for (int i = 0; i < polygon.Vertices.Length; i++)
                {
                    float t = Vector3.Dot(Normal, polygon.Vertices[i].Pos) - W;
                    int type = t < -Epsilon ? Back : t > Epsilon ? Front : Coplanar;
                    polygonType |= type;
                    types[i] = type;
                }

                switch (polygonType)
                {
                    case Coplanar:
                        (Vector3.Dot(Normal, polygon.Plane.Normal) > 0 ? coplanarFront : coplanarBack).Add(polygon);
                        break;
                    case Front:
                        front.Add(polygon);
                        break;
                    case Back:
                        back.Add(polygon);
                        break;
                    default:
                        var f = new List<CsgVertex>();
                        var b = new List<CsgVertex>();
                        for (int i = 0; i < polygon.Vertices.Length; i++)
                        {
                            int j = (i + 1) % polygon.Vertices.Length;
                            int ti = types[i];
                            int tj = types[j];
                            CsgVertex vi = polygon.Vertices[i];
                            CsgVertex vj = polygon.Vertices[j];
                            if (ti != Back) f.Add(vi);
                            if (ti != Front) b.Add(ti != Back ? vi : vi.Clone());
                            if ((ti | tj) == Spanning)
                            {
                                float denom = Vector3.Dot(Normal, vj.Pos - vi.Pos);
                                float t = Math.Abs(denom) > Epsilon
                                    ? (W - Vector3.Dot(Normal, vi.Pos)) / denom
                                    : 0.5f;
                                CsgVertex v = vi.Interpolate(vj, t);
                                f.Add(v);
                                b.Add(v.Clone());
                            }
                        }

                        if (f.Count >= 3) front.Add(new CsgPolygon(f.ToArray()));
                        if (b.Count >= 3) back.Add(new CsgPolygon(b.ToArray()));
                        break;
                }
            }
        }

        internal sealed class CsgPolygon
        {
            public CsgVertex[] Vertices;
            public CsgPlane Plane;

            public CsgPolygon(CsgVertex[] vertices)
            {
                Vertices = vertices;
                Plane = CsgPlane.FromPoints(vertices[0].Pos, vertices[1].Pos, vertices[2].Pos);
            }

            public CsgPolygon Clone() => new CsgPolygon(Vertices.Select(v => v.Clone()).ToArray());

            public void Flip()
            {
                Array.Reverse(Vertices);
                foreach (var v in Vertices) v.Flip();
                Plane.Flip();
            }
        }

        internal sealed class CsgNode
        {
            private CsgPlane? _plane;
            private CsgNode? _front;
            private CsgNode? _back;
            private readonly List<CsgPolygon> _polygons = new();

            public CsgNode() { }

            public CsgNode(IEnumerable<CsgPolygon> polygons) : this()
            {
                var list = polygons.ToList();
                if (list.Count > 0) Build(list);
            }

            public CsgNode? Clone()
            {
                var node = new CsgNode();
                node._plane = _plane?.Clone();
                node._front = _front?.Clone();
                node._back = _back?.Clone();
                node._polygons.AddRange(_polygons.Select(p => p.Clone()));
                return node;
            }

            public void Invert()
            {
                foreach (var poly in _polygons) poly.Flip();
                _plane?.Flip();
                _front?.Invert();
                _back?.Invert();
                (_front, _back) = (_back, _front);
            }

            public List<CsgPolygon> ClipPolygons(IEnumerable<CsgPolygon> polygons)
            {
                if (_plane == null) return polygons.Select(p => p.Clone()).ToList();

                var front = new List<CsgPolygon>();
                var back = new List<CsgPolygon>();
                foreach (var poly in polygons)
                    _plane.SplitPolygon(poly, front, back, front, back);

                if (_front != null) front = _front.ClipPolygons(front);
                if (_back != null) back = _back.ClipPolygons(back);
                else back.Clear();

                front.AddRange(back);
                return front;
            }

            public void ClipTo(CsgNode other)
            {
                var clipped = other.ClipPolygons(_polygons);
                _polygons.Clear();
                _polygons.AddRange(clipped);
                _front?.ClipTo(other);
                _back?.ClipTo(other);
            }

            public List<CsgPolygon> AllPolygons()
            {
                var polygons = _polygons.Select(p => p.Clone()).ToList();
                if (_front != null) polygons.AddRange(_front.AllPolygons());
                if (_back != null) polygons.AddRange(_back.AllPolygons());
                return polygons;
            }

            public void Build(IList<CsgPolygon> polygons)
            {
                if (polygons.Count == 0) return;
                if (_plane == null) _plane = polygons[0].Plane.Clone();

                var front = new List<CsgPolygon>();
                var back = new List<CsgPolygon>();
                foreach (var poly in polygons)
                    _plane.SplitPolygon(poly, _polygons, _polygons, front, back);

                if (front.Count > 0)
                {
                    _front ??= new CsgNode();
                    _front.Build(front);
                }

                if (back.Count > 0)
                {
                    _back ??= new CsgNode();
                    _back.Build(back);
                }
            }
        }

        internal sealed class CsgSolid
        {
            private List<CsgPolygon> _polygons = new();

            public static CsgSolid FromPolygons(IEnumerable<CsgPolygon> polygons) =>
                new CsgSolid { _polygons = polygons.Select(p => p.Clone()).ToList() };

            public CsgSolid Clone() => FromPolygons(_polygons);

            public CsgSolid MergeUnion(CsgSolid other)
            {
                var a = new CsgNode(Clone()._polygons);
                var b = new CsgNode(other.Clone()._polygons);
                a.ClipTo(b);
                b.ClipTo(a);
                b.Invert();
                b.ClipTo(a);
                b.Invert();
                a.Build(b.AllPolygons());
                return FromPolygons(a.AllPolygons());
            }

            public CsgSolid Subtract(CsgSolid other)
            {
                var a = new CsgNode(Clone()._polygons);
                var b = new CsgNode(other.Clone()._polygons);
                a.Invert();
                a.ClipTo(b);
                b.ClipTo(a);
                b.Invert();
                b.ClipTo(a);
                b.Invert();
                a.Build(b.AllPolygons());
                a.Invert();
                return FromPolygons(a.AllPolygons());
            }

            public CsgSolid MergeIntersect(CsgSolid other)
            {
                var a = new CsgNode(Clone()._polygons);
                var b = new CsgNode(other.Clone()._polygons);
                a.Invert();
                b.ClipTo(a);
                b.Invert();
                a.ClipTo(b);
                b.ClipTo(a);
                a.Build(b.AllPolygons());
                a.Invert();
                return FromPolygons(a.AllPolygons());
            }

            public List<CsgPolygon> ToPolygons() => _polygons.Select(p => p.Clone()).ToList();
        }
    }
}
