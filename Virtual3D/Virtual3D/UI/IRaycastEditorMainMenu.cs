using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class IRaycastEditorMainMenu : IMainMenu
    {
        public Action? OnBackToEditor { get; set; }
        public Action? OnSetTestMap { get; set; }
        public Action? OnConfigure { get; set; }

        public IRaycastEditorMainMenu()
        {
            // File Menu
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "Set Test Map", Tooltip = "Select a map to use as the raycasting base", OnClick = () => OnSetTestMap?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Back To Editor", Tooltip = "Return to the main editor menu", OnClick = () => OnBackToEditor?.Invoke() });
            
            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });

            // Edit Menu
            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = "Undo", ShortcutText = "Ctrl+Z", OnClick = () => Virtual3D.Core.HistoryManager.Undo() });
            editMenu.AddItem(new IMenuItem { Text = "Redo", ShortcutText = "Ctrl+Y", OnClick = () => Virtual3D.Core.HistoryManager.Redo() });
            AddItem(new IMenuItem { Text = "Edit", SubMenu = editMenu });

            // Raycaster Menu
            var raycasterMenu = new IVerticalMenu();
            raycasterMenu.AddItem(new IMenuItem { Text = "Configure", Tooltip = "Adjust rendering settings and resolution", OnClick = () => OnConfigure?.Invoke() });
            AddItem(new IMenuItem { Text = "Raycaster", SubMenu = raycasterMenu });

            // Help Menu
            var helpMenu = new IVerticalMenu();
            helpMenu.AddItem(new IMenuItem { Text = "Controls", OnClick = () => Console.WriteLine("RMB + Drag to Rotate") });
            AddItem(new IMenuItem { Text = "Help", SubMenu = helpMenu });
        }
    }
}
