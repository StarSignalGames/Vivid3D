using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Lays out hub cards in a row, expanding hovered cards and shifting neighbors to the right.</summary>
    public sealed class EditorHubCardRow : UIControl
    {
        public float CardGap { get; set; } = 16f;
        public float BaseCardHeight { get; set; } = 136f;

        public EditorHubCardRow()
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
            if (BackgroundColor.W > 0f)
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);

            var back = new List<UIControl>();
            var front = new List<UIControl>();
            foreach (var child in Children)
            {
                if (child is EditorHubWorkspaceCard card && card.HoverAmount > 0.01f)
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
            var cards = new List<EditorHubWorkspaceCard>();
            foreach (var child in Children)
            {
                if (child is EditorHubWorkspaceCard card)
                    cards.Add(card);
            }

            if (cards.Count == 0)
                return;

            float rowHeight = Math.Max(Size.Y, BaseCardHeight * 1.2f);
            float x = 0f;

            foreach (var card in cards)
            {
                Vector2 visualSize = card.BaseSize * card.HoverScale;
                card.Size = visualSize;
                card.Position = new Vector2(x, (rowHeight - visualSize.Y) * 0.5f);
                x += visualSize.X + CardGap;
            }
        }
    }
}
