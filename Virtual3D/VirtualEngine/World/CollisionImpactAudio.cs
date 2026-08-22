using System;

namespace Virtual3D.World
{
    /// <summary>
    /// Maps physics impact strength (m/s) to collision one-shot audio volume and pitch.
    /// </summary>
    public static class CollisionImpactAudio
    {
        public const float ImpactReferenceMin = 0.01f;
        public const float ImpactReferenceMax = 3.0f;
        private const float VolumeExponent = 2.0f;
        private const float PitchAtMin = 0.2f;
        private const float PitchAtMax = 1.2f;

        public static float MapVolume(float impactStrength)
        {
            float t = NormalizeImpact(impactStrength);
            return MathF.Pow(t, VolumeExponent);
        }

        public static float MapPitch(float impactStrength)
        {
            float t = NormalizeImpact(impactStrength);
            return PitchAtMin + t * (PitchAtMax - PitchAtMin);
        }

        private static float NormalizeImpact(float impactStrength)
        {
            float range = ImpactReferenceMax - ImpactReferenceMin;
            if (range <= 0f)
                return 0f;
            float t = (impactStrength - ImpactReferenceMin) / range;
            return Math.Clamp(t, 0f, 1f);
        }
    }
}
