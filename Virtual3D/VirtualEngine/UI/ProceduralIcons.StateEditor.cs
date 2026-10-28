using System;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// State Editor toolbar glyphs — descriptive silhouettes (not reused generic icons).
    /// </summary>
    public static partial class ProceduralIcons
    {
        private static Tex2D? _saveAs;
        private static Tex2D? _stateComposite;
        private static Tex2D? _stateLeaf;
        private static Tex2D? _stateMore;
        private static Tex2D? _stateUp;
        private static Tex2D? _stateDelete;

        /// <summary>Floppy with outbound arrow — Save As.</summary>
        public static Tex2D SaveAs => _saveAs ??= CreateSaveAsIcon();

        /// <summary>Nested rounded cards — composite / parent state.</summary>
        public static Tex2D StateComposite => _stateComposite ??= CreateStateCompositeIcon();

        /// <summary>Single card with play tip — leaf / runnable state.</summary>
        public static Tex2D StateLeaf => _stateLeaf ??= CreateStateLeafIcon();

        /// <summary>Three chrome gems (entry / any / exit) — advanced palette.</summary>
        public static Tex2D StateMore => _stateMore ??= CreateStateMoreIcon();

        /// <summary>Up-chevron into a parent frame — scope up.</summary>
        public static Tex2D StateUp => _stateUp ??= CreateStateUpIcon();

        /// <summary>Trash can — delete selection.</summary>
        public static Tex2D StateDelete => _stateDelete ??= CreateStateDeleteIcon();

        private static Tex2D CreateSaveAsIcon()
        {
            return CreateIcon(data =>
            {
                // Compact floppy body
                DrawRectFilled(data, 1, 3, 10, 11, 100, 200, 170, 230);
                DrawRectFilled(data, 3, 4, 5, 3, 40, 60, 55, 220);
                DrawRectFilled(data, 3, 9, 6, 4, 180, 230, 210, 240);
                PutPixel(data, 5, 10, 40, 60, 55, 255);
                // Outbound arrow (save-as / export twin)
                DrawLine(data, 10, 2, 14, 2, 230, 210, 90, 255);
                DrawLine(data, 14, 2, 14, 6, 230, 210, 90, 255);
                PutPixel(data, 12, 1, 230, 210, 90, 255);
                PutPixel(data, 13, 1, 230, 210, 90, 255);
                PutPixel(data, 14, 1, 230, 210, 90, 255);
                PutPixel(data, 13, 0, 230, 210, 90, 255);
                PutPixel(data, 15, 3, 230, 210, 90, 255);
                PutPixel(data, 15, 4, 230, 210, 90, 255);
            }, 100, 220, 180);
        }

        private static Tex2D CreateStateCompositeIcon()
        {
            return CreateIcon(data =>
            {
                // Outer parent card
                DrawRectOutline(data, 1, 2, 13, 12, 170, 140, 230, 255);
                DrawRectFilled(data, 2, 3, 11, 3, 120, 95, 180, 200);
                // Inner child card
                DrawRectFilled(data, 4, 7, 8, 5, 90, 200, 140, 230);
                DrawRectOutline(data, 4, 7, 8, 5, 200, 240, 210, 255);
            }, 170, 140, 230);
        }

        private static Tex2D CreateStateLeafIcon()
        {
            return CreateIcon(data =>
            {
                DrawRectFilled(data, 2, 3, 12, 10, 55, 140, 100, 230);
                DrawRectFilled(data, 2, 3, 12, 3, 40, 100, 75, 255);
                // Play tip — runnable leaf
                PutPixel(data, 7, 8, 230, 245, 235, 255);
                PutPixel(data, 8, 8, 230, 245, 235, 255);
                PutPixel(data, 8, 9, 230, 245, 235, 255);
                PutPixel(data, 9, 9, 230, 245, 235, 255);
                PutPixel(data, 7, 10, 230, 245, 235, 255);
                PutPixel(data, 8, 10, 230, 245, 235, 255);
                PutPixel(data, 6, 9, 230, 245, 235, 255);
            }, 80, 200, 140);
        }

        private static Tex2D CreateStateMoreIcon()
        {
            return CreateIcon(data =>
            {
                // Entry (green), Any (amber), Exit (red) — advanced chrome kinds
                DrawRectFilled(data, 1, 5, 4, 6, 50, 200, 120, 255);
                DrawRectFilled(data, 6, 5, 4, 6, 230, 170, 60, 255);
                DrawRectFilled(data, 11, 5, 4, 6, 220, 80, 90, 255);
                // Tiny header bands
                DrawRectFilled(data, 1, 5, 4, 2, 30, 140, 80, 255);
                DrawRectFilled(data, 6, 5, 4, 2, 180, 120, 30, 255);
                DrawRectFilled(data, 11, 5, 4, 2, 160, 40, 50, 255);
            }, 200, 200, 210);
        }

        private static Tex2D CreateStateUpIcon()
        {
            return CreateIcon(data =>
            {
                // Parent frame
                DrawRectOutline(data, 2, 2, 12, 12, 160, 180, 210, 220);
                // Up chevron
                DrawLine(data, 4, 10, 8, 5, 220, 230, 245, 255);
                DrawLine(data, 8, 5, 12, 10, 220, 230, 245, 255);
                DrawLine(data, 5, 10, 8, 6, 220, 230, 245, 255);
                DrawLine(data, 8, 6, 11, 10, 220, 230, 245, 255);
                DrawRectFilled(data, 6, 9, 5, 2, 220, 230, 245, 255);
            }, 160, 190, 230);
        }

        private static Tex2D CreateStateDeleteIcon()
        {
            return CreateIcon(data =>
            {
                // Lid
                DrawRectFilled(data, 4, 3, 8, 2, 230, 110, 110, 255);
                DrawRectFilled(data, 6, 2, 4, 1, 230, 110, 110, 255);
                // Can body
                DrawRectFilled(data, 5, 5, 6, 9, 200, 80, 90, 240);
                // Ridges
                DrawLine(data, 6, 7, 6, 12, 255, 180, 180, 255);
                DrawLine(data, 8, 7, 8, 12, 255, 180, 180, 255);
                DrawLine(data, 10, 7, 10, 12, 255, 180, 180, 255);
            }, 220, 90, 95);
        }
    }
}
