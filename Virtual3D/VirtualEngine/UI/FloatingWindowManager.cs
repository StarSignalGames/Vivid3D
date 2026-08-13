using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// Manages real OS windows for undocked <see cref="IWindow"/> panels.
    /// Each frame: sync hosts with floating panels, poll events, update, render.
    /// </summary>
    public static class FloatingWindowManager
    {
        private static readonly Dictionary<IWindow, FloatingWindowHost> _hosts =
            new Dictionary<IWindow, FloatingWindowHost>();

        /// <summary>
        /// When false (default), undocked panels stay inside the main editor client —
        /// matching the DX12 backend. Satellite OS windows each allocate a Vulkan
        /// swapchain and call <c>DeviceWaitIdle</c> on first present, which drops
        /// the editor to single-digit FPS (Blend Space, Particle FX, etc.).
        /// </summary>
        public static bool EnableOsFloatingWindows { get; set; } = false;

        /// <summary>When true, the main window should not drive GameInput or ProcessInput.</summary>
        public static bool SuppressMainUiInput { get; private set; }

        public static bool IsAnyExternalPanelDragging =>
            _hosts.Values.Any(h => h.Panel.IsExternalPanelDragging);

        public static bool IsExternal(IWindow? window) =>
            window != null && window.IsExternalFloating;

        public static bool IsExternalOverlay(UIControl control) =>
            control.ExternalOverlayHost is IWindow w && IsExternal(w);

        /// <summary>OS floating panel currently receiving input this frame.</summary>
        public static IWindow? InputHostPanel { get; private set; }

        internal static void SetInputHostPanel(IWindow? panel) => InputHostPanel = panel;

        public static bool TryGetHost(IWindow panel, out FloatingWindowHost host) =>
            _hosts.TryGetValue(panel, out host!);

        public static void SetHostBounds(IWindow panel, Vector2 screenTopLeft, Vector2 clientSize)
        {
            if (!TryGetHost(panel, out var host)) return;
            host.SetBounds(
                new Vector2i((int)MathF.Round(screenTopLeft.X), (int)MathF.Round(screenTopLeft.Y)),
                new Vector2i(
                    Math.Max(240, (int)MathF.Round(clientSize.X)),
                    Math.Max(180, (int)MathF.Round(clientSize.Y))));
        }

        /// <summary>
        /// Poll satellite events and route input before the main window updates GameUI.
        /// </summary>
        public static void EarlyFrame(FrameEventArgs args)
        {
            if (!EnableOsFloatingWindows)
            {
                // Match DX12: no satellite hosts. Clear any leftover state from a prior session.
                if (_hosts.Count > 0)
                    ShutdownHostsOnly();
                SuppressMainUiInput = false;
                SetInputHostPanel(null);
                DragPreviewManager.EarlyFrame(args);
                return;
            }

            if (VulkanEngine.Context == null) return;
            var ui = GameManager.CurrentUI;
            if (ui == null) return;

            UiCoordinates.SyncScreenMouse();

            SyncHosts(ui);

            foreach (var host in _hosts.Values.ToList())
            {
                host.PollEvents();
                if (!host.Panel.IsVisible)
                    RemoveHost(host.Panel);
            }

            SuppressMainUiInput = false;
            SetInputHostPanel(null);
            UIControl.MouseWheelConsumed = false;
            GameInput.BeginInputFrame();

            // Win32 resize cursors for the topmost satellite under the pointer.
            foreach (var host in _hosts.Values.Reverse())
            {
                if (!host.CanReceiveInputAtCursor()) continue;
                host.SyncSystemCursor();
                break;
            }

            // Title-bar drag on an external panel: keep updating even when cursor is over the main window.
            foreach (var host in _hosts.Values)
            {
                if (host.Panel.IsExternalPanelDragging)
                {
                    host.ProcessExternalDrag(ui);
                    SuppressMainUiInput = true;
                    break;
                }
            }

            if (!SuppressMainUiInput)
            {
                // Locked resize/drag must keep receiving input even if the cursor leaves the client area.
                if (GameUI.MouseLockedControl is IWindow lockedWin
                    && TryGetHost(lockedWin, out var lockHost)
                    && (lockedWin.IsResizing || lockedWin.IsExternalPanelDragging))
                {
                    lockHost.ApplyInputAndProcess();
                    SuppressMainUiInput = true;
                }
                else
                {
                    // Normal interaction when cursor is over a visible (topmost) satellite client area.
                    foreach (var host in _hosts.Values.Reverse())
                    {
                        if (!host.IsMouseInClientArea()) continue;
                        if (!host.CanReceiveInputAtCursor() && !host.HasScrollInputThisFrame()) continue;
                        host.ApplyInputAndProcess();
                        SuppressMainUiInput = true;
                        break;
                    }
                }
            }

            if (!SuppressMainUiInput)
            {
                // Clear hover left on an OS floating panel when the cursor moved back to the main window.
                if (GameUI.HoveredControl?.FindExternalFloatingWindow() != null)
                    GameUI.HoveredControl = null;
            }

            // Re-sync after drag/dock may have changed panel parent (closes OS hosts same frame).
            SyncHosts(ui);
            DragPreviewManager.EarlyFrame(args);
        }

        public static void PrepareExternalDrop(IWindow panel)
        {
            if (!TryGetHost(panel, out var host)) return;
            var ui = panel.OwnerUI;
            if (ui == null) return;
            host.UpdateDockPreview(ui);
        }

        public static void EndExternalPanelDrag(IWindow panel)
        {
            if (TryGetHost(panel, out var host))
                host.ResetPanelDrag();
        }

        public static void LateFrame(FrameEventArgs args)
        {
            if (!EnableOsFloatingWindows || VulkanEngine.Context == null)
            {
                DragPreviewManager.LateFrame(args);
                return;
            }

            // Focused text/number fields must keep receiving keys even when the cursor
            // is over the main window or another panel (main input may have overwritten Keys).
            foreach (var host in _hosts.Values)
            {
                if (host.OwnsFocusedEditableControl())
                    host.SyncKeyboardFromHost();
            }

            foreach (var host in _hosts.Values.ToList())
            {
                if (host.Panel.IsVisible)
                    host.UpdatePanelLogic(args);
            }

            DragPreviewManager.LateFrame(args);
        }

        public static void Update(FrameEventArgs args)
        {
            EarlyFrame(args);
            LateFrame(args);
        }

        public static void Render()
        {
            if (EnableOsFloatingWindows && VulkanEngine.Context != null)
            {
                foreach (var host in _hosts.Values.ToList())
                {
                    if (!host.Panel.IsVisible) continue;
                    try
                    {
                        host.Render();
                    }
                    catch (Exception ex) when (ex.Message.Contains("ErrorDeviceLost") || ex.Message.Contains("DeviceLost"))
                    {
                        // Satellite window GPU submission lost the device.  Log and skip this
                        // host's render for the current frame; the error propagates naturally
                        // to the main frame catch in LightWindow.OnRenderFrame.
                        Console.WriteLine($"[FloatingWindow] Render skipped (device lost) for '{host.Panel.Title}': {ex.Message}");
                        throw; // re-throw so LightWindow.OnRenderFrame skips the rest of the frame
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[FloatingWindow] Render error for '{host.Panel.Title}': {ex.Message}");
                    }
                }
            }

            // Drag preview is independent of panel floating windows — always tick when active.
            DragPreviewManager.Render();
        }

        private static void SyncHosts(GameUI ui)
        {
            var desired = CollectFloatingPanels(ui).ToHashSet();

            foreach (var panel in desired)
            {
                if (!_hosts.ContainsKey(panel))
                    CreateHost(panel, ui);
            }

            foreach (var kvp in _hosts.ToList())
            {
                if (!desired.Contains(kvp.Key) || !kvp.Key.IsVisible)
                    RemoveHost(kvp.Key);
            }
        }

        private static IEnumerable<IWindow> CollectFloatingPanels(GameUI ui)
        {
            foreach (var root in ui.EditorRoots.Concat(ui.Roots))
            {
                if (root is IWindow win && ShouldExternalize(win))
                    yield return win;
            }
        }

        private static bool ShouldExternalize(IWindow w)
        {
            if (!EnableOsFloatingWindows) return false;
            if (!w.IsVisible) return false;
            if (w.Parent != null) return false;
            if (w.IsDocked) return false;
            if (w.IsDockedGuest) return false;
            if (w.IsTabbed) return false;
            if (w.DragsOSWindow) return false;
            if (!w.CanBeOSWindow) return false;
            if (w.OwnerUI == null) return false;
            return true;
        }

        /// <summary>Call when a panel was just docked so the OS host closes immediately.</summary>
        public static void OnPanelDocked(IWindow panel)
        {
            panel.IsExternalFloating = false;
            panel.OwnerUI?.NotifyControlReparented(panel);

            if (_hosts.TryGetValue(panel, out var host))
            {
                host.HideNativeWindow();
                _hosts.Remove(panel);
                try
                {
                    host.Dispose();
                    EngineDiagnostics.LogVerbose($"[FloatingWindow] Closed OS window for '{panel.Title}' (docked)");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[FloatingWindow] Error disposing docked host for '{panel.Title}': {ex.Message}");
                }
            }
        }

        private static void CreateHost(IWindow panel, GameUI ui)
        {
            if (panel.Parent != null || panel.IsTabbed || panel.IsDocked || !ShouldExternalize(panel))
                return;

            Vector2 abs = panel.GetAbsolutePosition();
            Vector2 hostScreen = panel.IsExternalPanelDragging
                ? UiCoordinates.GetCursorScreenPosition() - panel.DragOffset
                : UiCoordinates.MainClientToScreen(abs);
            var hostLoc = new Vector2i(
                (int)MathF.Round(hostScreen.X),
                (int)MathF.Round(hostScreen.Y));

            try
            {
                var host = new FloatingWindowHost(panel, ui, hostLoc);
                if (panel.IsExternalPanelDragging)
                    host.SyncHostDragPosition(panel.DragOffset);
                _hosts[panel] = host;
                EngineDiagnostics.LogVerbose($"[FloatingWindow] Opened OS window for '{panel.Title}' ({panel.Size.X}x{panel.Size.Y})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FloatingWindow] Failed to create OS window for '{panel.Title}': {ex.Message}");
                panel.IsExternalFloating = false;
            }
        }

        private static void RemoveHost(IWindow panel)
        {
            if (!_hosts.TryGetValue(panel, out var host)) return;
            _hosts.Remove(panel);
            try
            {
                host.Dispose();
                EngineDiagnostics.LogVerbose($"[FloatingWindow] Closed OS window for '{panel.Title}'");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FloatingWindow] Error disposing host for '{panel.Title}': {ex.Message}");
            }
        }

        public static void Shutdown()
        {
            ShutdownHostsOnly();
            DragPreviewManager.Shutdown();
            SuppressMainUiInput = false;
        }

        private static void ShutdownHostsOnly()
        {
            foreach (var panel in _hosts.Keys.ToList())
                RemoveHost(panel);
        }
    }
}
