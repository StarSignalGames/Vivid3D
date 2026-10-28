using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.AI;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Unity/Gridline-inspired state machine look: orthogonal H/V wires with filleted corners,
    /// bus-style bundling (shared corridors that diverge at targets), subtle grid, state cards.
    /// </summary>
    public sealed class StateGraphVisualStyle : IGraphVisualStyle
    {
        public static readonly StateGraphVisualStyle Instance = new();

        public Vector4 CanvasBackground { get; set; } = new(0.12f, 0.13f, 0.15f, 1f);
        /// <summary>Only used for rare same-pair reverse fans; forward wires prefer bus merge.</summary>
        public float WireParallelSpacing { get; set; } = 14f;
        public bool WireObstacleAvoidance { get; set; } = true;
        public float CornerRadius { get; set; } = 10f;
        public float Stub { get; set; } = 28f;
        /// <summary>Snap shared H/V runways onto this grid so near-parallel wires become one.</summary>
        public float BusChannelSpacing { get; set; } = 20f;
        /// <summary>Raw midpoints within this distance join the same bus channel.</summary>
        public float BusMergeDistance { get; set; } = 36f;
        public Vector4 WireColor { get; set; } = new(0.72f, 0.76f, 0.82f, 1f);

        public void DrawBackground(Draw2D renderer, Vector2 canvasSize, Vector2 viewOffset)
        {
            renderer.DrawRect(Vector2.Zero, canvasSize, CanvasBackground, null);

            // Soft major/minor grid (stays put under pan via viewOffset)
            var minor = new Vector4(1f, 1f, 1f, 0.035f);
            var major = new Vector4(1f, 1f, 1f, 0.07f);
            const float step = 24f;
            float ox = viewOffset.X % step;
            float oy = viewOffset.Y % step;
            for (float x = ox; x < canvasSize.X; x += step)
            {
                bool isMajor = Math.Abs(((x - viewOffset.X) / step) % 4f) < 0.01f;
                renderer.DrawLine(new Vector2(x, 0), new Vector2(x, canvasSize.Y), isMajor ? major : minor, 1f);
            }
            for (float y = oy; y < canvasSize.Y; y += step)
            {
                bool isMajor = Math.Abs(((y - viewOffset.Y) / step) % 4f) < 0.01f;
                renderer.DrawLine(new Vector2(0, y), new Vector2(canvasSize.X, y), isMajor ? major : minor, 1f);
            }
        }

        public WirePath Route(
            Vector2 start,
            Vector2 end,
            GraphEdgeRouter.PinSide startSide,
            GraphEdgeRouter.PinSide endSide,
            int parallelIndex,
            int parallelCount,
            IReadOnlyList<(Vector2 Min, Vector2 Max)>? obstacles)
        {
            // Single-wire path (drag preview / non-bundled). Prefer <see cref="RouteBundled"/> for graphs.
            float bus = ProposeBus(start, end, startSide, endSide);
            bus = SnapBus(bus);
            var corners = BuildOrthogonalCorners(start, end, startSide, endSide, bus, 0f, 0f);
            if (WireObstacleAvoidance && obstacles != null && obstacles.Count > 0)
                NudgeAroundObstacles(corners, obstacles, snapAfter: true);
            return FilletPath(corners, CornerRadius);
        }

        /// <summary>
        /// Bus-style routing: wires that share a corridor snap onto one H/V runway and only
        /// diverge at stubs toward their own pins (yFiles-style edge grouping).
        /// </summary>
        public Dictionary<EditorLink, WirePath> RouteBundled(
            IReadOnlyList<(EditorLink Link, Vector2 Start, Vector2 End,
                GraphEdgeRouter.PinSide StartSide, GraphEdgeRouter.PinSide EndSide,
                IReadOnlyList<(Vector2 Min, Vector2 Max)>? Obstacles)> edges)
        {
            var result = new Dictionary<EditorLink, WirePath>(edges.Count);
            if (edges.Count == 0) return result;

            // Collect proposed bus coordinates per edge (midY for vertical flow, midX/xLane for others)
            var proposals = new float[edges.Count];
            var kinds = new byte[edges.Count]; // 0 = forward V midY, 1 = reverse V xLane, 2 = H midX, 3 = reverse H yLane
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                proposals[i] = ProposeBus(e.Start, e.End, e.StartSide, e.EndSide);
                kinds[i] = BusKind(e.Start, e.End, e.StartSide, e.EndSide);
            }

            // Cluster separately per kind so H and V buses never fight
            var assigned = new float[edges.Count];
            for (byte kind = 0; kind <= 3; kind++)
            {
                var idxs = new List<int>();
                for (int i = 0; i < edges.Count; i++)
                    if (kinds[i] == kind) idxs.Add(i);
                if (idxs.Count == 0) continue;
                var clustered = ClusterBus(idxs.Select(i => proposals[i]).ToList(), BusMergeDistance, BusChannelSpacing);
                for (int j = 0; j < idxs.Count; j++)
                    assigned[idxs[j]] = clustered[j];
            }

            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                var corners = BuildOrthogonalCorners(
                    e.Start, e.End, e.StartSide, e.EndSide, assigned[i], 0f, 0f);
                if (WireObstacleAvoidance && e.Obstacles != null && e.Obstacles.Count > 0)
                    NudgeAroundObstacles(corners, e.Obstacles, snapAfter: true);
                result[e.Link] = FilletPath(corners, CornerRadius);
            }
            return result;
        }

        private static byte BusKind(
            Vector2 start, Vector2 end,
            GraphEdgeRouter.PinSide startSide, GraphEdgeRouter.PinSide endSide)
        {
            bool verticalFlow = startSide is GraphEdgeRouter.PinSide.Bottom or GraphEdgeRouter.PinSide.Top
                                && endSide is GraphEdgeRouter.PinSide.Top or GraphEdgeRouter.PinSide.Bottom;
            if (verticalFlow)
            {
                bool goingDown = end.Y >= start.Y + 42f;
                if (goingDown && startSide == GraphEdgeRouter.PinSide.Bottom && endSide == GraphEdgeRouter.PinSide.Top)
                    return 0; // forward midY
                return 1; // reverse xLane
            }
            bool goingRight = end.X >= start.X + 42f;
            if (goingRight && startSide == GraphEdgeRouter.PinSide.Right && endSide == GraphEdgeRouter.PinSide.Left)
                return 2; // forward midX
            return 3; // reverse yLane
        }

        private float ProposeBus(
            Vector2 start, Vector2 end,
            GraphEdgeRouter.PinSide startSide, GraphEdgeRouter.PinSide endSide)
        {
            float stub = Stub;
            Vector2 a = OffsetAlong(start, startSide, stub);
            byte kind = BusKind(start, end, startSide, endSide);
            if (kind == 0)
                return (a.Y + (end.Y - stub)) * 0.5f;
            if (kind == 1)
            {
                float side = end.X >= start.X ? 1f : -1f;
                float bow = Math.Max(72f, Math.Abs(end.X - start.X) * 0.4f + 56f);
                return ((start.X + end.X) * 0.5f) + side * bow;
            }
            if (kind == 2)
                return (a.X + (end.X - stub)) * 0.5f;
            {
                float side = end.Y >= start.Y ? 1f : -1f;
                float bow = Math.Max(64f, Math.Abs(end.Y - start.Y) * 0.35f + 48f);
                return a.Y + side * bow;
            }
        }

        private static List<float> ClusterBus(List<float> raw, float mergeDist, float snap)
        {
            if (raw.Count == 0) return raw;
            var order = Enumerable.Range(0, raw.Count).OrderBy(i => raw[i]).ToList();
            var clusterId = new int[raw.Count];
            var means = new List<float>();
            var counts = new List<int>();

            foreach (int i in order)
            {
                float v = raw[i];
                int best = -1;
                float bestDist = float.MaxValue;
                for (int c = 0; c < means.Count; c++)
                {
                    float d = Math.Abs(v - means[c]);
                    if (d <= mergeDist && d < bestDist)
                    {
                        bestDist = d;
                        best = c;
                    }
                }
                if (best < 0)
                {
                    clusterId[i] = means.Count;
                    means.Add(v);
                    counts.Add(1);
                }
                else
                {
                    clusterId[i] = best;
                    means[best] = (means[best] * counts[best] + v) / (counts[best] + 1);
                    counts[best]++;
                }
            }

            var assigned = new List<float>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
                assigned.Add(SnapBus(means[clusterId[i]], snap));
            return assigned;
        }

        private float SnapBus(float v) => SnapBus(v, BusChannelSpacing);

        private static float SnapBus(float v, float spacing)
        {
            if (spacing < 1f) return v;
            return MathF.Round(v / spacing) * spacing;
        }

        public void DrawWire(Draw2D renderer, WirePath path, Vector4 color, float thickness, bool selected, bool flowArrow, bool dashed = false)
        {
            if (path.Points.Count < 2) return;
            // Prefer semantic link color; fall back to style default only when caller passed opaque white-ish pin tint
            Vector4 col = selected
                ? new Vector4(1f, 0.82f, 0.28f, 1f)
                : color;
            float t = selected ? 3.2f : (dashed ? 2.15f : 2.25f);

            // Soft under-glow (solid only — dashed stays crisp)
            if (!dashed)
            {
                for (int i = 1; i < path.Points.Count; i++)
                    renderer.DrawLine(path.Points[i - 1], path.Points[i], new Vector4(col.X, col.Y, col.Z, 0.18f), t + 3f);
            }

            if (dashed)
                DrawDashedPolyline(renderer, path.Points, col, t);
            else
            {
                for (int i = 1; i < path.Points.Count; i++)
                    renderer.DrawLine(path.Points[i - 1], path.Points[i], col, t);
            }

            if (flowArrow)
                DefaultGraphVisualStyle.DrawArrow(renderer, path.Points[^1], path.EndDirection, col, t);
        }

        public void DrawWireLabel(Draw2D renderer, Font font, WirePath path, string label, Vector4? accent = null)
        {
            Vector2 mid = path.LabelPos;
            // ~75% larger than the original 0.62 scale
            float scale = 0.62f * 1.75f;
            // Size pill from full line metrics (Ascent+Descent) — MeasureString height alone
            // under-counts descenders once the baseline is placed, which clipped "HeardNoise"/"auto".
            float textW = font.MeasureString(label, scale).X;
            float lineH = font.Height * scale;
            const float padX = 9f;
            const float padY = 7f;
            Vector2 pillSize = new Vector2(textW + padX * 2f, lineH + padY * 2f);
            Vector2 pillPos = mid - pillSize * 0.5f - new Vector2(0, 10f);
            float r = 6f;
            var bg = new Vector4(0.1f, 0.11f, 0.13f, 0.94f);
            Vector4 border = accent.HasValue
                ? new Vector4(accent.Value.X, accent.Value.Y, accent.Value.Z, 0.85f)
                : new Vector4(0.4f, 0.45f, 0.52f, 0.95f);
            Vector4 text = accent ?? new Vector4(0.92f, 0.94f, 0.97f, 1f);
            renderer.DrawRoundedRect(pillPos, pillSize, bg, r, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(pillPos, pillSize, border, r, 1.15f);
            float baseline = pillPos.Y + padY + font.Ascent * scale;
            font.DrawString(renderer, label, new Vector2(pillPos.X + padX, baseline), scale, text);
        }

        /// <summary>Walk a polyline drawing dash/gap segments (no Draw2D dashed primitive).</summary>
        internal static void DrawDashedPolyline(Draw2D renderer, IReadOnlyList<Vector2> points, Vector4 color, float thickness,
            float dashLen = 9f, float gapLen = 6f)
        {
            if (points.Count < 2) return;
            float phase = 0f;
            bool draw = true;
            for (int i = 1; i < points.Count; i++)
            {
                Vector2 a = points[i - 1];
                Vector2 b = points[i];
                Vector2 d = b - a;
                float len = d.Length;
                if (len < 1e-4f) continue;
                Vector2 dir = d / len;
                float traveled = 0f;
                while (traveled < len)
                {
                    float remain = (draw ? dashLen : gapLen) - phase;
                    float step = Math.Min(remain, len - traveled);
                    Vector2 p0 = a + dir * traveled;
                    Vector2 p1 = a + dir * (traveled + step);
                    if (draw)
                        renderer.DrawLine(p0, p1, color, thickness);
                    traveled += step;
                    phase += step;
                    float period = draw ? dashLen : gapLen;
                    if (phase >= period - 0.01f)
                    {
                        phase = 0f;
                        draw = !draw;
                    }
                }
            }
        }

        // Card chrome — keep in sync with TryDrawNode / FitNodeSize
        private const float CardRadius = 8f;
        private const float CardAccentW = 4f;
        private const float CardHeaderH = 36f;
        private const float CardTextPadL = 12f;
        private const float CardTextPadR = 12f;
        private const float CardBodyPadY = 8f;
        private const float TitleScale = 0.86f * 1.5f;
        private const float CaptionScale = 0.58f * 1.5f;
        private const float MinNodeW = 200f;
        private const float MaxNodeW = 320f;
        private const int CaptionMaxLines = 2;

        public bool TryDrawNode(INodeControl node, Draw2D renderer, Font? font)
        {
            if (node.Node is not StateMachineEditorNode sn) return false;

            Font drawFont = font ?? GameUI.CurrentFont;
            FitNodeSize(sn, drawFont);
            // INodeControl owns hit-test / pin layout size — keep it in sync with the card
            node.Size = sn.Size;

            // Modern Blender/Entangle-inspired card: flat body, accent rail, dark header band,
            // ports sit just outside the card so they never collide with captions.
            Vector4 accent = sn.GetTitleColor();
            Vector4 body = new Vector4(0.125f, 0.13f, 0.155f, 0.98f);
            Vector4 header = new Vector4(0.095f, 0.1f, 0.12f, 1f);
            bool sel = node.IsSelected || node.IsFocused || sn.IsDebugActive;
            Vector4 border = sel
                ? new Vector4(accent.X, accent.Y, accent.Z, 1f)
                : new Vector4(0.28f, 0.3f, 0.36f, 1f);

            float textLeft = CardAccentW + CardTextPadL;
            float maxTextW = Math.Max(24f, sn.Size.X - textLeft - CardTextPadR);

            // Soft drop shadow
            renderer.DrawRoundedRect(new Vector2(2, 3), sn.Size, new Vector4(0, 0, 0, 0.35f), CardRadius + 1f, BlendMode.Alpha);

            // Body
            renderer.DrawRoundedRect(Vector2.Zero, sn.Size, body, CardRadius, BlendMode.Alpha);

            // Header band (dark — Blender readability)
            renderer.DrawRoundedRect(Vector2.Zero, new Vector2(sn.Size.X, CardHeaderH), header, CardRadius, BlendMode.Alpha);
            renderer.DrawRect(new Vector2(0, CardRadius), new Vector2(sn.Size.X, CardHeaderH - CardRadius + 1), header, null);

            // Accent rail (kind color) — Entangle-style
            renderer.DrawRect(new Vector2(0, 0), new Vector2(CardAccentW, sn.Size.Y), accent, null);
            renderer.DrawRect(new Vector2(0, 0), new Vector2(CardAccentW + 1, CardRadius), accent, null);
            renderer.DrawRect(new Vector2(0, sn.Size.Y - CardRadius), new Vector2(CardAccentW + 1, CardRadius), accent, null);

            // Header underline
            renderer.DrawLine(new Vector2(CardAccentW, CardHeaderH), new Vector2(sn.Size.X - 1, CardHeaderH),
                new Vector4(accent.X, accent.Y, accent.Z, 0.55f), 1.25f);

            float badgeReserve = 0f;
            if (sn.IsEntryOrDefault && sn.Kind == StateNodeKind.Leaf)
            {
                const string badge = "default";
                float bScale = 0.55f * 1.5f;
                float bLineH = drawFont.Height * bScale;
                float bTextW = drawFont.MeasureString(badge, bScale).X;
                Vector2 bPill = new Vector2(bTextW + 10f, bLineH + 4f);
                Vector2 bPos = new Vector2(sn.Size.X - bPill.X - 8f, (CardHeaderH - bPill.Y) * 0.5f);
                badgeReserve = bPill.X + 10f;
                renderer.DrawRoundedRect(bPos, bPill,
                    new Vector4(accent.X, accent.Y, accent.Z, 0.25f), 4f, BlendMode.Alpha);
                drawFont.DrawString(renderer, badge,
                    new Vector2(bPos.X + 5f, bPos.Y + 2f + drawFont.Ascent * bScale),
                    bScale, accent);
            }

            string title = EllipsizeToWidth(drawFont, sn.Name ?? "", TitleScale,
                Math.Max(24f, maxTextW - badgeReserve));
            float textY = (CardHeaderH - drawFont.Height * TitleScale) * 0.5f + drawFont.Ascent * TitleScale;
            drawFont.DrawString(renderer, title, new Vector2(textLeft, textY), TitleScale,
                new Vector4(0.96f, 0.97f, 0.99f, 1f));

            // Caption: wrap up to 2 lines within padded width; ellipsize last line if needed
            string sub = CaptionFor(sn);
            if (!string.IsNullOrEmpty(sub))
            {
                var lines = WrapToWidth(drawFont, sub, CaptionScale, maxTextW, CaptionMaxLines);
                float lineH = drawFont.Height * CaptionScale;
                float blockH = lines.Count * lineH;
                float bodyTop = CardHeaderH + CardBodyPadY;
                float bodyBottom = sn.Size.Y - CardBodyPadY;
                float startY = bodyTop + Math.Max(0f, (bodyBottom - bodyTop - blockH) * 0.5f)
                    + drawFont.Ascent * CaptionScale;
                var capColor = new Vector4(0.58f, 0.62f, 0.68f, 1f);
                for (int i = 0; i < lines.Count; i++)
                {
                    drawFont.DrawString(renderer, lines[i],
                        new Vector2(textLeft, startY + i * lineH), CaptionScale, capColor);
                }
            }

            // Outline (thicker when selected — accent)
            renderer.DrawRoundedRectOutline(new Vector2(0.5f, 0.5f), sn.Size - new Vector2(1f, 1f), border, CardRadius,
                sel ? 2.25f : 1.15f);

            // Ports just outside the card edges
            foreach (var pin in sn.Inputs.Concat(sn.Outputs))
            {
                Vector2 local = PortLocal(node, pin);
                DrawPort(renderer, local, accent, sel);
            }

            return true;
        }

        /// <summary>
        /// Grow width (capped) so title/caption fit; wrap caption to 2 lines and grow height.
        /// Codex/G6 pattern: prefer wrap, then ellipsis, keep label ≤ ~90% of card.
        /// </summary>
        public static void FitNodeSize(StateMachineEditorNode sn, Font font)
        {
            float textPad = CardAccentW + CardTextPadL + CardTextPadR;
            float titleNeed = font.MeasureString(sn.Name ?? "", TitleScale).X + textPad;
            if (sn.IsEntryOrDefault && sn.Kind == StateNodeKind.Leaf)
                titleNeed += 64f; // room for "default" badge

            string cap = CaptionFor(sn);
            float capNeed = 0f;
            int capLines = 0;
            if (!string.IsNullOrEmpty(cap))
            {
                // Prefer fitting full caption on one line when under MaxNodeW
                float oneLine = font.MeasureString(cap, CaptionScale).X + textPad;
                capNeed = oneLine;
                // Probe wrap at max width to know height
                float probeW = MaxNodeW - textPad;
                var lines = WrapToWidth(font, cap, CaptionScale, probeW, CaptionMaxLines);
                capLines = lines.Count;
                float widest = 0f;
                for (int i = 0; i < lines.Count; i++)
                    widest = Math.Max(widest, font.MeasureString(lines[i], CaptionScale).X);
                // If wrapping, width only needs the wrapped line max (still ≤ MaxNodeW)
                if (capLines > 1)
                    capNeed = widest + textPad;
            }

            float w = Math.Clamp(Math.Max(titleNeed, Math.Max(capNeed, MinNodeW)), MinNodeW, MaxNodeW);

            float h = CardHeaderH + CardBodyPadY * 2f;
            if (capLines > 0)
                h += font.Height * CaptionScale * Math.Max(1, capLines);
            else
                h += font.Height * CaptionScale;
            // Floor so chrome nodes stay chunky
            float minH = sn.Kind is StateNodeKind.Entry or StateNodeKind.Exit or StateNodeKind.Any
                or StateNodeKind.History or StateNodeKind.Conduit or StateNodeKind.Alias
                ? 82f : 96f;
            sn.Size = new Vector2(w, Math.Max(minH, h));
        }

        private static string CaptionFor(StateMachineEditorNode sn)
        {
            // Prefer author Description — pixel wrap/ellipsis handles overflow (no char cut)
            if (!string.IsNullOrWhiteSpace(sn.Description))
                return sn.Description.Trim();
            return sn.Kind switch
            {
                StateNodeKind.Leaf => string.IsNullOrEmpty(sn.TypeName) ? "state" : ShortType(sn.TypeName!),
                StateNodeKind.Final => "final",
                StateNodeKind.Entry => "starts here",
                StateNodeKind.Exit => "leaves scope",
                StateNodeKind.Any => "global interrupt",
                StateNodeKind.History => "resume prior",
                StateNodeKind.Conduit => "weighted branch",
                StateNodeKind.Alias => "shared exit",
                StateNodeKind.Parallel => "runs together · open",
                StateNodeKind.Composite => "group · double-click",
                _ => sn.Kind.ToString().ToLowerInvariant()
            };
        }

        private static string EllipsizeToWidth(Font font, string text, float scale, float maxWidth)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 0f) return "";
            if (font.MeasureString(text, scale).X <= maxWidth) return text;

            const string ellipsis = "…";
            float ellW = font.MeasureString(ellipsis, scale).X;
            if (ellW >= maxWidth) return ellipsis;

            // Binary search longest prefix that fits with ellipsis
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                float w = font.MeasureString(text[..mid], scale).X + ellW;
                if (w <= maxWidth) lo = mid;
                else hi = mid - 1;
            }
            return lo <= 0 ? ellipsis : text[..lo] + ellipsis;
        }

        private static List<string> WrapToWidth(Font font, string text, float scale, float maxWidth, int maxLines)
        {
            var lines = new List<string>(maxLines);
            if (string.IsNullOrEmpty(text) || maxWidth <= 0f || maxLines <= 0)
                return lines;

            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                lines.Add(EllipsizeToWidth(font, text, scale, maxWidth));
                return lines;
            }

            string current = "";
            for (int i = 0; i < words.Length; i++)
            {
                string word = words[i];
                string test = string.IsNullOrEmpty(current) ? word : current + " " + word;
                if (font.MeasureString(test, scale).X <= maxWidth)
                {
                    current = test;
                    continue;
                }

                if (!string.IsNullOrEmpty(current))
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    // Single word longer than max — ellipsize it as its own line
                    lines.Add(EllipsizeToWidth(font, word, scale, maxWidth));
                    current = "";
                }

                if (lines.Count >= maxLines)
                {
                    // Remaining words go into last line with ellipsis
                    string rest = string.IsNullOrEmpty(current)
                        ? string.Join(' ', words.Skip(i + 1))
                        : current + (i + 1 < words.Length ? " " + string.Join(' ', words.Skip(i + 1)) : "");
                    if (!string.IsNullOrEmpty(rest))
                    {
                        if (lines.Count == maxLines)
                            lines[^1] = EllipsizeToWidth(font, lines[^1] + (lines[^1].Length > 0 ? " " : "") + rest, scale, maxWidth);
                        else
                            lines.Add(EllipsizeToWidth(font, rest, scale, maxWidth));
                    }
                    return lines;
                }
            }

            if (!string.IsNullOrEmpty(current))
            {
                if (lines.Count >= maxLines)
                    lines[^1] = EllipsizeToWidth(font, lines[^1] + " " + current, scale, maxWidth);
                else
                    lines.Add(current);
            }

            // If we filled maxLines but measured last still overflows, ellipsize
            if (lines.Count > 0)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (font.MeasureString(lines[i], scale).X > maxWidth)
                        lines[i] = EllipsizeToWidth(font, lines[i], scale, maxWidth);
                }
            }
            return lines;
        }

        private static void DrawPort(Draw2D renderer, Vector2 center, Vector4 accent, bool selected)
        {
            // Outer ring + filled core (Blender socket readability)
            renderer.DrawCircle(center, 6.2f, new Vector4(0.06f, 0.07f, 0.09f, 1f), 20);
            renderer.DrawCircle(center, 5.0f, selected ? accent : new Vector4(0.78f, 0.82f, 0.88f, 1f), 20);
            renderer.DrawCircle(center, 2.6f, new Vector4(0.12f, 0.13f, 0.16f, 1f), 16);
        }

        private static string ShortType(string typeName)
        {
            int dot = typeName.LastIndexOf('.');
            return dot >= 0 ? typeName[(dot + 1)..] : typeName;
        }

        /// <summary>Ports sit slightly outside the card so captions never collide.</summary>
        internal static Vector2 PortLocal(INodeControl node, EditorPin pin)
        {
            const float outset = 1.5f;
            return pin.ResolvedSide switch
            {
                EditorPinSide.Top => new Vector2(node.Size.X * 0.5f, -outset),
                EditorPinSide.Bottom => new Vector2(node.Size.X * 0.5f, node.Size.Y + outset),
                EditorPinSide.Left => new Vector2(-outset, INodeControl.HeaderHeight * 0.5f),
                EditorPinSide.Right => new Vector2(node.Size.X + outset, INodeControl.HeaderHeight * 0.5f),
                _ => new Vector2(node.Size.X * 0.5f, pin.IsInput ? -outset : node.Size.Y + outset)
            };
        }

        /// <param name="bus">Shared runway: midY (fwd V), xLane (rev V), midX (fwd H), or yLane (rev H).</param>
        private List<Vector2> BuildOrthogonalCorners(
            Vector2 start, Vector2 end,
            GraphEdgeRouter.PinSide startSide, GraphEdgeRouter.PinSide endSide,
            float bus, float parallelSign, float lane)
        {
            float stub = Stub;
            var pts = new List<Vector2> { start };

            Vector2 a = OffsetAlong(start, startSide, stub);
            pts.Add(a);

            byte kind = BusKind(start, end, startSide, endSide);
            if (kind == 0)
            {
                // Forward V-H-V on shared horizontal bus
                float midY = bus;
                float lo = Math.Min(a.Y, end.Y - stub) + 2f;
                float hi = Math.Max(a.Y, end.Y - stub) - 2f;
                if (hi > lo) midY = MathHelper.Clamp(midY, lo, hi);
                pts.Add(new Vector2(a.X, midY));
                pts.Add(new Vector2(end.X, midY));
                pts.Add(new Vector2(end.X, end.Y - stub));
            }
            else if (kind == 1)
            {
                // Reverse U: shared vertical bus (xLane), then approach
                float xLane = bus + parallelSign * lane;
                float drop = a.Y + stub * 0.5f;
                float approach = end.Y - stub;
                pts.Add(new Vector2(a.X, drop));
                pts.Add(new Vector2(xLane, drop));
                pts.Add(new Vector2(xLane, approach));
                pts.Add(new Vector2(end.X, approach));
            }
            else if (kind == 2)
            {
                float midX = bus;
                pts.Add(new Vector2(midX, a.Y));
                pts.Add(new Vector2(midX, end.Y));
                pts.Add(new Vector2(end.X - stub, end.Y));
            }
            else
            {
                float yLane = bus + parallelSign * lane;
                pts.Add(new Vector2(a.X + stub, a.Y));
                pts.Add(new Vector2(a.X + stub, yLane));
                pts.Add(new Vector2(end.X - stub, yLane));
                pts.Add(new Vector2(end.X - stub, end.Y));
            }

            pts.Add(end);
            CollapseNearDuplicates(pts);
            return pts;
        }

        private static Vector2 OffsetAlong(Vector2 p, GraphEdgeRouter.PinSide side, float d)
            => side switch
            {
                GraphEdgeRouter.PinSide.Left => p + new Vector2(-d, 0),
                GraphEdgeRouter.PinSide.Right => p + new Vector2(d, 0),
                GraphEdgeRouter.PinSide.Top => p + new Vector2(0, -d),
                _ => p + new Vector2(0, d)
            };

        private static void CollapseNearDuplicates(List<Vector2> pts)
        {
            for (int i = pts.Count - 2; i >= 0; i--)
            {
                if (Vector2.DistanceSquared(pts[i], pts[i + 1]) < 1f)
                    pts.RemoveAt(i + 1);
            }
        }

        private void NudgeAroundObstacles(
            List<Vector2> corners,
            IReadOnlyList<(Vector2 Min, Vector2 Max)> obstacles,
            bool snapAfter)
        {
            // Shift horizontal mid segments that pierce a node AABB
            for (int i = 1; i < corners.Count - 2; i++)
            {
                Vector2 a = corners[i];
                Vector2 b = corners[i + 1];
                bool horizontal = Math.Abs(a.Y - b.Y) < 1f;
                if (!horizontal) continue;
                foreach (var (min, max) in obstacles)
                {
                    float y = a.Y;
                    if (y > min.Y && y < max.Y)
                    {
                        float midX0 = Math.Min(a.X, b.X);
                        float midX1 = Math.Max(a.X, b.X);
                        if (midX1 > min.X && midX0 < max.X)
                        {
                            float above = min.Y - 16f;
                            float below = max.Y + 16f;
                            float ny = Math.Abs(above - y) < Math.Abs(below - y) ? above : below;
                            if (snapAfter) ny = SnapBus(ny);
                            corners[i] = new Vector2(a.X, ny);
                            corners[i + 1] = new Vector2(b.X, ny);
                        }
                    }
                }
            }
        }

        private WirePath FilletPath(List<Vector2> corners, float radius)
        {
            var path = new WirePath();
            if (corners.Count == 0) return path;
            if (corners.Count == 1)
            {
                path.Points.Add(corners[0]);
                return path;
            }

            path.Points.Add(corners[0]);
            for (int i = 1; i < corners.Count - 1; i++)
            {
                Vector2 prev = corners[i - 1];
                Vector2 curr = corners[i];
                Vector2 next = corners[i + 1];
                Vector2 d0 = curr - prev;
                Vector2 d1 = next - curr;
                float len0 = d0.Length;
                float len1 = d1.Length;
                if (len0 < 1e-3f || len1 < 1e-3f)
                {
                    path.Points.Add(curr);
                    continue;
                }
                d0 /= len0;
                d1 /= len1;
                float r = Math.Min(radius, Math.Min(len0, len1) * 0.45f);
                if (r < 2f)
                {
                    path.Points.Add(curr);
                    continue;
                }

                Vector2 enter = curr - d0 * r;
                Vector2 leave = curr + d1 * r;
                path.Points.Add(enter);
                // Quarter-ish arc samples
                const int arc = 6;
                for (int s = 1; s < arc; s++)
                {
                    float t = s / (float)arc;
                    // Quadratic through curr as control
                    float u = 1f - t;
                    Vector2 p = u * u * enter + 2f * u * t * curr + t * t * leave;
                    path.Points.Add(p);
                }
                path.Points.Add(leave);
            }
            path.Points.Add(corners[^1]);
            return path;
        }
    }
}
