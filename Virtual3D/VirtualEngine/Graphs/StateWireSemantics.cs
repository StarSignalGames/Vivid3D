using OpenTK.Mathematics;
using Virtual3D.AI;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Semantic wire palette for state graphs (Stately / Walsh-style: color = meaning, not decoration).
    /// Labels still carry the trigger name — color reinforces the story for accessibility.
    /// </summary>
    public static class StateWireSemantics
    {
        // Soft, dark-UI friendly — fixed roles across all machines
        public static readonly Vector4 Automatic = new(0.40f, 0.80f, 0.78f, 1f);   // teal  — scope entry / immediate
        public static readonly Vector4 Complete  = new(0.48f, 0.82f, 0.52f, 1f);   // green — success / progress forward
        public static readonly Vector4 Return    = new(0.58f, 0.74f, 0.64f, 1f);   // sage  — settle / feedback loop
        public static readonly Vector4 Event     = new(0.92f, 0.70f, 0.28f, 1f);   // amber — interrupt / external signal
        public static readonly Vector4 Delay     = new(0.46f, 0.68f, 0.92f, 1f);   // blue  — timed wait
        public static readonly Vector4 Guard     = new(0.72f, 0.55f, 0.90f, 1f);   // violet — conditional gate

        public static Vector4 ColorFor(StateTransitionTrigger trigger, bool isReturn)
        {
            if (isReturn && trigger == StateTransitionTrigger.OnComplete)
                return Return;
            return trigger switch
            {
                StateTransitionTrigger.Automatic => Automatic,
                StateTransitionTrigger.OnComplete => Complete,
                StateTransitionTrigger.OnEvent => Event,
                StateTransitionTrigger.AfterDelay => Delay,
                StateTransitionTrigger.Guard => Guard,
                _ => Complete
            };
        }

        /// <summary>
        /// Dashed = feedback / optional (Walsh edge convention): return loops and guards.
        /// </summary>
        public static bool DashedFor(StateTransitionTrigger trigger, bool isReturn)
            => isReturn || trigger == StateTransitionTrigger.Guard;

        /// <summary>Target sits above source — typical settle-back in top-down HFSM.</summary>
        public static bool IsReturnFlow(float startY, float endY)
            => endY + 8f < startY;
    }
}
