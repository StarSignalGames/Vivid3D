using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Male Human torso1 — ANSUR hourglass (X+Z) shell, curved front/back,
/// BodyParts3D-inspired pec/abs/lat/oblique bulges. Planar Hole topology.
/// </summary>
public struct V3
{
    public double X, Y, Z;
    public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double s) => new V3(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(V3 a, V3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static V3 Cross(V3 a, V3 b) => new V3(
        a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Length => Math.Sqrt(Dot(this, this));
    public V3 Normalized()
    {
        double l = Length;
        return l < 1e-12 ? new V3(0, 1, 0) : this * (1.0 / l);
    }
}

public struct Frame
{
    public V3 F, R, U;
    public static Frame From(V3 forward, V3 upHint)
    {
        var f = forward.Normalized();
        var r = V3.Cross(f, upHint).Normalized();
        var u = V3.Cross(r, f).Normalized();
        return new Frame { F = f, R = r, U = u };
    }
}

public static class Torso1Gen
{
    sealed class Vert { public V3 P, N; public double U, V; }
    sealed class Conn
    {
        public V3 Origin, Forward, Up, Right;
        public double Radius; public int Segments;
        public List<int> Ring = new List<int>();
        public List<int[]> Lip = new List<int[]>();
    }

    static readonly List<Vert> Verts = new List<Vert>();
    static readonly List<int[]> Faces = new List<int[]>();
    struct Rect { public double U0, V0, U1, V1; }

    // ANSUR II male P50 + athletic bias
    const double YNeck = 1.517, YAcromion = 1.439, YAxilla = 1.328;
    const double YChest = 1.289, YWaist = 1.055, YHip = 0.920;
    const double XShoulder = 0.250; // bideltoid/2 — arm sockets live here
    const double RNeck = 0.055, RArm = 0.050, RLeg = 0.060, Lip = 0.028;
    const int Seg = 8;

    // Half-width vs height — V-taper + hip flare (not a constant box)
    static double XAt(double y)
    {
        double ySh = 0.5 * (YAxilla + YAcromion);
        if (y <= YWaist) return Lerp(0.175, 0.138, Inv(YHip, YWaist, y));   // hip → slim waist
        if (y <= YChest) return Lerp(0.138, 0.210, Inv(YWaist, YChest, y));  // waist → ribcage
        if (y <= ySh) return Lerp(0.210, XShoulder, Inv(YChest, ySh, y));   // → shoulders
        return Lerp(XShoulder, 0.095, Inv(ySh, YNeck, y));                  // → neck
    }

    static double ZAt(double y)
    {
        // Hourglass depth: slim waist, deep chest (pecs), taper to neck/hips
        if (y <= YWaist) return Lerp(0.118, 0.092, Inv(YHip, YWaist, y));
        if (y <= YChest) return Lerp(0.092, 0.172, Inv(YWaist, YChest, y));
        double ySh = 0.5 * (YAxilla + YAcromion);
        if (y <= ySh) return Lerp(0.172, 0.125, Inv(YChest, ySh, y));
        return Lerp(0.125, 0.068, Inv(ySh, YNeck, y));
    }

    // Front curve: Z deeper at center (barrel chest), less at sides
    static double FrontZ(double x, double y)
    {
        double z = ZAt(y);
        double hw = Math.Max(1e-6, XAt(y));
        double t = Math.Min(1.0, Math.Abs(x) / hw);
        double curve = Math.Sqrt(Math.Max(0, 1.0 - t * t * 0.72));
        return z * (0.62 + 0.38 * curve);
    }
    static double BackZ(double x, double y)
    {
        double z = ZAt(y) * 0.90;
        double hw = Math.Max(1e-6, XAt(y));
        double t = Math.Min(1.0, Math.Abs(x) / hw);
        double curve = Math.Sqrt(Math.Max(0, 1.0 - t * t * 0.55));
        return -z * (0.68 + 0.32 * curve);
    }

    public static void Build(string outDir)
    {
        Verts.Clear(); Faces.Clear();
        Directory.CreateDirectory(outDir);
        double ySh = 0.5 * (YAxilla + YAcromion);
        double y0 = YHip, y1 = YWaist, y2 = YChest, y3 = YNeck;

        var uvFL = new Rect { U0 = 0.02, V0 = 0.22, U1 = 0.18, V1 = 0.58 };
        var uvFM = new Rect { U0 = 0.18, V0 = 0.22, U1 = 0.32, V1 = 0.58 };
        var uvFR = new Rect { U0 = 0.32, V0 = 0.22, U1 = 0.48, V1 = 0.58 };
        var uvFU = new Rect { U0 = 0.02, V0 = 0.60, U1 = 0.48, V1 = 0.98 };
        var uvBL = new Rect { U0 = 0.52, V0 = 0.22, U1 = 0.75, V1 = 0.58 };
        var uvBR = new Rect { U0 = 0.75, V0 = 0.22, U1 = 0.98, V1 = 0.58 };
        var uvBU = new Rect { U0 = 0.52, V0 = 0.60, U1 = 0.98, V1 = 0.98 };
        var uvSide = new Rect { U0 = 0.02, V0 = 0.02, U1 = 0.24, V1 = 0.18 };
        var uvSideU = new Rect { U0 = 0.26, V0 = 0.02, U1 = 0.48, V1 = 0.18 };
        var uvTop = new Rect { U0 = 0.52, V0 = 0.02, U1 = 0.74, V1 = 0.18 };
        var uvHipL = new Rect { U0 = 0.76, V0 = 0.02, U1 = 0.86, V1 = 0.18 };
        var uvHipR = new Rect { U0 = 0.88, V0 = 0.02, U1 = 0.98, V1 = 0.18 };

        // Front: 4 vertical strips (curved Z) so bottom splits at x=0 for hip welds
        double xM = X * 0.50;
        // hip→waist
        Bulge(P(-X, y0, +1), P(-xM, y0, +1), P(-xM, y1, +1), P(-X, y1, +1), uvFL, PecAbs);
        Bulge(P(-xM, y0, +1), P(0, y0, +1), P(0, y1, +1), P(-xM, y1, +1), uvFM, PecAbs);
        Bulge(P(0, y0, +1), P(+xM, y0, +1), P(+xM, y1, +1), P(0, y1, +1), uvFM, PecAbs);
        Bulge(P(+xM, y0, +1), P(+X, y0, +1), P(+X, y1, +1), P(+xM, y1, +1), uvFR, PecAbs);
        // waist→chest
        Bulge(P(-X, y1, +1), P(-xM, y1, +1), P(-xM, y2, +1), P(-X, y2, +1), uvFL, PecAbs);
        Bulge(P(-xM, y1, +1), P(0, y1, +1), P(0, y2, +1), P(-xM, y2, +1), uvFM, PecAbs);
        Bulge(P(0, y1, +1), P(+xM, y1, +1), P(+xM, y2, +1), P(0, y2, +1), uvFM, PecAbs);
        Bulge(P(+xM, y1, +1), P(+X, y1, +1), P(+X, y2, +1), P(+xM, y2, +1), uvFR, PecAbs);
        // upper front — bottom edge includes x=0 mid for weld to split chest
        BulgePoly(new[] {
            P(-X, y2, +1), P(-xM, y2, +1), P(0, y2, +1), P(+xM, y2, +1), P(+X, y2, +1),
            P(+X, y3, +1), P(-X, y3, +1)
        }, new V3(0, 0, 1), uvFU, PecAbs);

        // Back: split at x=0 too
        Bulge(P(0, y0, -1), P(-xM, y0, -1), P(-xM, y1, -1), P(0, y1, -1), uvBL, LatTrap);
        Bulge(P(-xM, y0, -1), P(-X, y0, -1), P(-X, y1, -1), P(-xM, y1, -1), uvBL, LatTrap);
        Bulge(P(+xM, y0, -1), P(0, y0, -1), P(0, y1, -1), P(+xM, y1, -1), uvBR, LatTrap);
        Bulge(P(+X, y0, -1), P(+xM, y0, -1), P(+xM, y1, -1), P(+X, y1, -1), uvBR, LatTrap);
        Bulge(P(0, y1, -1), P(-xM, y1, -1), P(-xM, y2, -1), P(0, y2, -1), uvBL, LatTrap);
        Bulge(P(-xM, y1, -1), P(-X, y1, -1), P(-X, y2, -1), P(-xM, y2, -1), uvBL, LatTrap);
        Bulge(P(+xM, y1, -1), P(0, y1, -1), P(0, y2, -1), P(+xM, y2, -1), uvBR, LatTrap);
        Bulge(P(+X, y1, -1), P(+xM, y1, -1), P(+xM, y2, -1), P(+X, y2, -1), uvBR, LatTrap);
        BulgePoly(new[] {
            P(+X, y2, -1), P(+xM, y2, -1), P(0, y2, -1), P(-xM, y2, -1), P(-X, y2, -1),
            P(-X, y3, -1), P(+X, y3, -1)
        }, new V3(0, 0, -1), uvBU, LatTrap);

        // Lower sides (planar ±X) hip→chest; upper sides = shoulder holes
        Bulge(
            new V3(-X, y0, FrontZ(-X, y0)), new V3(-X, y2, FrontZ(-X, y2)),
            new V3(-X, y2, BackZ(-X, y2)), new V3(-X, y0, BackZ(-X, y0)),
            uvSide, Oblique);
        Bulge(
            new V3(+X, y0, BackZ(+X, y0)), new V3(+X, y2, BackZ(+X, y2)),
            new V3(+X, y2, FrontZ(+X, y2)), new V3(+X, y0, FrontZ(+X, y0)),
            uvSide, Oblique);

        var left = Hole(new[] {
            new V3(-X, y2, FrontZ(-X, y2)), new V3(-X, y3, FrontZ(-X, y3)),
            new V3(-X, y3, BackZ(-X, y3)), new V3(-X, y2, BackZ(-X, y2))
        }, new V3(-X, ySh, 0), new V3(-1, 0, 0), new V3(0, 1, 0), RArm, uvSideU);

        var right = Hole(new[] {
            new V3(+X, y2, BackZ(+X, y2)), new V3(+X, y3, BackZ(+X, y3)),
            new V3(+X, y3, FrontZ(+X, y3)), new V3(+X, y2, FrontZ(+X, y2))
        }, new V3(+X, ySh, 0), new V3(1, 0, 0), new V3(0, 1, 0), RArm, uvSideU);

        var neck = Hole(new[] {
            new V3(-X, y3, BackZ(-X, y3)), new V3(-X, y3, FrontZ(-X, y3)),
            new V3(+X, y3, FrontZ(+X, y3)), new V3(+X, y3, BackZ(+X, y3))
        }, new V3(0, y3, 0), new V3(0, 1, 0), new V3(0, 0, 1), RNeck, uvTop);

        var hipL = Hole(new[] {
            new V3(-X, y0, FrontZ(-X, y0)), new V3(0, y0, FrontZ(0, y0)),
            new V3(0, y0, BackZ(0, y0)), new V3(-X, y0, BackZ(-X, y0))
        }, new V3(-0.086, y0, 0), new V3(0, -1, 0), new V3(0, 0, 1), RLeg, uvHipL);

        var hipR = Hole(new[] {
            new V3(0, y0, BackZ(0, y0)), new V3(+X, y0, BackZ(+X, y0)),
            new V3(+X, y0, FrontZ(+X, y0)), new V3(0, y0, FrontZ(0, y0))
        }, new V3(0.086, y0, 0), new V3(0, -1, 0), new V3(0, 0, 1), RLeg, uvHipR);

        RecalcNormals();
        int boundary = CountBoundary();
        if (boundary != 5 * Seg)
            throw new InvalidOperationException("Boundary " + boundary + " != 40\n" + string.Join("\n", DescribeBoundary()));

        CheckRing(neck, "neck"); CheckRing(left, "l"); CheckRing(right, "r");
        CheckRing(hipL, "hl"); CheckRing(hipR, "hr");

        File.WriteAllText(Path.Combine(outDir, "torso1.chunk"), ToJson(neck, left, right, hipL, hipR), Encoding.UTF8);
        WriteMaps(outDir);
        Console.WriteLine("Torso1 curved-front verts=" + Verts.Count + " faces=" + Faces.Count + " boundary=" + boundary);
    }

    static V3 P(double x, double y, int facing) =>
        new V3(x, y, facing > 0 ? FrontZ(x, y) : BackZ(x, y));

    static double PecAbs(V3 c)
    {
        double ax = Math.Abs(c.X), y = c.Y, push = 0;
        if (c.Z <= 0) return 0;
        if (y > YWaist && y < YAcromion)
        {
            double cy = Smooth(YWaist, YChest, y) * (1 - 0.35 * Smooth(YChest, YAcromion, y));
            push += 0.055 * cy * Smooth(0.03, 0.12, ax) * (1 - Smooth(0.12, 0.22, ax));
            push -= 0.022 * cy * (1 - Smooth(0, 0.035, ax));
        }
        if (y > YHip && y < YChest)
        {
            double ay = Smooth(YHip, YWaist, y) * (1 - 0.25 * Smooth(YWaist, YChest, y));
            double packs = 0.5 + 0.5 * Math.Cos((y - YWaist) * Math.PI * 6);
            push += 0.032 * ay * packs * (1 - Smooth(0, 0.1, ax));
            push -= 0.014 * ay * (1 - Smooth(0, 0.025, ax));
            push += 0.022 * ay * Smooth(0.08, 0.18, ax);
        }
        return push;
    }
    static double LatTrap(V3 c)
    {
        if (c.Z >= 0) return 0;
        double ax = Math.Abs(c.X), y = c.Y, push = 0;
        if (y > YWaist && y < YAcromion)
            push += 0.042 * Smooth(YWaist, YChest, y) * Smooth(0.04, 0.18, ax);
        if (y > YChest) push += 0.028 * Smooth(YChest, YAcromion, y) * (1 - Smooth(0, 0.1, ax));
        return push;
    }
    static double Oblique(V3 c)
    {
        double y = c.Y;
        if (y < YHip || y > YChest) return 0.012;
        return 0.014 + 0.02 * Smooth(YHip, YWaist, y) * (1 - Smooth(YWaist, YChest, y));
    }

    static void Bulge(V3 a, V3 b, V3 c, V3 d, Rect rect, Func<V3, double> bulge)
    {
        V3 outward = V3.Cross(b - a, d - a).Normalized();
        if (outward.Length < 1e-6) outward = new V3(0, 0, 1);
        // fix outward to face away from axis
        V3 mid = (a + b + c + d) * 0.25;
        if (V3.Dot(outward, new V3(mid.X, 0, mid.Z)) < 0) outward = outward * -1;

        var frame = Frame.From(outward, new V3(0, 1, 0));
        var corners = new[] { a, b, c, d };
        Extents(corners, mid, frame, out double minR, out double minU, out double spanR, out double spanU);
        int[] idx = new int[4];
        for (int i = 0; i < 4; i++)
        {
            Project(corners[i], mid, frame, minR, minU, spanR, spanU, rect, out double u, out double v);
            idx[i] = AddVert(corners[i], u, v);
        }
        V3 center = mid + outward * bulge(mid);
        Project(center, mid, frame, minR, minU, spanR, spanU, rect, out double mu, out double mv);
        int m = AddVert(center, mu, mv);
        AddTri(idx[0], idx[1], m, outward);
        AddTri(idx[1], idx[2], m, outward);
        AddTri(idx[2], idx[3], m, outward);
        AddTri(idx[3], idx[0], m, outward);
    }

    static void BulgePoly(V3[] corners, V3 outward, Rect rect, Func<V3, double> bulge)
    {
        var frame = Frame.From(outward, new V3(0, 1, 0));
        var center = new V3(0, 0, 0);
        foreach (var c in corners) center += c;
        center *= 1.0 / corners.Length;
        Extents(corners, center, frame, out double minR, out double minU, out double spanR, out double spanU);
        int[] idx = new int[corners.Length];
        for (int i = 0; i < corners.Length; i++)
        {
            Project(corners[i], center, frame, minR, minU, spanR, spanU, rect, out double u, out double v);
            idx[i] = AddVert(corners[i], u, v);
        }
        V3 mid = center + outward.Normalized() * bulge(center);
        Project(mid, center, frame, minR, minU, spanR, spanU, rect, out double mu, out double mv);
        int m = AddVert(mid, mu, mv);
        for (int i = 0; i < corners.Length; i++)
            AddTri(idx[i], idx[(i + 1) % corners.Length], m, outward);
    }

    static Conn Hole(V3[] corners, V3 origin, V3 forward, V3 upHint, double radius, Rect rect)
    {
        var frame = Frame.From(forward, upHint);
        Extents(corners, origin, frame, out double minR, out double minU, out double spanR, out double spanU);
        int[] outer = new int[4];
        for (int i = 0; i < 4; i++)
        {
            Project(corners[i], origin, frame, minR, minU, spanR, spanU, rect, out double u, out double v);
            outer[i] = AddVert(corners[i], u, v);
        }
        Array.Sort(outer, (a, b) => Angle(Verts[a].P, origin, frame).CompareTo(Angle(Verts[b].P, origin, frame)));

        int[] inner = new int[Seg];
        var ip = new V3[Seg];
        for (int i = 0; i < Seg; i++)
        {
            double t = i * 2.0 * Math.PI / Seg;
            ip[i] = origin + frame.R * (radius * Math.Cos(t)) + frame.U * (radius * Math.Sin(t));
            Project(ip[i], origin, frame, minR, minU, spanR, spanU, rect, out double u, out double v);
            inner[i] = AddVert(ip[i], u, v);
        }

        var spans = new List<int>[4];
        var seen = new bool[Seg];
        for (int s = 0; s < 4; s++)
        {
            double a0 = Angle(Verts[outer[s]].P, origin, frame);
            double a1 = Angle(Verts[outer[(s + 1) % 4]].P, origin, frame);
            double span = a1 - a0; if (span <= 0) span += Math.PI * 2;
            var list = new List<int>();
            for (int i = 0; i < Seg; i++)
            {
                double rel = Angle(ip[i], origin, frame) - a0;
                if (rel < 0) rel += Math.PI * 2;
                if (rel >= -1e-7 && rel < span - 1e-7) list.Add(i);
            }
            list.Sort((ia, ib) =>
            {
                double ra = Angle(ip[ia], origin, frame) - a0, rb = Angle(ip[ib], origin, frame) - a0;
                if (ra < 0) ra += Math.PI * 2; if (rb < 0) rb += Math.PI * 2;
                return ra.CompareTo(rb);
            });
            spans[s] = list;
            foreach (int i in list) { if (seen[i]) throw new InvalidOperationException("dup"); seen[i] = true; }
        }
        for (int i = 0; i < Seg; i++) if (!seen[i]) throw new InvalidOperationException("miss " + i);

        for (int s = 0; s < 4; s++)
        {
            int oA = outer[s], oB = outer[(s + 1) % 4];
            var chain = new List<int> { oA };
            foreach (int i in spans[s]) chain.Add(inner[i]);
            chain.Add(oB);
            for (int k = 1; k < chain.Count - 1; k++) AddTri(chain[0], chain[k], chain[k + 1], forward);
            int next = (s + 1) % 4;
            int L = spans[s].Count > 0 ? inner[spans[s][spans[s].Count - 1]] : oA;
            int R = spans[next].Count > 0 ? inner[spans[next][0]] : outer[(next + 1) % 4];
            if (L != R) AddTri(L, oB, R, forward);
        }

        int[] ext = new int[Seg];
        for (int i = 0; i < Seg; i++)
            ext[i] = AddVert(ip[i] + frame.F * Lip, Verts[inner[i]].U, Verts[inner[i]].V);

        var conn = new Conn
        {
            Origin = origin + frame.F * Lip, Forward = frame.F, Up = frame.U, Right = frame.R,
            Radius = radius, Segments = Seg
        };
        int fs = Faces.Count;
        for (int i = 0; i < Seg; i++)
        {
            int j = (i + 1) % Seg;
            var mid = (Verts[inner[i]].P + Verts[inner[j]].P + Verts[ext[i]].P + Verts[ext[j]].P) * 0.25;
            var radial = mid - origin; radial = radial - frame.F * V3.Dot(radial, frame.F);
            AddTri(inner[i], inner[j], ext[j], radial); AddTri(inner[i], ext[j], ext[i], radial);
        }
        for (int fi = fs; fi < Faces.Count; fi++) conn.Lip.Add(Faces[fi]);
        for (int i = 0; i < Seg; i++) conn.Ring.Add(ext[i]);
        return conn;
    }

    static void Project(V3 p, V3 o, Frame f, double minR, double minU, double spanR, double spanU, Rect rect, out double u, out double v)
    {
        var d = p - o;
        u = rect.U0 + (V3.Dot(d, f.R) - minR) / spanR * (rect.U1 - rect.U0);
        v = rect.V0 + (V3.Dot(d, f.U) - minU) / spanU * (rect.V1 - rect.V0);
    }
    static void Extents(V3[] c, V3 o, Frame f, out double minR, out double minU, out double spanR, out double spanU)
    {
        minR = minU = double.MaxValue; double maxR = double.MinValue, maxU = double.MinValue;
        foreach (var p in c)
        {
            var d = p - o; double r = V3.Dot(d, f.R), u = V3.Dot(d, f.U);
            if (r < minR) minR = r; if (r > maxR) maxR = r;
            if (u < minU) minU = u; if (u > maxU) maxU = u;
        }
        spanR = Math.Max(1e-6, maxR - minR); spanU = Math.Max(1e-6, maxU - minU);
    }
    static double Angle(V3 p, V3 o, Frame f)
    {
        var d = p - o;
        double ang = Math.Atan2(V3.Dot(d, f.U), V3.Dot(d, f.R));
        return ang < 0 ? ang + Math.PI * 2 : ang;
    }

    static void RecalcNormals()
    {
        foreach (var v in Verts) v.N = new V3(0, 0, 0);
        foreach (var f in Faces)
        {
            var n = V3.Cross(Verts[f[1]].P - Verts[f[0]].P, Verts[f[2]].P - Verts[f[0]].P);
            Verts[f[0]].N += n; Verts[f[1]].N += n; Verts[f[2]].N += n;
        }
        foreach (var v in Verts) v.N = v.N.Normalized();
    }

    static int AddVert(V3 p, double u, double v) { Verts.Add(new Vert { P = p, U = u, V = v }); return Verts.Count - 1; }
    static void AddTri(int a, int b, int c, V3 outward)
    {
        var n = V3.Cross(Verts[b].P - Verts[a].P, Verts[c].P - Verts[a].P);
        Faces.Add(V3.Dot(n, outward) < 0 ? new[] { a, c, b } : new[] { a, b, c });
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * (t < 0 ? 0 : t > 1 ? 1 : t);
    static double Inv(double a, double b, double v) => Math.Max(0, Math.Min(1, (v - a) / Math.Max(1e-9, b - a)));
    static double Smooth(double a, double b, double v) { double t = Inv(a, b, v); return t * t * (3 - 2 * t); }

    static string Key(V3 p) =>
        p.X.ToString("0.00000", CultureInfo.InvariantCulture) + "|" +
        p.Y.ToString("0.00000", CultureInfo.InvariantCulture) + "|" +
        p.Z.ToString("0.00000", CultureInfo.InvariantCulture);

    static int CountBoundary()
    {
        var use = new Dictionary<string, int>();
        foreach (var f in Faces)
        for (int e = 0; e < 3; e++)
        {
            string a = Key(Verts[f[e]].P), b = Key(Verts[f[(e + 1) % 3]].P);
            string k = string.CompareOrdinal(a, b) <= 0 ? a + "#" + b : b + "#" + a;
            use.TryGetValue(k, out int n); use[k] = n + 1;
        }
        int bc = 0;
        foreach (var kv in use)
        {
            if (kv.Value == 1) bc++;
            else if (kv.Value > 2) throw new InvalidOperationException("Non-manifold " + kv.Value);
        }
        return bc;
    }
    static List<string> DescribeBoundary()
    {
        var use = new Dictionary<string, int>(); var ends = new Dictionary<string, string>();
        foreach (var f in Faces)
        for (int e = 0; e < 3; e++)
        {
            string a = Key(Verts[f[e]].P), b = Key(Verts[f[(e + 1) % 3]].P);
            string k = string.CompareOrdinal(a, b) <= 0 ? a + "#" + b : b + "#" + a;
            use.TryGetValue(k, out int n); use[k] = n + 1; ends[k] = a + " -- " + b;
        }
        var lines = new List<string>();
        foreach (var kv in use) if (kv.Value == 1) lines.Add(ends[kv.Key]);
        lines.Sort(); return lines;
    }
    static void CheckRing(Conn c, string name)
    {
        for (int i = 0; i < c.Ring.Count; i++)
        {
            var d = Verts[c.Ring[i]].P - c.Origin;
            if (Math.Abs(V3.Dot(d, c.Forward)) > 1e-4) throw new InvalidOperationException(name + " plane");
            if (Math.Abs((d - c.Forward * V3.Dot(d, c.Forward)).Length - c.Radius) > 1e-4)
                throw new InvalidOperationException(name + " radius");
        }
    }

    static string F(double x) => x.ToString("0.######", CultureInfo.InvariantCulture);
    static string A3(V3 p) => "[" + F(p.X) + ", " + F(p.Y) + ", " + F(p.Z) + "]";

    static string ToJson(Conn neck, Conn left, Conn right, Conn hipL, Conn hipR)
    {
        V3 min = new V3(1e9, 1e9, 1e9), max = new V3(-1e9, -1e9, -1e9);
        foreach (var v in Verts)
        {
            min.X = Math.Min(min.X, v.P.X); min.Y = Math.Min(min.Y, v.P.Y); min.Z = Math.Min(min.Z, v.P.Z);
            max.X = Math.Max(max.X, v.P.X); max.Y = Math.Max(max.Y, v.P.Y); max.Z = Math.Max(max.Z, v.P.Z);
        }
        var sb = new StringBuilder();
        sb.AppendLine("{ \"format\": \"virtual3d.being.chunk\", \"version\": 1,");
        sb.AppendLine("  \"name\": \"torso1\", \"bodyType\": \"Male Human\", \"part\": \"Torso\", \"side\": \"Center\",");
        sb.AppendLine("  \"meta\": { \"source\": \"Curved-front ANSUR shell + BodyParts3D muscle bulges\" },");
        sb.AppendLine("  \"mesh\": { \"vertices\": [");
        for (int i = 0; i < Verts.Count; i++)
        {
            var v = Verts[i];
            sb.AppendLine("    { \"p\": " + A3(v.P) + ", \"n\": " + A3(v.N) + ", \"uv\": [" + F(v.U) + ", " + F(v.V) + "] }" + (i + 1 < Verts.Count ? "," : ""));
        }
        sb.AppendLine("  ], \"faces\": [");
        for (int i = 0; i < Faces.Count; i++)
            sb.AppendLine("    [" + Faces[i][0] + ", " + Faces[i][1] + ", " + Faces[i][2] + "]" + (i + 1 < Faces.Count ? "," : ""));
        sb.AppendLine("  ], \"bounds\": { \"min\": " + A3(min) + ", \"max\": " + A3(max) + " } },");
        sb.AppendLine("  \"material\": { \"albedo\": \"torso1_albedo.png\", \"normal\": \"torso1_normal.png\", \"roughness\": \"torso1_roughness.png\", \"metallic\": \"torso1_metallic.png\", \"ao\": \"torso1_ao.png\" },");
        sb.AppendLine("  \"connections\": [");
        W(sb, neck, "neck", "Head", "Center", false); W(sb, left, "shoulder_l", "Arms", "Left", false);
        W(sb, right, "shoulder_r", "Arms", "Right", false); W(sb, hipL, "hip_l", "Legs", "Left", false);
        W(sb, hipR, "hip_r", "Legs", "Right", true);
        sb.AppendLine("  ] }");
        return sb.ToString();
    }
    static void W(StringBuilder sb, Conn c, string id, string acc, string side, bool last)
    {
        sb.AppendLine("    { \"id\": \"" + id + "\", \"accepts\": \"" + acc + "\", \"side\": \"" + side + "\", \"role\": \"output\",");
        sb.AppendLine("      \"segments\": " + c.Segments + ", \"radius\": " + F(c.Radius) + ",");
        sb.AppendLine("      \"origin\": " + A3(c.Origin) + ", \"forward\": " + A3(c.Forward) + ", \"up\": " + A3(c.Up) + ", \"right\": " + A3(c.Right) + ",");
        sb.Append("      \"vertices\": [");
        for (int i = 0; i < c.Ring.Count; i++) sb.Append("{ \"index\": " + c.Ring[i] + ", \"p\": " + A3(Verts[c.Ring[i]].P) + "}" + (i + 1 < c.Ring.Count ? ", " : ""));
        sb.AppendLine("], \"faces\": [");
        for (int i = 0; i < c.Lip.Count; i++) sb.Append("[" + c.Lip[i][0] + "," + c.Lip[i][1] + "," + c.Lip[i][2] + "]" + (i + 1 < c.Lip.Count ? "," : ""));
        sb.AppendLine("] }" + (last ? "" : ","));
    }

    static void WriteMaps(string outDir)
    {
        const int w = 512, h = 512; var rng = new Random(5566);
        Save(Fill(w, h, (u, v) =>
        {
            double shade = 0.85 + 0.18 * v; double cx = Math.Abs(u - 0.25);
            if (u < 0.5)
            {
                shade += 0.12 * Math.Exp(-Math.Pow((cx - 0.12) / 0.07, 2)) * Smooth(0.55, 0.92, v);
                shade -= 0.08 * Math.Exp(-Math.Pow(cx / 0.028, 2)) * Smooth(0.55, 0.95, v);
                shade += 0.07 * (0.5 + 0.5 * Math.Cos(v * Math.PI * 12)) * Smooth(0.12, 0.55, v) * (1 - Smooth(0, 0.1, cx));
            }
            int n = rng.Next(-6, 7);
            return new[] { Clamp((int)(205 * shade) + n), Clamp((int)(155 * shade) + n), Clamp((int)(124 * shade) + n / 2) };
        }), Path.Combine(outDir, "torso1_albedo.png"));
        Save(Fill(w, h, (u, v) =>
        {
            double dx = u < 0.5 ? -0.5 * Math.Tanh((u - 0.25) * 14) : 0;
            double dy = u < 0.5 ? 0.25 * Math.Sin(v * Math.PI * 10) : 0;
            return new[] { Clamp((int)(128 + dx * 55)), Clamp((int)(128 + dy * 55)), 255 };
        }), Path.Combine(outDir, "torso1_normal.png"));
        Save(Fill(w, h, (u, v) => { int t = Clamp(142 - (int)(8 * v)); return new[] { t, t, t }; }), Path.Combine(outDir, "torso1_roughness.png"));
        Save(Fill(w, h, (u, v) => new[] { 6, 6, 6 }), Path.Combine(outDir, "torso1_metallic.png"));
        Save(Fill(w, h, (u, v) =>
        {
            double ao = 0.76 + 0.2 * v;
            if (u < 0.5) ao -= 0.14 * Math.Exp(-Math.Pow(Math.Abs(u - 0.25) / 0.03, 2));
            int t = Clamp((int)(ao * 255)); return new[] { t, t, t };
        }), Path.Combine(outDir, "torso1_ao.png"));
    }
    static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;
    static Bitmap Fill(int w, int h, Func<double, double, int[]> px)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
        var bytes = new byte[data.Stride * h];
        for (int y = 0; y < h; y++)
        {
            double vv = 1 - y / (double)(h - 1);
            for (int x = 0; x < w; x++)
            {
                var rgb = px(x / (double)(w - 1), vv);
                int i = y * data.Stride + x * 3;
                bytes[i] = (byte)rgb[2]; bytes[i + 1] = (byte)rgb[1]; bytes[i + 2] = (byte)rgb[0];
            }
        }
        Marshal.Copy(bytes, 0, data.Scan0, bytes.Length); bmp.UnlockBits(data); return bmp;
    }
    static void Save(Bitmap bmp, string path) { bmp.Save(path, ImageFormat.Png); bmp.Dispose(); }
}
