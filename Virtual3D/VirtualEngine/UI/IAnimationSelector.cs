using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.UI
{
    /// <summary>
    /// A small modal window to select an animation from a GameSprite.
    /// Used by the Cinematic Editor to record animation keyframes.
    /// </summary>
    public class IAnimationSelector : IWindow
    {
        public Action<string>? OnAnimationSelected;

        private string? _selectedAnim;
        private ISelector _selector;

        public IAnimationSelector(GameSprite sprite)
        {
            Title = "Select Animation";
            Size = new Vector2(240, 300);
            ShowTitleBar = true;
            ShowCloseButton = true;
            IsDraggable = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var root = new IVBox { Padding = new Vector4(10), Interval = 8, AutoSizeChildren = false, StretchWidth = true, Size = new Vector2(240, 300) };
            AddChild(root);

            _selectedAnim = sprite.CurrentAnimation?.Name ?? "Idle";

            var selectorLabel = new TextLabel { Text = "Selected Animation:", Size = new Vector2(220, 20), TextScale = 0.65f, TextColor = new Vector4(0.6f, 0.6f, 0.6f, 1.0f) };
            root.AddChild(selectorLabel);

            var animNames = sprite.Animations.Select(a => a.Name).ToList();
            _selector = new ISelector { Label = "Anim", Items = animNames, Size = new Vector2(220, 32), TextScale = 0.75f };
            _selector.SelectedIndex = animNames.IndexOf(_selectedAnim);
            _selector.OnSelectedIndexChanged = (idx) => _selectedAnim = animNames[idx];
            root.AddChild(_selector);

            PopulateAnimations(sprite);
            root.AddChild(new IVBox { Size = new Vector2(220, 10) }); // Spacer

            var createBtn = new TextButton { Text = "Create Keyframe", Size = new Vector2(220, 36), ShowBody = true, NormalColor = new Vector4(0.25f, 0.55f, 0.35f, 1.0f) };
            createBtn.OnClick = () => {
                if (!string.IsNullOrEmpty(_selectedAnim))
                {
                    OnAnimationSelected?.Invoke(_selectedAnim);
                    IsVisible = false;
                    IsEnabled = false;
                    OnClose?.Invoke();
                }
            };
            root.AddChild(createBtn);
        }

        private void PopulateAnimations(GameSprite sprite)
        {
            // Initializing selected animation from sprite if possible
            if (string.IsNullOrEmpty(_selectedAnim) && sprite.Animations.Count > 0)
                _selectedAnim = sprite.Animations[0].Name;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
        }
    }
}
