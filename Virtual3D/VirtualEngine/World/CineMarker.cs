using System.ComponentModel;
using System.Text.Json.Serialization;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Named beat / cut marker on a cinematic timeline (editor + serialized with <c>.cine</c>).
    /// </summary>
    public class CineMarker
    {
        [ShowInEditor]
        [Category("Marker")]
        [Description("Display name shown on the timeline ruler.")]
        public string Name { get; set; } = "Marker";

        [ShowInEditor]
        [Category("Marker")]
        [Description("Time in seconds from the start of the cinematic.")]
        public float Time { get; set; }

        [JsonIgnore]
        [Browsable(false)]
        public string DisplayLabel => string.IsNullOrWhiteSpace(Name) ? "Marker" : Name;
    }
}
