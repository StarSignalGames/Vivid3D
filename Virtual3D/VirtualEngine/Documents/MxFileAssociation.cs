using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Virtual3D.Documents
{
    /// <summary>
    /// Registers <c>.mx</c> so Windows Explorer opens VirtualReader with the file path as argv[0].
    /// Uses HKCU (no elevation). Safe to call on every reader/installer start.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static class MxFileAssociation
    {
        public const string ProgId = "Virtual3D.MX";
        public const string Extension = ".mx";
        public const string FriendlyTypeName = "Virtual3D MX Document";

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private const int ShcneAssocChanged = 0x08000000;
        private const uint ShcnfIdList = 0x0000;

        /// <summary>
        /// Ensures <paramref name="readerExePath"/> is the open handler for <c>.mx</c> under the current user.
        /// </summary>
        public static bool EnsureRegistered(string? readerExePath)
        {
            if (!OperatingSystem.IsWindows())
                return false;

            if (string.IsNullOrWhiteSpace(readerExePath) || !File.Exists(readerExePath))
            {
                Console.WriteLine("[MxFileAssociation] VirtualReader exe not found; skipping .mx registration.");
                return false;
            }

            string exe = Path.GetFullPath(readerExePath);
            string command = $"\"{exe}\" \"%1\"";
            string icon = $"\"{exe}\",0";

            try
            {
                using (RegistryKey ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Extension)!)
                {
                    ext.SetValue(null, ProgId);
                    ext.SetValue("Content Type", "application/x-virtual3d-mx");
                    ext.SetValue("PerceivedType", "document");
                }

                using (RegistryKey prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId)!)
                {
                    prog.SetValue(null, FriendlyTypeName);
                }

                using (RegistryKey iconKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\DefaultIcon")!)
                {
                    iconKey.SetValue(null, icon);
                }

                using (RegistryKey open = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\shell\open\command")!)
                {
                    open.SetValue(null, command);
                }

                SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
                Console.WriteLine($"[MxFileAssociation] Registered {Extension} → {exe}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MxFileAssociation] Failed to register {Extension}: {ex.Message}");
                return false;
            }
        }

        /// <summary>Resolves VirtualReader.exe under a Virtual3D install root (or null).</summary>
        public static string? FindReaderExeUnderInstallRoot(string installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
                return null;

            string[] candidates =
            {
                Path.Combine(installRoot, "VirtualReader", "VirtualReader.exe"),
                Path.Combine(installRoot, "Virtual3D", "VirtualReader.exe"),
                Path.Combine(installRoot, "VirtualReader.exe"),
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                    return path;
            }

            try
            {
                string[] matches = Directory.GetFiles(installRoot, "VirtualReader.exe", SearchOption.AllDirectories);
                if (matches.Length > 0)
                    return matches[0];
            }
            catch
            {
                /* ignore */
            }

            return null;
        }
    }
}
