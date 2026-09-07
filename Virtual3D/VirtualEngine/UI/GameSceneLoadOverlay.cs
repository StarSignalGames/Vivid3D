using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Full-screen game loading UI: optional scene image, "Loading {SceneName}", and a 0–100% bar.
    /// </summary>
    public sealed class GameSceneLoadOverlay : UIControl
    {
        private readonly IImage? _image;
        private readonly TextLabel _label;
        private readonly IProgressBar _bar;
        private volatile float _progress;

        public GameSceneLoadOverlay(string? sceneDisplayName = null, string? sceneImagePath = null)
        {
            CanBeEdited = false;
            CanFocus = false;
            BackgroundColor = new Vector4(0.04f, 0.04f, 0.06f, 1f);

            if (!string.IsNullOrWhiteSpace(sceneImagePath))
            {
                _image = new IImage
                {
                    Name = "SceneImage",
                    KeepAspectRatio = true,
                    CanBeEdited = false,
                    TexturePath = sceneImagePath
                };
                AddChild(_image);
            }

            string name = string.IsNullOrWhiteSpace(sceneDisplayName) ? "Scene" : sceneDisplayName.Trim();
            _label = new TextLabel
            {
                Text = $"Loading {name}",
                Size = new Vector2(420, 28),
                TextScale = 1.05f,
                TextColor = Vector4.One,
                HorizontalAlignment = UIAlignment.Center,
                CanBeEdited = false
            };
            AddChild(_label);

            _bar = new IProgressBar
            {
                Size = new Vector2(420, 22),
                Progress = 0f,
                SmoothAnimation = false,
                ShowPercentage = true,
                CanBeEdited = false
            };
            AddChild(_bar);
        }

        /// <summary>Progress in 0–1. Status strings from the loader are ignored.</summary>
        public void Report(float fraction)
        {
            _progress = Math.Clamp(fraction, 0f, 1f);
            // Apply immediately — load reports often arrive after this frame's OnUpdate.
            _bar.Progress = _progress;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            var ui = OwnerUI;
            if (ui != null)
            {
                Size = ui.Size;
                Position = Vector2.Zero;
            }

            float barW = Math.Min(420f, Math.Max(160f, Size.X * 0.45f));
            float cx = (Size.X - barW) * 0.5f;
            float cy = Size.Y * 0.5f;

            if (_image != null)
            {
                float imgW = Math.Min(Size.X * 0.7f, 640f);
                float imgH = Math.Min(Size.Y * 0.35f, 360f);
                _image.Size = new Vector2(imgW, imgH);
                _image.Position = new Vector2((Size.X - imgW) * 0.5f, Math.Max(24f, cy - imgH - 72f));
            }

            _label.Size = new Vector2(barW, 28);
            _label.Position = new Vector2(cx, cy - 44);
            _bar.Size = new Vector2(barW, 22);
            _bar.Position = new Vector2(cx, cy);
            _bar.Progress = _progress;
        }

        public static GameSceneLoadOverlay Show(GameUI ui, string? sceneDisplayName = null, string? sceneImagePath = null)
        {
            var overlay = new GameSceneLoadOverlay(sceneDisplayName, sceneImagePath);
            ui.AddControl(overlay);
            overlay.Size = ui.Size;
            return overlay;
        }
    }
}
