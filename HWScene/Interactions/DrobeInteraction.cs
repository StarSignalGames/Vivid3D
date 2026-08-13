using System;
using Virtual3D.World;

/// <summary>
/// HWScene test interaction — drop onto a GraphNode (e.g. Drobe).
/// Each click starts <see cref="EventPath"/> (no once-only guard).
/// </summary>
public class DrobeInteraction : NodeInteraction
{
    /// <summary>
    /// .event asset to start on every click. Drop an event file onto this in the inspector.
    /// </summary>
    public string? EventPath { get; set; }

    public DrobeInteraction()
    {
        Name = "DrobeInteraction";
    }

    public override void Clicked()
    {
        if (string.IsNullOrWhiteSpace(EventPath))
        {
            Console.WriteLine("[DrobeInteraction] EventPath is empty.");
            return;
        }

        EventRunner.Start(EventPath);
    }
}
