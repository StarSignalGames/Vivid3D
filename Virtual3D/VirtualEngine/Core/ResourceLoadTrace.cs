using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Virtual3D.Draw;

namespace Virtual3D.Core
{
    public enum ResourceTraceKind
    {
        TextureCpu,
        TextureGpu,
        Model,
        GpuResource
    }

    /// <summary>
    /// Always-on ledger of texture/model loads and large GPU allocations (RTs, atlas, particles).
    /// Used by Debug → Save Memory Trace to diagnose editor VRAM spikes.
    /// </summary>
    public static class ResourceLoadTrace
    {
        private static readonly ConcurrentQueue<Entry> _events = new();
        private static readonly ConcurrentDictionary<string, LiveTexture> _textures = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, LiveModel> _models = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, LiveGpu> _gpuResources = new(StringComparer.OrdinalIgnoreCase);
        private static string _currentSection = "Startup";
        private static int _eventCount;
        private static int _gpuSeq;
        private const int MaxEvents = 30000;

        public static string CurrentSection
        {
            get => Volatile.Read(ref _currentSection) ?? "Startup";
            set => SetSection(value);
        }

        public static void SetSection(string? section)
        {
            string name = string.IsNullOrWhiteSpace(section) ? "Unknown" : section.Trim();
            string prev = CurrentSection;
            if (string.Equals(prev, name, StringComparison.OrdinalIgnoreCase))
                return;

            Volatile.Write(ref _currentSection!, name);
            Enqueue(ResourceTraceKind.GpuResource, "(section)", 0, 0, 0, 0, $"enter {name}", name);
        }

        public static string SectionForState(object? state)
        {
            if (state == null)
                return "None";

            string typeName = state.GetType().Name;
            return typeName switch
            {
                "SEditorMain" => "Editor Hub",
                "S3DEditor" => "S3DEditor",
                "SMapEditor" => "Map Editor",
                "SGUIDesigner" => "GUI Designer",
                "SProjectManager" => "Project Manager",
                "SFXDesigner" => "FX Designer",
                "S3DParticleFX" => "S3D Particle FX",
                "SMaterialEditor" => "Material Editor",
                "SPostProcessDesigner" => "PostProcess Designer",
                "SLogicGraphEditor" => "Logic Graph Editor",
                "SCodeEditor" => "Code Editor",
                "SRaycastEditor" => "Raycast Editor",
                "GameState" => "Game",
                _ => typeName.StartsWith("S", StringComparison.Ordinal) && typeName.Length > 1
                    ? typeName.Substring(1)
                    : typeName
            };
        }

        private sealed class Entry
        {
            public DateTime Utc;
            public ResourceTraceKind Kind;
            public string Section = "";
            public string Source = "";
            public int Width;
            public int Height;
            public int MipLevels;
            public long EstBytes;
            public string Detail = "";
        }

        private sealed class LiveTexture
        {
            public string Section = "";
            public string Source = "";
            public int Width;
            public int Height;
            public int MipLevels;
            public long CpuBytes;
            public long GpuBytes;
            public bool GuiPreview;
        }

        private sealed class LiveModel
        {
            public string Section = "";
            public string Source = "";
            public int MeshCount;
            public int VertexCount;
            public int IndexCount;
            public int TextureCount;
            public long EstCpuBytes;
            public long DiskBytes;
        }

        private sealed class LiveGpu
        {
            public string Section = "";
            public string Name = "";
            public long Bytes;
            public string Detail = "";
            public DateTime Utc;
        }

        public static void NoteTextureCpu(string? source, int width, int height, long cpuBytes, bool guiPreview = false, string? detail = null)
        {
            string key = MakeTextureKey(source, guiPreview);
            string src = string.IsNullOrWhiteSpace(source) ? "(unnamed)" : source.Trim();
            string section = CurrentSection;

            _textures.AddOrUpdate(
                key,
                _ => new LiveTexture
                {
                    Section = section,
                    Source = src,
                    Width = width,
                    Height = height,
                    CpuBytes = Math.Max(0, cpuBytes),
                    GuiPreview = guiPreview
                },
                (_, prev) =>
                {
                    if (string.IsNullOrEmpty(prev.Section))
                        prev.Section = section;
                    prev.Source = src;
                    if (width > 0) prev.Width = width;
                    if (height > 0) prev.Height = height;
                    if (cpuBytes > 0) prev.CpuBytes = cpuBytes;
                    prev.GuiPreview = guiPreview;
                    return prev;
                });

            Enqueue(ResourceTraceKind.TextureCpu, src, width, height, 0, cpuBytes,
                detail ?? (guiPreview ? "gui-preview" : "cpu"), section);
        }

        public static void NoteTextureGpu(string? source, int width, int height, int mipLevels, long gpuBytes, bool guiPreview = false)
        {
            string src = string.IsNullOrWhiteSpace(source) ? "(unnamed)" : source.Trim();
            string section = CurrentSection;
            long bytes = gpuBytes > 0
                ? gpuBytes
                : EstimateMipChainBytes(width, height, mipLevels);

            // Unnamed GPU uploads must not collapse onto one dictionary key.
            string key = string.Equals(src, "(unnamed)", StringComparison.Ordinal)
                ? $"unnamed-gpu#{Interlocked.Increment(ref _gpuSeq)}"
                : MakeTextureKey(source, guiPreview);

            _textures.AddOrUpdate(
                key,
                _ => new LiveTexture
                {
                    Section = section,
                    Source = src,
                    Width = width,
                    Height = height,
                    MipLevels = Math.Max(1, mipLevels),
                    GpuBytes = bytes,
                    GuiPreview = guiPreview
                },
                (_, prev) =>
                {
                    if (string.IsNullOrEmpty(prev.Section))
                        prev.Section = section;
                    prev.Source = src;
                    if (width > 0) prev.Width = width;
                    if (height > 0) prev.Height = height;
                    prev.MipLevels = Math.Max(1, mipLevels);
                    prev.GpuBytes = bytes;
                    prev.GuiPreview = guiPreview;
                    return prev;
                });

            Enqueue(ResourceTraceKind.TextureGpu, src, width, height, mipLevels, bytes,
                guiPreview ? "gpu gui-preview" : "gpu", section);
        }

        /// <summary>
        /// Sum of live scene texture GPU bytes (VTU). Excludes GUI previews and rows already cleared.
        /// Reads the live ledger only; cheap enough to call at a throttled overlay rate.
        /// </summary>
        public static long SumLiveSceneTextureGpuBytes()
        {
            long total = 0;
            foreach (var row in _textures.Values)
            {
                if (!row.GuiPreview)
                    total += Math.Max(0, row.GpuBytes);
            }
            return total;
        }

        /// <summary>Zero GPU/CPU ledger bytes for a disposed texture (keeps history events).</summary>
        public static void ClearTextureLive(string? source, bool guiPreview = false)
        {
            if (string.IsNullOrWhiteSpace(source))
                return;
            string key = MakeTextureKey(source, guiPreview);
            if (_textures.TryGetValue(key, out var row))
            {
                row.GpuBytes = 0;
                row.CpuBytes = 0;
            }
        }

        /// <summary>
        /// Record a GPU buffer / render-target / pool allocation (real Vk memory size).
        /// When <paramref name="replaceLive"/> is true, updates a single live row keyed by name
        /// (grow-on-demand / recreate paths) instead of appending another lifetime entry.
        /// </summary>
        /// <returns>Dictionary key for later <see cref="ClearGpuResourceKey"/> on dispose.</returns>
        public static string? NoteGpuResource(string? name, long bytes, string? detail = null, bool replaceLive = false)
        {
            if (bytes <= 0)
                return null;

            string section = CurrentSection;
            string label = string.IsNullOrWhiteSpace(name) ? $"gpu#{Interlocked.Increment(ref _gpuSeq)}" : name.Trim();
            string key = replaceLive && !string.IsNullOrWhiteSpace(name)
                ? $"live:{label}"
                : $"{label}#{Interlocked.Increment(ref _gpuSeq)}";

            _gpuResources[key] = new LiveGpu
            {
                Section = section,
                Name = label,
                Bytes = bytes,
                Detail = detail ?? "",
                Utc = DateTime.UtcNow
            };

            Enqueue(ResourceTraceKind.GpuResource, label, 0, 0, 0, bytes,
                detail ?? (replaceLive ? "gpu-live" : "gpu-alloc"), section);
            return key;
        }

        /// <summary>
        /// Record a raw VkDeviceMemory allocation by handle. Pair with <see cref="ReleaseDeviceMemory"/>
        /// at the matching vkFreeMemory so the row is removed when the memory is freed.
        /// </summary>
        public static void NoteDeviceMemory(ulong memoryHandle, long bytes, string label)
        {
            if (memoryHandle == 0 || bytes <= 0)
                return;
            NoteGpuResource($"mem:0x{memoryHandle:x} {label}", bytes, "DeviceMemory");
        }

        /// <summary>Remove the row recorded by <see cref="NoteDeviceMemory"/> for this handle.</summary>
        public static void ReleaseDeviceMemory(ulong memoryHandle)
        {
            if (memoryHandle == 0)
                return;
            ClearGpuResourcesByNamePrefix($"mem:0x{memoryHandle:x} ");
        }

        /// <summary>Upsert a named live GPU allocation (atlas grow, froxel upgrade, etc.).</summary>
        public static void NoteGpuResourceLive(string? name, long bytes, string? detail = null)
            => NoteGpuResource(name, bytes, detail, replaceLive: true);

        /// <summary>Remove a previously upserted live GPU row (after dispose / shrink).</summary>
        public static void ClearGpuResourceLive(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            _gpuResources.TryRemove($"live:{name.Trim()}", out _);
        }

        /// <summary>Remove a specific allocation row by the key returned from <see cref="NoteGpuResource"/>.</summary>
        public static void ClearGpuResourceKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;
            _gpuResources.TryRemove(key, out _);
        }

        /// <summary>Drop all live GPU rows whose display name starts with <paramref name="namePrefix"/> (e.g. "rt.").</summary>
        public static void ClearGpuResourcesByNamePrefix(string namePrefix)
        {
            if (string.IsNullOrEmpty(namePrefix))
                return;
            foreach (var key in _gpuResources.Keys)
            {
                if (_gpuResources.TryGetValue(key, out var row)
                    && row.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    _gpuResources.TryRemove(key, out _);
                }
            }
        }

        public static void NoteModel(string? source, ImportedModel model, long diskBytes = 0)
        {
            if (model == null)
                return;

            string src = string.IsNullOrWhiteSpace(source) ? "(unnamed-model)" : source.Trim();
            string section = CurrentSection;
            int verts = 0;
            int indices = 0;
            foreach (var mesh in model.Meshes)
            {
                if (mesh == null) continue;
                verts += mesh.VertexCount;
                indices += mesh.IndexCount;
            }

            long estCpu = (long)verts * Vertex.SizeInBytes + (long)indices * sizeof(uint);
            foreach (var tex in model.LoadedTextures)
            {
                if (tex == null) continue;
                estCpu += Math.Max(tex.EstimatedCpuPixelBytes, (long)tex.Width * tex.Height * 4L);
            }

            _models.AddOrUpdate(
                src,
                _ => new LiveModel
                {
                    Section = section,
                    Source = src,
                    MeshCount = model.Meshes.Count,
                    VertexCount = verts,
                    IndexCount = indices,
                    TextureCount = model.LoadedTextures.Count,
                    EstCpuBytes = estCpu,
                    DiskBytes = Math.Max(0, diskBytes)
                },
                (_, prev) =>
                {
                    if (string.IsNullOrEmpty(prev.Section))
                        prev.Section = section;
                    prev.MeshCount = model.Meshes.Count;
                    prev.VertexCount = verts;
                    prev.IndexCount = indices;
                    prev.TextureCount = model.LoadedTextures.Count;
                    prev.EstCpuBytes = estCpu;
                    if (diskBytes > 0) prev.DiskBytes = diskBytes;
                    return prev;
                });

            Enqueue(ResourceTraceKind.Model, src, 0, 0, 0, estCpu,
                $"meshes={model.Meshes.Count} verts={verts} idx={indices} tex={model.LoadedTextures.Count} disk={FormatBytes(diskBytes)}",
                section);
        }

        public static long EstimateMipChainBytes(int width, int height, int mipLevels, int bytesPerPixel = 4)
        {
            if (width <= 0 || height <= 0)
                return 0;

            int levels = Math.Max(1, mipLevels);
            long total = 0;
            int w = width;
            int h = height;
            for (int i = 0; i < levels; i++)
            {
                total += (long)w * h * bytesPerPixel;
                if (w == 1 && h == 1)
                    break;
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
            return total;
        }

        public static void WriteToFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Path is empty.", nameof(path));

            try { ResourceManager.SyncLoadTraceFromCaches(); }
            catch { /* ignore */ }

            using var proc = Process.GetCurrentProcess();
            proc.Refresh();

            var (vfsBytes, vfsCount, texCount, modelCount, texCpuBytes) = ResourceManager.GetMemoryDiagStats();
            string? vramLine = null;
            long systemUsed = 0, systemTotal = 0;
            try
            {
                if (Virtual3D.Graphics.GpuVramMonitor.TryGet(out ulong used, out ulong total) && total > 0)
                {
                    systemUsed = (long)used;
                    systemTotal = (long)total;
                    vramLine = $"System VRAM (dedicated): {FormatBytes(systemUsed)} / {FormatBytes(systemTotal)}";
                }
            }
            catch { /* ignore */ }

            var textures = _textures.Values
                .OrderByDescending(t => t.GpuBytes > 0 ? t.GpuBytes : t.CpuBytes)
                .ThenBy(t => t.Source, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var models = _models.Values
                .OrderByDescending(m => m.EstCpuBytes)
                .ThenBy(m => m.Source, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var gpu = _gpuResources.Values
                .OrderByDescending(g => g.Bytes)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var events = _events.ToArray();

            long texCpuSum = textures.Sum(t => t.CpuBytes);
            long texGpuSum = textures.Sum(t => t.GpuBytes);
            long modelSum = models.Sum(m => m.EstCpuBytes);
            long gpuPoolSum = gpu.Sum(g => g.Bytes);

            var sectionTotals = new Dictionary<string, SectionTotal>(StringComparer.OrdinalIgnoreCase);
            void Accrue(string? section, long texVram, long texCpu, long modelBytes, long gpuBytes, int texN, int modelN, int gpuN)
            {
                string key = string.IsNullOrWhiteSpace(section) ? "(unknown)" : section.Trim();
                if (!sectionTotals.TryGetValue(key, out var tot))
                {
                    tot = new SectionTotal { Name = key };
                    sectionTotals[key] = tot;
                }
                tot.TexVram += Math.Max(0, texVram);
                tot.TexCpu += Math.Max(0, texCpu);
                tot.ModelBytes += Math.Max(0, modelBytes);
                tot.GpuPoolBytes += Math.Max(0, gpuBytes);
                tot.TextureCount += texN;
                tot.ModelCount += modelN;
                tot.GpuAllocCount += gpuN;
            }

            foreach (var t in textures)
            {
                long vram = t.GpuBytes > 0 ? t.GpuBytes : t.CpuBytes;
                Accrue(t.Section, vram, t.CpuBytes, 0, 0, 1, 0, 0);
            }
            foreach (var m in models)
                Accrue(m.Section, 0, 0, m.EstCpuBytes, 0, 0, 1, 0);
            foreach (var g in gpu)
                Accrue(g.Section, 0, 0, 0, g.Bytes, 0, 0, 1);

            var sb = new StringBuilder(128 * 1024);
            const int rule = 96;
            void Rule(char c = '=') => sb.AppendLine(new string(c, rule));
            void Blank() => sb.AppendLine();
            void Heading(string title)
            {
                Blank();
                Rule('-');
                sb.AppendLine($"  {title}");
                Rule('-');
            }

            Rule();
            sb.AppendLine("  Virtual3D Resource Memory Trace");
            Rule();
            sb.AppendLine($"  Written:     {DateTime.Now:yyyy-MM-dd HH:mm:ss}  (UTC {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z)");
            sb.AppendLine($"  Active section: {CurrentSection}");
            sb.AppendLine($"  Mode:        {ProjectInfo.Mode}");
            sb.AppendLine($"  Project:     {ProjectInfo.CurrentProjectPath}");
            sb.AppendLine($"  Exe:         {AppDomain.CurrentDomain.BaseDirectory}");
            Blank();
            sb.AppendLine("  Process");
            sb.AppendLine($"    Working set:  {FormatBytes(proc.WorkingSet64)}");
            sb.AppendLine($"    Private:      {FormatBytes(proc.PrivateMemorySize64)}");
            sb.AppendLine($"    GC heap:      {FormatBytes(GC.GetTotalMemory(false))}");
            if (vramLine != null)
                sb.AppendLine($"    {vramLine}");
            Blank();
            sb.AppendLine("  ResourceManager cache");
            sb.AppendLine($"    VFS blobs:    {FormatBytes(vfsBytes)}  ({vfsCount} entries)");
            sb.AppendLine($"    Tex cache:    {texCount}   Tex CPU retained: {FormatBytes(texCpuBytes)}");
            sb.AppendLine($"    Model cache:  {modelCount}");
            Blank();
            sb.AppendLine("  Trace ledger (approx)");
            sb.AppendLine($"    GPU pools/RTs: {gpu.Count}   {FormatBytes(gpuPoolSum)}   ← usually the empty-scene VRAM spike");
            sb.AppendLine($"    Textures:      {textures.Count}   GPU {FormatBytes(texGpuSum)}   CPU {FormatBytes(texCpuSum)}");
            sb.AppendLine($"    Models:         {models.Count}   CPU/mesh {FormatBytes(modelSum)}");
            sb.AppendLine($"    Events:         {events.Length}");
            sb.AppendLine($"    Combined est:   {FormatBytes(gpuPoolSum + texGpuSum + texCpuSum + modelSum)}");
            if (systemUsed > 0)
                sb.AppendLine($"    Unaccounted vs system VRAM: {FormatBytes(Math.Max(0, systemUsed - (gpuPoolSum + texGpuSum)))}");

            Heading("GPU POOLS / RENDER TARGETS (largest first) — primary VRAM consumers");
            sb.AppendLine($"  {"Section",-22} {"Size",12}  Name");
            sb.AppendLine($"  {new string('-', 22)} {new string('-', 12)}  {new string('-', 50)}");
            foreach (var g in gpu)
            {
                string section = string.IsNullOrEmpty(g.Section) ? "(unknown)" : g.Section;
                sb.Append("  ");
                sb.Append(Truncate(section, 22).PadRight(22));
                sb.Append(' ');
                sb.Append(FormatBytes(g.Bytes).PadLeft(12));
                sb.Append("  ");
                sb.Append(g.Name);
                if (!string.IsNullOrEmpty(g.Detail))
                    sb.Append($"  ({g.Detail})");
                sb.AppendLine();
            }
            if (gpu.Count == 0)
                sb.AppendLine("  (none — GPU pool hooks may be missing on this build)");

            Heading("TEXTURES (largest GPU VRAM first)");
            sb.AppendLine("  GPU Est uses real VkDeviceMemory size when available (mip chain included).");
            sb.AppendLine("  CPU Est is retained pixel mirrors (editor often keeps these; game frees after upload).");
            sb.AppendLine($"  {"Section",-22} {"GPU VRAM",10} {"CPU keep",10} {"Size",11} {"Mips",4}  Source");
            sb.AppendLine($"  {new string('-', 22)} {new string('-', 10)} {new string('-', 10)} {new string('-', 11)} {new string('-', 4)}  {new string('-', 40)}");
            foreach (var t in textures)
            {
                string section = string.IsNullOrEmpty(t.Section) ? "(unknown)" : t.Section;
                string src = t.Source;
                if (t.GuiPreview) src += "  [gui]";
                sb.Append("  ");
                sb.Append(Truncate(section, 22).PadRight(22));
                sb.Append(' ');
                sb.Append(FormatBytes(t.GpuBytes).PadLeft(10));
                sb.Append(' ');
                sb.Append(FormatBytes(t.CpuBytes).PadLeft(10));
                sb.Append(' ');
                sb.Append($"{t.Width}x{t.Height}".PadLeft(11));
                sb.Append(' ');
                sb.Append(t.MipLevels.ToString().PadLeft(4));
                sb.Append("  ");
                sb.AppendLine(src);
            }
            if (textures.Count == 0)
                sb.AppendLine("  (none)");

            Heading("MODELS (largest first)");
            sb.AppendLine($"  {"Section",-22} {"CPU Est",10} {"Disk",10} {"Meshes",6} {"Verts",7} {"Idx",7} {"Tex",3}  Source");
            sb.AppendLine($"  {new string('-', 22)} {new string('-', 10)} {new string('-', 10)} {new string('-', 6)} {new string('-', 7)} {new string('-', 7)} {new string('-', 3)}  {new string('-', 40)}");
            foreach (var m in models)
            {
                string section = string.IsNullOrEmpty(m.Section) ? "(unknown)" : m.Section;
                sb.Append("  ");
                sb.Append(Truncate(section, 22).PadRight(22));
                sb.Append(' ');
                sb.Append(FormatBytes(m.EstCpuBytes).PadLeft(10));
                sb.Append(' ');
                sb.Append(FormatBytes(m.DiskBytes).PadLeft(10));
                sb.Append(' ');
                sb.Append(m.MeshCount.ToString().PadLeft(6));
                sb.Append(' ');
                sb.Append(m.VertexCount.ToString().PadLeft(7));
                sb.Append(' ');
                sb.Append(m.IndexCount.ToString().PadLeft(7));
                sb.Append(' ');
                sb.Append(m.TextureCount.ToString().PadLeft(3));
                sb.Append("  ");
                sb.AppendLine(m.Source);
            }
            if (models.Count == 0)
                sb.AppendLine("  (none)");

            Heading("SECTION TOTALS (estimated VRAM)");
            sb.AppendLine("  Attribution = section active when the resource was allocated.");
            sb.AppendLine("  Est. VRAM = GPU pools/RTs + texture GPU (or CPU fallback) + model mesh estimates.");
            Blank();
            sb.AppendLine($"  {"Section",-28} {"Est. VRAM",12} {"GPU pools",12} {"Tex VRAM",10} {"Models",10}  counts");
            sb.AppendLine($"  {new string('-', 28)} {new string('-', 12)} {new string('-', 12)} {new string('-', 10)} {new string('-', 10)}  ------");

            long grand = 0;
            foreach (var tot in sectionTotals.Values.OrderByDescending(t => t.EstimatedVram))
            {
                long est = tot.EstimatedVram;
                grand += est;
                sb.Append("  ");
                sb.Append(Truncate(tot.Name, 28).PadRight(28));
                sb.Append(' ');
                sb.Append(FormatBytes(est).PadLeft(12));
                sb.Append(' ');
                sb.Append(FormatBytes(tot.GpuPoolBytes).PadLeft(12));
                sb.Append(' ');
                sb.Append(FormatBytes(tot.TexVram).PadLeft(10));
                sb.Append(' ');
                sb.Append(FormatBytes(tot.ModelBytes).PadLeft(10));
                sb.Append($"  gpu={tot.GpuAllocCount} tex={tot.TextureCount} model={tot.ModelCount}");
                sb.AppendLine();
                sb.AppendLine($"      →  {tot.Name} Total: {FormatBytes(est)}");
            }
            if (sectionTotals.Count == 0)
                sb.AppendLine("  (none)");

            Blank();
            sb.AppendLine($"  Combined section total: {FormatBytes(grand)}");
            if (vramLine != null)
                sb.AppendLine($"  ({vramLine})");

            Heading("EVENT LOG (chronological)");
            foreach (var e in events)
            {
                if (e.Source == "(section)")
                {
                    sb.AppendLine($"  {e.Utc.ToLocalTime():HH:mm:ss.fff}  [{e.Section}]  {e.Detail}");
                    continue;
                }

                sb.Append($"  {e.Utc.ToLocalTime():HH:mm:ss.fff}  ");
                sb.Append($"[{Truncate(e.Section, 18)}]  ");
                sb.Append($"{e.Kind,-12}  ");
                sb.Append($"{FormatBytes(e.EstBytes),10}  ");
                if (e.Width > 0 && e.Height > 0)
                    sb.Append($"{e.Width}x{e.Height}");
                else
                    sb.Append("-");
                if (e.MipLevels > 1)
                    sb.Append($" mips={e.MipLevels}");
                sb.Append("  ");
                sb.Append(e.Source);
                if (!string.IsNullOrEmpty(e.Detail))
                    sb.Append($"  ({e.Detail})");
                sb.AppendLine();
            }

            Blank();
            Rule();
            sb.AppendLine("  End of trace");
            Rule();

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private sealed class SectionTotal
        {
            public string Name = "";
            public long TexVram;
            public long TexCpu;
            public long ModelBytes;
            public long GpuPoolBytes;
            public int TextureCount;
            public int ModelCount;
            public int GpuAllocCount;
            public long EstimatedVram => GpuPoolBytes + TexVram + ModelBytes;
        }

        private static void Enqueue(ResourceTraceKind kind, string source, int w, int h, int mips, long bytes, string detail, string? section = null)
        {
            int n = Interlocked.Increment(ref _eventCount);
            if (n > MaxEvents)
                _events.TryDequeue(out _);

            _events.Enqueue(new Entry
            {
                Utc = DateTime.UtcNow,
                Kind = kind,
                Section = section ?? CurrentSection,
                Source = source,
                Width = w,
                Height = h,
                MipLevels = mips,
                EstBytes = Math.Max(0, bytes),
                Detail = detail ?? ""
            });
        }

        private static string MakeTextureKey(string? source, bool guiPreview)
        {
            string src = string.IsNullOrWhiteSpace(source) ? "(unnamed)" : source.Trim();
            return guiPreview ? src + "\0gui" : src;
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
                return value ?? "";
            if (max <= 1)
                return value.Substring(0, max);
            return value.Substring(0, max - 1) + "…";
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024)
                return $"{kb:0.0} KB";
            double mb = kb / 1024.0;
            if (mb < 1024)
                return $"{mb:0.00} MB";
            return $"{mb / 1024.0:0.00} GB";
        }
    }
}
