namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Shared gizmo snap / step settings (Unreal-style step mode).
    /// </summary>
    public static class GizmoGlobals
    {
        public static float RotateStepDegrees { get; set; } = 5f;
        public static float TranslateStepDegrees { get; set; } = 5f;

        public static bool RotateStepMode { get; set; }
        public static bool TranslateStepMode { get; set; }
    }
}
