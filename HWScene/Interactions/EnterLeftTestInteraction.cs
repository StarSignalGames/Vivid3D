using Virtual3D.Core;
using Virtual3D.World;

/// <summary>
/// HWScene test interaction for Entered / Left on collision / interaction volumes.
/// Prints to the S3DEditor console panel.
/// </summary>
public class EnterLeftTestInteraction : NodeInteraction
{
    public EnterLeftTestInteraction()
    {
        Name = "EnterLeftTestInteraction";
    }

    public override void Entered()
    {
        EngineDiagnostics.EditorConsole?.WriteLine("Entered", 0.35f, 0.95f, 0.55f);
    }

    public override void Left()
    {
        EngineDiagnostics.EditorConsole?.WriteLine("Left", 0.95f, 0.55f, 0.35f);
    }
}
