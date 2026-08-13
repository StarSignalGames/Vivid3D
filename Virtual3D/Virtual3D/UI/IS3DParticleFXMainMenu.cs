using System;
using Virtual3D.UI;

namespace VirtualEditor.UI
{
    public class IS3DParticleFXMainMenu : IMainMenu
    {
        public Action? OnBackToEditor { get; set; }
        public Action? OnNewFX { get; set; }
        public Action? OnLoadFX { get; set; }
        public Action? OnSaveFX { get; set; }
        public Action? OnSaveFXAs { get; set; }
        public Action? OnShowPreview { get; set; }
        public Action? OnShowProperties { get; set; }
        public Action? OnShowContentBrowser { get; set; }
        public Action? OnShowFxSceneGraph { get; set; }
        public Action? OnShowTemplates { get; set; }
        public Action? OnResetCamera { get; set; }

        public Action? OnCreateBillboard { get; set; }
        public Action? OnCreateRibbon { get; set; }
        public Action? OnCreateTipTrail { get; set; }
        public Action? OnCreateLightning { get; set; }
        public Action? OnCreateForceField { get; set; }
        public Action? OnCreateAfterburner { get; set; }
        public Action? OnCreateComposite { get; set; }

        public IS3DParticleFXMainMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "New FX", Icon = ProceduralIcons.New, Tooltip = "Create a new 3D particle effect", OnClick = () => OnNewFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Load FX...", Icon = ProceduralIcons.Load, Tooltip = "Load a 3D particle effect file", OnClick = () => OnLoadFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = "Save FX", Icon = ProceduralIcons.Save, Tooltip = "Save the current 3D particle effect", OnClick = () => OnSaveFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = "Save FX As...", Icon = ProceduralIcons.Save, Tooltip = "Save the current 3D particle effect to a new file", OnClick = () => OnSaveFXAs?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Back To Editor", Icon = ProceduralIcons.Exit, Tooltip = "Return to the workspace hub", OnClick = () => OnBackToEditor?.Invoke() });
            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });

            var createMenu = new IVerticalMenu();
            createMenu.AddItem(new IMenuItem
            {
                Text = "Billboard",
                Tooltip = "Add a blank camera-facing particle layer with a visible default spray",
                OnClick = () => OnCreateBillboard?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Ribbon",
                Tooltip = "Add a blank ballistic ribbon/streak layer",
                OnClick = () => OnCreateRibbon?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Tip Trail",
                Tooltip = "Add a blank tip-driven trail (wing tips, fins) that follows the emitter",
                OnClick = () => OnCreateTipTrail?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Lightning",
                Tooltip = "Add a blank branching lightning bolt layer",
                OnClick = () => OnCreateLightning?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Force Field",
                Tooltip = "Add a blank hex shield / force-field shell",
                OnClick = () => OnCreateForceField?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Afterburner",
                Tooltip = "Add a blank dual-shell afterburner plume (with tip ribbon)",
                OnClick = () => OnCreateAfterburner?.Invoke()
            });
            createMenu.AddItem(new IMenuItem { IsSeparator = true });
            createMenu.AddItem(new IMenuItem
            {
                Text = "Composite FX",
                Tooltip = "Add a blank multi-layer FX (burst + sparks) to customize",
                OnClick = () => OnCreateComposite?.Invoke()
            });
            AddItem(new IMenuItem { Text = "Create", SubMenu = createMenu });

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = "Undo", ShortcutText = "Ctrl+Z", OnClick = () => Virtual3D.Core.HistoryManager.Undo() });
            editMenu.AddItem(new IMenuItem { Text = "Redo", ShortcutText = "Ctrl+Y", OnClick = () => Virtual3D.Core.HistoryManager.Redo() });
            AddItem(new IMenuItem { Text = "Edit", SubMenu = editMenu });

            var viewMenu = new IVerticalMenu();
            viewMenu.AddItem(new IMenuItem { Text = "Reset Camera", OnClick = () => OnResetCamera?.Invoke() });
            AddItem(new IMenuItem { Text = "View", SubMenu = viewMenu });

            var windowsMenu = new IVerticalMenu();
            windowsMenu.AddItem(new IMenuItem { Text = "Preview", Icon = ProceduralIcons.SceneView, OnClick = () => OnShowPreview?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = "FX Scene Graph", Icon = ProceduralIcons.SceneGraph, OnClick = () => OnShowFxSceneGraph?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = "Templates", Icon = ProceduralIcons.PFX32, OnClick = () => OnShowTemplates?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = "Properties Editor", Icon = ProceduralIcons.Properties, OnClick = () => OnShowProperties?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = "Content Browser", Icon = ProceduralIcons.Window, OnClick = () => OnShowContentBrowser?.Invoke() });
            AddItem(new IMenuItem { Text = "Windows", SubMenu = windowsMenu });
        }
    }
}
