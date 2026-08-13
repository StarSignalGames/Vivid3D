using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>Rounded inset panel used for grouped editor/plugin content.</summary>
    public class IInsetPanel : UIControl
    {
        public IInsetPanel()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            CanBeEdited = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRoundedRectGradientVertical(
                Vector2.Zero,
                Size,
                theme.InputBgColor * new Vector4(1f, 1f, 1f, 0.92f),
                theme.BackgroundColor * new Vector4(1f, 1f, 1f, 0.88f),
                theme.ButtonCornerRadius,
                BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(
                Vector2.Zero,
                Size,
                theme.InputBorderColor * new Vector4(1f, 1f, 1f, 0.85f),
                theme.ButtonCornerRadius,
                1f,
                BlendMode.Alpha);

            base.OnRender(renderer, font);
        }
    }
}
