using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class EditorLink
    {
        public EditorPin Start { get; } // Output
        public EditorPin End { get; }   // Input

        /// <summary>Optional host payload (e.g. state-machine transition id).</summary>
        public object? UserData { get; set; }

        /// <summary>Optional mid-wire caption drawn by <see cref="IGraphEditor"/>.</summary>
        public string? Label { get; set; }

        /// <summary>When set, overrides the default pin-type wire color (semantic state flow).</summary>
        public Vector4? WireColor { get; set; }

        /// <summary>Dashed stroke — feedback / return / guard (Walsh edge convention).</summary>
        public bool WireDashed { get; set; }

        public EditorLink(EditorPin start, EditorPin end)
        {
            Start = start;
            End = end;
        }
    }
}
