using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    /// <summary>Lays out project cards in a row; hover scales visually without shifting neighbors.</summary>
    internal sealed class ManagerProjectCardRow : UIControl
    {
        public float CardGap { get; set; } = 16f;
        public float BaseCardHeight { get; set; } = 168f;

        public ManagerProjectCardRow()
        {
            AcceptsChildren = true;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            LayoutCards();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutCards();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var back = new List<UIControl>();
            var front = new List<UIControl>();
            foreach (var child in Children)
            {
                if (child is IManagerGridCard card && card.HoverAmount > 0.01f)
                    front.Add(child);
                else
                    back.Add(child);
            }

            foreach (var child in back)
            {
                if (child.IsVisible)
                    child.Render(renderer, font);
            }

            foreach (var child in front)
            {
                if (child.IsVisible)
                    child.Render(renderer, font);
            }
        }

        private void LayoutCards()
        {
            float rowHeight = Math.Max(Size.Y, BaseCardHeight * 1.2f);
            float x = 0f;
            bool any = false;

            foreach (var child in Children)
            {
                if (child is not IManagerGridCard card || child is not UIControl uiChild)
                    continue;

                any = true;
                Vector2 visualSize = card.BaseSize * card.HoverScale;
                uiChild.Size = visualSize;
                uiChild.Position = new Vector2(x, (rowHeight - visualSize.Y) * 0.5f);
                x += card.BaseSize.X + CardGap;
            }

            if (!any)
                return;
        }
    }
}
