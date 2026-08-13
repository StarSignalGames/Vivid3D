using System;
using System.ComponentModel;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// StarWing interaction — drop onto any GraphNode.
/// When <see cref="Clicked"/> is called, starts the assigned <see cref="EventPath"/> (.event).
/// </summary>
public class StarWingInteraction : NodeInteraction
{
    /// <summary>
    /// .event asset to start when this interaction is clicked.
    /// Drop an event file onto this property in the inspector.
    /// </summary>
    [ShowInEditor]
    [Category("Event")]
    [Description("Project-relative .event started when Clicked() is called.")]
    public string? EventPath { get; set; }

    public StarWingInteraction()
    {
        Name = "StarWing Interaction";
    }

    public override void Clicked()
    {
        if (!IsActive)
            return;

        if (string.IsNullOrWhiteSpace(EventPath))
        {
            Console.WriteLine("[StarWingInteraction] EventPath is empty.");
            return;
        }

        EventRunner.Start(EventPath);
    }
}
