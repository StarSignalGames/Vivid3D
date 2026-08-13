using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class IFXDesignerMainMenu : IMainMenu
    {
        public Action? OnBackToEditor { get; set; }
        public Action? OnNewFX { get; set; }
        public Action? OnLoadFX { get; set; }
        public Action? OnSaveFX { get; set; }
        public Action? OnSetTestMap { get; set; }

        public IFXDesignerMainMenu()
        {
            // File Menu
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "New FX", Tooltip = "Create a new blank particle effect", OnClick = () => OnNewFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Load FX", Tooltip = "Load an existing particle effect file", OnClick = () => OnLoadFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = "Save FX", Tooltip = "Save the current particle effect to disk", OnClick = () => OnSaveFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Set Test Map", Tooltip = "Load a map for testing particle collisions", OnClick = () => OnSetTestMap?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Back To Editor", Tooltip = "Close the FX Designer and return to the main workspace", OnClick = () => OnBackToEditor?.Invoke() });
            
            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });

            // Edit Menu
            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = "Undo", ShortcutText = "Ctrl+Z", OnClick = () => Virtual3D.Core.HistoryManager.Undo() });
            editMenu.AddItem(new IMenuItem { Text = "Redo", ShortcutText = "Ctrl+Y", OnClick = () => Virtual3D.Core.HistoryManager.Redo() });
            AddItem(new IMenuItem { Text = "Edit", SubMenu = editMenu });
        }
    }
}
