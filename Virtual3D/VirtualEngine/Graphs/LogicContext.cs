using System.Collections.Generic;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Holds the runtime state for a logic graph execution.
    /// </summary>
    public class LogicContext
    {
        /// <summary>
        /// The GraphNode (Actor) that "owns" this execution.
        /// Useful for 'Self' nodes.
        /// </summary>
        public GraphNode? Self { get; set; }

        /// <summary>
        /// Time elapsed since the last frame.
        /// </summary>
        public float DeltaTime { get; set; }

        /// <summary>
        /// Global variables or ephemeral state for the current graph run.
        /// </summary>
        public Dictionary<string, object> Variables { get; } = new Dictionary<string, object>();

        /// <summary>
        /// Cached output values for the current tick to avoid redundant calculations.
        /// Clear this at the start of every 'Tick' event.
        /// </summary>
        private Dictionary<EditorPin, object?> _cachedValues = new Dictionary<EditorPin, object?>();

        public LogicContext(GraphNode? self = null)
        {
            Self = self;
        }

        public void ClearCache()
        {
            _cachedValues.Clear();
        }

        public object? GetCachedValue(EditorPin pin)
        {
            _cachedValues.TryGetValue(pin, out var val);
            return val;
        }

        public void SetCachedValue(EditorPin pin, object? value)
        {
            _cachedValues[pin] = value;
        }
    }
}
