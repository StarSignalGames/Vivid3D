using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Windowing.Common.Input;
using StbImageSharp;

namespace Virtual3D.Core
{
    /// <summary>
    /// Resolves optional project splash / build icon assets and writes Windows .ico for exports.
    /// </summary>
    public static class ProjectBuildBranding
    {
        public const string DefaultSplashRelative = "game/UI/splash.png";
        public const string DefaultIconRelative = "game/UI/icon.png";
        public const string DefaultIntroVideoRelative = "game/UI/company.mp4";
        public const string BuildIconFileName = "gameicon.ico";
        /// <summary>Loose game-cursor copy written beside standalone game/ (keeps original extension).</summary>
        public const string BuildGameCursorBaseName = "gamecursor";
        /// <summary>Loose company/team intro video written into standalone game/ (keeps original extension).</summary>
        public const string BuildIntroVideoBaseName = "company";

        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
        private static readonly string[] GameCursorExtensions = { ".bmp", ".png", ".jpg", ".jpeg", ".ani" };
        private static readonly string[] IntroVideoExtensions =
            { ".mp4", ".webm", ".mov", ".mkv", ".avi", ".m4v" };

        public static bool IsImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            if (!ext.StartsWith('.'))
                ext = "." + ext;
            foreach (string allowed in ImageExtensions)
            {
                if (string.Equals(ext, allowed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Static images + engine-decoded .ani for Project Manager game cursor.</summary>
        public static bool IsGameCursorExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            if (!ext.StartsWith('.'))
                ext = "." + ext;
            foreach (string allowed in GameCursorExtensions)
            {
                if (string.Equals(ext, allowed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Absolute path to the splash image for play / editor boot, or null.</summary>
        public static string? ResolveSplashAbsolutePath(string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            // Prefer the loose file Create Build copies beside game/ (works when assets are only in data.content).
            string shipped = Path.Combine(root, "splash.png");
            if (File.Exists(shipped))
                return shipped;

            string? rel = ProjectSettings.Current.SplashImagePath?.Trim();
            if (!string.IsNullOrEmpty(rel))
            {
                string abs = Path.IsPathRooted(rel) ? rel : Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                    return abs;
            }

            string fallback = Path.Combine(root, DefaultSplashRelative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fallback))
                return fallback;

            return null;
        }

        /// <summary>
        /// Splash image bytes from disk or project VFS (packed builds where only data.content has the image).
        /// </summary>
        public static byte[]? TryLoadSplashImageBytes(string? projectRoot = null)
        {
            string? abs = ResolveSplashAbsolutePath(projectRoot);
            if (!string.IsNullOrEmpty(abs) && File.Exists(abs))
            {
                try { return File.ReadAllBytes(abs); }
                catch { /* fall through to VFS */ }
            }

            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            var candidates = new List<string>();
            string? configured = ProjectSettings.Current.SplashImagePath?.Trim();
            if (!string.IsNullOrEmpty(configured))
                candidates.Add(configured.Replace('\\', '/'));
            candidates.Add("splash.png");
            candidates.Add(DefaultSplashRelative);

            foreach (string rel in candidates)
            {
                try
                {
                    byte[]? data = ResourceManager.LoadVFileData(rel);
                    if (data != null && data.Length > 16)
                        return data;
                }
                catch { /* try next */ }
            }

            return null;
        }

        /// <summary>Absolute path to the PNG used to generate build icons, or null.</summary>
        public static string? ResolveIconSourceAbsolutePath(string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            string? rel = ProjectSettings.Current.BuildIconPath?.Trim();
            if (!string.IsNullOrEmpty(rel))
            {
                string abs = Path.IsPathRooted(rel) ? rel : Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                    return abs;
            }

            string fallback = Path.Combine(root, DefaultIconRelative.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fallback) ? fallback : null;
        }

        /// <summary>Writes a single-image PNG-in-ICO to <paramref name="icoPath"/>.</summary>
        public static bool TryWriteIcoFromImageFile(string imagePath, string icoPath)
        {
            try
            {
                if (!File.Exists(imagePath))
                    return false;

                byte[] png = File.ReadAllBytes(imagePath);
                if (png.Length < 8)
                    return false;

                // Already PNG — wrap as ICO (Windows Vista+ reads PNG-compressed entries).
                if (png[0] == 0x89 && png[1] == 0x50)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(icoPath) ?? ".");
                    File.WriteAllBytes(icoPath, WrapPngAsIco(png));
                    return true;
                }

                using Stream stream = File.OpenRead(imagePath);
                ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                byte[] encoded = EncodePngRgba(image.Width, image.Height, image.Data);
                Directory.CreateDirectory(Path.GetDirectoryName(icoPath) ?? ".");
                File.WriteAllBytes(icoPath, WrapPngAsIco(encoded));
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] TryWriteIcoFromImageFile failed ({imagePath}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Copies splash / game cursor / company intro video into the build game folder.
        /// Icon handling is separate — see <see cref="TryCreateBuildIconIco"/> /
        /// <see cref="TryDeleteLooseBuildIconFiles"/>.
        /// </summary>
        public static void ApplyToBuildFolder(string sourceProjectDir, string buildRootFolder)
        {
            string gameDir = Path.Combine(buildRootFolder, "game");
            Directory.CreateDirectory(gameDir);

            string? splashSrc = ResolveSplashAbsolutePath(sourceProjectDir);
            if (splashSrc != null)
            {
                try
                {
                    string dest = Path.Combine(gameDir, "splash.png");
                    File.Copy(splashSrc, dest, true);
                    Console.WriteLine($"[ProjectBuildBranding] Copied splash -> {dest}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ProjectBuildBranding] Splash copy failed: {ex.Message}");
                }
            }

            TryCopyGameCursorToBuild(sourceProjectDir, gameDir);
            TryCopyIntroVideoToBuild(sourceProjectDir, gameDir);
        }

        /// <summary>
        /// Builds a Windows .ico from the project build-icon source.
        /// When <paramref name="embedIntoExe"/> is true, writes to a temp file (caller embeds then deletes).
        /// When false, writes <c>gameicon.ico</c> into the build root (and optionally game/).
        /// </summary>
        public static string? TryCreateBuildIconIco(string sourceProjectDir, string buildRootFolder, bool embedIntoExe)
        {
            string? iconSrc = ResolveIconSourceAbsolutePath(sourceProjectDir);
            if (iconSrc == null)
                return null;

            try
            {
                string icoPath = embedIntoExe
                    ? Path.Combine(Path.GetTempPath(), $"Virtual3D_BuildIcon_{Guid.NewGuid():N}.ico")
                    : Path.Combine(buildRootFolder, BuildIconFileName);

                if (!TryWriteIcoFromImageFile(iconSrc, icoPath))
                    return null;

                Console.WriteLine($"[ProjectBuildBranding] Wrote build icon ICO from {iconSrc} -> {icoPath}");

                if (!embedIntoExe)
                {
                    try
                    {
                        string gameIco = Path.Combine(buildRootFolder, "game", BuildIconFileName);
                        Directory.CreateDirectory(Path.GetDirectoryName(gameIco)!);
                        File.Copy(icoPath, gameIco, true);
                    }
                    catch { /* optional mirror */ }
                }

                return icoPath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] Build icon ICO failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Removes any leftover loose <c>gameicon.ico</c> from the build folder.</summary>
        public static void TryDeleteLooseBuildIconFiles(string buildRootFolder)
        {
            TryDeleteFile(Path.Combine(buildRootFolder, BuildIconFileName));
            TryDeleteFile(Path.Combine(buildRootFolder, "game", BuildIconFileName));
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    Console.WriteLine($"[ProjectBuildBranding] Removed loose icon {path}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] Could not delete {path}: {ex.Message}");
            }
        }

        /// <summary>Absolute path to configured game cursor on disk, or null.</summary>
        public static string? ResolveGameCursorAbsolutePath(string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            string? rel = ProjectSettings.Current.GameCursorPath?.Trim();
            if (string.IsNullOrEmpty(rel))
                return null;

            string abs = Path.IsPathRooted(rel)
                ? rel
                : Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(abs) ? abs : null;
        }

        /// <summary>Loose <c>gamecursor.*</c> written by Create Build under the game folder.</summary>
        public static string? ResolveShippedGameCursorAbsolutePath(string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            foreach (string ext in GameCursorExtensions)
            {
                string candidate = Path.Combine(root, BuildGameCursorBaseName + ext);
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        private static void TryCopyGameCursorToBuild(string sourceProjectDir, string gameDir)
        {
            string? src = ResolveGameCursorAbsolutePath(sourceProjectDir);
            if (src == null)
                return;

            try
            {
                string ext = Path.GetExtension(src);
                if (string.IsNullOrEmpty(ext) || !IsGameCursorExtension(ext))
                    ext = ".png";
                string dest = Path.Combine(gameDir, BuildGameCursorBaseName + ext.ToLowerInvariant());
                File.Copy(src, dest, true);
                Console.WriteLine($"[ProjectBuildBranding] Copied game cursor -> {dest}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] Game cursor copy failed: {ex.Message}");
            }
        }

        /// <summary>Loose <c>company.*</c> written by Create Build under the game folder.</summary>
        public static string? ResolveShippedIntroVideoAbsolutePath(string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            foreach (string ext in IntroVideoExtensions)
            {
                string candidate = Path.Combine(root, BuildIntroVideoBaseName + ext);
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        private static void TryCopyIntroVideoToBuild(string sourceProjectDir, string gameDir)
        {
            // Prefer configured project path on the source tree (not a previously shipped build file).
            string? src = null;
            string? rel = ProjectSettings.Current.IntroVideoPath?.Trim();
            if (!string.IsNullOrEmpty(rel))
            {
                string abs = Path.IsPathRooted(rel)
                    ? rel
                    : Path.Combine(sourceProjectDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                    src = abs;
            }

            if (src == null)
            {
                string fallback = Path.Combine(
                    sourceProjectDir,
                    DefaultIntroVideoRelative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fallback))
                    src = fallback;
            }

            if (src == null)
                return;

            try
            {
                string ext = Path.GetExtension(src);
                if (string.IsNullOrEmpty(ext) || !ProjectIntroVideoPlayer.IsVideoExtension(ext))
                    ext = ".mp4";
                string dest = Path.Combine(gameDir, BuildIntroVideoBaseName + ext.ToLowerInvariant());
                File.Copy(src, dest, true);
                Console.WriteLine($"[ProjectBuildBranding] Copied intro video -> {dest}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] Intro video copy failed: {ex.Message}");
            }
        }

        /// <summary>Absolute path to optional company/team intro video on disk, or null.</summary>
        public static string? ResolveIntroVideoAbsolutePath(string? configuredRelative = null, string? projectRoot = null)
        {
            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            // Prefer the loose file Create Build copies into game/ (works when assets are only in data.content).
            string? shipped = ResolveShippedIntroVideoAbsolutePath(root);
            if (!string.IsNullOrEmpty(shipped))
                return shipped;

            string? rel = configuredRelative ?? ProjectSettings.Current.IntroVideoPath;
            if (!string.IsNullOrWhiteSpace(rel))
            {
                string trimmed = rel.Trim().Replace('\\', '/');
                string abs = Path.IsPathRooted(trimmed)
                    ? trimmed
                    : Path.Combine(root, trimmed.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                    return abs;
            }

            string fallback = Path.Combine(root, DefaultIntroVideoRelative.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fallback) ? fallback : null;
        }

        /// <summary>
        /// Project-relative / VFS key for the intro video when no loose file exists
        /// (packed GamePlayer builds).
        /// </summary>
        public static string? ResolveIntroVideoVfsKey(string? configuredRelative = null)
        {
            string? rel = configuredRelative ?? ProjectSettings.Current.IntroVideoPath;
            if (!string.IsNullOrWhiteSpace(rel))
                return rel.Trim().Replace('\\', '/');

            return DefaultIntroVideoRelative;
        }

        /// <summary>Embeds <paramref name="icoPath"/> into a Win32 PE (launcher exe). Returns false on non-Windows or failure.</summary>
        public static bool TryApplyWindowsExeIcon(string exePath, string icoPath) =>
            WindowsExeIconInjector.TryApplyIcon(exePath, icoPath);

        public static WindowIcon? TryLoadOsWindowIcon(string? imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                return null;

            try
            {
                byte[] rgba;
                int w, h;
                if (IsPngFile(imagePath))
                {
                    using Stream stream = File.OpenRead(imagePath);
                    ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                    rgba = image.Data;
                    w = image.Width;
                    h = image.Height;
                }
                else
                {
                    using Stream stream = File.OpenRead(imagePath);
                    ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                    rgba = image.Data;
                    w = image.Width;
                    h = image.Height;
                }

                var images = new List<Image> { new Image(w, h, rgba) };
                if (w > 32 || h > 32)
                    images.Add(DownscaleImage(rgba, w, h, 32, 32));
                if (w > 16 || h > 16)
                    images.Add(DownscaleImage(rgba, w, h, 16, 16));
                return new WindowIcon(images.ToArray());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectBuildBranding] Window icon failed ({imagePath}): {ex.Message}");
                return null;
            }
        }

        /// <summary>Display name for standalone window title (falls back to project folder name).</summary>
        public static string ResolveProductDisplayName(string? projectRoot = null)
        {
            string? custom = ProjectSettings.Current.ProductDisplayName?.Trim();
            if (!string.IsNullOrEmpty(custom))
                return custom;

            string? root = projectRoot ?? ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return ProductInfo.ProductName;
            return Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        private static bool IsPngFile(string path)
        {
            try
            {
                Span<byte> header = stackalloc byte[4];
                using var fs = File.OpenRead(path);
                return fs.Read(header) >= 4 && header[0] == 0x89 && header[1] == 0x50;
            }
            catch
            {
                return false;
            }
        }

        private static Image DownscaleImage(byte[] src, int sw, int sh, int dw, int dh)
        {
            byte[] data = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
            {
                int sy = y * sh / dh;
                for (int x = 0; x < dw; x++)
                {
                    int sx = x * sw / dw;
                    int si = (sy * sw + sx) * 4;
                    int di = (y * dw + x) * 4;
                    data[di] = src[si];
                    data[di + 1] = src[si + 1];
                    data[di + 2] = src[si + 2];
                    data[di + 3] = src[si + 3];
                }
            }

            return new Image(dw, dh, data);
        }

        private static byte[] WrapPngAsIco(byte[] png)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);

            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)1);

            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write((uint)png.Length);
            w.Write((uint)22);

            w.Write(png);
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>Minimal uncompressed PNG (filter 0) for non-PNG icon sources.</summary>
        private static byte[] EncodePngRgba(int width, int height, byte[] rgba)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);

            w.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

            WriteChunk(w, "IHDR", bw =>
            {
                bw.Write((uint)width);
                bw.Write((uint)height);
                bw.Write((byte)8);
                bw.Write((byte)6);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((byte)0);
            });

            int rowBytes = width * 4;
            byte[] raw = new byte[(rowBytes + 1) * height];
            for (int y = 0; y < height; y++)
            {
                int dst = y * (rowBytes + 1);
                raw[dst] = 0;
                Buffer.BlockCopy(rgba, y * rowBytes, raw, dst + 1, rowBytes);
            }

            byte[] compressed = DeflateStore(raw);
            WriteChunk(w, "IDAT", bw => bw.Write(compressed));
            WriteChunk(w, "IEND", _ => { });

            w.Flush();
            return ms.ToArray();
        }

        private static void WriteChunk(BinaryWriter w, string type, Action<BinaryWriter> writePayload)
        {
            using var payload = new MemoryStream();
            using (var pw = new BinaryWriter(payload))
                writePayload(pw);

            byte[] data = payload.ToArray();
            w.Write((uint)data.Length);
            w.Write(System.Text.Encoding.ASCII.GetBytes(type));
            w.Write(data);
            uint crc = Crc32(type, data);
            w.Write(crc);
        }

        private static uint Crc32(string type, byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in System.Text.Encoding.ASCII.GetBytes(type))
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (byte b in data)
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFF;
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        private static byte[] DeflateStore(byte[] input)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x78);
            ms.WriteByte(0x01);

            int offset = 0;
            while (offset < input.Length)
            {
                int blockLen = Math.Min(65535, input.Length - offset);
                bool final = offset + blockLen >= input.Length;
                ms.WriteByte((byte)(final ? 1 : 0));
                ms.WriteByte((byte)(blockLen & 0xFF));
                ms.WriteByte((byte)((blockLen >> 8) & 0xFF));
                ms.WriteByte((byte)(~blockLen & 0xFF));
                ms.WriteByte((byte)((~blockLen >> 8) & 0xFF));
                ms.Write(input, offset, blockLen);
                offset += blockLen;
            }

            uint a = 1, b = 0;
            for (int i = 0; i < input.Length; i++)
            {
                a = (a + input[i]) % 65521;
                b = (b + a) % 65521;
            }

            uint adler = (b << 16) | a;
            ms.WriteByte((byte)((adler >> 24) & 0xFF));
            ms.WriteByte((byte)((adler >> 16) & 0xFF));
            ms.WriteByte((byte)((adler >> 8) & 0xFF));
            ms.WriteByte((byte)(adler & 0xFF));
            return ms.ToArray();
        }
    }
}
