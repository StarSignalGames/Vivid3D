using System;

namespace Virtual3D.UI
{
    /// <summary>Frame-rate independent easing for chrome motion (hover fades, selection glides, menu open).</summary>
    public static class UIAnim
    {
        /// <summary>Hover / press fades (~90 ms to settle).</summary>
        public const float Fast = 28f;
        /// <summary>Selection glides, tab indicator slides (~150 ms).</summary>
        public const float Medium = 18f;

        /// <summary>Motion runs only with flat (Modern) chrome; legacy themes snap as before.</summary>
        public static bool Enabled => GameUI.CurrentTheme?.FlatChrome == true;

        public static float Approach(float current, float target, float dt, float speed)
        {
            if (!Enabled || dt <= 0f)
                return target;
            float t = 1f - MathF.Exp(-speed * dt);
            float next = current + (target - current) * t;
            return MathF.Abs(target - next) < 0.001f ? target : next;
        }
    }
}
