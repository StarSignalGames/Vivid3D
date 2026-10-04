using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Virtual3D.Core;
using Virtual3D.Scripting;
using Virtual3D.UI;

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

            var assembly = ScriptManager.Instance.CurrentAssembly;
            if (assembly == null)
                return;

            var loadFailures = new StringBuilder();

            foreach (var type in assembly.GetTypes())
            {
                if (!IsEditorPluginType(type))
                    continue;

                try
                {
                    var probe = CreatePluginInstance(type);
                    if (string.IsNullOrWhiteSpace(probe.MenuPath))
                    {
                        string msg = $"{type.Name}: no menu path set (call SetMenuName in InitEditorWindow).";
                        Console.WriteLine($"[EditorPluginManager] Skipping {msg}");
                        loadFailures.AppendLine(msg);
                        continue;
                    }

                    _plugins.Add(new EditorPluginInfo(type, probe.MenuPath, probe.Title, probe.Singleton));
                    Console.WriteLine($"[EditorPluginManager] Found plugin {type.Name} at menu '{probe.MenuPath}'.");
                }
                catch (Exception ex)
                {
                    string msg = $"{type.Name}: {ex.Message}";
                    Console.WriteLine($"[EditorPluginManager] Failed to load plugin {msg}");
                    loadFailures.AppendLine(msg);
                }
            }

            if (loadFailures.Length > 0)
                ShowPluginError("Editor Plugin Discovery Failed", loadFailures.ToString());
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
                        var window = IEditorWindow.Open(plugin.Type);
                        showWindow(window);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[EditorPluginManager] Failed to open plugin {plugin.Type.Name}: {ex.Message}");
                        ShowPluginError(
                            "Editor Plugin Failed",
                            $"Could not open {plugin.Type.Name}:\n\n{ex.Message}");
                    }
                });

                if (leafItem != null)
                    _registeredMenuItems.Add(leafItem);
            }
        }

        private static void ShowPluginError(string title, string message)
        {
            var ui = GameManager.StateHost?.GetCurrentState()?.UI ?? GameManager.CurrentUI;
            if (ui == null)
            {
                Console.WriteLine($"[EditorPluginManager] {title}: {message}");
                return;
            }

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

        public Type Type { get; }
        public string MenuPath { get; }
        public string Title { get; }
        public bool Singleton { get; }
    }
}
