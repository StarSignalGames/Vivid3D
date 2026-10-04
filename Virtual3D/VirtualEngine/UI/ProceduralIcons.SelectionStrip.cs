using System;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>Bold 32px icons for the Scene View selection action strip.</summary>
    public static partial class ProceduralIcons
    {
        private static Tex2D? _selFocus32;
        private static Tex2D? _selIsolate32;
        private static Tex2D? _selVisible32;
        private static Tex2D? _selStatic32;
        private static Tex2D? _selShadows32;
        private static Tex2D? _selDuplicate32;
        private static Tex2D? _selDelete32;

        public static Tex2D SelFocus32 => _selFocus32 ??= CreateSelFocusIcon32();
        public static Tex2D SelIsolate32 => _selIsolate32 ??= CreateSelIsolateIcon32();
        public static Tex2D SelVisible32 => _selVisible32 ??= CreateSelVisibleIcon32();
        public static Tex2D SelStatic32 => _selStatic32 ??= CreateSelStaticIcon32();
        public static Tex2D SelShadows32 => _selShadows32 ??= CreateSelShadowsIcon32();
        public static Tex2D SelDuplicate32 => _selDuplicate32 ??= CreateSelDuplicateIcon32();
        public static Tex2D SelDelete32 => _selDelete32 ??= CreateSelDeleteIcon32();

        private static Tex2D CreateSelFocusIcon32()
        {
            // Frame brackets + crosshair — “look at / frame this”
            return CreateIcon32(data =>
            {
                byte r = 90, g = 210, b = 255;
                // Corner brackets
                DrawRectFilled32(data, 3, 3, 9, 3, r, g, b, 255);
                DrawRectFilled32(data, 3, 3, 3, 9, r, g, b, 255);
                DrawRectFilled32(data, 20, 3, 9, 3, r, g, b, 255);
                DrawRectFilled32(data, 26, 3, 3, 9, r, g, b, 255);
                DrawRectFilled32(data, 3, 26, 9, 3, r, g, b, 255);
                DrawRectFilled32(data, 3, 20, 3, 9, r, g, b, 255);
                DrawRectFilled32(data, 20, 26, 9, 3, r, g, b, 255);
                DrawRectFilled32(data, 26, 20, 3, 9, r, g, b, 255);
                // Crosshair
                DrawRectFilled32(data, 15, 10, 2, 12, 255, 255, 255, 255);
                DrawRectFilled32(data, 10, 15, 12, 2, 255, 255, 255, 255);
                // Center dot
                DrawRectFilled32(data, 14, 14, 4, 4, 255, 220, 80, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelIsolateIcon32()
        {
            // One bright object, two dim ghosts — “solo / isolate”
            return CreateIcon32(data =>
            {
                // Dim neighbors
                DrawRectFilled32(data, 3, 12, 7, 10, 90, 95, 105, 160);
                DrawRectFilled32(data, 22, 12, 7, 10, 90, 95, 105, 160);
                // Bright center
                DrawRectFilled32(data, 11, 8, 10, 14, 80, 200, 255, 255);
                DrawRectFilled32(data, 12, 9, 8, 4, 180, 235, 255, 255);
                // Spotlight rays
                DrawLine32(data, 16, 2, 12, 7, 255, 230, 90, 255);
                DrawLine32(data, 16, 2, 16, 7, 255, 230, 90, 255);
                DrawLine32(data, 16, 2, 20, 7, 255, 230, 90, 255);
                DrawRectFilled32(data, 14, 1, 4, 3, 255, 230, 90, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelVisibleIcon32()
        {
            // Thick eye — visibility toggle
            return CreateIcon32(data =>
            {
                // Lid almond (filled)
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        // Ellipse-ish eye shape
                        double nx = (x - 16) / 13.0;
                        double ny = (y - 16) / 7.5;
                        double d = nx * nx + ny * ny;
                        if (d <= 1.0 && y >= 9 && y <= 23)
                            PutPixel32(data, x, y, 230, 235, 245, 255);
                    }
                }
                // Iris
                for (int y = 11; y <= 21; y++)
                {
                    for (int x = 11; x <= 21; x++)
                    {
                        double d = Math.Sqrt((x - 16) * (x - 16) + (y - 16) * (y - 16));
                        if (d <= 5.2)
                            PutPixel32(data, x, y, 50, 140, 255, 255);
                        if (d <= 2.4)
                            PutPixel32(data, x, y, 20, 24, 30, 255);
                    }
                }
                // Highlight
                PutPixel32(data, 14, 13, 255, 255, 255, 255);
                PutPixel32(data, 15, 13, 255, 255, 255, 220);
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelStaticIcon32()
        {
            // Cube + lock — “Is Static”
            return CreateIcon32(data =>
            {
                // Cube body
                DrawRectFilled32(data, 5, 12, 14, 14, 120, 190, 255, 255);
                DrawRectFilled32(data, 6, 13, 12, 4, 180, 220, 255, 255);
                DrawRectFilled32(data, 17, 14, 3, 12, 70, 130, 200, 255);
                // Lock body
                DrawRectFilled32(data, 16, 16, 11, 10, 255, 210, 70, 255);
                DrawRectFilled32(data, 18, 18, 7, 6, 40, 36, 28, 255);
                // Shackle
                DrawRectFilled32(data, 18, 10, 2, 7, 255, 210, 70, 255);
                DrawRectFilled32(data, 24, 10, 2, 7, 255, 210, 70, 255);
                DrawRectFilled32(data, 18, 10, 8, 2, 255, 210, 70, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelShadowsIcon32()
        {
            // Sun + cube casting shadow
            return CreateIcon32(data =>
            {
                // Sun
                for (int y = 3; y <= 11; y++)
                {
                    for (int x = 19; x <= 28; x++)
                    {
                        double d = Math.Sqrt((x - 24) * (x - 24) + (y - 7) * (y - 7));
                        if (d <= 4.0)
                            PutPixel32(data, x, y, 255, 210, 40, 255);
                    }
                }
                // Rays
                DrawLine32(data, 24, 1, 24, 3, 255, 210, 40, 255);
                DrawLine32(data, 29, 7, 31, 7, 255, 210, 40, 255);
                DrawLine32(data, 28, 3, 30, 2, 255, 210, 40, 255);

                // Cube
                DrawRectFilled32(data, 6, 10, 12, 12, 160, 175, 200, 255);
                DrawRectFilled32(data, 7, 11, 10, 3, 210, 220, 235, 255);

                // Cast shadow blob
                for (int y = 22; y <= 28; y++)
                {
                    for (int x = 4; x <= 26; x++)
                    {
                        double nx = (x - 14) / 10.0;
                        double ny = (y - 25) / 3.2;
                        if (nx * nx + ny * ny <= 1.0)
                            PutPixel32(data, x, y, 30, 30, 36, 230);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelDuplicateIcon32()
        {
            // Two overlapping cards + plus
            return CreateIcon32(data =>
            {
                // Back card
                DrawRectFilled32(data, 8, 6, 14, 16, 70, 120, 200, 220);
                DrawRectOutline32(data, 8, 6, 14, 16, 160, 200, 255, 255);
                // Front card
                DrawRectFilled32(data, 12, 10, 14, 16, 90, 170, 255, 255);
                DrawRectOutline32(data, 12, 10, 14, 16, 220, 235, 255, 255);
                // Plus badge
                DrawRectFilled32(data, 20, 18, 10, 10, 60, 200, 110, 255);
                DrawRectFilled32(data, 24, 20, 2, 6, 255, 255, 255, 255);
                DrawRectFilled32(data, 21, 22, 8, 2, 255, 255, 255, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateSelDeleteIcon32()
        {
            // Trash can — unmistakably delete
            return CreateIcon32(data =>
            {
                // Lid
                DrawRectFilled32(data, 7, 8, 18, 3, 255, 90, 90, 255);
                DrawRectFilled32(data, 12, 5, 8, 3, 255, 90, 90, 255);
                // Body
                DrawRectFilled32(data, 9, 11, 14, 16, 230, 70, 70, 255);
                DrawRectFilled32(data, 10, 12, 12, 3, 255, 140, 140, 255);
                // Ribs
                DrawRectFilled32(data, 12, 16, 2, 8, 40, 20, 20, 255);
                DrawRectFilled32(data, 15, 16, 2, 8, 40, 20, 20, 255);
                DrawRectFilled32(data, 18, 16, 2, 8, 40, 20, 20, 255);
            }, 255, 255, 255);
        }
    }
}
