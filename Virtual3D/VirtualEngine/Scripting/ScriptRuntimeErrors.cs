using System;
using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.UI;

namespace Virtual3D.Scripting
{
    /// <summary>
    /// Surfaces script / state load failures: always copies the full text to the clipboard,
    /// shows a message box when a UI exists, and optionally closes Test Project via
    /// <see cref="OnEditorTestFailure"/>.
    /// </summary>
    public static class ScriptRuntimeErrors
    {
        /// <summary>
        /// Editor Test Project hook: close the preview and show <paramref name="body"/> on the
        /// editor UI. Signature: (title, body).
        /// </summary>
        public static Action<string, string>? OnEditorTestFailure { get; set; }

        /// <summary>
        /// Present a script/state failure. Copies <paramref name="details"/> to the clipboard.
        /// In editor Test Project, closes the preview and opens a message box. In GamePlayer,
        /// shows a message box on the active UI when available.
        /// </summary>
        public static void Present(string title, string details)
        {
            string body = string.IsNullOrWhiteSpace(details)
                ? "(No diagnostics.)"
                : details.Trim();
            string full = $"{title}\n\n{body}\n\n(Full error text copied to clipboard.)";

            try { GameInput.ClipboardString = full; }
            catch { /* clipboard may be unavailable early in boot */ }

            Console.WriteLine($"[ScriptRuntimeErrors] {title}");
            Console.WriteLine(body);

            if (OnEditorTestFailure != null)
            {
                try { OnEditorTestFailure(title, full); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ScriptRuntimeErrors] OnEditorTestFailure failed: {ex.Message}");
                }
                return;
            }

            var ui = GameManager.PlayOrCurrentUI ?? GameManager.CurrentUI;
            if (ui != null)
            {
                try { IMessageBox.Show(ui, title, full); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ScriptRuntimeErrors] IMessageBox failed: {ex.Message}");
                }
            }
        }
    }
}
