using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Helpers for scripts (.rl) that need to work with multi-line text. Resonance has no string split.
    /// </summary>
    public static class TextFileLines
    {
        /// <summary>Format seconds as mm:ss.t (tenths), for on-screen timing.</summary>
        public static string FormatTime(float seconds)
        {
            if (seconds < 0f)
                seconds = 0f;
            int totalTenths = (int)(seconds * 10f);
            int minutes = totalTenths / 600;
            int secs = (totalTenths / 10) % 60;
            int tenths = totalTenths % 10;
            return $"{minutes:00}:{secs:00}.{tenths}";
        }

        /// <summary>Split text into lines (handles CRLF and LF). Empty lines are kept for spacing.</summary>
        public static List<string> Split(string? text)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text))
                return lines;
            foreach (string line in text.Replace("\r", "").Split('\n'))
                lines.Add(line);
            return lines;
        }
    }
}
