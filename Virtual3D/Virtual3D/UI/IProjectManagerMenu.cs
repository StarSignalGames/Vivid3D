using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using VirtualEditor.Localization;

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
            projectMenu.AddItem(new IMenuItem { Text = Loc.T("Load Project"), Tooltip = Loc.T("Load an existing project"), OnClick = () => OnLoadProject?.Invoke() });
            projectMenu.AddItem(new IMenuItem { Text = Loc.T("Save Project"), Tooltip = Loc.T("Save the current project"), OnClick = () => OnSaveProject?.Invoke() });
            projectMenu.AddItem(new IMenuItem { IsSeparator = true });
            projectMenu.AddItem(new IMenuItem { Text = Loc.T("Back To Editor"), Tooltip = Loc.T("Return to the main editor screen"), OnClick = () => OnBackToEditor?.Invoke() });

            AddItem(new IMenuItem { Text = Loc.T("Project"), SubMenu = projectMenu });
        }
    }
}
