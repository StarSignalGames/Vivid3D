using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Virtual3D.Core;
using Virtual3D.Scripting;
using Virtual3D.UI;
using VirtualEngine.Resonance;

namespace VirtualEditor.EditorPlugins
{
    public sealed class EditorPluginManager
    {
        private readonly List<EditorPluginInfo> _plugins = new();
        private readonly List<IMenuItem> _registeredMenuItems = new();

        public IReadOnlyList<EditorPluginInfo> Plugins => _plugins;

        public void DiscoverPlugins()
        {
            _plugins.Clear();

            DiscoverCsharpPlugins();
            DiscoverResonancePlugins();
        }

        void DiscoverCsharpPlugins()
        {
            var assembly = ScriptManager.Instance.CurrentAssembly;
            if (assembly == null)
            {
                string reason = string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError)
                    ? "No compiled script assembly (CurrentAssembly is null)."
                    : ScriptManager.Instance.LastCompilationError;
                EngineDiagnostics.PrintError($"[EditorPluginManager] Cannot discover IEditorWindow plugins:\n{reason}");
                // ScriptManager already queues a MessageBox for compile failures — don't double-dialog.
                if (string.IsNullOrEmpty(ScriptManager.Instance.LastCompilationError))
                    ShowPluginError("Editor Window Compilation Failed", reason);
                return;
            }

            var loadFailures = new StringBuilder();
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
                foreach (var le in ex.LoaderExceptions)
                {
                    if (le == null) continue;
                    string msg = le.Message;
                    EngineDiagnostics.PrintError($"[EditorPluginManager] Type load error: {msg}");
                    loadFailures.AppendLine(msg);
                }
            }

            int pluginTypeCount = 0;
            foreach (var type in types)
            {
                if (!IsEditorPluginType(type))
                    continue;

                pluginTypeCount++;
                try
                {
                    var probe = CreatePluginInstance(type);
                    if (string.IsNullOrWhiteSpace(probe.MenuPath))
                    {
                        string msg = $"{type.Name}: no menu path set (call SetMenuName in InitEditorWindow).";
                        EngineDiagnostics.PrintWarning($"[EditorPluginManager] Skipping {msg}");
                        loadFailures.AppendLine(msg);
                        continue;
                    }

                    _plugins.Add(new EditorPluginInfo(type, probe.MenuPath, probe.Title, probe.Singleton));
                    EngineDiagnostics.Print($"[EditorPluginManager] Found plugin {type.Name} at menu '{probe.MenuPath}'.");
                }
                catch (Exception ex)
                {
                    string msg = $"{type.Name}: {ex.Message}";
                    EngineDiagnostics.PrintError($"[EditorPluginManager] Failed to load plugin {msg}");
                    if (ex.InnerException != null)
                        EngineDiagnostics.PrintError($"  Inner: {ex.InnerException.Message}");
                    loadFailures.AppendLine(msg);
                    if (ex.InnerException != null)
                        loadFailures.AppendLine($"  Inner: {ex.InnerException.Message}");
                }
            }

            if (pluginTypeCount == 0 && ScriptManager.Instance.IncludeEditorScripts)
            {
                EngineDiagnostics.PrintWarning(
                    "[EditorPluginManager] No IEditorWindow types in the compiled assembly. " +
                    "Place plugins under Code/Editor or EditorWindows and ensure they compile.");
            }

            if (loadFailures.Length > 0)
                ShowPluginError("Editor Plugin Discovery Failed", loadFailures.ToString());
        }

        void DiscoverResonancePlugins()
        {
            try
            {
                var mods = ResonanceSession.Current.DiscoverEditorMods();
                foreach (var mod in mods)
                {
                    _plugins.Add(EditorPluginInfo.FromResonance(mod.ScriptPath, mod.ClassName, mod.MenuPath, mod.Title));
                }

                if (mods.Count == 0)
                {
                    EngineDiagnostics.Print(
                        "[EditorPluginManager] No Resonance *.editormod EditorWindow plugins in this project " +
                        "(place class … < EditorWindow under Editor/ or elsewhere).");
                }
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintError($"[EditorPluginManager] Resonance editor discovery failed: {ex.Message}");
            }
        }

        public void RegisterMenuItems(IMainMenu mainMenu, Action<IWindow> showWindow)
        {
            if (mainMenu == null)
                throw new ArgumentNullException(nameof(mainMenu));
            if (showWindow == null)
                throw new ArgumentNullException(nameof(showWindow));

            foreach (var plugin in _plugins)
            {
                var leafItem = AddMenuPath(mainMenu, plugin.MenuPath, () =>
                {
                    try
                    {
                        var window = plugin.Open();
                        showWindow(window);
                    }
                    catch (Exception ex)
                    {
                        string name = plugin.DisplayName;
                        EngineDiagnostics.PrintError(
                            $"[EditorPluginManager] Failed to open plugin {name}: {ex.Message}");
                        ShowPluginError(
                            "Editor Plugin Failed",
                            $"Could not open {name}:\n\n{ex.Message}");
                    }
                });

                if (leafItem != null)
                    _registeredMenuItems.Add(leafItem);
            }
        }

        private static void ShowPluginError(string title, string message)
        {
            EngineDiagnostics.PrintError($"[EditorPluginManager] {title}:\n{message}");

            var ui = GameManager.StateHost?.GetCurrentState()?.UI ?? GameManager.CurrentUI;
            if (ui == null)
                return;

            if (ui.Overlays.OfType<IMessageBox>().Any(b => b.Title == title))
                return;

            IMessageBox.Show(ui, title, message);
        }

        public void ClearRegisteredMenuItems()
        {
            foreach (var item in _registeredMenuItems)
            {
                item.Parent?.RemoveChild(item);
            }

            _registeredMenuItems.Clear();
        }

        public void Refresh(IMainMenu mainMenu, Action<IWindow> showWindow)
        {
            IEditorWindow.ClearSingletons();
            ClearRegisteredMenuItems();
            DiscoverPlugins();
            RegisterMenuItems(mainMenu, showWindow);
        }

        private static bool IsEditorPluginType(Type type)
        {
            return !type.IsAbstract
                && !type.IsInterface
                && type != typeof(IEditorWindow)
                && type != typeof(RlEditorWindow)
                && typeof(IEditorWindow).IsAssignableFrom(type);
        }

        private static IEditorWindow CreatePluginInstance(Type type)
        {
            return (IEditorWindow)Activator.CreateInstance(type)!;
        }

        private static IMenuItem? AddMenuPath(IMainMenu mainMenu, string menuPath, Action onClick)
        {
            var parts = menuPath
                .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 0)
                return null;

            string rootName = parts[0];
            var rootTab = mainMenu.Children.OfType<IMenuItem>().FirstOrDefault(item => item.Text == rootName);

            if (parts.Length == 1)
            {
                if (rootTab == null)
                {
                    rootTab = new IMenuItem(rootName, onClick);
                    mainMenu.AddItem(rootTab);
                    return rootTab;
                }

                var rootMenu = GetOrCreateSubMenu(rootTab);
                var leaf = new IMenuItem { Text = rootName, OnClick = onClick };
                rootMenu.AddItem(leaf);
                return leaf;
            }

            if (rootTab == null)
            {
                var rootMenu = new IVerticalMenu();
                rootTab = new IMenuItem(rootName, null) { SubMenu = rootMenu };
                mainMenu.AddItem(rootTab);
            }

            var currentMenu = GetOrCreateSubMenu(rootTab);
            for (int i = 1; i < parts.Length - 1; i++)
            {
                string segment = parts[i];
                var segmentItem = currentMenu.Children
                    .OfType<IMenuItem>()
                    .FirstOrDefault(item => item.Text == segment && item.SubMenu != null);

                if (segmentItem == null)
                {
                    var segmentMenu = new IVerticalMenu();
                    segmentItem = new IMenuItem(segment, null) { SubMenu = segmentMenu };
                    currentMenu.AddItem(segmentItem);
                }

                currentMenu = segmentItem.SubMenu!;
            }

            string leafName = parts[^1];
            var leafItem = new IMenuItem { Text = leafName, OnClick = onClick };
            currentMenu.AddItem(leafItem);
            return leafItem;
        }

        private static IVerticalMenu GetOrCreateSubMenu(IMenuItem menuItem)
        {
            if (menuItem.SubMenu == null)
                menuItem.SubMenu = new IVerticalMenu();

            return menuItem.SubMenu;
        }
    }

    public sealed class EditorPluginInfo
    {
        public EditorPluginInfo(Type type, string menuPath, string title, bool singleton)
        {
            Type = type;
            MenuPath = menuPath;
            Title = title;
            Singleton = singleton;
        }

        EditorPluginInfo(string scriptPath, string className, string menuPath, string title)
        {
            ScriptPath = scriptPath;
            ClassName = className;
            MenuPath = menuPath;
            Title = title;
            Singleton = true;
        }

        public static EditorPluginInfo FromResonance(string scriptPath, string className, string menuPath, string title) =>
            new(scriptPath, className, menuPath, title);

        public Type? Type { get; }
        public string? ScriptPath { get; }
        public string? ClassName { get; }
        public string MenuPath { get; }
        public string Title { get; }
        public bool Singleton { get; }

        public bool IsResonance => !string.IsNullOrEmpty(ScriptPath);

        public string DisplayName => IsResonance ? (ClassName ?? "RlEditorWindow") : (Type?.Name ?? "EditorWindow");

        public IEditorWindow Open()
        {
            if (IsResonance)
                return RlEditorWindow.Open(ScriptPath!, ClassName ?? "");
            return IEditorWindow.Open(Type!);
        }
    }
}
