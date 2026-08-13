using System.Runtime.Versioning;

namespace AppInstaller;

/// <summary>
/// Creates the post-install Start Menu and Desktop shortcuts for the Virtual3D Manager,
/// using an .ico generated from the embedded v3dicon.png.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShortcutInstaller
{
    private const string ManagerRelativePath = @"Virtual3DManager\Virtual3DManager.exe";
    private const string ShortcutName = "Virtual3D Manager";
    private const string StartMenuFolder = "Virtual3D";

    /// <summary>Absolute path to the installed Virtual3D Manager executable.</summary>
    public static string GetManagerExePath(string installRoot) =>
        Path.Combine(installRoot, ManagerRelativePath);

    /// <summary>
    /// Writes the icon + shortcuts. Never throws; logs and continues so a shortcut failure
    /// doesn't abort an otherwise successful install.
    /// </summary>
    public static void Create(InstallerContext ctx, string installRoot)
    {
        string managerExe = GetManagerExePath(installRoot);
        if (!File.Exists(managerExe))
        {
            Console.WriteLine($"[Installer] Manager exe not found at '{managerExe}'; skipping shortcuts.");
            return;
        }

        // Remove stray "Virtual3D" exe links left by earlier installer builds so the Start Menu
        // shows only the Virtual3D folder (with the Manager inside), not a loose top-level entry.
        CleanupLegacyShortcuts();

        string workingDir = Path.GetDirectoryName(managerExe)!;
        string iconPath = WriteIcon(installRoot);

        if (ctx.CreateStartMenuShortcut)
        {
            try
            {
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                string folder = Path.Combine(programs, StartMenuFolder);
                Directory.CreateDirectory(folder);
                string lnk = Path.Combine(folder, ShortcutName + ".lnk");
                CreateShortcut(lnk, managerExe, workingDir, iconPath, "Launch the Virtual3D Manager");
                Console.WriteLine($"[Installer] Start Menu shortcut created: {lnk}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Installer] Failed to create Start Menu shortcut: {ex.Message}");
            }
        }

        if (ctx.CreateDesktopShortcut)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                string lnk = Path.Combine(desktop, ShortcutName + ".lnk");
                CreateShortcut(lnk, managerExe, workingDir, iconPath, "Launch the Virtual3D Manager");
                Console.WriteLine($"[Installer] Desktop shortcut created: {lnk}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Installer] Failed to create Desktop shortcut: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Deletes loose "Virtual3D.lnk" shortcuts (all-users and per-user, Start Menu + Desktop)
    /// created by older installer builds that linked straight to the exe with no folder.
    /// </summary>
    private static void CleanupLegacyShortcuts()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        ];

        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root))
                continue;

            string legacy = Path.Combine(root, "Virtual3D.lnk");
            try
            {
                if (File.Exists(legacy))
                {
                    File.Delete(legacy);
                    Console.WriteLine($"[Installer] Removed legacy shortcut: {legacy}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Installer] Could not remove legacy shortcut '{legacy}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Writes v3dicon.ico next to the install root (built from the embedded PNG) and returns
    /// its path, falling back to the manager exe's own icon when the PNG isn't available.
    /// </summary>
    private static string WriteIcon(string installRoot)
    {
        string fallback = Path.Combine(installRoot, ManagerRelativePath);
        try
        {
            byte[]? png = InstallerResources.LoadIconPngBytes();
            if (png == null)
                return fallback;

            string iconPath = Path.Combine(installRoot, "v3dicon.ico");
            File.WriteAllBytes(iconPath, WrapPngAsIco(png));
            return iconPath;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Installer] Failed to write icon file, using exe icon: {ex.Message}");
            return fallback;
        }
    }

    /// <summary>
    /// Wraps a PNG in a single-image .ico container. Windows Vista+ reads PNG-compressed
    /// icon entries directly, so no re-encoding of the pixel data is required.
    /// </summary>
    private static byte[] WrapPngAsIco(byte[] png)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        // ICONDIR
        w.Write((ushort)0);   // reserved
        w.Write((ushort)1);   // type: 1 = icon
        w.Write((ushort)1);   // image count

        // ICONDIRENTRY — width/height of 0 means 256 (or "use the PNG's own size").
        w.Write((byte)0);     // width
        w.Write((byte)0);     // height
        w.Write((byte)0);     // palette count
        w.Write((byte)0);     // reserved
        w.Write((ushort)1);   // color planes
        w.Write((ushort)32);  // bits per pixel
        w.Write((uint)png.Length);
        w.Write((uint)22);    // offset: 6 (ICONDIR) + 16 (ICONDIRENTRY)

        w.Write(png);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Creates a .lnk via the Windows Script Host COM object (no extra references needed).
    /// </summary>
    private static void CreateShortcut(
        string shortcutPath,
        string targetPath,
        string workingDirectory,
        string iconPath,
        string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
            throw new InvalidOperationException("WScript.Shell is unavailable on this system.");

        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell == null)
            throw new InvalidOperationException("Failed to create WScript.Shell instance.");

        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDirectory;
            shortcut.IconLocation = iconPath + ",0";
            shortcut.Description = description;
            shortcut.WindowStyle = 1;
            shortcut.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
