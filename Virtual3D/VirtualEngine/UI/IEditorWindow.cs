using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// Base class for editor plugins. Project scripts that inherit from this type are
    /// discovered when S3DEditor starts and exposed through the main menu.
    /// </summary>
    public class IEditorWindow : IWindow
    {
        private static readonly Dictionary<string, IEditorWindow> _singletonInstances = new(StringComparer.Ordinal);

        public string MenuPath { get; private set; } = string.Empty;

        /// <summary>
        /// When true, only one instance of this plugin window is kept alive and reopened on menu click.
        /// </summary>
        public bool Singleton { get; protected set; } = true;

        protected void SetMenuName(string menuPath)
        {
            MenuPath = menuPath?.Trim() ?? string.Empty;
        }

        /// <summary>Alias for <see cref="SetMenuName"/> (docs historically used this name).</summary>
        protected void SetMenuPath(string menuPath) => SetMenuName(menuPath);

        /// <summary>
        /// Called from the constructor. Keep this lightweight — plugin discovery constructs
        /// instances only to read <see cref="MenuPath"/>. Put UI / IO work in
        /// <see cref="BuildEditorContent"/>.
        /// </summary>
        protected virtual void InitEditorWindow()
        {
        }

        /// <summary>
        /// Builds chrome and content the first time the window is opened from the menu.
        /// </summary>
        protected virtual void BuildEditorContent()
        {
        }

        private bool _contentBuilt;

        /// <summary>Ensures <see cref="BuildEditorContent"/> has run (idempotent).</summary>
        public void EnsureContentBuilt()
        {
            if (_contentBuilt)
                return;
            _contentBuilt = true;
            BuildEditorContent();
        }

        public IEditorWindow()
        {
            InitEditorWindow();
        }

        public static IEditorWindow Open(Type pluginType)
        {
            string key = GetPluginKey(pluginType);

            if (_singletonInstances.TryGetValue(key, out var existing))
            {
                existing.EnsureContentBuilt();
                existing.IsVisible = true;
                return existing;
            }

            var window = (IEditorWindow)Activator.CreateInstance(pluginType)!;
            window.EnsureContentBuilt();

            Action? pluginOnClose = window.OnClose;
            window.OnClose = () =>
            {
                if (window.Singleton)
                    _singletonInstances.Remove(key);

                pluginOnClose?.Invoke();
            };

            if (window.Singleton)
                _singletonInstances[key] = window;

            return window;
        }

        /// <summary>Invoked after C# plugin singletons are cleared (RL hosts subscribe).</summary>
        public static event Action? SingletonsCleared;

        public static void ClearSingletons()
        {
            foreach (var window in _singletonInstances.Values)
                window.IsVisible = false;

            _singletonInstances.Clear();
            SingletonsCleared?.Invoke();
        }

        private static string GetPluginKey(Type pluginType)
            => pluginType.FullName ?? pluginType.Name;
    }
}
