using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace VirtualEditor.UI
{
    /// <summary>Native-styled file picker hosted in a floating OS window.</summary>
    public static class FileBrowser
    {
        public static void Show(GameUI ui, Action<string?> onComplete)
            => Show(ui, null, onComplete);

        public static void Show(GameUI ui, FileBrowserOptions? options, Action<string?> onComplete)
        {
            if (ui == null) throw new ArgumentNullException(nameof(ui));
            if (onComplete == null) throw new ArgumentNullException(nameof(onComplete));

            var opts = options ?? new FileBrowserOptions();
            opts.InitialDirectory = BrowserPathMemory.ResolveDirectory(
                opts.MemoryKey, opts.InitialDirectory, opts.ClampToProjectRoot);

            var dialog = new FileBrowserWindow(opts, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    BrowserPathMemory.RememberFileSelection(opts.MemoryKey, path);
                onComplete(path);
            });

            // Prefer in-client dialog — OS floating panels are often disabled and left the
            // picker invisible / non-interactive behind the tool window.
            dialog.CanBeOSWindow = false;
            dialog.StayOnTop = true;

            Vector2 screen = GameManager.ScreenSize;
            if (screen.X < 1f || screen.Y < 1f)
                screen = ui.Size;

            dialog.Position = new Vector2(
                MathF.Max(16f, (screen.X - dialog.Size.X) * 0.5f),
                MathF.Max(16f, (screen.Y - dialog.Size.Y) * 0.5f));

            ui.AddControl(dialog);
        }
    }
}
