using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Terrain brush gizmo — a sci-fi broken-ring indicator that wraps the terrain surface,
    /// centred on the mouse world-hit position.
    ///
    /// Design:
    ///   • Four arc segments (each 70°) with 20° gaps at N / S / E / W.
    ///   • A radial tick mark at each cardinal gap (points inward).
    ///   • A small central dot.
    ///   • A ghost outer ring slightly larger than the brush radius.
    ///   • All geometry conforms to terrain height via <see cref="TerrainData.GetHeightAtWorld"/>.
    ///   • Colour: electric cyan; brightness encodes brush strength.
    /// </summary>
    public class TerrainBrushGizmo : GizmoBase
    {
        // ── geometry constants ────────────────────────────────────────────────
        private const int   ArcSegments  = 44;      // vertices per 70° arc
        private const float RingHalfFrac = 0.058f;  // ring half-width / radius  (was 0.022 — thicker)
        private const float TickOutFrac  = 0.22f;   // how far tick extends past outer ring
        private const float TickInFrac   = 0.18f;   // how far tick extends inside inner ring
        private const float TickHalfW    = 0.032f;  // tick half-width / radius  (was 0.016 — thicker)
        private const float DotFrac      = 0.07f;   // central dot radius / brush radius
        private const int   DotSegs      = 16;
        private const float GhostScale   = 1.12f;   // ghost ring radius / main radius
        private const float GhostFrac    = 0.022f;  // ghost ring half-width / ghost radius (was 0.008)
        private const float HeightBias   = 0.12f;   // metres above terrain surface

        private GraphNode? _ringNode;
        private Mesh?      _ringMesh;
        private Vector3    _center    = Vector3.Zero;
        private float      _lastRadius   = -1f;
        private float      _lastStrength = -1f;
        private bool       _meshDirty    = true;

        public override bool IsDragging => false;

        // ── public API ────────────────────────────────────────────────────────

        public Vector3 Center
        {
            get => _center;
            set
            {
                if ((_center - value).LengthSquared > 1e-6f)
                {
                    _center   = value;
                    _meshDirty = true;
                }
            }
        }

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos,
                                         CameraComponent camera, Vector2 viewportSize) => false;
        public override void OnMouseMove(Vector2 mousePos, Vector2 delta,
                                         CameraComponent camera, Vector2 viewportSize) { }
        public override void OnMouseUp(MouseButton button) { }

        public override void Render(GameRenderer renderer, CameraComponent camera)
        {
            var terrain = EditorGlobals.ActiveTerrain;
            if (terrain == null || EditorGlobals.CurrentEditorMode != EditorMode.Terrain)
                return;

            float radius   = EditorGlobals.TerrainBrushRadius;
            float strength = EditorGlobals.TerrainBrushStrength;

            if (_meshDirty
                || MathF.Abs(radius   - _lastRadius)   > 0.01f
                || MathF.Abs(strength - _lastStrength) > 0.001f)
            {
                RebuildMesh(terrain, radius, strength);
                _lastRadius   = radius;
                _lastStrength = strength;
                _meshDirty    = false;
            }

            if (_ringNode == null) return;

            // Vertices are relative to _center; place the node at world _center.
            _ringNode.LocalPosition = _center;
            _ringNode.LocalRotation = Matrix4.Identity;
            _ringNode.UpdateWorldTransform(Matrix4.Identity);

            if (EditorGlobals.CurrentGraph != null
                && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(_ringNode))
            {
                EditorGlobals.CurrentGraph.GizmoRoots.Add(_ringNode);
            }
        }

        public void Remove()
        {
            if (_ringNode != null)
                EditorGlobals.CurrentGraph?.GizmoRoots.Remove(_ringNode);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Mesh building — all positions are LOCAL (relative to _center)
        // ─────────────────────────────────────────────────────────────────────

        private void RebuildMesh(TerrainData terrain, float radius, float strength)
        {
            // Brightness 0.50 → 1.0 driven by brush strength (higher minimum so it's
            // always clearly visible even at very low strength values).
            float bright = Math.Clamp(0.50f + strength * 0.50f, 0.40f, 1.0f);

            var colMain  = new Vector4(0.15f * bright, 0.92f * bright, 1.00f * bright, 0.97f); // electric cyan
            var colTick  = new Vector4(bright,          bright,          bright,          1.00f); // white
            var colDot   = new Vector4(0.55f * bright, 1.00f * bright, 1.00f * bright, 1.00f);  // bright cyan-white
            var colGhost = new Vector4(0.10f,           0.50f,           0.80f,           0.35f); // dim blue ghost

            var verts = new List<Vertex>(1200);
            var inds  = new List<uint>(2400);

            float outerR = radius;
            float innerR = radius - radius * RingHalfFrac * 2f;

            // ── 1. Main arcs (4 × 70°, gaps centred at 0°/90°/180°/270°) ─────
            //   Arc spans: [10°→80°], [100°→170°], [190°→260°], [280°→350°]
            float[] arcStarts = { 10f, 100f, 190f, 280f };
            foreach (float startDeg in arcStarts)
                AddArc(verts, inds, terrain, _center, outerR, innerR,
                       startDeg, 70f, ArcSegments, colMain);

            // ── 2. Cardinal tick marks (at 0°, 90°, 180°, 270°) ──────────────
            for (int i = 0; i < 4; i++)
                AddTickMark(verts, inds, terrain, _center, radius, i * 90f, colTick);

            // ── 3. Central dot ────────────────────────────────────────────────
            float dotR = radius * DotFrac;
            float dotY = terrain.GetHeightAtWorld(_center.X, _center.Z) - _center.Y + HeightBias;
            AddDisk(verts, inds, dotY, dotR, DotSegs, colDot);

            // ── 4. Ghost outer ring (4 arcs, same gaps, thinner, lower alpha) ─
            float ghostR  = radius * GhostScale;
            float ghostI  = ghostR - ghostR * GhostFrac * 2f;
            foreach (float startDeg in arcStarts)
                AddArc(verts, inds, terrain, _center, ghostR, ghostI,
                       startDeg, 70f, ArcSegments / 2, colGhost);

            // ── Upload ────────────────────────────────────────────────────────
            _ringMesh?.Dispose();
            _ringMesh = new Mesh(verts.ToArray(), inds.ToArray());

            if (_ringNode == null)
                _ringNode = new GraphNode { Name = "TerrainBrushGizmo" };
            else
            {
                var old = _ringNode.GetComponent<StaticMeshComponent>();
                if (old != null) _ringNode.RemoveComponent(old);
            }

            var smc = _ringNode.AddComponent<StaticMeshComponent>();
            smc.Mesh     = _ringMesh;
            smc.Material = new MaterialSimple { Color = colMain };
        }

        // ── Arc ring strip (terrain-conforming) ──────────────────────────────

        private static void AddArc(
            List<Vertex> verts, List<uint> inds,
            TerrainData terrain, Vector3 center,
            float outerR, float innerR,
            float startDeg, float spanDeg, int segs,
            Vector4 col)
        {
            var  up      = Vector3.UnitY;
            uint baseIdx = (uint)verts.Count;

            for (int i = 0; i <= segs; i++)
            {
                float angle = MathHelper.DegreesToRadians(startDeg + (float)i / segs * spanDeg);
                float cos   = MathF.Cos(angle);
                float sin   = MathF.Sin(angle);

                float oxLocal = cos * outerR;
                float ozLocal = sin * outerR;
                float ixLocal = cos * innerR;
                float izLocal = sin * innerR;

                // Height is LOCAL (relative to center.Y)
                float oy = terrain.GetHeightAtWorld(center.X + oxLocal, center.Z + ozLocal) - center.Y + HeightBias;
                float iy = terrain.GetHeightAtWorld(center.X + ixLocal, center.Z + izLocal) - center.Y + HeightBias;

                verts.Add(new Vertex(new Vector3(oxLocal, oy, ozLocal), up, Vector2.Zero, up, col));
                verts.Add(new Vertex(new Vector3(ixLocal, iy, izLocal), up, Vector2.Zero, up, col));
            }

            for (int i = 0; i < segs; i++)
            {
                uint o0 = baseIdx + (uint)(i * 2);
                uint i0 = baseIdx + (uint)(i * 2 + 1);
                uint o1 = baseIdx + (uint)((i + 1) * 2);
                uint i1 = baseIdx + (uint)((i + 1) * 2 + 1);

                inds.Add(o0); inds.Add(i0); inds.Add(o1);
                inds.Add(o1); inds.Add(i0); inds.Add(i1);
            }
        }

        // ── Cardinal tick mark (radial rectangle pointing inward) ────────────

        private static void AddTickMark(
            List<Vertex> verts, List<uint> inds,
            TerrainData terrain, Vector3 center,
            float radius, float angleDeg,
            Vector4 col)
        {
            float angle    = MathHelper.DegreesToRadians(angleDeg);
            float cos      = MathF.Cos(angle);
            float sin      = MathF.Sin(angle);
            float perpCos  = -sin;   // perpendicular direction
            float perpSin  =  cos;

            float halfW  = radius * TickHalfW;
            float rOuter = radius * (1f + TickOutFrac);   // extends past outer ring
            float rInner = radius * (1f - TickInFrac);    // extends into inner ring

            var  up    = Vector3.UnitY;
            uint base0 = (uint)verts.Count;

            // Rectangle corners: outerLeft, outerRight, innerLeft, innerRight
            (float wx, float wz)[] corners =
            {
                (cos * rOuter + perpCos *  halfW, sin * rOuter + perpSin *  halfW),
                (cos * rOuter + perpCos * -halfW, sin * rOuter + perpSin * -halfW),
                (cos * rInner + perpCos *  halfW, sin * rInner + perpSin *  halfW),
                (cos * rInner + perpCos * -halfW, sin * rInner + perpSin * -halfW),
            };

            foreach (var (wx, wz) in corners)
            {
                float wy = terrain.GetHeightAtWorld(center.X + wx, center.Z + wz) - center.Y + HeightBias;
                verts.Add(new Vertex(new Vector3(wx, wy, wz), up, Vector2.Zero, up, col));
            }

            // Two triangles for the quad
            inds.Add(base0 + 0); inds.Add(base0 + 1); inds.Add(base0 + 2);
            inds.Add(base0 + 2); inds.Add(base0 + 1); inds.Add(base0 + 3);
        }

        // ── Central disk ─────────────────────────────────────────────────────

        private static void AddDisk(
            List<Vertex> verts, List<uint> inds,
            float localY, float radius, int segs,
            Vector4 col)
        {
            var  up  = Vector3.UnitY;
            uint hub = (uint)verts.Count;

            verts.Add(new Vertex(new Vector3(0f, localY, 0f), up, Vector2.Zero, up, col));

            for (int i = 0; i < segs; i++)
            {
                float angle = (float)i / segs * MathF.PI * 2f;
                float x     = MathF.Cos(angle) * radius;
                float z     = MathF.Sin(angle) * radius;
                verts.Add(new Vertex(new Vector3(x, localY, z), up, Vector2.Zero, up, col));
            }

            for (int i = 0; i < segs; i++)
            {
                uint a = hub + 1 + (uint)i;
                uint b = hub + 1 + (uint)((i + 1) % segs);
                inds.Add(hub); inds.Add(a); inds.Add(b);
            }
        }
    }
}
