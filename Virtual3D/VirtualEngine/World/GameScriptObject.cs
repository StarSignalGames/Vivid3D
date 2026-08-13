using System;
using System.ComponentModel;
using System.IO;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Core;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public abstract class GameScriptObject : GameObject
    {
        [Browsable(false)]
        public string ScriptFilePath { get; set; } = string.Empty;

        private static Tex2D? _editorIcon;

        public virtual void OnInit()
        {
        }

        public override void RenderEditor(Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)
        {
            if (ProjectInfo.Mode != EngineMode.Editor) return;

            if (_editorIcon == null)
            {
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/scriptobject.png");
                if (File.Exists(iconPath))
                    _editorIcon = new Tex2D(iconPath);
                else
                {
                    // Try the fallback script_icon.png if scriptobject.png is missing
                    string fallbackPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/script_icon.png");
                    if (File.Exists(fallbackPath))
                        _editorIcon = new Tex2D(fallbackPath);
                }
            }

            float relX = (WorldPosition.X - camera.Position.X) * camera.Scale;
            float relY = (WorldPosition.Y - camera.Position.Y) * camera.Scale;
            Vector2 p = viewCenter + GameMaths.RotateVec2(new Vector2(relX, relY), camera.Rotation);

            if (_editorIcon != null)
            {
                renderer.DrawQuad(
                    p + new Vector2(-iconSize / 2, -iconSize / 2),
                    p + new Vector2(-iconSize / 2,  iconSize / 2),
                    p + new Vector2( iconSize / 2,  iconSize / 2),
                    p + new Vector2( iconSize / 2, -iconSize / 2),
                    Vector4.One, _editorIcon, Vector2.Zero, Vector2.One);
            }
            else
            {
                // Fallback: white square
                renderer.DrawRect(p - new Vector2(iconSize * 0.5f), new Vector2(iconSize), new Vector4(0.6f, 0.8f, 1.0f, 0.9f), null);
            }

            if (isSelected)
            {
                renderer.DrawRectOutline(p - new Vector2(iconSize * 0.6f), new Vector2(iconSize * 1.2f), new Vector4(1, 1, 1, 1), 2.0f);
            }
        }

        public override void Update(float dt)
        {
            // Call the user-facing update hook only during play
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                OnUpdate(dt);
            }
            // Then propagate to children (lights etc.)
            base.Update(dt);
        }

        public virtual void OnUpdate(float dt)
        {
        }

        public virtual void OnRender(Draw2D renderer)
        {
        }

        public virtual void OnPlay()
        {
        }

        public virtual void OnPause()
        {
        }

        public override void OnStop()
        {
        }
    }
}
