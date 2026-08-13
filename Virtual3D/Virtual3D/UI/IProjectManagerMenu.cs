using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class IProjectManagerMenu : IMainMenu
    {
        public Action? OnBackToEditor { get; set; }
        public Action? OnLoadProject { get; set; }
        public Action? OnSaveProject { get; set; }

        public IProjectManagerMenu()
        {
            // Project Menu
            var projectMenu = new IVerticalMenu();
            projectMenu.AddItem(new IMenuItem { Text = "Load Project", Tooltip = "Load an existing project", OnClick = () => OnLoadProject?.Invoke() });
            projectMenu.AddItem(new IMenuItem { Text = "Save Project", Tooltip = "Save the current project", OnClick = () => OnSaveProject?.Invoke() });
            projectMenu.AddItem(new IMenuItem { IsSeparator = true });
            projectMenu.AddItem(new IMenuItem { Text = "Back To Editor", Tooltip = "Return to the main editor screen", OnClick = () => OnBackToEditor?.Invoke() });

            AddItem(new IMenuItem { Text = "Project", SubMenu = projectMenu });
        }
    }
}
