using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;

namespace VirtualEditor.UI
{
    public enum MemoryExhaustedChoice
    {
        Cancel,
        Exit,
        SaveAndExit
    }

    public sealed class IMemoryExhaustedDialog : IWindow
    {
        private bool _resolved;

        public IMemoryExhaustedDialog(string message, Action<MemoryExhaustedChoice> onChoice)
        {
            Title = "Out of Memory";
            Size = new Vector2(520, 220);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = false;
            ShowCloseButton = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var root = new IVBox { Padding = new Vector4(16), Interval = 14, AutoSizeChildren = false };
            AddChild(root);

            root.AddChild(new TextLabel
            {
                Text = message,
                Size = new Vector2(480, 88),
                TextScale = 0.82f,
                WordWrap = true
            });

            var row = new IHBox { Size = new Vector2(480, 32), Interval = 10, AutoSizeChildren = false };

            void Resolve(MemoryExhaustedChoice choice)
            {
                if (_resolved) return;
                _resolved = true;
                IsVisible = false;
                OwnerUI?.RemoveControl(this);
                onChoice(choice);
            }

            void AddBtn(string text, float width, MemoryExhaustedChoice choice)
            {
                var btn = new TextButton
                {
                    Text = text,
                    Size = new Vector2(width, 32),
                    TextScale = 0.82f,
                    ShowBody = true
                };
                btn.OnClick = () => Resolve(choice);
                row.AddChild(btn);
            }

            AddBtn("Save and Exit", 150f, MemoryExhaustedChoice.SaveAndExit);
            AddBtn("Exit", 100f, MemoryExhaustedChoice.Exit);
            AddBtn("Cancel", 100f, MemoryExhaustedChoice.Cancel);
            root.AddChild(row);

            OnClose = () => Resolve(MemoryExhaustedChoice.Cancel);
        }

        public static void Show(GameUI ui, string detail, Action<MemoryExhaustedChoice> onChoice)
        {
            string message =
                "The editor ran out of video or system memory. Save the scene and exit to reset memory.\n\n" +
                detail;
            var dlg = new IMemoryExhaustedDialog(message, onChoice);
            dlg.Position = new Vector2(
                Math.Max(40, (ui.Size.X - dlg.Size.X) * 0.5f),
                Math.Max(40, (ui.Size.Y - dlg.Size.Y) * 0.5f));
            ui.AddControl(dlg);
        }
    }
}
