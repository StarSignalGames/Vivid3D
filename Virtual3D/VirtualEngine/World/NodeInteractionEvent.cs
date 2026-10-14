using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Engine interaction that starts a <c>.event</c> when Used (Interact / E).
    /// Subclass for custom gates; leave <see cref="EventPath"/> empty to no-op.
    /// </summary>
    public class NodeInteractionEvent : NodeInteraction
    {
        /// <summary>
        /// Project-relative path to a <c>.event</c> asset fired on Use / Interact.
        /// Drop an event file onto this property in the inspector.
        /// </summary>
        [ShowInEditor]
        [Category("Interaction")]
        [Description("Event (.event) started when this interaction is Used (E / Interact).")]
        public string? EventPath { get; set; }

        public NodeInteractionEvent()
        {
            Name = "NodeInteractionEvent";
        }

        /// <summary>Interact (E) currently routes through <see cref="Clicked"/>.</summary>
        public override void Clicked() => StartBoundEvent();

        public override void Used() => StartBoundEvent();

        /// <summary>Starts <see cref="EventPath"/> when set. Safe to call from subclasses.</summary>
        protected void StartBoundEvent()
        {
            if (string.IsNullOrWhiteSpace(EventPath))
                return;
            EventRunner.Start(EventPath);
        }
    }
}
