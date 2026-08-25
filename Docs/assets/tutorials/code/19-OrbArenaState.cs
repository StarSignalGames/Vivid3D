using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.States;
using Virtual3D.UI;

public class OrbArenaState : State
{
    private TextLabel? _score;
    private int _orbs;

    public override void InitState()
    {
        base.InitState();
        var hud = ResourceManager.LoadUI(
            "ui/orb-arena.ui",
            new Vector2(Window.ClientSize.X, Window.ClientSize.Y));
        UI.AddCollection(hud);
        _score = hud.FindControl<TextLabel>("Score Label");
        SetScore(0);
    }

    public void SetScore(int value)
    {
        _orbs = value;
        if (_score != null)
            _score.Text = "Orbs: " + value;
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);
        float dt = (float)args.Time;
        _ = dt;
    }
}
