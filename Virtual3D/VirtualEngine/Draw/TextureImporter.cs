using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public static class TextureImporter
    {
        private static readonly string[] AlbedoSuffixes = { "_albedo", "_diff", "_diffuse", "_basecolor", "_base_color", "_albe", "_bc", "_color" };
        private static readonly string[] NormalSuffixes = { "_normal", "_norm", "_n", "_nor", "_normalgl", "_normaldx" };
        private static readonly string[] MetallicSuffixes = { "_metalic", "_metallic", "_metal", "_m", "_met" };
        private static readonly string[] RoughnessSuffixes = { "_roughness", "_rough", "_r", "_ro" };
        private static readonly string[] AOSuffixes = { "_ao", "_ambientocclusion", "_occlusion", "_occ" };
        private static readonly string[] EmissiveSuffixes = { "_emissive", "_em", "_emit", "_glow" };
        private static readonly string[] HeightSuffixes = { "_height", "_disp", "_displacement", "_bump", "_h" };

        private static readonly string[] ImageExtensions =
        {
            ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".tiff", ".tif", ".webp", ".dds"
        };

        /// <summary>
        /// Fab / Unreal / Sketchfab / glTF packed ORM-style maps. Longest suffixes first so
        /// <c>wall_metallicroughness</c> is not mistaken for <c>_roughness</c>.
        /// Channel layout (confirmed Sketchfab staff + glTF 2.0): R = AO (optional), G = Roughness, B = Metallic.
        /// </summary>
        private static readonly string[] MetallicRoughnessSuffixes =
        {
            "_occlusionroughnessmetallic",
            "_metallicroughness",
            "_metalroughness",
            "_metal_roughness",
            "_metal_rough",
            "_metalrough",
            "_orm",
            "_rm"
        };

        public static bool IsPackedMetallicRoughnessPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name))
                return false;

            // Also catch names that contain the token mid-string (e.g. wall_MetallicRoughness_LOD0)
            if (name.IndexOf("metallicroughness", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("metalroughness", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("occlusionroughnessmetallic", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            foreach (var suffix in MetallicRoughnessSuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        public static string? FindMapHeuristic(string baseTexturePath, string mapType, List<string> searchDirs)
        {
            string baseFileName = Path.GetFileNameWithoutExtension(baseTexturePath);
            if (string.IsNullOrEmpty(baseFileName)) return null;

            // Try to identify prefix by stripping common suffixes from the base name
            string? prefix = GetPrefix(baseFileName);
            if (prefix == null) return null;

            string[] suffixes = GetSuffixes(mapType);
            if (suffixes.Length == 0)
                return null;

            // 1) Exact constructed candidates (fast path)
            foreach (var dir in searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                    continue;

                foreach (var suffix in suffixes)
                {
                    foreach (var ext in ImageExtensions)
                    {
                        string candidate = Path.Combine(dir, prefix + suffix + ext);
                        if (File.Exists(candidate))
                            return candidate;
                    }
                }
            }

            // 2) Directory scan — case-insensitive + .JPEG/.PNG and loose prefix matches
            //    (e.g. mesh stem "player" → "Player_albedo.JPEG", or "PlayerPilot_metallic.JPEG").
            return FindSiblingMap(searchDirs, mapType, preferredPrefix: prefix);
        }

        /// <summary>
        /// Scan folders for a map by PBR suffix.
        /// When <paramref name="preferredPrefix"/> is set, only files whose stem matches that
        /// prefix (exact, <c>prefix_variant</c>, or camelCase extension of a short mesh stem)
        /// are accepted — never another material's <c>*_metallic</c> / <c>*_roughness</c>.
        /// When prefix is null, the first suffix hit is returned (suffix-only discovery).
        /// </summary>
        public static string? FindSiblingMap(
            IEnumerable<string> searchDirs,
            string mapType,
            string? preferredPrefix = null)
        {
            string[] suffixes = GetSuffixes(mapType);
            if (suffixes.Length == 0)
                return null;

            string? preferredHit = null;
            string? anyHit = null;
            bool requirePrefix = !string.IsNullOrEmpty(preferredPrefix);

            foreach (string dir in searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                    continue;

                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { continue; }

                foreach (string file in files)
                {
                    if (!IsImageExtension(Path.GetExtension(file)))
                        continue;

                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrEmpty(name))
                        continue;

                    if (!NameEndsWithMapSuffix(name, suffixes, out string matchedSuffix))
                        continue;

                    // `_rm` ends with `_m`, so packed maps must not win dedicated metallic/roughness searches.
                    if (!IsPackedMapType(mapType) && IsPackedMetallicRoughnessPath(file))
                        continue;

                    if (requirePrefix)
                    {
                        string mapStem = name.Substring(0, name.Length - matchedSuffix.Length);
                        if (!MapStemMatchesPreferredPrefix(mapStem, preferredPrefix!))
                            continue;

                        // Exact stem wins immediately; variant / camelCase kept as preferredHit.
                        if (mapStem.Equals(preferredPrefix, StringComparison.OrdinalIgnoreCase))
                            return file;

                        preferredHit ??= file;
                        continue;
                    }

                    anyHit ??= file;
                }

                if (preferredHit != null)
                    return preferredHit;
            }

            // Never fall back to an unrelated suffix hit when a material/albedo prefix was given.
            return preferredHit ?? (requirePrefix ? null : anyHit);
        }

        /// <summary>
        /// True when <paramref name="mapStem"/> belongs to <paramref name="preferredPrefix"/>:
        /// exact, <c>prefix_LOD0</c>-style variants, or camelCase extension (<c>player</c>→<c>PlayerPilot</c>).
        /// Rejects word-prefix collisions (<c>Metal</c>↛<c>MetallicFloor</c>).
        /// </summary>
        private static bool MapStemMatchesPreferredPrefix(string mapStem, string preferredPrefix)
        {
            if (string.IsNullOrEmpty(mapStem) || string.IsNullOrEmpty(preferredPrefix))
                return false;

            if (mapStem.Equals(preferredPrefix, StringComparison.OrdinalIgnoreCase))
                return true;

            // BrickWall_LOD0 / BrickWall.LOD0 while albedo stem is BrickWall
            if (mapStem.StartsWith(preferredPrefix + "_", StringComparison.OrdinalIgnoreCase)
                || mapStem.StartsWith(preferredPrefix + ".", StringComparison.OrdinalIgnoreCase))
                return true;

            // Short mesh stem "player" → "PlayerPilot": boundary must be a new CamelCase word,
            // not a lowercase continuation that turns Metal into MetallicFloor.
            if (preferredPrefix.Length >= 3
                && mapStem.Length > preferredPrefix.Length
                && mapStem.StartsWith(preferredPrefix, StringComparison.OrdinalIgnoreCase))
            {
                char next = mapStem[preferredPrefix.Length];
                if (char.IsUpper(next))
                    return true;
            }

            return false;
        }

        private static bool IsImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            foreach (string known in ImageExtensions)
            {
                if (ext.Equals(known, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool NameEndsWithMapSuffix(string name, string[] suffixes, out string matchedSuffix)
        {
            matchedSuffix = "";
            // Longest first so _base_color wins over _color, _metallicroughness over _roughness
            foreach (string suffix in suffixes.OrderByDescending(s => s.Length))
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    matchedSuffix = suffix;
                    return true;
                }
            }
            return false;
        }

        private static string? GetPrefix(string fileName)
        {
            // Packed suffixes first (longest), then the rest — avoids stripping "_roughness"
            // from "..._metallicroughness".
            var allSuffixes = MetallicRoughnessSuffixes
                .Concat(AlbedoSuffixes).Concat(NormalSuffixes).Concat(MetallicSuffixes)
                .Concat(RoughnessSuffixes).Concat(AOSuffixes).Concat(EmissiveSuffixes).Concat(HeightSuffixes)
                .OrderByDescending(s => s.Length);

            foreach (var s in allSuffixes)
            {
                if (fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                {
                    return fileName.Substring(0, fileName.Length - s.Length);
                }
            }
            
            // If no standard suffix found, use the whole name as prefix
            return fileName;
        }

        private static string[] GetSuffixes(string mapType)
        {
            return mapType.ToLowerInvariant() switch
            {
                "albedo" => AlbedoSuffixes,
                "normal" => NormalSuffixes,
                "metalic" => MetallicSuffixes,
                "metallic" => MetallicSuffixes,
                "roughness" => RoughnessSuffixes,
                "ao" => AOSuffixes,
                "emissive" => EmissiveSuffixes,
                "height" => HeightSuffixes,
                "metalrough" or "metallicroughness" or "orm" => MetallicRoughnessSuffixes,
                _ => Array.Empty<string>()
            };
        }

        /// <summary>
        /// Fills missing PBR map slots by searching sibling files derived from a base texture name
        /// or the mesh/file stem when the FBX embeds no diffuse path.
        /// </summary>
        public static void ApplyMissingPBRMaps(
            MaterialPBR mat,
            string? baseMapPath,
            List<string> searchDirs,
            string? logTag = null,
            string? meshStem = null)
        {
            string tag = string.IsNullOrEmpty(logTag) ? "TextureImporter" : logTag;
            string? stem = meshStem;
            if (string.IsNullOrEmpty(stem) && !string.IsNullOrEmpty(baseMapPath))
                stem = GetPrefix(Path.GetFileNameWithoutExtension(baseMapPath)!);

            // FBX with DefaultMaterial often has no TextureDiffuse — discover albedo beside the mesh.
            if (mat.AlbedoMap == null)
            {
                string? albedoPath = null;
                if (!string.IsNullOrEmpty(baseMapPath))
                    albedoPath = FindMapHeuristic(baseMapPath, "Albedo", searchDirs);
                albedoPath ??= FindSiblingMap(searchDirs, "Albedo", preferredPrefix: stem);

                if (albedoPath != null)
                {
                    try
                    {
                        mat.AlbedoMap = ResourceManager.LoadTexture(albedoPath, forGuiPreview: false, applyTextureQuality: true);
                        mat.ImportedAlbedoSourcePath ??= albedoPath;
                        Console.WriteLine($"[{tag}]   ✓ Albedo discovered beside mesh: {Path.GetFileName(albedoPath)}");
                        EngineDiagnostics.LogTextureLoaded(tag, "Albedo", albedoPath);
                        baseMapPath ??= albedoPath;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[{tag}]   ✗ Albedo discover failed ({Path.GetFileName(albedoPath)}): {ex.Message}");
                    }
                }
            }

            if (string.IsNullOrEmpty(baseMapPath) && !string.IsNullOrEmpty(mat.AlbedoMap?.Path))
                baseMapPath = mat.AlbedoMap!.Path;

            // Prefer the albedo stem over a short mesh stem so sibling maps cannot latch onto
            // another material that merely shares a *_metallic / *_roughness suffix.
            if (!string.IsNullOrEmpty(baseMapPath))
                stem = GetPrefix(Path.GetFileNameWithoutExtension(baseMapPath)!);

            if (string.IsNullOrEmpty(baseMapPath) && string.IsNullOrEmpty(stem))
            {
                // Still try suffix-only discovery for remaining maps
                mat.NormalMap ??= TryLoadSiblingMap(searchDirs, "Normal", null, tag);
                TryAssignDedicatedMetallicRoughness(mat, heuristicBase: null, searchDirs, stem: null, tag);
                mat.AOMap ??= TryLoadSiblingMap(searchDirs, "AO", null, tag);
                mat.EmissiveMap ??= TryLoadSiblingMap(searchDirs, "Emissive", null, tag);
                mat.HeightMap ??= TryLoadSiblingMap(searchDirs, "Height", null, tag);
                // Packed RM/ORM only fills metallic/roughness slots still missing after dedicated maps.
                ApplyPackedMetallicRoughnessMaps(mat, mat.AlbedoMap?.Path, searchDirs, logTag);
                MaterialPBR.EnsureEmissiveDefaults(mat);
                return;
            }

            string heuristicBase = baseMapPath ?? (stem + "_albedo.png");

            mat.NormalMap ??= TryLoadHeuristicMap(heuristicBase, "Normal", searchDirs, logTag)
                ?? TryLoadSiblingMap(searchDirs, "Normal", stem, tag);
            TryAssignDedicatedMetallicRoughness(mat, heuristicBase, searchDirs, stem, tag);
            mat.AOMap ??= TryLoadHeuristicMap(heuristicBase, "AO", searchDirs, logTag)
                ?? TryLoadSiblingMap(searchDirs, "AO", stem, tag);
            mat.EmissiveMap ??= TryLoadHeuristicMap(heuristicBase, "Emissive", searchDirs, logTag)
                ?? TryLoadSiblingMap(searchDirs, "Emissive", stem, tag);
            mat.HeightMap ??= TryLoadHeuristicMap(heuristicBase, "Height", searchDirs, logTag)
                ?? TryLoadSiblingMap(searchDirs, "Height", stem, tag);

            // Packed RM/ORM is a fallback: skip channels that already have a dedicated map.
            ApplyPackedMetallicRoughnessMaps(mat, baseMapPath ?? heuristicBase, searchDirs, logTag);

            MaterialPBR.EnsureEmissiveDefaults(mat);
        }

        /// <summary>True when a slot already has a dedicated (non-packed) metallic or roughness map.</summary>
        private static bool HasDedicatedPbrMap(Tex2D? map) =>
            map != null && !IsPackedMetallicRoughnessPath(map.Path);

        private static bool IsPackedMapType(string mapType) =>
            mapType.Equals("metalrough", StringComparison.OrdinalIgnoreCase)
            || mapType.Equals("metallicroughness", StringComparison.OrdinalIgnoreCase)
            || mapType.Equals("orm", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Loads sibling metallic/roughness files when present. Replaces a slot that currently
        /// points at a packed RM/ORM file so dedicated maps always win.
        /// </summary>
        private static void TryAssignDedicatedMetallicRoughness(
            MaterialPBR mat,
            string? heuristicBase,
            List<string> searchDirs,
            string? stem,
            string tag)
        {
            if (!HasDedicatedPbrMap(mat.MetallicMap))
            {
                Tex2D? tex = !string.IsNullOrEmpty(heuristicBase)
                    ? TryLoadHeuristicMap(heuristicBase, "Metalic", searchDirs, tag)
                    : null;
                tex ??= TryLoadSiblingMap(searchDirs, "Metalic", stem, tag);
                if (tex != null)
                    mat.MetallicMap = tex;
            }

            if (!HasDedicatedPbrMap(mat.RoughnessMap))
            {
                Tex2D? tex = !string.IsNullOrEmpty(heuristicBase)
                    ? TryLoadHeuristicMap(heuristicBase, "Roughness", searchDirs, tag)
                    : null;
                tex ??= TryLoadSiblingMap(searchDirs, "Roughness", stem, tag);
                if (tex != null)
                    mat.RoughnessMap = tex;
            }
        }

        private static Tex2D? TryLoadSiblingMap(List<string> searchDirs, string mapType, string? stem, string tag)
        {
            string? path = FindSiblingMap(searchDirs, mapType, preferredPrefix: stem);
            if (path == null)
                return null;
            if (IsPackedMetallicRoughnessPath(path) && !IsPackedMapType(mapType))
                return null;

            try
            {
                var tex = ResourceManager.LoadTexture(path, forGuiPreview: false, applyTextureQuality: true);
                Console.WriteLine($"[{tag}]   ✓ {mapType} discovered: {Path.GetFileName(path)}");
                EngineDiagnostics.LogTextureLoaded(tag, mapType, path);
                return tex;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{tag}]   ✗ {mapType} discover failed ({Path.GetFileName(path)}): {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Packed RM/ORM fallback: unpack G→Roughness and B→Metallic (R→AO when still empty)
        /// only for slots that do not already have a dedicated metallic or roughness map.
        /// </summary>
        public static void ApplyPackedMetallicRoughnessMaps(MaterialPBR mat, string? baseMapPath, List<string>? searchDirs, string? logTag = null)
        {
            string tag = string.IsNullOrEmpty(logTag) ? "TextureImporter" : logTag;

            bool metalIsPacked = IsPackedMetallicRoughnessPath(mat.MetallicMap?.Path);
            bool roughIsPacked = IsPackedMetallicRoughnessPath(mat.RoughnessMap?.Path);
            bool needMetal = mat.MetallicMap == null || metalIsPacked;
            bool needRough = mat.RoughnessMap == null || roughIsPacked;

            if (!needMetal && !needRough)
                return;

            string? packedPath = null;
            if (metalIsPacked)
                packedPath = mat.MetallicMap!.Path;
            else if (roughIsPacked)
                packedPath = mat.RoughnessMap!.Path;
            else if (!string.IsNullOrEmpty(baseMapPath) && searchDirs != null)
                packedPath = FindMapHeuristic(baseMapPath, "metalrough", searchDirs);

            // Also accept a base path that itself is the packed map
            if (packedPath == null && IsPackedMetallicRoughnessPath(baseMapPath))
                packedPath = ResolveExistingPath(baseMapPath!, searchDirs);

            if (string.IsNullOrEmpty(packedPath))
                return;

            packedPath = ResolveExistingPath(packedPath, searchDirs) ?? packedPath;

            if (!TryUnpackMetallicRoughnessFile(packedPath, tag, out Tex2D metal, out Tex2D rough, out Tex2D? ao))
                return;

            if (needMetal)
                mat.MetallicMap = metal;
            if (needRough)
                mat.RoughnessMap = rough;
            if (mat.AOMap == null && ao != null)
                mat.AOMap = ao;
        }

        /// <summary>
        /// Resolves <paramref name="pathOrName"/> against search dirs when needed, then unpacks.
        /// Returns null maps on failure.
        /// </summary>
        public static bool TryUnpackMetallicRoughnessFile(
            string path,
            string? logTag,
            out Tex2D metallic,
            out Tex2D roughness,
            out Tex2D? ao)
        {
            metallic = null!;
            roughness = null!;
            ao = null;

            string tag = string.IsNullOrEmpty(logTag) ? "TextureImporter" : logTag;
            try
            {
                // Sync decode so pixels exist for channel split (ResourceManager may return a loading placeholder).
                Tex2D packed;
                if (File.Exists(path))
                {
                    packed = LoadTexture(path);
                }
                else
                {
                    // Cached / content-relative paths may only resolve through ResourceManager.
                    packed = ResourceManager.LoadTexture(path, forGuiPreview: false, applyTextureQuality: true);
                    byte[] pixels = packed.GetPixelData();
                    if (pixels.Length < packed.Width * packed.Height * 4 || packed.Width <= 0)
                    {
                        EngineDiagnostics.LogTextureFailed(tag, "MetallicRoughness", path);
                        return false;
                    }
                }

                if (!TryUnpackMetallicRoughness(packed, path, out metallic, out roughness, out ao))
                {
                    EngineDiagnostics.LogTextureFailed(tag, "MetallicRoughness", path);
                    return false;
                }

                Console.WriteLine($"[{tag}]   ✓ Packed MetallicRoughness split: {Path.GetFileName(path)} (G→Roughness, B→Metallic)");
                EngineDiagnostics.LogTextureLoaded(tag, "MetallicRoughness", path);
                EngineDiagnostics.LogTextureLoaded(tag, "Metallic", path + " [B]");
                EngineDiagnostics.LogTextureLoaded(tag, "Roughness", path + " [G]");
                if (ao != null)
                    EngineDiagnostics.LogTextureLoaded(tag, "AO", path + " [R]");
                return true;
            }
            catch (ImageLoadException ex)
            {
                Console.WriteLine($"[{tag}]   ✗ Packed MetallicRoughness failed: {ex.Message}");
                EngineDiagnostics.LogTextureFailed(tag, "MetallicRoughness", path);
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{tag}]   ✗ Packed MetallicRoughness failed: {ex.Message}");
                EngineDiagnostics.LogTextureFailed(tag, "MetallicRoughness", path);
                return false;
            }
        }

        /// <summary>
        /// glTF 2.0 / Sketchfab / Fab ORM: R=AO, G=Roughness, B=Metallic (linear). Each channel is splat into RGB for .r samplers.
        /// </summary>
        public static bool TryUnpackMetallicRoughness(
            Tex2D packed,
            string sourcePath,
            out Tex2D metallic,
            out Tex2D roughness,
            out Tex2D? ao)
        {
            metallic = null!;
            roughness = null!;
            ao = null;

            byte[] src = packed.GetPixelData();
            int pixelCount = packed.Width * packed.Height;
            if (pixelCount <= 0 || src.Length < pixelCount * 4)
                return false;

            byte[] metalBytes = new byte[pixelCount * 4];
            byte[] roughBytes = new byte[pixelCount * 4];
            byte[] aoBytes = new byte[pixelCount * 4];

            long aoSum = 0;
            for (int i = 0; i < pixelCount; i++)
            {
                int o = i * 4;
                byte r = src[o];
                byte g = src[o + 1];
                byte b = src[o + 2];
                aoSum += r;

                metalBytes[o] = b;
                metalBytes[o + 1] = b;
                metalBytes[o + 2] = b;
                metalBytes[o + 3] = 255;

                roughBytes[o] = g;
                roughBytes[o + 1] = g;
                roughBytes[o + 2] = g;
                roughBytes[o + 3] = 255;

                aoBytes[o] = r;
                aoBytes[o + 1] = r;
                aoBytes[o + 2] = r;
                aoBytes[o + 3] = 255;
            }

            metallic = new Tex2D(packed.Width, packed.Height, metalBytes)
            {
                Path = sourcePath,
                GenerateMipmaps = true
            };
            roughness = new Tex2D(packed.Width, packed.Height, roughBytes)
            {
                Path = sourcePath,
                GenerateMipmaps = true
            };

            // Only expose AO when the red channel carries meaningful variation (not flat white/black filler).
            double aoMean = aoSum / (double)pixelCount;
            if (aoMean > 8 && aoMean < 250)
            {
                ao = new Tex2D(packed.Width, packed.Height, aoBytes)
                {
                    Path = sourcePath,
                    GenerateMipmaps = true
                };
            }

            return true;
        }

        /// <summary>
        /// If <paramref name="path"/> exists, return it. Otherwise search <paramref name="searchDirs"/>
        /// for a file with the same filename (handles relocated assets / broken absolute paths),
        /// then try alternate image extensions (e.g. .png → .JPEG).
        /// </summary>
        public static string? ResolveExistingPath(string path, List<string>? searchDirs)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            if (File.Exists(path))
                return path;

            string fileName = Path.GetFileName(path);
            if (string.IsNullOrEmpty(fileName))
                return null;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string? currentExt = Path.GetExtension(fileName);

            IEnumerable<string> DirsToSearch()
            {
                string? beside = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(beside))
                    yield return beside;
                if (searchDirs == null)
                    yield break;
                foreach (var dir in searchDirs)
                {
                    if (!string.IsNullOrEmpty(dir))
                        yield return dir;
                }
            }

            foreach (var dir in DirsToSearch())
            {
                if (!Directory.Exists(dir))
                    continue;

                string exact = Path.Combine(dir, fileName);
                if (File.Exists(exact))
                    return exact;

                // Case-insensitive + alternate extension scan in this folder
                string? hit = FindFileIgnoreCaseAndExt(dir, stem, currentExt);
                if (hit != null)
                    return hit;
            }

            return null;
        }

        /// <summary>
        /// Recursive project-tree lookup by filename (and alternate image extensions).
        /// Used when the fast local searchDirs miss.
        /// </summary>
        public static string? FindFileInProjectTree(string? projectRoot, string? fileNameOrPath)
        {
            if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
                return null;
            if (string.IsNullOrWhiteSpace(fileNameOrPath))
                return null;

            string fileName = Path.GetFileName(fileNameOrPath);
            if (string.IsNullOrEmpty(fileName))
                return null;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string? preferredExt = Path.GetExtension(fileName);

            try
            {
                // Exact filename match anywhere under the project
                foreach (string hit in Directory.EnumerateFiles(projectRoot, fileName, SearchOption.AllDirectories))
                    return hit;

                // Same stem, any image extension (FourLane…_BaseColor.png vs .JPEG)
                string? altHit = null;
                foreach (string hit in Directory.EnumerateFiles(projectRoot, stem + ".*", SearchOption.AllDirectories))
                {
                    if (!IsImageExtension(Path.GetExtension(hit)))
                        continue;
                    string ext = Path.GetExtension(hit);
                    if (!string.IsNullOrEmpty(preferredExt)
                        && ext.Equals(preferredExt, StringComparison.OrdinalIgnoreCase))
                        return hit;
                    altHit ??= hit;
                }
                return altHit;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Appends every subdirectory under <paramref name="projectRoot"/> to <paramref name="searchDirs"/>
        /// (once). Enables heuristic sibling-map discovery after a project-wide hit.
        /// </summary>
        public static void AppendAllProjectSubdirectories(List<string> searchDirs, string? projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
                return;

            // Sentinel: avoid repeating a full walk
            const string marker = ".__v3d_project_wide__";
            if (searchDirs.Contains(marker, StringComparer.Ordinal))
                return;
            searchDirs.Add(marker);

            try
            {
                Console.WriteLine($"[TextureImporter] Expanding texture search to all folders under {projectRoot}...");
                Console.Out.Flush();
                int added = 0;
                foreach (string sub in Directory.EnumerateDirectories(projectRoot, "*", SearchOption.AllDirectories))
                {
                    if (!searchDirs.Contains(sub, StringComparer.OrdinalIgnoreCase))
                    {
                        searchDirs.Add(sub);
                        added++;
                    }
                }
                Console.WriteLine($"[TextureImporter] Project-wide search ready (+{added} folders, {searchDirs.Count} total entries)");
                Console.Out.Flush();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TextureImporter] Project-wide expand failed: {ex.Message}");
                Console.Out.Flush();
            }
        }

        private static string? FindFileIgnoreCaseAndExt(string dir, string stem, string? preferredExt)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { return null; }

            string? altExtHit = null;
            foreach (string file in files)
            {
                if (!IsImageExtension(Path.GetExtension(file)))
                    continue;

                string name = Path.GetFileNameWithoutExtension(file);
                if (!name.Equals(stem, StringComparison.OrdinalIgnoreCase))
                    continue;

                string ext = Path.GetExtension(file);
                if (!string.IsNullOrEmpty(preferredExt)
                    && ext.Equals(preferredExt, StringComparison.OrdinalIgnoreCase))
                    return file;

                altExtHit ??= file;
            }

            return altExtHit;
        }

        private static Tex2D? TryLoadHeuristicMap(string baseMapPath, string mapType, List<string> searchDirs, string? logTag)
        {
            string? path = FindMapHeuristic(baseMapPath, mapType, searchDirs);
            if (path == null)
                return null;

            // Never assign a packed metallicroughness file as a single-channel map
            if (IsPackedMetallicRoughnessPath(path))
                return null;

            string tag = string.IsNullOrEmpty(logTag) ? "TextureImporter" : logTag;
            try
            {
                var tex = ResourceManager.LoadTexture(path, forGuiPreview: false, applyTextureQuality: true);
                Console.WriteLine($"[{tag}]   ✓ {mapType} found via Heuristic: {Path.GetFileName(path)}");
                EngineDiagnostics.LogTextureLoaded(tag, mapType, path);
                return tex;
            }
            catch (ImageLoadException ex)
            {
                Console.WriteLine($"[{tag}]   ✗ {mapType} heuristic failed: {ex.Message}");
                EngineDiagnostics.LogTextureFailed(tag, mapType, path);
                return null;
            }
        }

        public static Tex2D LoadTexture(string? path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ImageLoadException(path ?? string.Empty, "Required image path is empty.");

            ImageLoadException.ThrowIfMissing(path, File.Exists(path));

            try
            {
                TextureQuality quality = EngineSettings.Current.TextureQuality;
                if (TexDiskCache.TryLoad(path, out int cacheW, out int cacheH, out byte[] cacheRgba, quality))
                    return new Tex2D(cacheW, cacheH, cacheRgba)
                    {
                        Path = path,
                        UsesTextureQuality = true,
                        LoadedTextureQuality = quality
                    };

                using var stream = File.OpenRead(path);
                var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                byte[] pixels = TexDiskCache.CookRgba8(image.Data, image.Width, image.Height, quality, out int outW, out int outH);
                TexDiskCache.SaveAsync(path, image.Width, image.Height, image.Data, quality);
                return new Tex2D(outW, outH, pixels)
                {
                    Path = path,
                    UsesTextureQuality = true,
                    LoadedTextureQuality = quality
                };
            }
            catch (Exception ex) when (ex is not ImageLoadException)
            {
                ImageLoadException.ThrowOnFailure(path, ex);
                throw;
            }
        }
    }
}
