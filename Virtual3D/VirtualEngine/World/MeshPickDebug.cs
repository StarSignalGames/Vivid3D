using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>Per-click mesh pick trace for the S3D editor console (EngineDiagnostics.EditorConsole).</summary>
    public static class MeshPickDebug
    {
        public static bool Enabled { get; set; } = false;

        /// <summary>True only while servicing a single mouse-pick raycast (not per-frame BVH/ECS updates).</summary>
        public static bool TraceActive { get; private set; }

        public static void BeginClickTrace()
        {
            if (!Enabled)
                return;
            TraceActive = true;
        }

        public static void EndClickTrace()
        {
            if (!TraceActive)
                return;

            TraceActive = false;

            if (!Enabled)
                return;

            for (int i = 0; i < 4; i++)
                EngineDiagnostics.EditorConsole?.WriteLine("", 1f, 1f, 1f);
        }

        public static void Line(string message)
        {
            if (!Enabled || !TraceActive)
                return;

            string line = $"[Pick] {message}";
            EngineDiagnostics.EditorConsole?.WriteLine(line, 0.92f, 0.88f, 0.55f);
        }

        public static void Section(string title) => Line($"--- {title} ---");
    }
}
