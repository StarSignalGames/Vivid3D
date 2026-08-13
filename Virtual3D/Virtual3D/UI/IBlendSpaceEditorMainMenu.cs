using System;
using Virtual3D.UI;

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
                Text = "Load Blend Space...",
                Tooltip = "Load a saved blend space (.blendspace.json)",
                OnClick = () => OnLoad?.Invoke()
            });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem
            {
                Text = "Save Blend Space...",
                Tooltip = "Save the current blend space to JSON",
                OnClick = () => OnSave?.Invoke()
            });

            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });
        }
    }
}
