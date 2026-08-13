using System;
using Virtual3D.World;

/// <summary>
/// HWScene test interaction — drop onto any GraphNode in the scene tree.
/// Assign TargetLight, then Clicked / Used toggles that light on/off.
/// </summary>
public class TestNodeInteraction : NodeInteraction
{
    /// <summary>Optional GraphNode reference slot (drag a node from the scene graph).</summary>
    public GraphNode? TargetNode { get; set; }

    /// <summary>Light to toggle (drag a node that has a GameLight3D component).</summary>
    public GameLight3D? TargetLight { get; set; }

    public TestNodeInteraction()
    {
        Name = "TestNodeInteraction";
    }

    public override void Clicked()
    {
        ToggleLight("Clicked");
    }

    public override void DoubleClicked()
    {
        ToggleLight("DoubleClicked");
    }

    public override void Used()
    {
        ToggleLight("Used");
    }

    private void ToggleLight(string source)
    {
        if (TargetLight == null)
        {
            Console.WriteLine($"[TestNodeInteraction.{source}] No TargetLight assigned.");
            return;
        }

        TargetLight.IsEnabled = !TargetLight.IsEnabled;
        Console.WriteLine(
            $"[TestNodeInteraction.{source}] Light '{TargetLight.Owner?.Name ?? TargetLight.Name}' " +
            $"→ {(TargetLight.IsEnabled ? "ON" : "OFF")}");
    }
}
