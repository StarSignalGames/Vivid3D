using System;
using Virtual3D.UI;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IBlendSpaceEditorMainMenu : IMainMenu
    {
        public Action? OnLoad { get; set; }
        public Action? OnSave { get; set; }

        public IBlendSpaceEditorMainMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Load Blend Space..."),
                Tooltip = Loc.T("Load a saved blend space (.blendspace.json)"),
                OnClick = () => OnLoad?.Invoke()
            });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Save Blend Space..."),
                Tooltip = Loc.T("Save the current blend space to JSON"),
                OnClick = () => OnSave?.Invoke()
            });

            AddItem(new IMenuItem { Text = Loc.T("File"), SubMenu = fileMenu });
        }
    }
}
