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

        /// <summary>
        /// When true, Align gizmo also rotates the node so local +Y matches the hit normal.
        /// </summary>
        public static bool AlignToNormal { get; set; } = true;

        /// <summary>
        /// When true with Align to Normal, extra ring raycasts average the hit normal
        /// so slight surface bumpiness does not tilt the object.
        /// </summary>
        public static bool SmartAlign { get; set; } = true;
    }
}
