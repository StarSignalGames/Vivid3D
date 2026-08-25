using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public enum UnsavedChangesChoice
    {
        Cancel,
        DontSave,
        Save
    }

    public sealed class IUnsavedChangesDialog : IWindow
    {
        private bool _resolved;

        public IUnsavedChangesDialog(string message, Action<UnsavedChangesChoice> onChoice)
        {
            Title = Loc.T("Unsaved Changes");
            Size = new Vector2(460, 180);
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
                Size = new Vector2(420, 48),
                TextScale = 0.85f,
                WordWrap = true
            });

            var row = new IHBox { Size = new Vector2(420, 32), Interval = 10, AutoSizeChildren = false };

            void Resolve(UnsavedChangesChoice choice)
            {
                if (_resolved) return;
                _resolved = true;
                IsVisible = false;
                OwnerUI?.RemoveControl(this);
                onChoice(choice);
            }

            void AddBtn(string text, UnsavedChangesChoice choice)
            {
                var btn = new TextButton
                {
                    Text = text,
                    Size = new Vector2(120, 32),
                    TextScale = 0.85f,
                    ShowBody = true
                };
                btn.OnClick = () => Resolve(choice);
                row.AddChild(btn);
            }

            AddBtn(Loc.T("Save"), UnsavedChangesChoice.Save);
            AddBtn(Loc.T("Don't Save"), UnsavedChangesChoice.DontSave);
            AddBtn(Loc.T("Cancel"), UnsavedChangesChoice.Cancel);
            root.AddChild(row);

            OnClose = () => Resolve(UnsavedChangesChoice.Cancel);
        }

        public static void Show(GameUI ui, string message, Action<UnsavedChangesChoice> onChoice)
        {
            var dlg = new IUnsavedChangesDialog(message, onChoice);
            dlg.Position = new Vector2(
                Math.Max(40, (ui.Size.X - dlg.Size.X) * 0.5f),
                Math.Max(40, (ui.Size.Y - dlg.Size.Y) * 0.5f));
            ui.AddControl(dlg);
        }
    }
}
