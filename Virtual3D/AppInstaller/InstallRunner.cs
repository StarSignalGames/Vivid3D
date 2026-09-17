using System.IO.Compression;
using System.Threading;

namespace AppInstaller;

/// <summary>
/// Extracts the embedded install payload to the chosen location on a background thread,
/// exposing thread-safe progress so the UI thread can animate the progress bar.
/// </summary>
public sealed class InstallRunner
{
    private readonly InstallerContext _ctx;
    private readonly object _lock = new();

    private float _progress;
    private string _caption = "Preparing installation...";
    private Thread? _thread;

    private volatile bool _completed;
    private volatile bool _failed;
    private string? _error;

    public InstallRunner(InstallerContext context)
    {
        _ctx = context;
    }

    public bool IsCompleted => _completed;
    public bool IsFailed => _failed;
    public string? Error => _error;

    /// <summary>Thread-safe snapshot of the current progress (0..1) and status caption.</summary>
    public (float Progress, string Caption) Snapshot()
    {
        lock (_lock)
            return (_progress, _caption);
    }

    public void Start()
    {
        if (_thread != null)
            return;

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Virtual3D-Install"
        };
        _thread.Start();
    }

    private void Report(float progress, string caption)
    {
        lock (_lock)
        {
            _progress = Math.Clamp(progress, 0f, 1f);
            _caption = caption;
        }
    }

    private void Run()
    {
        try
        {
            Report(0f, "Preparing installation...");

            string target = Path.GetFullPath(_ctx.InstallPath);
            Directory.CreateDirectory(target);

            using Stream? payload = InstallerResources.OpenPayloadZip();
            if (payload == null)
            {
                throw new FileNotFoundException(
                    "Install payload (Virtual3DAppInstaller.zip) is missing from the installer package.");
            }

            // Embedded resource streams are seekable; copy to memory only if needed.
            Stream zipStream = payload;
            MemoryStream? buffered = null;
            if (!payload.CanSeek)
            {
                buffered = new MemoryStream();
                payload.CopyTo(buffered);
                buffered.Position = 0;
                zipStream = buffered;
            }

            try
            {
                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
                ExtractArchive(archive, target);
            }
            finally
            {
                buffered?.Dispose();
            }

            Report(0.98f, "Configuring environment...");
            SetInstallEnvironment(target);

            Report(0.99f, "Creating shortcuts...");
            if (OperatingSystem.IsWindows())
            {
                ShortcutInstaller.Create(_ctx, target);
                RegisterMxAssociation(target);
            }

            Report(1f, "Installation complete.");
            _completed = true;
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            _failed = true;
            Report(_progress, $"Installation failed: {ex.Message}");
            Console.WriteLine($"[Installer] Install failed: {ex}");
        }
    }

    private static void RegisterMxAssociation(string installRoot)
    {
        try
        {
            string? readerExe = Virtual3D.Documents.MxFileAssociation.FindReaderExeUnderInstallRoot(installRoot);
            if (readerExe == null)
            {
                Console.WriteLine("[Installer] VirtualReader.exe not found in install; skipping .mx association.");
                return;
            }

            if (Virtual3D.Documents.MxFileAssociation.EnsureRegistered(readerExe))
                Console.WriteLine($"[Installer] Registered .mx → {readerExe}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Installer] Failed to register .mx association: {ex.Message}");
        }
    }

    private void ExtractArchive(ZipArchive archive, string target)
    {
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
            totalBytes += entry.Length;
        if (totalBytes <= 0)
            totalBytes = 1;

        string targetFull = Path.GetFullPath(target)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // If the payload wraps everything in a single top-level folder (e.g. named after the
        // zip), strip it so its contents land directly in the install directory.
        string rootPrefix = GetCommonRootFolder(archive);

        long written = 0;
        foreach (var entry in archive.Entries)
        {
            string relative = entry.FullName.Replace('\\', '/');
            if (rootPrefix.Length > 0 &&
                relative.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                relative = relative.Substring(rootPrefix.Length);
            }

            // The stripped root folder entry itself resolves to nothing; skip it.
            if (relative.Length == 0)
                continue;

            string destPath = Path.GetFullPath(Path.Combine(target, relative));

            // Zip-slip guard: never write outside the target directory.
            if (!destPath.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !destPath.Equals(targetFull, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Directory entry.
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            using (Stream entryStream = entry.Open())
            using (var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                entryStream.CopyTo(fileStream);
            }

            written += entry.Length;
            Report((float)written / totalBytes, $"Installing {relative}");
        }
    }

    /// <summary>
    /// Returns the single shared top-level folder ("Name/") that every entry lives under,
    /// or an empty string when the archive has multiple roots or top-level files.
    /// </summary>
    private static string GetCommonRootFolder(ZipArchive archive)
    {
        string? root = null;
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0)
                continue;

            int slash = name.IndexOf('/');
            if (slash < 0)
                return string.Empty; // a file sits at the archive root -> nothing to strip

            string first = name.Substring(0, slash);
            if (root == null)
                root = first;
            else if (!string.Equals(root, first, StringComparison.OrdinalIgnoreCase))
                return string.Empty; // more than one top-level folder
        }

        return root == null ? string.Empty : root + "/";
    }

    /// <summary>
    /// Registers the install location as machine-wide V3D_Path / V3D_ROOT environment variables
    /// so the engine and tools can locate the installation. Requires the elevated (admin) process.
    /// </summary>
    private static void SetInstallEnvironment(string installPath)
    {
        string value = installPath.EndsWith(Path.DirectorySeparatorChar)
            ? installPath
            : installPath + Path.DirectorySeparatorChar;

        try
        {
            Environment.SetEnvironmentVariable("V3D_Path", value, EnvironmentVariableTarget.Machine);
            Environment.SetEnvironmentVariable("V3D_ROOT", value, EnvironmentVariableTarget.Machine);
            Console.WriteLine($"[Installer] Set V3D_Path / V3D_ROOT = {value}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Installer] Failed to set environment variables: {ex.Message}");
        }
    }
}
