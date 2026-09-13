using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Virtual3D.Documents;

namespace DocsToMx
{
    internal static class HtmlDocsConverter
    {
        private static readonly string[] SkipDirs = { "assets", "bin", "obj" };

        public static MX Convert(string docsRoot)
        {
            docsRoot = Path.GetFullPath(docsRoot);
            var files = Directory.GetFiles(docsRoot, "*.html", SearchOption.AllDirectories)
                .Select(f => Path.GetFullPath(f))
                .Where(f => !IsSkipped(docsRoot, f))
                .OrderBy(f => Rel(docsRoot, f), StringComparer.OrdinalIgnoreCase)
                .ToList();

            var mx = new MX
            {
                Title = "Virtual3D Documentation",
                Author = "Virtual3D",
                Summary = "Editor, tutorials, gems, API, and tool reference.",
                Created = DateTime.Now,
                Modified = DateTime.Now
            };

            var idByRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                string rel = Rel(docsRoot, file);
                idByRel[rel] = PageIdFromRel(rel);
            }

            var ctx = new ConvertContext(docsRoot, mx, idByRel);
            foreach (string file in files)
                ConvertFile(ctx, file);

            BuildIndex(ctx);
            Console.WriteLine($"[DocsToMx] Converted {mx.Pages.Count} HTML pages");
            return mx;
        }

        private static bool IsSkipped(string root, string file)
        {
            string rel = Rel(root, file).Replace('\\', '/');
            return SkipDirs.Any(d => rel.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase));
        }

        private static string Rel(string root, string file)
            => Path.GetRelativePath(root, file).Replace('\\', '/');

        private static string PageIdFromRel(string rel)
        {
            string noExt = rel.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                ? rel[..^5]
                : rel;
            if (string.Equals(noExt, "index", StringComparison.OrdinalIgnoreCase))
                return "home";
            return MX.SanitizeId(noExt.Replace('/', '-'));
        }

        private static void ConvertFile(ConvertContext ctx, string file)
        {
            var html = new HtmlDocument();
            html.OptionEmptyCollection = true;
            html.Load(file, Encoding.UTF8);

            string rel = Rel(ctx.Root, file);
            string pageId = ctx.IdByRel[rel];
            string title = TitleOf(html) ?? Path.GetFileNameWithoutExtension(file);
            var page = ctx.Mx.AddPage(pageId, title);
            ctx.PageByRel[rel] = page;
            ctx.TitleByRel[rel] = title;

            HtmlNode content = html.DocumentNode.SelectSingleNode("//main[contains(@class,'main')]")
                ?? html.DocumentNode.SelectSingleNode("//div[contains(@class,'landing')]")
                ?? html.DocumentNode.SelectSingleNode("//body")
                ?? html.DocumentNode;

            ctx.CurrentPage = page;
            ctx.CurrentRel = rel;
            ConvertChildren(ctx, content);
        }

        private static string? TitleOf(HtmlDocument html)
        {
            var h1 = html.DocumentNode.SelectSingleNode("//main//h1")
                     ?? html.DocumentNode.SelectSingleNode("//h1");
            if (h1 != null)
            {
                string t = Collapse(h1.InnerText);
                if (!string.IsNullOrWhiteSpace(t))
                    return t;
            }

            var title = html.DocumentNode.SelectSingleNode("//title");
            if (title == null)
                return null;
            string raw = Collapse(title.InnerText);
            const string suffix = " - Virtual3D";
            if (raw.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                raw = raw[..^suffix.Length].Trim();
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
        }

        private static void ConvertChildren(ConvertContext ctx, HtmlNode parent)
        {
            foreach (var child in parent.ChildNodes)
                ConvertNode(ctx, child);
        }

        private static void ConvertNode(ConvertContext ctx, HtmlNode node)
        {
            if (node.NodeType == HtmlNodeType.Comment)
                return;
            if (node.NodeType == HtmlNodeType.Text)
            {
                string text = Collapse(node.InnerText);
                if (!string.IsNullOrWhiteSpace(text))
                    ctx.Mx.AddParagraph(ctx.CurrentPage!, text);
                return;
            }

            if (node.NodeType != HtmlNodeType.Element)
                return;

            string name = node.Name.ToLowerInvariant();
            string cls = node.GetAttributeValue("class", "");

            if (name is "script" or "style" or "nav" or "aside" or "button" or "input" or "svg")
                return;
            if (HasClass(cls, "topbar") || HasClass(cls, "sidebar") || HasClass(cls, "mobile-toggle"))
                return;

            switch (name)
            {
                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                    AddHeading(ctx, node, name[1] - '0');
                    return;
                case "p":
                    AddParagraph(ctx, node);
                    return;
                case "ul":
                case "ol":
                    AddList(ctx, node, ordered: name == "ol");
                    return;
                case "pre":
                    AddCode(ctx, node);
                    return;
                case "table":
                    AddTable(ctx, node);
                    return;
                case "figure":
                    AddFigure(ctx, node);
                    return;
                case "img":
                    AddImage(ctx, node, node.GetAttributeValue("alt", null));
                    return;
                case "blockquote":
                    ctx.Mx.AddQuote(ctx.CurrentPage!, Collapse(node.InnerText));
                    return;
                case "hr":
                    ctx.Mx.AddRule(ctx.CurrentPage!);
                    return;
                case "a":
                    if (HasClass(cls, "card"))
                    {
                        AddCard(ctx, node);
                        return;
                    }
                    {
                        string? href = ResolveHref(ctx, node.GetAttributeValue("href", ""));
                        string text = Collapse(node.InnerText);
                        if (!string.IsNullOrWhiteSpace(text) && !string.IsNullOrEmpty(href))
                            ctx.Mx.AddLink(ctx.CurrentPage!, text, href);
                        else if (!string.IsNullOrWhiteSpace(text))
                            ctx.Mx.AddParagraph(ctx.CurrentPage!, text);
                    }
                    return;
                case "div":
                case "section":
                case "article":
                case "header":
                case "main":
                    if (HasClass(cls, "callout"))
                    {
                        AddCallout(ctx, node);
                        return;
                    }
                    if (HasClass(cls, "card-grid"))
                    {
                        foreach (var card in node.SelectNodes("./a[contains(@class,'card')]") ?? Enumerable.Empty<HtmlNode>())
                            AddCard(ctx, card);
                        return;
                    }
                    if (HasClass(cls, "toc-api"))
                    {
                        AddLinkList(ctx, node);
                        return;
                    }
                    if (HasClass(cls, "member"))
                    {
                        AddMember(ctx, node);
                        return;
                    }
                    ConvertChildren(ctx, node);
                    return;
                case "code":
                    if (HasClass(cls, "member-sig"))
                    {
                        ctx.Mx.AddCode(ctx.CurrentPage!, CollapsePre(node.InnerText), "csharp");
                        return;
                    }
                    AddParagraph(ctx, node);
                    return;
                default:
                    ConvertChildren(ctx, node);
                    return;
            }
        }

        private static void AddHeading(ConvertContext ctx, HtmlNode node, int level)
        {
            string id = node.GetAttributeValue("id", "")?.Trim() ?? "";
            if (string.IsNullOrEmpty(id) && node.ParentNode != null
                && string.Equals(node.ParentNode.Name, "div", StringComparison.OrdinalIgnoreCase)
                && HasClass(node.ParentNode.GetAttributeValue("class", ""), "member"))
            {
                id = node.ParentNode.GetAttributeValue("id", "") ?? "";
            }

            string text = VisibleHeadingText(node);
            if (string.IsNullOrWhiteSpace(text))
                return;
            if (level >= 3 && IsUpdatesPage(ctx) && LooksLikeSlug(text))
                text = TitleFromSlug(text);
            ctx.Mx.AddHeading(ctx.CurrentPage!, level, text, string.IsNullOrEmpty(id) ? null : id);

            var extras = new List<MxInline>();
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeType != HtmlNodeType.Element)
                    continue;
                string childCls = child.GetAttributeValue("class", "");
                if (!HasClass(childCls, "meta") && !HasClass(childCls, "badge"))
                    continue;
                string extra = Collapse(child.InnerText);
                if (string.IsNullOrWhiteSpace(extra))
                    continue;
                if (extras.Count > 0)
                    extras.Add(new MxInline { Text = " · ", Italic = true });
                extras.Add(new MxInline { Text = extra, Italic = true });
            }
            if (extras.Count > 0)
                ctx.Mx.AddRichParagraph(ctx.CurrentPage!, extras.ToArray());
        }

        private static string VisibleHeadingText(HtmlNode node)
        {
            var sb = new StringBuilder();
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeType == HtmlNodeType.Text)
                {
                    sb.Append(child.InnerText);
                    continue;
                }
                if (child.NodeType != HtmlNodeType.Element)
                    continue;
                string cls = child.GetAttributeValue("class", "");
                if (HasClass(cls, "meta") || HasClass(cls, "badge"))
                    continue;
                sb.Append(child.InnerText);
            }
            string text = Collapse(sb.ToString());
            return string.IsNullOrWhiteSpace(text) ? Collapse(node.InnerText) : text;
        }

        private static void AddParagraph(ConvertContext ctx, HtmlNode node)
        {
            var inlines = ParseInlines(ctx, node);
            if (inlines.Count == 0)
                return;
            if (inlines.Count == 1 && string.IsNullOrEmpty(inlines[0].Link) && !inlines[0].Code && !inlines[0].Italic)
            {
                ctx.Mx.AddParagraph(ctx.CurrentPage!, inlines[0].Text, inlines[0].Bold);
                return;
            }
            ctx.Mx.AddRichParagraph(ctx.CurrentPage!, inlines.ToArray());
        }

        private static void AddCallout(ConvertContext ctx, HtmlNode node)
        {
            string text = Collapse(node.InnerText);
            if (string.IsNullOrWhiteSpace(text))
                return;
            string kind = "info";
            if (text.StartsWith("Pitfall", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Warning", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Error", StringComparison.OrdinalIgnoreCase))
                kind = "warning";
            else if (text.StartsWith("Success", StringComparison.OrdinalIgnoreCase))
                kind = "success";
            ctx.Mx.AddCallout(ctx.CurrentPage!, kind, text);
        }

        private static void AddCode(ConvertContext ctx, HtmlNode node)
        {
            var code = node.SelectSingleNode(".//code") ?? node;
            string text = CollapsePre(code.InnerText);
            if (string.IsNullOrWhiteSpace(text))
                return;
            ctx.Mx.AddCode(ctx.CurrentPage!, text, "csharp");
        }

        private static void AddTable(ConvertContext ctx, HtmlNode node)
        {
            var rows = new List<List<string>>();
            foreach (var tr in node.SelectNodes(".//tr") ?? Enumerable.Empty<HtmlNode>())
            {
                var cells = tr.SelectNodes("./th|./td");
                if (cells == null || cells.Count == 0)
                    continue;
                rows.Add(cells.Select(c => Collapse(c.InnerText)).ToList());
            }
            if (rows.Count == 0)
                return;

            bool hasHeader = node.SelectSingleNode(".//th") != null;
            if (hasHeader)
                ctx.Mx.AddTable(ctx.CurrentPage!, rows[0], rows.Skip(1));
            else
                ctx.Mx.AddTable(ctx.CurrentPage!, Array.Empty<string>(), rows);
        }

        private static void AddList(ConvertContext ctx, HtmlNode node, bool ordered)
        {
            if (IsFeatureList(node))
            {
                AddFeatureList(ctx, node);
                return;
            }

            var items = new List<(string Text, string? Link)>();
            CollectListItems(ctx, node, items);
            if (items.Count == 0)
                return;
            ctx.Mx.AddList(ctx.CurrentPage!, items, ordered);
        }

        private static bool IsFeatureList(HtmlNode node)
        {
            if (HasClass(node.GetAttributeValue("class", ""), "feature-list"))
                return true;

            var items = node.ChildNodes
                .Where(n => n.NodeType == HtmlNodeType.Element && n.Name.Equals("li", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (items.Count < 2)
                return false;

            int structured = 0;
            foreach (var li in items)
            {
                if (li.SelectSingleNode(".//strong") != null && li.SelectSingleNode(".//span") != null)
                    structured++;
            }
            return structured >= 2 && structured * 2 >= items.Count;
        }

        private static void AddFeatureList(ConvertContext ctx, HtmlNode list)
        {
            foreach (var li in list.ChildNodes.Where(n => n.NodeType == HtmlNodeType.Element && n.Name.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                var strong = li.SelectSingleNode(".//strong");
                string title = strong != null ? Collapse(strong.InnerText) : "";

                var descParts = new List<string>();
                foreach (var span in li.SelectNodes(".//span") ?? Enumerable.Empty<HtmlNode>())
                {
                    string spanCls = span.GetAttributeValue("class", "");
                    if (HasClass(spanCls, "meta") || HasClass(spanCls, "product-badge") || HasClass(spanCls, "badge"))
                        continue;
                    string part = Collapse(span.InnerText);
                    if (!string.IsNullOrWhiteSpace(part))
                        descParts.Add(part);
                }

                string desc = string.Join(" ", descParts);
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(desc))
                    desc = Collapse(li.InnerText);

                var links = new List<(string Text, string? Link)>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in li.SelectNodes(".//a[@href]") ?? Enumerable.Empty<HtmlNode>())
                {
                    string? href = ResolveHref(ctx, a.GetAttributeValue("href", ""));
                    if (string.IsNullOrEmpty(href))
                        continue;
                    string text = PrettyLinkText(ctx, Collapse(a.InnerText), href);
                    if (string.IsNullOrWhiteSpace(text))
                        continue;
                    string key = href + "\0" + text;
                    if (!seen.Add(key))
                        continue;
                    links.Add((text, href));
                }

                if (!string.IsNullOrWhiteSpace(title))
                    ctx.Mx.AddHeading(ctx.CurrentPage!, 4, title);
                if (!string.IsNullOrWhiteSpace(desc) && !string.Equals(desc, title, StringComparison.Ordinal))
                    ctx.Mx.AddParagraph(ctx.CurrentPage!, desc);
                if (links.Count == 1)
                    ctx.Mx.AddLink(ctx.CurrentPage!, links[0].Text, links[0].Link!);
                else if (links.Count > 1)
                    ctx.Mx.AddList(ctx.CurrentPage!, links);
            }
        }

        private static void CollectListItems(ConvertContext ctx, HtmlNode list, List<(string Text, string? Link)> items)
        {
            foreach (var li in list.ChildNodes.Where(n => n.NodeType == HtmlNodeType.Element && n.Name.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                string text = Collapse(li.InnerText);
                if (string.IsNullOrWhiteSpace(text))
                    continue;
                var a = li.SelectSingleNode(".//a[@href]");
                string? href = a != null ? ResolveHref(ctx, a.GetAttributeValue("href", "")) : null;
                items.Add((text, href));
            }
        }

        private static void AddFigure(ConvertContext ctx, HtmlNode node)
        {
            var img = node.SelectSingleNode(".//img");
            var cap = node.SelectSingleNode(".//figcaption");
            if (img != null)
                AddImage(ctx, img, cap != null ? Collapse(cap.InnerText) : img.GetAttributeValue("alt", null));
            else
                ConvertChildren(ctx, node);
        }

        private static void AddImage(ConvertContext ctx, HtmlNode img, string? caption)
        {
            string src = img.GetAttributeValue("src", "");
            if (string.IsNullOrWhiteSpace(src))
                return;
            string? path = ResolveFile(ctx, src);
            if (path == null || !File.Exists(path))
            {
                ctx.Mx.AddParagraph(ctx.CurrentPage!, caption ?? Path.GetFileName(src));
                return;
            }

            if (!ctx.MediaByPath.TryGetValue(path, out string? mediaId))
            {
                var block = ctx.Mx.AddImageFromFile(ctx.CurrentPage!, path, caption, img.GetAttributeValue("alt", null), 16L * 1024 * 1024);
                if (block != null)
                {
                    ctx.MediaByPath[path] = block.Media;
                    return;
                }
                return;
            }

            ctx.CurrentPage!.Blocks.Add(new MxImageBlock
            {
                Media = mediaId,
                Alt = img.GetAttributeValue("alt", null),
                Caption = caption,
                MaxWidth = 520
            });
        }

        private static void AddCard(ConvertContext ctx, HtmlNode card)
        {
            string href = ResolveHref(ctx, card.GetAttributeValue("href", "")) ?? "";
            var h = card.SelectSingleNode(".//h3|.//h2|.//h1");
            string title = h != null ? Collapse(h.InnerText) : Collapse(card.InnerText);
            var p = card.SelectSingleNode(".//p");
            if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrEmpty(href))
                ctx.Mx.AddLink(ctx.CurrentPage!, title, href);
            if (p != null)
            {
                string body = Collapse(p.InnerText);
                if (!string.IsNullOrWhiteSpace(body))
                    ctx.Mx.AddParagraph(ctx.CurrentPage!, body);
            }
        }

        private static void AddLinkList(ConvertContext ctx, HtmlNode node)
        {
            var items = new List<(string Text, string? Link)>();
            foreach (var a in node.SelectNodes(".//a[@href]") ?? Enumerable.Empty<HtmlNode>())
            {
                string text = Collapse(a.InnerText);
                if (string.IsNullOrWhiteSpace(text))
                    continue;
                items.Add((text, ResolveHref(ctx, a.GetAttributeValue("href", ""))));
            }
            if (items.Count > 0)
                ctx.Mx.AddList(ctx.CurrentPage!, items);
        }

        private static void AddMember(ConvertContext ctx, HtmlNode node)
        {
            string id = node.GetAttributeValue("id", "") ?? "";
            var h = node.SelectSingleNode(".//h3|.//h2");
            if (h != null)
            {
                string text = Collapse(h.InnerText);
                if (!string.IsNullOrWhiteSpace(text))
                    ctx.Mx.AddHeading(ctx.CurrentPage!, 3, text, string.IsNullOrEmpty(id) ? null : id);
            }

            var inherited = node.SelectSingleNode(".//*[contains(@class,'member-inherited')]");
            if (inherited != null)
                AddParagraph(ctx, inherited);

            var sig = node.SelectSingleNode(".//code[contains(@class,'member-sig')]");
            if (sig != null)
                ctx.Mx.AddCode(ctx.CurrentPage!, CollapsePre(sig.InnerText), "csharp");

            foreach (var p in node.SelectNodes("./p") ?? Enumerable.Empty<HtmlNode>())
                AddParagraph(ctx, p);
            foreach (var table in node.SelectNodes("./table") ?? Enumerable.Empty<HtmlNode>())
                AddTable(ctx, table);
        }

        private static List<MxInline> ParseInlines(ConvertContext ctx, HtmlNode node)
        {
            var list = new List<MxInline>();
            CollectInlines(ctx, node, list, bold: false, italic: false, code: false, link: null);
            return MergeInlines(list);
        }

        private static void CollectInlines(ConvertContext ctx, HtmlNode node, List<MxInline> into, bool bold, bool italic, bool code, string? link)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeType == HtmlNodeType.Text)
                {
                    string text = WebUtility.HtmlDecode(child.InnerText);
                    text = Regex.Replace(text, "[ \t\r\n\u00a0]+", " ");
                    if (string.IsNullOrEmpty(text))
                        continue;
                    if (into.Count == 0)
                        text = text.TrimStart();
                    if (text.Length == 0)
                        continue;
                    into.Add(new MxInline { Text = text, Bold = bold, Italic = italic, Code = code, Link = link });
                    continue;
                }

                if (child.NodeType != HtmlNodeType.Element)
                    continue;

                string n = child.Name.ToLowerInvariant();
                switch (n)
                {
                    case "br":
                        into.Add(new MxInline { Text = " ", Bold = bold, Italic = italic, Code = code, Link = link });
                        break;
                    case "strong":
                    case "b":
                        CollectInlines(ctx, child, into, true, italic, code, link);
                        break;
                    case "em":
                    case "i":
                        CollectInlines(ctx, child, into, bold, true, code, link);
                        break;
                    case "code":
                    case "kbd":
                        CollectInlines(ctx, child, into, bold, italic, true, link);
                        break;
                    case "a":
                        string? href = ResolveHref(ctx, child.GetAttributeValue("href", ""));
                        CollectInlines(ctx, child, into, bold, italic, code, href ?? link);
                        break;
                    case "span":
                    default:
                        CollectInlines(ctx, child, into, bold, italic, code, link);
                        break;
                }
            }
        }

        private static List<MxInline> MergeInlines(List<MxInline> src)
        {
            var dst = new List<MxInline>();
            foreach (var span in src)
            {
                if (dst.Count > 0)
                {
                    var last = dst[^1];
                    if (last.Bold == span.Bold && last.Italic == span.Italic && last.Code == span.Code
                        && last.Link == span.Link && last.Color == span.Color)
                    {
                        last.Text += span.Text;
                        continue;
                    }
                }
                dst.Add(span);
            }
            if (dst.Count > 0)
                dst[^1].Text = dst[^1].Text.TrimEnd();
            dst.RemoveAll(s => string.IsNullOrWhiteSpace(s.Text));
            return dst;
        }

        private static string? ResolveHref(ConvertContext ctx, string? href)
        {
            if (string.IsNullOrWhiteSpace(href))
                return null;
            href = href.Trim();
            if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                return null;
            if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return href;

            string? fragment = null;
            int hash = href.IndexOf('#');
            string pathPart = href;
            if (hash >= 0)
            {
                fragment = href[(hash + 1)..];
                pathPart = href[..hash];
            }

            string pageId;
            if (string.IsNullOrWhiteSpace(pathPart))
            {
                pageId = ctx.CurrentPage!.Id;
            }
            else
            {
                string? file = ResolveFile(ctx, pathPart);
                if (file == null || !file.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    return fragment != null ? MX.PageHref(ctx.CurrentPage!.Id, fragment) : null;
                string rel = Rel(ctx.Root, file);
                if (!ctx.IdByRel.TryGetValue(rel, out pageId!))
                    pageId = PageIdFromRel(rel);
            }

            return MX.PageHref(pageId, string.IsNullOrWhiteSpace(fragment) ? null : fragment);
        }

        private static string? ResolveFile(ConvertContext ctx, string src)
        {
            src = src.Replace('\\', '/');
            if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return null;
            string fromDir = Path.GetDirectoryName(Path.Combine(ctx.Root, ctx.CurrentRel.Replace('/', Path.DirectorySeparatorChar))) ?? ctx.Root;
            try
            {
                string full = Path.GetFullPath(Path.Combine(fromDir, src));
                return full;
            }
            catch
            {
                return null;
            }
        }

        private static void BuildIndex(ConvertContext ctx)
        {
            var groups = new (string Folder, string Title)[]
            {
                ("", "Home"),
                ("updates", "Updates Info"),
                ("tutorials", "Tutorials"),
                ("gems", "Gems"),
                ("guide", "General Guide"),
                ("api", "C# API"),
                ("api/gui", "GUI"),
                ("api/ref", "Member reference"),
                ("editor", "Editor tools"),
                ("editor/s3d-editor", "3D Scene Editor"),
                ("editor/material-editor", "Material Editor")
            };

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folderNodes = new Dictionary<string, MxIndexNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var (folder, title) in groups)
            {
                var pages = ctx.PageByRel
                    .Where(kv => FolderOf(kv.Key) == folder)
                    .OrderBy(kv => IndexSortKey(kv.Key), StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (pages.Count == 0)
                    continue;

                MxIndexNode? parent = null;
                int slash = folder.LastIndexOf('/');
                if (slash >= 0)
                {
                    string parentFolder = folder[..slash];
                    folderNodes.TryGetValue(parentFolder, out parent);
                }

                if (string.IsNullOrEmpty(folder))
                {
                    foreach (var kv in pages)
                    {
                        ctx.Mx.AddIndex("idx-" + kv.Value.Id, kv.Value.Title, kv.Value.Id);
                        used.Add(kv.Key);
                    }
                    continue;
                }

                var indexKv = pages.FirstOrDefault(p => RelFileName(p.Key).Equals("index.html", StringComparison.OrdinalIgnoreCase));
                MxPage? indexPage = indexKv.Value;
                var section = ctx.Mx.AddIndex("idx-" + MX.SanitizeId(folder), title, indexPage?.Id, parent: parent);
                folderNodes[folder] = section;
                foreach (var kv in pages)
                {
                    used.Add(kv.Key);
                    if (indexPage != null && kv.Value == indexPage)
                        continue;
                    ctx.Mx.AddIndex("idx-" + kv.Value.Id, kv.Value.Title, kv.Value.Id, parent: section);
                }
            }

            foreach (var kv in ctx.PageByRel.Where(p => !used.Contains(p.Key)))
                ctx.Mx.AddIndex("idx-" + kv.Value.Id, kv.Value.Title, kv.Value.Id);
        }

        private static string FolderOf(string rel)
        {
            int slash = rel.LastIndexOf('/');
            return slash < 0 ? "" : rel[..slash];
        }

        private static string RelFileName(string rel)
        {
            int slash = rel.LastIndexOf('/');
            return slash < 0 ? rel : rel[(slash + 1)..];
        }

        private static string IndexSortKey(string rel)
        {
            string name = RelFileName(rel);
            if (name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                return "0-" + rel;
            return "1-" + rel;
        }

        private static string PrettyLinkText(ConvertContext ctx, string text, string href)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;
            bool looksLikeFile = text.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains('/') || text.Contains('\\');
            if (!looksLikeFile)
                return text;
            if (ctx.Mx.TryResolve(href, out var page, out _) && page != null && !string.IsNullOrWhiteSpace(page.Title))
                return page.Title;
            return text;
        }

        private static bool IsUpdatesPage(ConvertContext ctx)
            => ctx.CurrentRel.StartsWith("updates/", StringComparison.OrdinalIgnoreCase)
               || ctx.CurrentRel.Equals("updates/index.html", StringComparison.OrdinalIgnoreCase);

        private static bool LooksLikeSlug(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Contains(' '))
                return false;
            return text.Contains('-') && text.Equals(text.ToLowerInvariant(), StringComparison.Ordinal);
        }

        private static string TitleFromSlug(string slug)
        {
            var parts = slug.Split('-', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0)
                    continue;
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
            }
            return string.Join(" ", parts);
        }

        private static bool HasClass(string cls, string name)
            => cls.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));

        private static string Collapse(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            string decoded = WebUtility.HtmlDecode(text);
            return Regex.Replace(decoded, @"\s+", " ").Trim();
        }

        private static string CollapsePre(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            string decoded = WebUtility.HtmlDecode(text).Replace("\r\n", "\n").Replace('\r', '\n');
            return decoded.Trim('\n');
        }

        private sealed class ConvertContext
        {
            public ConvertContext(string root, MX mx, Dictionary<string, string> idByRel)
            {
                Root = root;
                Mx = mx;
                IdByRel = idByRel;
            }

            public string Root { get; }
            public MX Mx { get; }
            public Dictionary<string, string> IdByRel { get; }
            public Dictionary<string, MxPage> PageByRel { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> TitleByRel { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> MediaByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
            public MxPage? CurrentPage { get; set; }
            public string CurrentRel { get; set; } = "";
        }
    }
}
