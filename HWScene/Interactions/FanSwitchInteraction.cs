using System;
using Virtual3D.Core;
using Virtual3D.World;

/// <summary>
/// HWScene test interaction — drop onto any GraphNode in the scene tree.
/// Clicked toggles global register <c>FanOn</c> and optionally starts <see cref="EventPath"/>.
/// </summary>
public class FanSwitchInteraction : NodeInteraction
{
    /// <summary>
    /// Optional .event asset to start when this switch is clicked (after toggling FanOn).
    /// Drop an event file onto this property in the inspector.
    /// </summary>
    public string? EventPath { get; set; }

    public const string FanOnRegister = "FanOn";

    public FanSwitchInteraction()
    {
        Name = "FanSwitchInteraction";
    }

    public override void Clicked()
    {
        bool next = !Register.GetOrDefault(FanOnRegister, false);
        Register.Set(FanOnRegister, next);
        Console.WriteLine($"[FanSwitchInteraction] {FanOnRegister} = {next}");

        if (!string.IsNullOrWhiteSpace(EventPath))
            EventRunner.Start(EventPath);
    }

    public override void DoubleClicked()
    {
    }

    public override void Used()
    {
    }
}
