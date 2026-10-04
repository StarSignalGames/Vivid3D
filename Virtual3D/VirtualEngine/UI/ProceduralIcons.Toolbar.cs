using System;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Bold 32px S3D editor toolbar icons — same “obvious at a glance” style as
    /// the Scene View selection strip.
    /// </summary>
    public static partial class ProceduralIcons
    {
        private static Tex2D CreateOmniIcon32()
        {
            // Move axes + rotate arc + scale corner cube
            return CreateIcon32(data =>
            {
                // Rotate arc (cyan)
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - 16) * (x - 16) + (y - 16) * (y - 16));
                        if (d >= 11.0 && d <= 13.5)
                        {
                            double ang = Math.Atan2(y - 16, x - 16);
                            if (ang > -2.2 && ang < 1.4)
                                PutPixel32(data, x, y, 60, 200, 255, 255);
                        }
                    }
                }
                // Arc arrowhead
                DrawRectFilled32(data, 24, 6, 3, 3, 60, 200, 255, 255);
                DrawLine32(data, 27, 5, 24, 8, 60, 200, 255, 255);
                DrawLine32(data, 27, 5, 28, 9, 60, 200, 255, 255);

                // X axis (red)
                DrawRectFilled32(data, 4, 14, 18, 4, 255, 70, 70, 255);
                FillArrowRight(data, 22, 16, 255, 70, 70);
                // Y axis (green)
                DrawRectFilled32(data, 14, 4, 4, 18, 50, 220, 90, 255);
                FillArrowUp(data, 16, 4, 50, 220, 90);

                // Scale cube (yellow) bottom-right
                DrawRectFilled32(data, 20, 20, 8, 8, 255, 210, 60, 255);
                DrawRectFilled32(data, 20, 20, 8, 2, 255, 235, 140, 255);
                DrawRectFilled32(data, 26, 20, 2, 8, 200, 160, 40, 255);

                // Center hub
                DrawRectFilled32(data, 13, 13, 6, 6, 240, 240, 245, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateTranslateIcon32()
        {
            // Classic RGB move gizmo — thick shafts + solid arrowheads
            return CreateIcon32(data =>
            {
                // X (red) horizontal
                DrawRectFilled32(data, 3, 14, 20, 4, 255, 70, 70, 255);
                FillArrowRight(data, 23, 16, 255, 70, 70);
                FillArrowLeft(data, 3, 16, 255, 70, 70);

                // Y (green) vertical
                DrawRectFilled32(data, 14, 3, 4, 20, 50, 220, 90, 255);
                FillArrowUp(data, 16, 3, 50, 220, 90);
                FillArrowDown(data, 16, 27, 50, 220, 90);

                // Center
                for (int y = 12; y <= 20; y++)
                    for (int x = 12; x <= 20; x++)
                    {
                        double d = Math.Sqrt((x - 16) * (x - 16) + (y - 16) * (y - 16));
                        if (d <= 4.0) PutPixel32(data, x, y, 235, 235, 245, 255);
                        if (d <= 2.0) PutPixel32(data, x, y, 80, 160, 255, 255);
                    }
            }, 255, 255, 255);
        }

        private static Tex2D CreateRotateIcon32()
        {
            // Thick ring + clear circular arrows
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 9.0 && d <= 13.0)
                        {
                            double ang = Math.Atan2(y - cy, x - cx); // -pi..pi
                            // Two gaps for arrowheads
                            bool gap1 = ang > 0.15 && ang < 0.55;
                            bool gap2 = ang > -2.95 && ang < -2.55;
                            if (gap1 || gap2) continue;

                            // RGB tint around the ring
                            byte r = 80, g = 180, b = 255;
                            if (ang > -0.5 && ang < 1.2) { r = 255; g = 80; b = 80; }      // right-ish red
                            else if (ang > 1.2 || ang < -2.0) { r = 50; g = 220; b = 90; } // top green
                            PutPixel32(data, x, y, r, g, b, 255);
                        }
                    }
                }

                // Arrowheads (cyan)
                FillArrowTip(data, 27, 14, 24, 10, 28, 10, 60, 200, 255);
                FillArrowTip(data, 5, 18, 8, 22, 4, 22, 60, 200, 255);

                // Center ball
                for (int y = 11; y <= 21; y++)
                    for (int x = 11; x <= 21; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 5.0)
                        {
                            byte v = (byte)(180 + (5.0 - d) * 15);
                            PutPixel32(data, x, y, (byte)(v / 2), v, 255, 255);
                        }
                    }
            }, 255, 255, 255);
        }

        private static Tex2D CreateScaleIcon32()
        {
            // Small cube → large cube with outward arrows (resize)
            return CreateIcon32(data =>
            {
                // Large outer cube frame
                DrawRectFilled32(data, 4, 4, 24, 3, 80, 170, 255, 255);
                DrawRectFilled32(data, 4, 25, 24, 3, 80, 170, 255, 255);
                DrawRectFilled32(data, 4, 4, 3, 24, 80, 170, 255, 255);
                DrawRectFilled32(data, 25, 4, 3, 24, 80, 170, 255, 255);

                // Small inner cube
                DrawRectFilled32(data, 11, 11, 10, 10, 50, 220, 90, 255);
                DrawRectFilled32(data, 11, 11, 10, 2, 140, 255, 180, 255);
                DrawRectFilled32(data, 19, 11, 2, 10, 30, 150, 60, 255);

                // Corner expand arrows (yellow)
                DrawRectFilled32(data, 22, 22, 6, 2, 255, 210, 60, 255);
                DrawRectFilled32(data, 26, 22, 2, 6, 255, 210, 60, 255);
                DrawRectFilled32(data, 4, 4, 6, 2, 255, 210, 60, 255);
                DrawRectFilled32(data, 4, 4, 2, 6, 255, 210, 60, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateAlignIcon32()
        {
            // Object dropping / snapping onto a surface
            return CreateIcon32(data =>
            {
                // Ground plane
                DrawRectFilled32(data, 3, 24, 26, 4, 180, 185, 200, 255);
                DrawRectFilled32(data, 3, 24, 26, 1, 230, 235, 245, 255);
                // Grid ticks on ground
                for (int i = 0; i < 5; i++)
                    DrawRectFilled32(data, 6 + i * 5, 26, 2, 2, 120, 125, 140, 255);

                // Floating box
                DrawRectFilled32(data, 10, 6, 12, 10, 80, 170, 255, 255);
                DrawRectFilled32(data, 10, 6, 12, 2, 160, 210, 255, 255);
                DrawRectFilled32(data, 20, 6, 2, 10, 50, 120, 200, 255);

                // Big snap arrow down (green)
                DrawRectFilled32(data, 14, 14, 4, 8, 50, 220, 90, 255);
                FillArrowDown(data, 16, 26, 50, 220, 90);

                // Magnet tip hint (yellow contact)
                DrawRectFilled32(data, 12, 22, 8, 2, 255, 210, 60, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateTranslateStepIcon32()
        {
            // Move arrow + ruler / step ticks
            return CreateIcon32(data =>
            {
                // Ruler body
                DrawRectFilled32(data, 4, 20, 24, 8, 255, 210, 60, 255);
                DrawRectFilled32(data, 4, 20, 24, 2, 255, 235, 140, 255);
                for (int i = 0; i < 6; i++)
                {
                    int x = 6 + i * 4;
                    int h = (i % 2 == 0) ? 6 : 3;
                    DrawRectFilled32(data, x, 22, 2, h, 80, 60, 20, 255);
                }

                // Green move arrow up from ruler
                DrawRectFilled32(data, 14, 4, 4, 16, 50, 220, 90, 255);
                FillArrowUp(data, 16, 4, 50, 220, 90);
            }, 255, 255, 255);
        }

        private static Tex2D CreateRotateStepIcon32()
        {
            // Protractor / stepped angle
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 18;
                // Semi-circle protractor
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 10.0 && d <= 13.5 && y <= cy + 1)
                            PutPixel32(data, x, y, 60, 180, 255, 255);
                    }
                }
                // Base bar
                DrawRectFilled32(data, 4, 18, 24, 3, 60, 180, 255, 255);

                // Degree ticks
                for (int i = 0; i <= 6; i++)
                {
                    double ang = Math.PI * i / 6.0; // 0..180
                    int ox = cx + (int)(13 * Math.Cos(Math.PI - ang));
                    int oy = cy - (int)(13 * Math.Sin(ang));
                    int ix = cx + (int)(9 * Math.Cos(Math.PI - ang));
                    int iy = cy - (int)(9 * Math.Sin(ang));
                    DrawLine32(data, ix, iy, ox, oy, 255, 210, 60, 255);
                }

                // Active wedge pointer
                DrawRectFilled32(data, 15, 6, 2, 12, 255, 210, 60, 255);
                DrawRectFilled32(data, 14, 5, 4, 3, 255, 210, 60, 255);

                // Hub
                DrawRectFilled32(data, 13, 16, 6, 6, 235, 235, 245, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreatePlayIcon32()
        {
            // Big green play triangle
            return CreateIcon32(data =>
            {
                for (int y = 5; y <= 26; y++)
                {
                    for (int x = 8; x <= 25; x++)
                    {
                        if (!PointInTriangle32(x, y, 25, 16, 8, 5, 8, 27))
                            continue;
                        // Vertical gradient green
                        byte g = (byte)(180 + (y - 5) * 2);
                        PutPixel32(data, x, y, 40, g, 80, 255);
                    }
                }
                // Highlight edge
                DrawLine32(data, 8, 5, 25, 16, 180, 255, 200, 200);
            }, 255, 255, 255);
        }

        private static Tex2D CreatePauseIcon32()
        {
            // Two thick amber bars
            return CreateIcon32(data =>
            {
                DrawRectFilled32(data, 8, 6, 6, 20, 255, 190, 50, 255);
                DrawRectFilled32(data, 18, 6, 6, 20, 255, 190, 50, 255);
                DrawRectFilled32(data, 8, 6, 6, 3, 255, 230, 140, 255);
                DrawRectFilled32(data, 18, 6, 6, 3, 255, 230, 140, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateStopIcon32()
        {
            // Big red stop square
            return CreateIcon32(data =>
            {
                DrawRectFilled32(data, 8, 8, 16, 16, 230, 60, 60, 255);
                DrawRectFilled32(data, 8, 8, 16, 3, 255, 140, 140, 255);
                DrawRectFilled32(data, 21, 8, 3, 16, 180, 40, 40, 255);
            }, 255, 255, 255);
        }

        // ── filled arrow helpers (toolbar icons) ─────────────────────────────

        private static void FillArrowRight(byte[] data, int tipX, int cy, byte r, byte g, byte b)
        {
            for (int y = cy - 5; y <= cy + 5; y++)
            {
                for (int x = tipX - 5; x <= tipX + 1; x++)
                {
                    if (PointInTriangle32(x, y, tipX + 1, cy, tipX - 5, cy - 5, tipX - 5, cy + 5))
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }
        }

        private static void FillArrowLeft(byte[] data, int tipX, int cy, byte r, byte g, byte b)
        {
            for (int y = cy - 5; y <= cy + 5; y++)
            {
                for (int x = tipX - 1; x <= tipX + 5; x++)
                {
                    if (PointInTriangle32(x, y, tipX - 1, cy, tipX + 5, cy - 5, tipX + 5, cy + 5))
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }
        }

        private static void FillArrowUp(byte[] data, int cx, int tipY, byte r, byte g, byte b)
        {
            for (int y = tipY - 1; y <= tipY + 5; y++)
            {
                for (int x = cx - 5; x <= cx + 5; x++)
                {
                    if (PointInTriangle32(x, y, cx, tipY - 1, cx - 5, tipY + 5, cx + 5, tipY + 5))
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }
        }

        private static void FillArrowDown(byte[] data, int cx, int tipY, byte r, byte g, byte b)
        {
            for (int y = tipY - 5; y <= tipY + 1; y++)
            {
                for (int x = cx - 5; x <= cx + 5; x++)
                {
                    if (PointInTriangle32(x, y, cx, tipY + 1, cx - 5, tipY - 5, cx + 5, tipY - 5))
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }
        }

        private static void FillArrowTip(
            byte[] data, int ax, int ay, int bx, int by, int cx, int cy, byte r, byte g, byte b)
        {
            int minX = Math.Min(ax, Math.Min(bx, cx));
            int maxX = Math.Max(ax, Math.Max(bx, cx));
            int minY = Math.Min(ay, Math.Min(by, cy));
            int maxY = Math.Max(ay, Math.Max(by, cy));
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                    if (PointInTriangle32(x, y, ax, ay, bx, by, cx, cy))
                        PutPixel32(data, x, y, r, g, b, 255);
        }
    }
}
