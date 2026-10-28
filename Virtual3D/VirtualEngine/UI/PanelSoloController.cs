using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>
    /// Space-bar panel solo: the docked <see cref="IWindow"/> under the mouse fills the dock;
    /// Space again restores the previous dock layout from an in-memory snapshot (disk layout untouched).
    /// The layout change is queued and applied at the start of the next <see cref="GameUI.Update"/>
    /// so the tree is not rebuilt during <c>ProcessInput</c>.
    /// </summary>
    public static class PanelSoloController
    {
        private static GameUI? _ui;
        private static SavedLayoutDto? _snapshot;
        private static List<IWindow>? _knownWindows;
        private static IWindow? _soloed;
        private static Vector2 _floatingSavedPos;
        private static Vector2 _floatingSavedSize;
        private static bool _wasFloatingSolo;

        private static GameUI? _pendingUi;
        private static Action? _pending;

        public static bool IsSoloed => _snapshot != null || _wasFloatingSolo;

        public static void ApplyPending(GameUI ui)
        {
            if (_pending == null || !ReferenceEquals(_pendingUi, ui))
                return;
            var action = _pending;
            _pending = null;
            _pendingUi = null;
            action();
        }

        /// <summary>
        /// Queue a solo toggle for the dock panel under the cursor.
        /// Returns true when Space was handled.
        /// </summary>
        public static bool TryToggleFromHover(GameUI ui)
        {
            if (ui == null || _pending != null)
                return _pending != null && ReferenceEquals(_pendingUi, ui);

            if (PointerBlocksSolo())
                return false;

            if (IsSoloed && ReferenceEquals(_ui, ui))
            {
                Queue(ui, Restore);
                return true;
            }

            if (IsSoloed)
                return false;

            IWindow? target = PickWindowUnderMouse(ui) ?? ResolveSoloTarget(GameUI.HoveredControl);
            if (target == null || !target.PersistInLayout || target.NoDockingAllowed)
                return false;
            if (target.OwnerUI != null && !ReferenceEquals(target.OwnerUI, ui))
                return false;

            IWindow captured = target;
            Queue(ui, () =>
            {
                if (ui.Dock != null)
                    EnterDockSolo(ui, captured);
                else
                    EnterFloatingSolo(ui, captured);
            });
            return true;
        }

        private static void Queue(GameUI ui, Action action)
        {
            _pendingUi = ui;
            _pending = action;
        }

        private static bool PointerBlocksSolo()
        {
            // Typing: Space must insert a space / stay in the field, even if the mouse
            // has moved onto empty chrome or another panel while the field stays focused.
            if (GameUI.FocusedControlIsTextInput())
                return true;

            // Pointer over a text field, code view, or graph node picker also blocks solo.
            for (UIControl? c = GameUI.HoveredControl; c != null; c = c.Parent)
            {
                if (c is TextInput or ITextEditor or ICodeView)
                    return true;
                if (c is IGraphEditor or INodeControl)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Smallest visible docked/floating panel whose screen rect contains the cursor.
        /// Scene View often has no leaf widget under the pointer, so hover alone misses it.
        /// </summary>
        private static IWindow? PickWindowUnderMouse(GameUI ui)
        {
            Vector2 mouse = ui.LocalMousePosition;
            IWindow? best = null;
            float bestArea = float.MaxValue;

            void Consider(IWindow? window)
            {
                if (window == null || !window.IsVisible || !window.IsEnabled)
                    return;
                if (!window.PersistInLayout || window.NoDockingAllowed)
                    return;
                if (window.OwnerUI != null && !ReferenceEquals(window.OwnerUI, ui))
                    return;

                Vector2 abs = window.GetAbsolutePosition();
                if (mouse.X < abs.X || mouse.Y < abs.Y || mouse.X > abs.X + window.Size.X || mouse.Y > abs.Y + window.Size.Y)
                    return;

                float area = Math.Max(1f, window.Size.X * window.Size.Y);
                if (area < bestArea)
                {
                    best = window;
                    bestArea = area;
                }
            }

            void Walk(UIControl? node)
            {
                if (node == null || !node.IsVisible)
                    return;
                if (node is EditorTabGroup group)
                {
                    Consider(group.ActiveWindow);
                    return;
                }
                if (node is ISplitter splitter)
                {
                    Walk(splitter.Control1);
                    Walk(splitter.Control2);
                }
            }

            Walk(ui.Dock?.RootNode);

            foreach (var root in ui.Roots)
            {
                if (root is IWindow floating && floating.Parent == null)
                    Consider(floating);
            }

            return best;
        }

        internal static IWindow? ResolveSoloTarget(UIControl? from)
        {
            for (UIControl? c = from; c != null; c = c.Parent)
            {
                if (c is IWindow window && window.PersistInLayout && !window.NoDockingAllowed)
                    return window;

                if (c is EditorTabGroup group && group.ActiveWindow != null)
                    return group.ActiveWindow;
            }

            return null;
        }

        private static void EnterDockSolo(GameUI ui, IWindow target)
        {
            var dock = ui.Dock!;
            _ui = ui;
            _wasFloatingSolo = false;
            _soloed = target;
            _snapshot = dock.CaptureLayoutSnapshot();
            dock.SuspendLayoutAutosave = true;

            var all = new List<IWindow>();
            dock.CollectAllLayoutWindows(all);
            _knownWindows = all;

            foreach (var win in all)
                GameUI.EnsureFullyUndocked(win);

            foreach (var win in all)
            {
                if (ReferenceEquals(win, target))
                    continue;
                win.IsVisible = false;
                win.IsDraggable = true;
                win.IsResizable = true;
                win.IsInternal = false;
                win.ShowTitleBar = true;
                win.IsTabbed = false;
            }

            target.IsVisible = true;
            var group = new EditorTabGroup();
            group.AddWindow(target, activate: true);
            dock.RootNode = group;
            dock.RecalculateLayout();
        }

        private static void EnterFloatingSolo(GameUI ui, IWindow target)
        {
            _ui = ui;
            _soloed = target;
            _snapshot = null;
            _knownWindows = null;
            _wasFloatingSolo = true;
            _floatingSavedPos = target.Position;
            _floatingSavedSize = target.Size;

            float top = ui.UsesShellChrome ? ui.ShellTitleHeight : 0f;
            if (ui.MainMenu != null && ui.MainMenu.IsVisible)
                top += ui.MainMenu.Size.Y;
            if (ui.ToolBar != null && ui.ToolBar.IsVisible && !ui.ToolBar.IsFloating
                && ui.ToolBar.DockEdge == ToolBarDockEdge.Top)
                top += ui.ToolBar.MeasureDockSpan();
            else if (ui.ToolBar != null && ui.ToolBar.IsVisible && ui.ToolBar.IsFloating)
            { /* floating toolbar does not inset solo */ }
            else if (ui.ToolBar != null && ui.ToolBar.IsVisible)
                top += ui.ToolBar.Size.Y;

            Vector2 uiSize = ui.Size;
            target.Position = new Vector2(0f, top);
            target.Size = new Vector2(MathHelper.Max(1f, uiSize.X), MathHelper.Max(1f, uiSize.Y - top));
            target.IsVisible = true;
            target.ShowTitleBar = true;
        }

        private static void Restore()
        {
            var ui = _ui;
            var snapshot = _snapshot;
            var known = _knownWindows;
            var floatingSolo = _wasFloatingSolo;
            var soloed = _soloed;
            var savedPos = _floatingSavedPos;
            var savedSize = _floatingSavedSize;

            _ui = null;
            _snapshot = null;
            _knownWindows = null;
            _soloed = null;
            _wasFloatingSolo = false;

            if (ui == null)
                return;

            if (floatingSolo && soloed != null)
            {
                soloed.Position = savedPos;
                soloed.Size = savedSize;
                return;
            }

            if (ui.Dock != null && snapshot != null)
            {
                if (known != null)
                {
                    foreach (var win in known)
                        win.IsVisible = true;
                }

                ui.Dock.RestoreLayoutSnapshot(snapshot, known);
                ui.Dock.SuspendLayoutAutosave = false;
            }
        }
    }
}
