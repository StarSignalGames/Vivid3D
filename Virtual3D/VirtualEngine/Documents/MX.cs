using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Virtual3D.Documents
{
    /// <summary>
    /// Media JSON (.mx) document: pages, outline/index, rich blocks, and media.
    /// On disk this is a ZIP package (<c>mx.json</c> + <c>media/*</c> binaries).
    /// Legacy single-file JSON (images as base64) still loads, streaming each image to disk.
    /// Internal links use <c>page:{id}</c> or <c>page:{id}#{blockId}</c>.
    /// </summary>
    public sealed class MX : IDisposable
    {
        public const string FormatId = "mx";
        public const int CurrentVersion = 2;
        public const string FileExtension = ".mx";
        public const string PackageJsonEntry = "mx.json";
        public const long DefaultMaxImageBytes = 12L * 1024 * 1024;

        private static readonly JsonSerializerOptions JsonOptions = CreateOptions();
        private static readonly AsyncLocal<string?> LoadScratchDir = new();

        private int _mediaSeq;
        private ZipArchive? _zip;
        private Stream? _packageStream;
        private string? _packagePath;
        private string? _scratchDir;
        private readonly object _ioLock = new();
        private bool _disposed;

        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = CurrentVersion;
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public string Summary { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.Now;
        public DateTime Modified { get; set; } = DateTime.Now;
        public Dictionary<string, string> Properties { get; set; } = new(StringComparer.Ordinal);

        public List<MxIndexNode> Index { get; set; } = new();
        public List<MxPage> Pages { get; set; } = new();
        public List<MxMedia> Media { get; set; } = new();

        public static MX Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new FileNotFoundException("MX file not found.", path);

            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.SequentialScan);
            try
            {
                if (IsZip(fs))
                    return LoadZip(path, fs);

                return LoadJson(path, fs);
            }
            catch
            {
                fs.Dispose();
                throw;
            }
        }

        public static MX Parse(string json)
        {
            string scratch = CreateScratchDir();
            LoadScratchDir.Value = scratch;
            try
            {
                var doc = JsonSerializer.Deserialize<MX>(json, JsonOptions)
                          ?? throw new InvalidDataException("MX JSON deserialized to null.");
                doc._scratchDir = scratch;
                return FinishLoad(doc);
            }
            catch
            {
                TryDeleteDir(scratch);
                throw;
            }
            finally
            {
                LoadScratchDir.Value = null;
            }
        }

        public void Save(string path)
        {
            Modified = DateTime.Now;
            Version = CurrentVersion;
            Format = FormatId;

            string full = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var sources = new List<(MxMedia Media, MediaSource Source, string? PreviousFile, byte[]? PreviousData)>(Media.Count);
            foreach (var media in Media)
                sources.Add((media, SnapshotMedia(media), media.File, media.Data));

            foreach (var (media, _, _, _) in sources)
            {
                media.File = ZipMediaName(media);
                media.Data = null;
            }

            string tmp = full + ".tmp";
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);

                using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    var jsonEntry = zip.CreateEntry(PackageJsonEntry, CompressionLevel.Fastest);
                    using (var jsonStream = jsonEntry.Open())
                        JsonSerializer.Serialize(jsonStream, this, JsonOptions);

                    foreach (var (media, source, _, _) in sources)
                        WriteMediaEntry(zip, media.File!, source);
                }

                ClosePackage();

                if (File.Exists(full))
                    File.Delete(full);
                File.Move(tmp, full);

                ReopenPackage(full);
                Console.WriteLine($"[MX] Saved {full} ({new FileInfo(full).Length} bytes)");
            }
            catch (Exception ex)
            {
                foreach (var (media, _, previousFile, previousData) in sources)
                {
                    media.File = previousFile;
                    media.Data = previousData;
                }
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                throw new InvalidOperationException($"Failed to write MX file '{full}': {ex.Message}", ex);
            }
        }

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        /// <summary>Load image/media bytes on demand from the ZIP, a scratch file, or in-memory data.</summary>
        public byte[]? LoadMediaBytes(string? id)
        {
            var media = FindMedia(id);
            if (media == null)
                return null;
            return LoadMediaBytes(media);
        }

        public byte[]? LoadMediaBytes(MxMedia media)
        {
            if (media == null)
                return null;
            if (_disposed)
                return null;
            if (media.Data != null && media.Data.Length > 0)
                return media.Data;

            lock (_ioLock)
            {
                if (_disposed)
                    return null;
                if (media.Data != null && media.Data.Length > 0)
                    return media.Data;

                if (!string.IsNullOrWhiteSpace(media.File))
                {
                    if (_zip != null)
                    {
                        var entry = _zip.GetEntry(NormalizeZipPath(media.File));
                        if (entry == null)
                            return null;
                        using var src = entry.Open();
                        using var ms = new MemoryStream(entry.Length > 0 && entry.Length <= int.MaxValue ? (int)entry.Length : 0);
                        src.CopyTo(ms);
                        return ms.ToArray();
                    }

                    if (Path.IsPathRooted(media.File) && File.Exists(media.File))
                        return File.ReadAllBytes(media.File);
                }
            }

            return null;
        }

        public MxPage AddPage(string id, string title)
        {
            var page = new MxPage { Id = SanitizeId(id), Title = title ?? "" };
            Pages.Add(page);
            return page;
        }

        public MxIndexNode AddIndex(string id, string title, string? pageId = null, string? blockId = null, MxIndexNode? parent = null)
        {
            var node = new MxIndexNode
            {
                Id = SanitizeId(id),
                Title = title ?? "",
                Page = pageId,
                Block = blockId
            };
            if (parent != null)
                parent.Children.Add(node);
            else
                Index.Add(node);
            return node;
        }

        public MxPage? FindPage(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;
            return Pages.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public MxMedia? FindMedia(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;
            return Media.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public bool TryResolve(string? href, out MxPage? page, out string? blockId)
        {
            page = null;
            blockId = null;
            if (string.IsNullOrWhiteSpace(href))
                return false;

            string spec = href.Trim();
            if (spec.StartsWith("page:", StringComparison.OrdinalIgnoreCase))
                spec = spec.Substring(5);

            string pageId = spec;
            int hash = spec.IndexOf('#');
            if (hash >= 0)
            {
                pageId = spec.Substring(0, hash);
                blockId = spec.Substring(hash + 1);
                if (string.IsNullOrWhiteSpace(blockId))
                    blockId = null;
            }

            if (string.IsNullOrWhiteSpace(pageId))
                return false;
            page = FindPage(pageId);
            return page != null;
        }

        public static string PageHref(string pageId, string? blockId = null)
        {
            string id = SanitizeId(pageId);
            return string.IsNullOrWhiteSpace(blockId) ? $"page:{id}" : $"page:{id}#{blockId}";
        }

        public MxHeadingBlock AddHeading(MxPage page, int level, string text, string? id = null)
        {
            var block = new MxHeadingBlock
            {
                Level = Math.Clamp(level, 1, 6),
                Text = text ?? "",
                Id = string.IsNullOrWhiteSpace(id) ? null : SanitizeId(id)
            };
            page.Blocks.Add(block);
            return block;
        }

        public MxParagraphBlock AddParagraph(MxPage page, string text, bool bold = false)
        {
            var block = new MxParagraphBlock { Text = text ?? "", Bold = bold };
            page.Blocks.Add(block);
            return block;
        }

        public MxParagraphBlock AddRichParagraph(MxPage page, params MxInline[] inlines)
        {
            var block = new MxParagraphBlock();
            block.Inlines.AddRange(inlines);
            page.Blocks.Add(block);
            return block;
        }

        public MxLinkBlock AddLink(MxPage page, string text, string href)
        {
            var block = new MxLinkBlock { Text = text ?? "", Href = href ?? "" };
            page.Blocks.Add(block);
            return block;
        }

        public MxListBlock AddList(MxPage page, IEnumerable<(string Text, string? Link)> items, bool ordered = false)
        {
            var block = new MxListBlock { Ordered = ordered };
            foreach (var (text, link) in items)
                block.Items.Add(new MxListItem { Text = text ?? "", Link = link });
            page.Blocks.Add(block);
            return block;
        }

        public MxTableBlock AddTable(MxPage page, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
        {
            var block = new MxTableBlock();
            if (header != null)
                block.Header.AddRange(header);
            if (rows != null)
            {
                foreach (var row in rows)
                    block.Rows.Add(row?.ToList() ?? new List<string>());
            }
            page.Blocks.Add(block);
            return block;
        }

        public MxTableBlock AddKeyValueTable(MxPage page, IReadOnlyList<(string Key, string Value)> rows)
            => AddTable(page, new[] { "Property", "Value" }, rows.Select(r => (IReadOnlyList<string>)new[] { r.Key, r.Value }));

        public MxQuoteBlock AddQuote(MxPage page, string text)
        {
            var block = new MxQuoteBlock { Text = text ?? "" };
            page.Blocks.Add(block);
            return block;
        }

        public MxCalloutBlock AddCallout(MxPage page, string kind, string text)
        {
            var block = new MxCalloutBlock { Kind = string.IsNullOrWhiteSpace(kind) ? "info" : kind, Text = text ?? "" };
            page.Blocks.Add(block);
            return block;
        }

        public MxCodeBlock AddCode(MxPage page, string text, string language = "")
        {
            var block = new MxCodeBlock { Text = text ?? "", Language = language ?? "" };
            page.Blocks.Add(block);
            return block;
        }

        public MxRuleBlock AddRule(MxPage page)
        {
            var block = new MxRuleBlock();
            page.Blocks.Add(block);
            return block;
        }

        public MxImageBlock? AddImageFromFile(MxPage page, string? filePath, string? caption = null, string? alt = null, long maxBytes = DefaultMaxImageBytes)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            var info = new FileInfo(filePath);
            if (info.Length > maxBytes)
            {
                AddParagraph(page, $"(Skipped large image {Path.GetFileName(filePath)}, {info.Length / (1024 * 1024)} MB)");
                return null;
            }

            string id = NextMediaId();
            string name = Path.GetFileName(filePath);
            string mime = MimeFromExtension(Path.GetExtension(filePath));
            Media.Add(new MxMedia
            {
                Id = id,
                Name = name,
                Mime = mime,
                File = Path.GetFullPath(filePath)
            });

            var block = new MxImageBlock
            {
                Media = id,
                Alt = alt ?? Path.GetFileName(filePath),
                Caption = caption ?? Path.GetFileName(filePath),
                MaxWidth = 520
            };
            page.Blocks.Add(block);
            return block;
        }

        public MxMedia AddMedia(string id, string name, string mime, byte[] data)
        {
            string mediaId = string.IsNullOrWhiteSpace(id) ? NextMediaId() : SanitizeId(id);
            string mediaName = name ?? "";
            string mediaMime = string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime;
            var media = new MxMedia
            {
                Id = mediaId,
                Name = mediaName,
                Mime = mediaMime,
                File = data != null && data.Length > 0
                    ? WriteScratchBytes(mediaId, mediaName, mediaMime, data)
                    : null
            };
            Media.Add(media);
            return media;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            lock (_ioLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                ClosePackageUnlocked();
            }
            TryDeleteDir(_scratchDir);
            _scratchDir = null;
            GC.SuppressFinalize(this);
        }

        internal static string WriteLoadedMediaBytes(string id, string? name, string? mime, byte[] bytes)
        {
            string dir = LoadScratchDir.Value ?? CreateScratchDir();
            if (string.IsNullOrEmpty(LoadScratchDir.Value))
                LoadScratchDir.Value = dir;
            Directory.CreateDirectory(dir);
            string ext = ExtensionFromMimeOrName(mime, name);
            string path = Path.Combine(dir, SanitizeId(string.IsNullOrWhiteSpace(id) ? "m" : id) + "_" + Guid.NewGuid().ToString("N") + ext);
            File.WriteAllBytes(path, bytes);
            if (bytes.Length >= 256 * 1024)
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            return path;
        }

        private string WriteScratchBytes(string id, string name, string mime, byte[] data)
        {
            _scratchDir ??= CreateScratchDir();
            Directory.CreateDirectory(_scratchDir);
            string path = Path.Combine(_scratchDir, SanitizeId(id) + ExtensionFromMimeOrName(mime, name));
            File.WriteAllBytes(path, data);
            return path;
        }

        private string NextMediaId()
        {
            _mediaSeq++;
            return $"m{_mediaSeq}";
        }

        public static string SanitizeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return "id";
            var chars = id.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray();
            string s = new string(chars).Trim('-');
            return string.IsNullOrEmpty(s) ? "id" : s;
        }

        public static string MimeFromExtension(string? ext) => (ext ?? "").ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            ".tga" => "image/x-tga",
            _ => "application/octet-stream"
        };

        public static string ExtensionFromMimeOrName(string? mime, string? name)
        {
            string fromName = Path.GetExtension(name ?? "");
            if (!string.IsNullOrEmpty(fromName) && fromName.Length <= 8)
                return fromName.ToLowerInvariant();

            return (mime ?? "").ToLowerInvariant() switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpg",
                "image/gif" => ".gif",
                "image/bmp" => ".bmp",
                "image/webp" => ".webp",
                "image/x-tga" or "image/tga" => ".tga",
                _ => ".bin"
            };
        }

        private static MX LoadJson(string path, FileStream fs)
        {
            string scratch = CreateScratchDir();
            LoadScratchDir.Value = scratch;
            try
            {
                using (fs)
                {
                    var doc = JsonSerializer.Deserialize<MX>(fs, JsonOptions)
                              ?? throw new InvalidDataException("MX JSON deserialized to null.");
                    doc._scratchDir = scratch;
                    Console.WriteLine($"[MX] Loaded JSON {path}");
                    return FinishLoad(doc);
                }
            }
            catch
            {
                TryDeleteDir(scratch);
                throw;
            }
            finally
            {
                LoadScratchDir.Value = null;
            }
        }

        private static MX LoadZip(string path, FileStream fs)
        {
            var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                var entry = zip.GetEntry(PackageJsonEntry)
                            ?? zip.GetEntry("document.json")
                            ?? throw new InvalidDataException("MX package is missing mx.json.");

                MX doc;
                using (var json = entry.Open())
                {
                    doc = JsonSerializer.Deserialize<MX>(json, JsonOptions)
                          ?? throw new InvalidDataException("MX JSON deserialized to null.");
                }

                doc._zip = zip;
                doc._packageStream = fs;
                doc._packagePath = path;
                Console.WriteLine($"[MX] Loaded package {path}");
                return FinishLoad(doc);
            }
            catch
            {
                zip.Dispose();
                throw;
            }
        }

        private static MX FinishLoad(MX doc)
        {
            if (!string.Equals(doc.Format, FormatId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(doc.Format))
            {
                throw new InvalidDataException($"Not an MX document (format '{doc.Format}').");
            }

            doc.Format = FormatId;
            if (doc.Version <= 0)
                doc.Version = CurrentVersion;
            doc._mediaSeq = doc.Media.Count;
            return doc;
        }

        private MediaSource SnapshotMedia(MxMedia media)
        {
            if (media.Data != null && media.Data.Length > 0)
                return new MediaSource { Bytes = media.Data };

            if (!string.IsNullOrWhiteSpace(media.File))
            {
                if (Path.IsPathRooted(media.File) && File.Exists(media.File))
                    return new MediaSource { DiskPath = media.File };

                if (_zip != null)
                {
                    string zipPath = NormalizeZipPath(media.File);
                    if (_zip.GetEntry(zipPath) != null)
                        return new MediaSource { ZipEntry = zipPath };
                }
            }

            return default;
        }

        private void WriteMediaEntry(ZipArchive zip, string entryName, MediaSource source)
        {
            string name = NormalizeZipPath(entryName);
            if (!string.IsNullOrEmpty(source.DiskPath) && File.Exists(source.DiskPath))
            {
                zip.CreateEntryFromFile(source.DiskPath, name, CompressionLevel.NoCompression);
                return;
            }

            if (source.Bytes != null && source.Bytes.Length > 0)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                using var dst = entry.Open();
                dst.Write(source.Bytes, 0, source.Bytes.Length);
                return;
            }

            if (!string.IsNullOrEmpty(source.ZipEntry) && _zip != null)
            {
                var old = _zip.GetEntry(source.ZipEntry);
                if (old == null)
                    return;
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                using var src = old.Open();
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
        }

        private void ClosePackage()
        {
            lock (_ioLock)
                ClosePackageUnlocked();
        }

        private void ClosePackageUnlocked()
        {
            try { _zip?.Dispose(); } catch { /* ignore */ }
            _zip = null;
            try { _packageStream?.Dispose(); } catch { /* ignore */ }
            _packageStream = null;
            _packagePath = null;
        }

        private void ReopenPackage(string path)
        {
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess);
            try
            {
                _zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
                _packageStream = fs;
                _packagePath = path;
            }
            catch
            {
                fs.Dispose();
                throw;
            }
        }

        private static string ZipMediaName(MxMedia media)
            => "media/" + SanitizeId(media.Id) + ExtensionFromMimeOrName(media.Mime, media.Name);

        private static string NormalizeZipPath(string path)
            => (path ?? "").Replace('\\', '/').TrimStart('/');

        private static bool IsZip(Stream stream)
        {
            if (!stream.CanSeek || stream.Length < 4)
                return false;
            long pos = stream.Position;
            Span<byte> magic = stackalloc byte[4];
            int n = stream.Read(magic);
            stream.Position = pos;
            return n >= 2 && magic[0] == (byte)'P' && magic[1] == (byte)'K';
        }

        private static string CreateScratchDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "VirtualMX", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDeleteDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // leftover temp files are cleaned by the OS eventually
            }
        }

        private static JsonSerializerOptions CreateOptions()
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                AllowTrailingCommas = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            options.Converters.Add(new MxBlockListConverter());
            options.Converters.Add(new MxMediaConverter());
            return options;
        }

        private struct MediaSource
        {
            public string? DiskPath;
            public string? ZipEntry;
            public byte[]? Bytes;
        }
    }

    public sealed class MxPage
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";

        [JsonConverter(typeof(MxBlockListConverter))]
        public List<MxBlock> Blocks { get; set; } = new();
    }

    public sealed class MxIndexNode
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Page { get; set; }
        public string? Block { get; set; }
        public List<MxIndexNode> Children { get; set; } = new();

        [JsonIgnore]
        public string Href => MX.PageHref(Page ?? Id, Block);
    }

    [JsonConverter(typeof(MxMediaConverter))]
    public sealed class MxMedia
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Mime { get; set; } = "application/octet-stream";
        public string? File { get; set; }

        /// <summary>In-memory bytes only. Never written to JSON; prefer <see cref="MX.LoadMediaBytes"/>.</summary>
        [JsonIgnore]
        public byte[]? Data { get; set; }
    }

    public sealed class MxMediaConverter : JsonConverter<MxMedia>
    {
        public override MxMedia Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected MX media object.");

            var media = new MxMedia();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    return media;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                string name = reader.GetString() ?? "";
                reader.Read();
                switch (name)
                {
                    case "id":
                        media.Id = reader.TokenType == JsonTokenType.String ? reader.GetString() ?? "" : "";
                        break;
                    case "name":
                        media.Name = reader.TokenType == JsonTokenType.String ? reader.GetString() ?? "" : "";
                        break;
                    case "mime":
                        media.Mime = reader.TokenType == JsonTokenType.String
                            ? reader.GetString() ?? media.Mime
                            : media.Mime;
                        break;
                    case "file":
                        media.File = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                        break;
                    case "data":
                        if (reader.TokenType == JsonTokenType.String)
                        {
                            byte[] bytes = reader.GetBytesFromBase64();
                            if (bytes.Length > 0)
                                media.File = MX.WriteLoadedMediaBytes(media.Id, media.Name, media.Mime, bytes);
                        }
                        else
                        {
                            reader.Skip();
                        }
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }

            throw new JsonException("Unterminated MX media object.");
        }

        public override void Write(Utf8JsonWriter writer, MxMedia value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("id", value.Id);
            writer.WriteString("name", value.Name);
            writer.WriteString("mime", value.Mime);
            if (!string.IsNullOrWhiteSpace(value.File) && !Path.IsPathRooted(value.File))
                writer.WriteString("file", value.File.Replace('\\', '/'));
            writer.WriteEndObject();
        }
    }
}
