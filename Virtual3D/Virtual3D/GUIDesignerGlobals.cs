using Virtual3D.UI;
using System;

namespace VirtualEditor
{
    public static class GUIDesignerGlobals
    {
        public static UIControl? CurrentControl { get; set; }
        public static UIControl? ActiveViewport { get; set; }

        public static float TranslateStepPx { get; set; } = 30f;
        public static float ResizeStepPx { get; set; } = 30f;
        public static float RotateStepDegrees { get; set; } = 5f;

        public static bool TranslateStepMode { get; set; }
        public static bool ResizeStepMode { get; set; }
        public static bool RotateStepMode { get; set; }

        public static float SnapDelta(float start, float current, float step)
        {
            if (step <= 0.0001f) return current;
            return start + MathF.Round((current - start) / step) * step;
        }
    }
}
