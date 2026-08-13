using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Sun / moon horizontal positions from the SunCalc / Jean Meeus formulas
    /// (https://github.com/mourner/suncalc — aa.quae.nl / Astronomical Algorithms).
    /// TimeOfDayHours is treated as local civil time at <see cref="PbrSkySettings.LongitudeDeg"/>.
    /// </summary>
    public static class PbrSkyAstronomy
    {
        public struct CelestialState
        {
            public Vector3 SunDir;
            public Vector3 MoonDir;
            public float SunElevation;
            public float MoonElevation;
            /// <summary>0 = new, 0.5 = full (SunCalc phase).</summary>
            public float MoonPhase;
            /// <summary>0..1 illuminated fraction.</summary>
            public float MoonFraction;
            public float NightFactor;
            public float SunLightIntensity;
            public float MoonLightIntensity;
            public Vector3 SunLightColor;
            public Vector3 MoonLightColor;
        }

        private const double Rad = Math.PI / 180.0;
        private const double DayMs = 1000.0 * 60 * 60 * 24;
        private const double J1970 = 2440588.0;
        private const double J2000 = 2451545.0;
        private const double Obliquity = 23.4397 * Rad; // Earth axial tilt

        public static CelestialState Evaluate(float timeOfDayHours, int dayOfYear, float latitudeDeg)
            => Evaluate(timeOfDayHours, dayOfYear, latitudeDeg, PbrSkySettings.LongitudeDeg, 2024);

        public static CelestialState Evaluate(
            float timeOfDayHours, int dayOfYear, float latitudeDeg, float longitudeDeg, int year)
        {
            float hours = timeOfDayHours % 24f;
            if (hours < 0f) hours += 24f;
            int doy = Math.Clamp(dayOfYear, 1, 366);

            // Local civil time at observer → UTC via longitude (15° = 1 hour).
            // Kind=Utc: we already applied the longitude offset; do not use machine TZ.
            DateTime local = DateFromDayOfYear(year, doy).AddHours(hours);
            DateTime utc = DateTime.SpecifyKind(
                local.AddHours(-longitudeDeg / 15.0),
                DateTimeKind.Utc);

            double lat = latitudeDeg * Rad;
            double lng = longitudeDeg * Rad;

            GetSunPosition(utc, lat, lng, out double sunAz, out double sunAlt);
            GetMoonPosition(utc, lat, lng, out double moonAz, out double moonAlt);
            GetMoonIllumination(utc, out double moonFraction, out double moonPhase);

            Vector3 sunDir = HorizontalToDirection(sunAz, sunAlt);
            Vector3 moonDir = HorizontalToDirection(moonAz, moonAlt);

            float sunEl = (float)sunAlt;
            float moonEl = (float)moonAlt;
            // Soft twilight ramp — keep a usable directional light while the disc is still visible
            // (disc uses elevation > -0.05). Hard-zero only well below the horizon.
            float sunAbove = SmoothStep(-0.05f, 0.12f, sunEl);
            float night = SmoothStep(0.05f, -0.12f, sunEl);

            float sunIntensity = 4.5f * sunAbove;
            Vector3 sunColor = Vector3.Lerp(
                new Vector3(1.0f, 0.55f, 0.25f),
                new Vector3(1.0f, 0.96f, 0.90f),
                SmoothStep(0f, 0.35f, sunEl));

            // Moon directional whenever above the horizon (not gated on night — crescent can light daytime).
            float moonAbove = moonEl > 0f ? SmoothStep(0f, 0.06f, moonEl) : 0f;
            float moonIntensity = 0.44f * moonAbove * MathF.Max((float)moonFraction, 0.12f);
            // Soften under a high sun so day stays sun-dominated, but keep real moonlight when the moon is up.
            moonIntensity *= MathHelper.Lerp(1f, 0.35f, Math.Clamp(sunAbove, 0f, 1f));
            if (moonEl <= 0f) moonIntensity = 0f;
            else moonIntensity = Math.Max(moonIntensity, 0.12f);
            if (sunEl <= -0.05f) sunIntensity = 0f;
            Vector3 moonColor = new Vector3(0.72f, 0.76f, 0.92f);

            return new CelestialState
            {
                SunDir = sunDir,
                MoonDir = moonDir,
                SunElevation = sunEl,
                MoonElevation = moonEl,
                MoonPhase = (float)moonPhase,
                MoonFraction = (float)moonFraction,
                NightFactor = night,
                SunLightIntensity = sunIntensity,
                MoonLightIntensity = moonIntensity,
                SunLightColor = sunColor,
                MoonLightColor = moonColor
            };
        }

        /// <summary>
        /// SunCalc azimuth is from south toward west. Convert to Y-up, +X east, +Z south.
        /// </summary>
        private static Vector3 HorizontalToDirection(double azimuthFromSouth, double altitude)
        {
            double cosAlt = Math.Cos(altitude);
            // az=0 → south (+Z), az=π/2 → west (−X), az=π → north (−Z), az=−π/2 → east (+X)
            float x = (float)(-Math.Sin(azimuthFromSouth) * cosAlt);
            float y = (float)Math.Sin(altitude);
            float z = (float)(Math.Cos(azimuthFromSouth) * cosAlt);
            var d = new Vector3(x, y, z);
            return d.LengthSquared > 1e-12f ? Vector3.Normalize(d) : new Vector3(0f, 1f, 0f);
        }

        private static DateTime DateFromDayOfYear(int year, int dayOfYear)
        {
            // Non-leap baseline; clamp day into year length.
            bool leap = DateTime.IsLeapYear(year);
            int max = leap ? 366 : 365;
            dayOfYear = Math.Clamp(dayOfYear, 1, max);
            return new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddDays(dayOfYear - 1);
        }

        // ---- SunCalc core (mourner/suncalc) ----

        private static double ToJulian(DateTime utc)
        {
            // JS SunCalc: date.valueOf()/dayMs - 0.5 + J1970 (UTC ms since Unix epoch).
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime u = utc.Kind == DateTimeKind.Utc
                ? utc
                : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            double ms = (u - epoch).TotalMilliseconds;
            return ms / DayMs - 0.5 + J1970;
        }

        private static double ToDays(DateTime utc) => ToJulian(utc) - J2000;

        private static double RightAscension(double l, double b) =>
            Math.Atan2(Math.Sin(l) * Math.Cos(Obliquity) - Math.Tan(b) * Math.Sin(Obliquity), Math.Cos(l));

        private static double Declination(double l, double b) =>
            Math.Asin(Math.Sin(b) * Math.Cos(Obliquity) + Math.Cos(b) * Math.Sin(Obliquity) * Math.Sin(l));

        // atan2(sin H, …) — azimuth from south
        private static double Azimuth(double H, double phi, double dec) =>
            Math.Atan2(Math.Sin(H), Math.Cos(H) * Math.Sin(phi) - Math.Tan(dec) * Math.Cos(phi));

        private static double Altitude(double H, double phi, double dec) =>
            Math.Asin(Math.Sin(phi) * Math.Sin(dec) + Math.Cos(phi) * Math.Cos(dec) * Math.Cos(H));

        private static double SiderealTime(double d, double lw) =>
            Rad * (280.16 + 360.9856235 * d) - lw;

        private static double SolarMeanAnomaly(double d) => Rad * (357.5291 + 0.98560028 * d);

        private static double EclipticLongitude(double M)
        {
            double C = Rad * (1.9148 * Math.Sin(M) + 0.02 * Math.Sin(2 * M) + 0.0003 * Math.Sin(3 * M));
            double P = Rad * 102.9372;
            return M + C + P + Math.PI;
        }

        private static void SunCoords(double d, out double ra, out double dec)
        {
            double M = SolarMeanAnomaly(d);
            double L = EclipticLongitude(M);
            ra = RightAscension(L, 0);
            dec = Declination(L, 0);
        }

        private static void GetSunPosition(DateTime utc, double lat, double lng, out double azimuth, out double altitude)
        {
            double lw = -lng;
            double phi = lat;
            double d = ToDays(utc);
            SunCoords(d, out double ra, out double dec);
            double H = SiderealTime(d, lw) - ra;
            azimuth = Azimuth(H, phi, dec);
            altitude = Altitude(H, phi, dec);
        }

        private static void MoonCoords(double d, out double ra, out double dec, out double dist)
        {
            double L = Rad * (218.316 + 13.176396 * d);
            double M = Rad * (134.963 + 13.064993 * d);
            double F = Rad * (93.272 + 13.229350 * d);

            double l = L + Rad * 6.289 * Math.Sin(M);
            double b = Rad * 5.128 * Math.Sin(F);
            dist = 385001.0 - 20905.0 * Math.Cos(M);
            ra = RightAscension(l, b);
            dec = Declination(l, b);
        }

        private static double AstroRefraction(double h)
        {
            if (h < 0) h = 0;
            return 0.0002967 / Math.Tan(h + 0.00312536 / (h + 0.08901179));
        }

        private static void GetMoonPosition(DateTime utc, double lat, double lng, out double azimuth, out double altitude)
        {
            double lw = -lng;
            double phi = lat;
            double d = ToDays(utc);
            MoonCoords(d, out double ra, out double dec, out _);
            double H = SiderealTime(d, lw) - ra;
            double h = Altitude(H, phi, dec);
            h += AstroRefraction(h);
            azimuth = Azimuth(H, phi, dec);
            altitude = h;
        }

        private static void GetMoonIllumination(DateTime utc, out double fraction, out double phase)
        {
            double d = ToDays(utc);
            SunCoords(d, out double sRa, out double sDec);
            MoonCoords(d, out double mRa, out double mDec, out double mDist);

            const double sDist = 149598000.0;
            double phi = Math.Acos(Math.Sin(sDec) * Math.Sin(mDec) + Math.Cos(sDec) * Math.Cos(mDec) * Math.Cos(sRa - mRa));
            double inc = Math.Atan2(sDist * Math.Sin(phi), mDist - sDist * Math.Cos(phi));
            double angle = Math.Atan2(
                Math.Cos(sDec) * Math.Sin(sRa - mRa),
                Math.Sin(sDec) * Math.Cos(mDec) - Math.Cos(sDec) * Math.Sin(mDec) * Math.Cos(sRa - mRa));

            fraction = (1.0 + Math.Cos(inc)) / 2.0;
            phase = 0.5 + 0.5 * inc * (angle < 0 ? -1.0 : 1.0) / Math.PI;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}
