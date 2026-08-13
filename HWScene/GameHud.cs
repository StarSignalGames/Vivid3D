using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// HWScene test HUD — loads <c>ui/gamehud.ui</c>, draws a centered crosshair, and updates a status label.
/// Assign via Tools → Scene Settings → Scene Hud (drop this script).
/// </summary>
public class GameHud : HudBase
{
    private UICollection? _hudUi;
    private TextLabel? _statusLabel;
    private Tex2D? _crosshair;
    private float _elapsed;

    public override void OnInit()
    {
        _hudUi = AddUI("ui/gamehud.ui");
        _statusLabel = FindControl<TextLabel>(_hudUi, "StatusLabel");
        if (_statusLabel == null)
            Console.WriteLine("[GameHud] Warning: StatusLabel not found in ui/gamehud.ui");
        else
            _statusLabel.Text = "GameHud ready";

        try
        {
            _crosshair = LoadTexture("ui/crosshair.png");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GameHud] Failed to load ui/crosshair.png: {ex.Message}");
            _crosshair = null;
        }
    }

    public override void OnUpdate(float dt)
    {
        _elapsed += dt;
        if (_statusLabel != null)
            _statusLabel.Text = $"GameHud  {_elapsed:0.0}s";
    }

    public override void OnDrawHud()
    {
        if (_crosshair == null)
            return;

        Vector2 screen = GetScreenSize();
        if (screen.X <= 0f || screen.Y <= 0f)
            return;

        float w = _crosshair.Width > 1 ? _crosshair.Width : 32f;
        float h = _crosshair.Height > 1 ? _crosshair.Height : 32f;
        w = Math.Min(w, 114f);
        h = Math.Min(h, 114f);
        Vector2 size = new Vector2(w, h);
        Vector2 pos = (screen - size) * 0.5f;
        RenderTexture(_crosshair, pos, size);
    }

    public override void OnDestroy()
    {
        Console.WriteLine("[GameHud] Destroyed");
        if (_hudUi != null)
        {
            RemoveUI(_hudUi);
            _hudUi = null;
        }
        _statusLabel = null;
        _crosshair = null;
    }
}
