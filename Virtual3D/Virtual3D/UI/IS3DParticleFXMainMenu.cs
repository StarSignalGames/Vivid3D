using System;
using Virtual3D.UI;
using VirtualEditor.Localization;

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
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New FX"), Icon = ProceduralIcons.New, Tooltip = Loc.T("Create a new 3D particle effect"), OnClick = () => OnNewFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Load FX..."), Icon = ProceduralIcons.Load, Tooltip = Loc.T("Load a 3D particle effect file"), OnClick = () => OnLoadFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save FX"), Icon = ProceduralIcons.Save, Tooltip = Loc.T("Save the current 3D particle effect"), OnClick = () => OnSaveFX?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save FX As..."), Icon = ProceduralIcons.Save, Tooltip = Loc.T("Save the current 3D particle effect to a new file"), OnClick = () => OnSaveFXAs?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Back To Editor"), Icon = ProceduralIcons.Exit, Tooltip = Loc.T("Return to the workspace hub"), OnClick = () => OnBackToEditor?.Invoke() });
            AddItem(new IMenuItem { Text = Loc.T("File"), SubMenu = fileMenu });

            var createMenu = new IVerticalMenu();
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Billboard"),
                Tooltip = Loc.T("Add a blank camera-facing particle layer with a visible default spray"),
                OnClick = () => OnCreateBillboard?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Ribbon"),
                Tooltip = Loc.T("Add a blank ballistic ribbon/streak layer"),
                OnClick = () => OnCreateRibbon?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Tip Trail"),
                Tooltip = Loc.T("Add a blank tip-driven trail (wing tips, fins) that follows the emitter"),
                OnClick = () => OnCreateTipTrail?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Lightning"),
                Tooltip = Loc.T("Add a blank branching lightning bolt layer"),
                OnClick = () => OnCreateLightning?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Force Field"),
                Tooltip = Loc.T("Add a blank hex shield / force-field shell"),
                OnClick = () => OnCreateForceField?.Invoke()
            });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Afterburner"),
                Tooltip = Loc.T("Add a blank dual-shell afterburner plume (with tip ribbon)"),
                OnClick = () => OnCreateAfterburner?.Invoke()
            });
            createMenu.AddItem(new IMenuItem { IsSeparator = true });
            createMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Composite FX"),
                Tooltip = Loc.T("Add a blank multi-layer FX (burst + sparks) to customize"),
                OnClick = () => OnCreateComposite?.Invoke()
            });
            AddItem(new IMenuItem { Text = Loc.T("Create"), SubMenu = createMenu });

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Undo"), ShortcutText = "Ctrl+Z", OnClick = () => Virtual3D.Core.HistoryManager.Undo() });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Redo"), ShortcutText = "Ctrl+Y", OnClick = () => Virtual3D.Core.HistoryManager.Redo() });
            AddItem(new IMenuItem { Text = Loc.T("Edit"), SubMenu = editMenu });

            var viewMenu = new IVerticalMenu();
            viewMenu.AddItem(new IMenuItem { Text = Loc.T("Reset Camera"), OnClick = () => OnResetCamera?.Invoke() });
            AddItem(new IMenuItem { Text = Loc.T("View"), SubMenu = viewMenu });

            var windowsMenu = new IVerticalMenu();
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Preview"), Icon = ProceduralIcons.SceneView, OnClick = () => OnShowPreview?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("FX Scene Graph"), Icon = ProceduralIcons.SceneGraph, OnClick = () => OnShowFxSceneGraph?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Templates"), Icon = ProceduralIcons.PFX32, OnClick = () => OnShowTemplates?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Properties Editor"), Icon = ProceduralIcons.Properties, OnClick = () => OnShowProperties?.Invoke() });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Content Browser"), Icon = ProceduralIcons.Window, OnClick = () => OnShowContentBrowser?.Invoke() });
            AddItem(new IMenuItem { Text = Loc.T("Windows"), SubMenu = windowsMenu });
        }
    }
}
