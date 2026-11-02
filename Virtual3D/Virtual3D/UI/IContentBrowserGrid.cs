using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Audio;
using Virtual3D.World;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class ContentItem
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsFolder { get; set; }
        public Tex2D? Thumbnail { get; set; }
        public Vector4 IconColor { get; set; } = Vector4.One;
        /// <summary>Up to 3 type icons for folder preview (most common file types first).</summary>
        public List<Tex2D?> FolderTypeIcons { get; set; } = new List<Tex2D?>();
        /// <summary>Human-readable breakdown for folder hover tooltip, e.g. "12 images".</summary>
        public List<string> FolderTypeSummary { get; set; } = new List<string>();
    }

    /// <summary>Maps file extensions to content-browser icon categories.</summary>
    internal static class ContentBrowserIcons
    {
        public static string? CategoryForExtension(string ext)
        {
            var project = ContentBrowserFileTypes.MatchExtension(ext);
            if (project != null)
                return project.Category;

            return ext switch
            {
                ".cs" => "script",
                ".rl" => "rlscript",
                ".mod" => "rlmod",
                ".png" or ".jpg" or ".jpeg" or ".tga" => "image",
                ".fbx" or ".obj" or ".v3d" => "model",
                ".mp3" or ".wav" => "audio",
                ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".m4v" or ".wmv" => "video",
                ".pfx" or ".particlefx.json" => "pfx",
                ".event" => "event",
                ".conv" => "conversation",
                ".ui" => "ui",
                ".cine" => "cinematic",
                ".lgraph" => "logicgraph",
                ".stm" => "statemachine",
                ".scene" => "scene",
                ".node" => "node",
                ".hdr" => "hdr",
                ".pk3" => "map",
                ".ttf" or ".otf" => "font",
                _ => null
            };
        }

        public static string? CategoryForPath(string path)
        {
            var project = ContentBrowserFileTypes.MatchPath(path);
            if (project != null)
                return project.Category;

            if (ParticleFXNode.IsParticleFxPath(path))
                return "pfx";
            return CategoryForExtension(Path.GetExtension(path).ToLowerInvariant());
        }

        public static Tex2D? GetIconForCategory(string category)
        {
            var project = ContentBrowserFileTypes.FindByCategory(category);
            if (project?.IconFactory != null)
            {
                try
                {
                    Tex2D? icon = project.IconFactory();
                    if (icon != null)
                        return icon;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ContentBrowserIcons] Project icon for '{category}' failed: {ex.Message}");
                }
            }

            return category switch
            {
                "script" => ProceduralIcons.Script32,
                "rlscript" => ProceduralIcons.ResonanceScript32,
                "rlmod" => ProceduralIcons.ResonanceScript32,
                "image" => ProceduralIcons.Image32,
                "model" => ProceduralIcons.Model32,
                "audio" => ProceduralIcons.Audio32,
                "video" => ProceduralIcons.Cinematic32,
                "pfx" => ProceduralIcons.PFX32,
                "event" => ProceduralIcons.Event32,
                "conversation" => ProceduralIcons.Conversation32,
                "ui" => ProceduralIcons.Window32,
                "cinematic" => ProceduralIcons.Cinematic32,
                "logicgraph" => ProceduralIcons.LogicGraph32,
                "scene" => ProceduralIcons.Scene128,
                "node" => ProceduralIcons.Node32,
                "hdr" => ProceduralIcons.Hdr32,
                "map" => ProceduralIcons.File32,
                "font" => ProceduralIcons.File32,
                "quest" => ProceduralIcons.Event32, // fallback if project icon missing
                _ => ProceduralIcons.File32
            };
        }

        public static Tex2D? GetIconForExtension(string ext) =>
            GetIconForCategory(CategoryForExtension(ext) ?? "");

        public static Tex2D? GetIconForPath(string path) =>
            GetIconForCategory(CategoryForPath(path) ?? "");

        public static string LabelForCategory(string category)
        {
            var project = ContentBrowserFileTypes.FindByCategory(category);
            if (project != null)
                return project.LabelPlural;

            return category switch
            {
                "script" => "scripts",
                "rlscript" => "Resonance scripts",
                "rlmod" => "Resonance mods",
                "image" => "images",
                "model" => "models",
                "audio" => "audio",
                "video" => "videos",
                "pfx" => "effects",
                "event" => "events",
                "conversation" => "conversations",
                "ui" => "ui",
                "cinematic" => "cinematics",
                "logicgraph" => "logic graphs",
                "scene" => "scenes",
                "node" => "nodes",
                "hdr" => "HDR skyboxes",
                "map" => "maps",
                "font" => "fonts",
                "quest" => "quests",
                _ => "files"
            };
        }
    }

    public class IContentBrowserGrid : UIControl
    {
        public List<ContentItem> Items { get; } = new List<ContentItem>();
        public Action<ContentItem>? OnItemSelected { get; set; }
        public Action<ContentItem>? OnItemDoubleClicked { get; set; }
        /// <summary>Right-click on a file/folder tile (item, screen mouse position).</summary>
        public Action<ContentItem, Vector2>? OnItemRightClicked { get; set; }
        public Action? OnFolderModified { get; set; }
        public string CurrentPath { get; set; } = "";

        public Vector2 ItemSize { get; set; } = new Vector2(140, 100);
        public float Padding { get; set; } = 5f;
        public float Spacing { get; set; } = 10f;

        private readonly List<(ContentItem item, Vector2 pos, int index)> _visibleItems = new();
        private readonly List<IconBlit> _iconBlits = new();
        private int _hoveredIndex = -1;
        private int _selectedIndex = -1;
        private int _quickLookIndex = -1;
        private int _dwellIndex = -1;
        private float _hoverDwell;
        private const float AudioPreviewDelay = 1.5f;
        private const float AudioPreviewButtonSize = 28f;
        private Channel? _previewChannel;
        private int _previewItem = -1;
        private bool _isDragging = false;
        private Vector2 _dragStart;
        private Vector2 _dragStartGlobal;



        public IContentBrowserGrid()
        {
            // Parent scroll container handles clipping
        }

        public override float GetContentHeight()
        {
            if (Items.Count == 0) return 0;
            
            float availableWidth = Size.X - (Padding * 2);
            int columns = Math.Max(1, (int)(availableWidth / (ItemSize.X + Spacing)));
            int rows = (int)Math.Ceiling((double)Items.Count / columns);
            
            return Padding * 2 + (rows * ItemSize.Y) + ((rows - 1) * Spacing);
        }

        private void GetVisibleYRange(out float visTop, out float visBottom)
        {
            visTop = 0f;
            visBottom = Size.Y;
            UIControl? p = Parent as UIControl;
            while (p != null)
            {
                if (p is IScrollContainer sc && sc.Content != null)
                {
                    float scrolled = -sc.Content.Position.Y;
                    visTop = scrolled;
                    visBottom = scrolled + sc.Size.Y;
                    return;
                }
                p = p.Parent as UIControl;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
            
            float availableWidth = Size.X - (Padding * 2);
            int columns = Math.Max(1, (int)(availableWidth / (ItemSize.X + Spacing)));
            GetVisibleYRange(out float visTop, out float visBottom);

            // Draw in texture-coherent passes so Draw2D does not flush on every tile
            // (each texture switch is a separate GPU batch on the swapchain).
            _visibleItems.Clear();
            for (int i = 0; i < Items.Count; i++)
            {
                int row = i / columns;
                int col = i % columns;
                Vector2 itemPos = new Vector2(
                    Padding + col * (ItemSize.X + Spacing),
                    Padding + row * (ItemSize.Y + Spacing)
                );
                if (itemPos.Y + ItemSize.Y < visTop || itemPos.Y > visBottom)
                    continue;
                _visibleItems.Add((Items[i], itemPos, i));
            }

            for (int v = 0; v < _visibleItems.Count; v++)
            {
                var (item, pos, index) = _visibleItems[v];
                bool isSelected = index == _selectedIndex;
                bool isHovered = index == _hoveredIndex;
                if (!isSelected && !isHovered)
                    continue;
                Vector4 topColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedBgTop : GameUI.CurrentTheme.ContentItemHoverBgTop;
                Vector4 bottomColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedBgBottom : GameUI.CurrentTheme.ContentItemHoverBgBottom;
                Vector4 outlineColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedOutline : GameUI.CurrentTheme.ContentItemHoverOutline;
                renderer.DrawRoundedRectGradientVertical(pos, ItemSize, topColor, bottomColor, 5.0f, BlendMode.Alpha);
                renderer.DrawRoundedRectOutline(pos, ItemSize, outlineColor, 5.0f, 1.0f, BlendMode.Alpha);
            }

            for (int v = 0; v < _visibleItems.Count; v++)
            {
                var (item, pos, _) = _visibleItems[v];
                if (!item.IsFolder || item.Thumbnail != null)
                    continue;
                MeasureTileIcon(ItemSize, font, out Vector2 iconSize, out Vector2 iconOffset);
                Vector2 iconPos = pos + iconOffset;
                renderer.DrawRect(iconPos, iconSize, Vector4.One, ProceduralIcons.FolderContentBack32);
            }

            _iconBlits.Clear();
            for (int v = 0; v < _visibleItems.Count; v++)
            {
                var (item, pos, _) = _visibleItems[v];
                MeasureTileIcon(ItemSize, font, out Vector2 iconSize, out Vector2 iconOffset);
                Vector2 iconPos = pos + iconOffset;
                if (item.Thumbnail != null)
                {
                    QueueIcon(item.Thumbnail, iconPos, iconSize, atlasThumbnails: true);
                    continue;
                }
                if (item.IsFolder)
                {
                    QueueFolderPeekIcons(item, iconPos, iconSize);
                    continue;
                }
                var tex = ContentBrowserIcons.GetIconForPath(item.Path);
                if (tex != null)
                    QueueIcon(tex, iconPos, iconSize, atlasThumbnails: false);
            }

            FlushIconBlits(renderer);

            for (int v = 0; v < _visibleItems.Count; v++)
            {
                var (item, pos, _) = _visibleItems[v];
                MeasureTileIcon(ItemSize, font, out Vector2 iconSize, out Vector2 iconOffset);
                Vector2 iconPos = pos + iconOffset;
                if (item.Thumbnail != null)
                {
                    Vector2 overlaySize = iconSize * 0.5f;
                    Vector2 overlayPos = iconPos + iconSize - overlaySize;
                    renderer.DrawRect(overlayPos, overlaySize, Vector4.One, ProceduralIcons.ImageIconOverlay32);
                }
                else if (item.IsFolder)
                {
                    renderer.DrawRect(iconPos, iconSize, Vector4.One, ProceduralIcons.FolderContentFront32);
                }
            }

            for (int v = 0; v < _visibleItems.Count; v++)
                RenderItemLabel(renderer, font, _visibleItems[v].item, _visibleItems[v].pos);

            DrawAudioPreviewButton(renderer);

            // Hovered item tooltips
            if (_hoveredIndex >= 0 && _hoveredIndex < Items.Count && font != null)
            {
                int row = _hoveredIndex / columns;
                int col = _hoveredIndex % columns;
                
                Vector2 itemPos = new Vector2(
                    Padding + col * (ItemSize.X + Spacing),
                    Padding + row * (ItemSize.Y + Spacing)
                );

                var hovered = Items[_hoveredIndex];

                // Folder content breakdown (recursive type counts).
                if (hovered.IsFolder && hovered.FolderTypeSummary.Count > 0)
                {
                    string breakdown = string.Join(", ", hovered.FolderTypeSummary);
                    const float bdScale = 0.62f;
                    Vector2 bdSize = font.MeasureString(breakdown, bdScale);
                    Vector2 bdBgSize = bdSize + new Vector2(12, font.Height * bdScale);
                    float bgY = ComputeHoverTooltipY(itemPos.Y, itemPos.Y + ItemSize.Y, bdBgSize.Y, visTop, visBottom, 6f);
                    float bgX = Math.Clamp(
                        itemPos.X + (ItemSize.X - bdBgSize.X) * 0.5f,
                        Padding,
                        Math.Max(Padding, Size.X - Padding - bdBgSize.X));
                    Vector2 bdBg = new Vector2(bgX, bgY);
                    Vector2 bdPos = bdBg + new Vector2(6, font.Ascent * bdScale);
                    renderer.DrawRect(bdBg, bdBgSize, GameUI.CurrentTheme.TooltipBgColor, null);
                    renderer.DrawRectOutline(bdBg, bdBgSize, GameUI.CurrentTheme.TooltipBorderColor, 1f);
                    font.DrawString(renderer, breakdown, bdPos, bdScale, GameUI.CurrentTheme.TooltipTextColor);
                }

                string fullText = hovered.Name;
                Vector2 textSize = font.MeasureString(fullText, 0.7f);

                if (textSize.X > ItemSize.X - 4)
                {
                    // Full name tooltip when truncated — prefer below; flip above if needed.
                    const float nameScale = 0.7f;
                    Vector2 nameBgSize = textSize + new Vector2(8, font.Height * nameScale);
                    float nameBgY = ComputeHoverTooltipY(
                        itemPos.Y,
                        itemPos.Y + ItemSize.Y,
                        nameBgSize.Y,
                        visTop,
                        visBottom,
                        4f,
                        preferBelow: true);
                    float nameBgX = Math.Clamp(
                        itemPos.X + (ItemSize.X - nameBgSize.X) * 0.5f,
                        Padding,
                        Math.Max(Padding, Size.X - Padding - nameBgSize.X));
                    Vector2 bgPos = new Vector2(nameBgX, nameBgY);
                    Vector2 textPos = bgPos + new Vector2(4, font.Ascent * nameScale);

                    renderer.DrawRect(bgPos, nameBgSize, GameUI.CurrentTheme.TooltipNameBgColor, null);
                    renderer.DrawRectOutline(bgPos, nameBgSize, GameUI.CurrentTheme.TooltipNameBorderColor, 1f);

                    font.DrawString(renderer, fullText, textPos, nameScale, GameUI.CurrentTheme.TextColor);
                }
            }

            DrawQuickLook(renderer, font);
        }

        private void DrawQuickLook(Draw2D renderer, Font? font)
        {
            if (_quickLookIndex < 0 || _quickLookIndex >= Items.Count || _isDragging)
                return;
            ContentItem item = Items[_quickLookIndex];
            Vector2 tile = new Vector2(220f, 168f);
            Vector2 itemPos = GetItemPositionAt(_quickLookIndex);
            float x = itemPos.X + ItemSize.X + 12f;
            if (x + tile.X > Size.X - 4f)
                x = itemPos.X - tile.X - 12f;
            float y = Math.Clamp(itemPos.Y, 4f, Math.Max(4f, Size.Y - tile.Y - 4f));
            var theme = GameUI.CurrentTheme;
            renderer.DrawRoundedRect(new Vector2(x, y), tile, theme.MenuBgColor, 8f);
            renderer.DrawRoundedRectOutline(new Vector2(x, y), tile, theme.MenuBorderColor, 8f, 1f);
            DrawItemPreview(renderer, font, item, new Vector2(x + 8f, y + 8f), new Vector2(tile.X - 16f, tile.Y - 16f), true, false);
        }

        /// <summary>
        /// Picks Y for a hover tooltip bg rect inside the scroll viewport, above or below the item.
        /// </summary>
        private static float ComputeHoverTooltipY(
            float itemTop,
            float itemBottom,
            float tooltipHeight,
            float visTop,
            float visBottom,
            float gap,
            bool preferBelow = false)
        {
            float spaceAbove = Math.Max(0f, itemTop - visTop);
            float spaceBelow = Math.Max(0f, visBottom - itemBottom);
            float need = tooltipHeight + gap;

            bool fitsAbove = spaceAbove >= need;
            bool fitsBelow = spaceBelow >= need;

            bool placeAbove;
            if (preferBelow)
            {
                if (fitsBelow) placeAbove = false;
                else if (fitsAbove) placeAbove = true;
                else placeAbove = spaceAbove > spaceBelow;
            }
            else
            {
                if (fitsAbove) placeAbove = true;
                else if (fitsBelow) placeAbove = false;
                else placeAbove = spaceAbove >= spaceBelow;
            }

            if (placeAbove)
            {
                float y = itemTop - tooltipHeight - gap;
                return Math.Max(visTop, y);
            }

            float yBelow = itemBottom + gap;
            return Math.Min(yBelow, Math.Max(visTop, visBottom - tooltipHeight));
        }

        private void QueueIcon(Tex2D tex, Vector2 pos, Vector2 size, bool atlasThumbnails, float rotation = 0f, Vector2 origin = default, Vector4? color = null)
        {
            Tex2D drawTex = tex;
            Vector2 uv0 = Vector2.Zero;
            Vector2 uv1 = Vector2.One;
            if (atlasThumbnails && ContentThumbnailAtlas.TryPlace(tex, out Tex2D atlas, out Vector2 a0, out Vector2 a1))
            {
                drawTex = atlas;
                uv0 = a0;
                uv1 = a1;
            }

            _iconBlits.Add(new IconBlit
            {
                Tex = drawTex,
                Pos = pos,
                Size = size,
                Uv0 = uv0,
                Uv1 = uv1,
                Color = color ?? Vector4.One,
                Rotation = rotation,
                Origin = origin,
                Rotated = MathF.Abs(rotation) > 0.001f
            });
        }

        private void QueueFolderPeekIcons(ContentItem item, Vector2 iconPos, Vector2 iconSize)
        {
            var peekIcons = item.FolderTypeIcons;
            if (peekIcons == null || peekIcons.Count == 0)
                return;

            float iconScale = iconSize.X / 58f;
            float peekSize = 30f * iconScale;
            Vector2 origin = new Vector2(0.5f, 0.5f);
            Vector2 peekSizeVec = new Vector2(peekSize, peekSize);
            float s = iconSize.X / 128f;
            float frontFlapY = iconPos.Y + 54f * s;
            float clusterCenterX = iconPos.X + 82f * s;
            float clusterCenterY = frontFlapY - peekSize * 0.46f;
            ReadOnlySpan<Vector2> fanOffsets = stackalloc Vector2[]
            {
                new Vector2(10f, 3f) * iconScale,
                new Vector2(-14f, -2f) * iconScale,
                new Vector2(0f, 11f) * iconScale,
            };
            ReadOnlySpan<float> fanRotations = stackalloc float[] { 0.30f, 0.18f, 0.24f };

            for (int i = peekIcons.Count - 1; i >= 0; i--)
            {
                var tex = peekIcons[i];
                if (tex == null) continue;
                int rank = peekIcons.Count - 1 - i;
                int slot = Math.Min(rank, fanOffsets.Length - 1);
                Vector2 center = new Vector2(clusterCenterX + fanOffsets[slot].X, clusterCenterY + fanOffsets[slot].Y);
                float rot = fanRotations[slot];
                bool isTop = rank == 0;
                Vector4 tint = isTop ? Vector4.One : new Vector4(0.92f, 0.94f, 0.98f, 0.92f);
                QueueIcon(tex, center + new Vector2(1.5f, 2f), peekSizeVec, false, rot, origin, new Vector4(0f, 0f, 0f, 0.38f));
                QueueIcon(tex, center, peekSizeVec, false, rot, origin, tint);
            }
        }

        private void FlushIconBlits(Draw2D renderer)
        {
            _iconBlits.Sort(static (a, b) =>
            {
                int ha = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a.Tex);
                int hb = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b.Tex);
                int cmp = ha.CompareTo(hb);
                if (cmp != 0) return cmp;
                return a.Rotated.CompareTo(b.Rotated);
            });

            for (int i = 0; i < _iconBlits.Count; i++)
            {
                IconBlit blit = _iconBlits[i];
                if (blit.Rotated)
                    renderer.DrawRectRotated(blit.Pos, blit.Size, blit.Color, blit.Rotation, blit.Origin, blit.Tex);
                else
                    renderer.DrawRect(blit.Pos, blit.Size, blit.Color, blit.Tex, blit.Uv0, blit.Uv1);
            }
        }

        private struct IconBlit
        {
            public Tex2D Tex;
            public Vector2 Pos, Size, Uv0, Uv1, Origin;
            public Vector4 Color;
            public float Rotation;
            public bool Rotated;
        }

        private void RenderItemLabel(Draw2D renderer, Font? font, ContentItem item, Vector2 pos)
        {
            if (font == null)
                return;
            MeasureTileIcon(ItemSize, font, out Vector2 iconSize, out Vector2 iconOffset);
            DrawTileLabel(renderer, font, item.Name, pos, ItemSize, iconSize, iconOffset, GameUI.CurrentTheme.TextColor);
        }

        private void RenderItem(Draw2D renderer, Font? font, ContentItem item, Vector2 pos, int index)
        {
            bool isSelected = (index == _selectedIndex);
            bool isHovered = (index == _hoveredIndex);
            DrawItemPreview(renderer, font, item, pos, ItemSize, isSelected, isHovered);
        }

        /// <summary>Draws a content tile for drag-preview OS windows and in-grid rendering.</summary>
        public static void DrawItemPreview(
            Draw2D renderer,
            Font? font,
            ContentItem item,
            Vector2 pos,
            Vector2 itemSize,
            bool isSelected = true,
            bool isHovered = false,
            Vector4? textColorOverride = null,
            Vector4? iconPlateColor = null)
        {
            if (isSelected || isHovered)
            {
                Vector4 topColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedBgTop : GameUI.CurrentTheme.ContentItemHoverBgTop;
                Vector4 bottomColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedBgBottom : GameUI.CurrentTheme.ContentItemHoverBgBottom;
                Vector4 outlineColor = isSelected ? GameUI.CurrentTheme.ContentItemSelectedOutline : GameUI.CurrentTheme.ContentItemHoverOutline;

                renderer.DrawRoundedRectGradientVertical(pos, itemSize, topColor, bottomColor, 5.0f, BlendMode.Alpha);
                renderer.DrawRoundedRectOutline(pos, itemSize, outlineColor, 5.0f, 1.0f, BlendMode.Alpha);
            }

            MeasureTileIcon(itemSize, font, out Vector2 iconSize, out Vector2 iconOffset);
            Vector2 iconPos = pos + iconOffset;

            // Optional contrasting plate behind the icon so it stays distinct from the
            // drag-preview background (icons often share the panel's hue otherwise).
            if (iconPlateColor.HasValue)
            {
                Vector2 platePad = new Vector2(5, 5);
                renderer.DrawRoundedRect(iconPos - platePad, iconSize + platePad * 2, iconPlateColor.Value, 8f, BlendMode.Alpha);
            }

            if (item.Thumbnail != null)
            {
                renderer.DrawRect(iconPos, iconSize, Vector4.One, item.Thumbnail);
                Vector2 overlaySize = iconSize * 0.5f;
                Vector2 overlayPos = iconPos + iconSize - overlaySize;
                renderer.DrawRect(overlayPos, overlaySize, Vector4.One, ProceduralIcons.ImageIconOverlay32);
            }
            else if (item.IsFolder)
            {
                RenderFolderIcon(renderer, iconPos, iconSize, item);
            }
            else
            {
                var tex = ContentBrowserIcons.GetIconForPath(item.Path);
                if (tex != null)
                    renderer.DrawRect(iconPos, iconSize, Vector4.One, tex);
            }

            if (font != null)
            {
                Vector4 textColor = textColorOverride ?? GameUI.CurrentTheme.TextColor;
                DrawTileLabel(renderer, font, item.Name, pos, itemSize, iconSize, iconOffset, textColor);
            }
        }

        private const float TileLabelScale = 0.7f;

        /// <summary>Icon grows with the tile; a label band stays under it.</summary>
        private static void MeasureTileIcon(Vector2 itemSize, Font? font, out Vector2 iconSize, out Vector2 iconOffset)
        {
            float labelH = font != null ? font.Height * TileLabelScale : 16f;
            const float top = 6f;
            const float bottom = 4f;
            const float gap = 4f;
            float side = MathF.Min(itemSize.X - 12f, itemSize.Y - top - gap - labelH - bottom);
            side = Math.Clamp(side, 18f, 128f);
            iconSize = new Vector2(side, side);
            iconOffset = new Vector2((itemSize.X - side) * 0.5f, top);
        }

        private static void DrawTileLabel(Draw2D renderer, Font font, string name, Vector2 pos, Vector2 itemSize, Vector2 iconSize, Vector2 iconOffset, Vector4 color)
        {
            float maxW = Math.Max(8f, itemSize.X - 8f);
            string display = FitTileLabel(font, name, maxW, TileLabelScale);
            Vector2 textSize = font.MeasureString(display, TileLabelScale);
            float bandTop = iconOffset.Y + iconSize.Y + 2f;
            float bandBottom = itemSize.Y - 2f;
            float bandH = Math.Max(font.Height * TileLabelScale, bandBottom - bandTop);
            float baseline = pos.Y + bandTop + (bandH - font.Height * TileLabelScale) * 0.5f + font.Ascent * TileLabelScale;
            float x = pos.X + (itemSize.X - textSize.X) * 0.5f;
            font.DrawString(renderer, display, new Vector2(x, baseline), TileLabelScale, color);
        }

        private static string FitTileLabel(Font font, string name, float maxWidth, float scale)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            if (font.MeasureString(name, scale).X <= maxWidth)
                return name;
            const string ellipsis = "...";
            int lo = 0;
            int hi = name.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                string candidate = name.Substring(0, mid) + ellipsis;
                if (font.MeasureString(candidate, scale).X <= maxWidth)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo == 0 ? ellipsis : name.Substring(0, lo) + ellipsis;
        }

        /// <summary>
        /// Layered folder: back plate, peeking type icons (most common first), then front flap.
        /// </summary>
        private static void RenderFolderIcon(Draw2D renderer, Vector2 iconPos, Vector2 iconSize, ContentItem item)
        {
            renderer.DrawRect(iconPos, iconSize, Vector4.One, ProceduralIcons.FolderContentBack32);
            DrawFolderPeekIcons(renderer, iconPos, iconSize, item);
            renderer.DrawRect(iconPos, iconSize, Vector4.One, ProceduralIcons.FolderContentFront32);
        }

        private static void DrawFolderPeekIcons(Draw2D renderer, Vector2 iconPos, Vector2 iconSize, ContentItem item)
        {
            var peekIcons = item.FolderTypeIcons;
            if (peekIcons != null && peekIcons.Count > 0)
            {
                float iconScale = iconSize.X / 58f;
                float peekSize = 30f * iconScale;
                Vector2 origin = new Vector2(0.5f, 0.5f);
                Vector2 peekSizeVec = new Vector2(peekSize, peekSize);

                // Map 128px icon-space coords to the displayed folder size.
                float s = iconSize.X / 128f;
                // Front flap top in source art is y=54 — tuck icon bottoms just below this line.
                float frontFlapY = iconPos.Y + 54f * s;
                float clusterCenterX = iconPos.X + 82f * s;
                float clusterCenterY = frontFlapY - peekSize * 0.46f;

                // Fan slots: spread icons apart so distinct types never stack on top of each other.
                ReadOnlySpan<Vector2> fanOffsets = stackalloc Vector2[]
                {
                    new Vector2(10f,  3f),   // rank 0 — most common, front-right
                    new Vector2(-14f, -2f),  // rank 1 — back-left
                    new Vector2(0f,   11f),  // rank 2 — lower center
                };
                ReadOnlySpan<float> fanRotations = stackalloc float[] { 0.30f, 0.18f, 0.24f };

                // Draw least-common first so the most common icon sits on top of the peek stack.
                for (int i = peekIcons.Count - 1; i >= 0; i--)
                {
                    var tex = peekIcons[i];
                    if (tex == null) continue;

                    int rank = peekIcons.Count - 1 - i; // 0 = most common
                    int slot = Math.Min(rank, fanOffsets.Length - 1);
                    Vector2 center = new Vector2(clusterCenterX + fanOffsets[slot].X * iconScale,
                                                 clusterCenterY + fanOffsets[slot].Y * iconScale);
                    float rot = fanRotations[slot];
                    bool isTop = rank == 0;
                    Vector4 tint = isTop ? Vector4.One : new Vector4(0.92f, 0.94f, 0.98f, 0.92f);

                    // Soft drop shadow for depth inside the pocket.
                    renderer.DrawRectRotated(
                        center + new Vector2(1.5f, 2f), peekSizeVec,
                        new Vector4(0f, 0f, 0f, 0.38f), rot, origin, tex);
                    renderer.DrawRectRotated(center, peekSizeVec, tint, rot, origin, tex);
                }
            }
        }

        private Vector2 GetItemPositionAt(int index)
        {
            float availableWidth = Size.X - (Padding * 2);
            int columns = Math.Max(1, (int)(availableWidth / (ItemSize.X + Spacing)));
            int row = index / columns;
            int col = index % columns;
            return new Vector2(
                Padding + col * (ItemSize.X + Spacing),
                Padding + row * (ItemSize.Y + Spacing));
        }

        private int GetItemIndexAt(Vector2 localMousePos)
        {
            float availableWidth = Size.X - (Padding * 2);
            int columns = Math.Max(1, (int)(availableWidth / (ItemSize.X + Spacing)));
            
            for (int i = 0; i < Items.Count; i++)
            {
                int row = i / columns;
                int col = i % columns;
                
                // Use local coordinates for hit testing
                Vector2 itemPos = new Vector2(
                    Padding + col * (ItemSize.X + Spacing),
                    Padding + row * (ItemSize.Y + Spacing)
                );

                if (localMousePos.X >= itemPos.X && localMousePos.X <= itemPos.X + ItemSize.X &&
                    localMousePos.Y >= itemPos.Y && localMousePos.Y <= itemPos.Y + ItemSize.Y)
                {
                    return i;
                }
            }
            
            return -1;
        }

        private static bool IsPreviewableSound(ContentItem item)
        {
            return !item.IsFolder && SoundNode.IsAudioPath(item.Path);
        }

        private bool TryGetAudioPreviewButton(out int index, out Vector2 pos, out Vector2 size)
        {
            index = _hoveredIndex;
            size = new Vector2(AudioPreviewButtonSize, AudioPreviewButtonSize);
            pos = Vector2.Zero;
            if (_isDragging || index < 0 || index >= Items.Count || _hoverDwell < AudioPreviewDelay)
                return false;
            if (!IsPreviewableSound(Items[index]))
                return false;
            Vector2 itemPos = GetItemPositionAt(index);
            MeasureTileIcon(ItemSize, GameUI.CurrentFont, out Vector2 iconSize, out Vector2 iconOffset);
            Vector2 iconPos = itemPos + iconOffset;
            pos = iconPos + (iconSize - size) * 0.5f;
            return true;
        }

        private bool TryPreviewButtonHit(Vector2 local, out int index)
        {
            index = -1;
            if (!TryGetAudioPreviewButton(out index, out Vector2 pos, out Vector2 size))
                return false;
            return local.X >= pos.X && local.X <= pos.X + size.X
                && local.Y >= pos.Y && local.Y <= pos.Y + size.Y;
        }

        private void DrawAudioPreviewButton(Draw2D renderer)
        {
            if (!TryGetAudioPreviewButton(out _, out Vector2 pos, out Vector2 size))
                return;
            bool hot = TryPreviewButtonHit(LocalMouseHit, out _);
            var theme = GameUI.CurrentTheme;
            Vector4 fill = hot ? theme.ButtonHoverTopColor : new Vector4(0.10f, 0.12f, 0.16f, 0.94f);
            Vector4 border = hot ? theme.ButtonSelectedBorderColor : new Vector4(1f, 1f, 1f, 0.35f);
            float radius = size.X * 0.5f;
            renderer.DrawRoundedRect(pos, size, fill, radius);
            renderer.DrawRoundedRectOutline(pos, size, border, radius, 1.25f);
            float glyph = 14f;
            Vector2 glyphPos = pos + (size - new Vector2(glyph, glyph)) * 0.5f + new Vector2(1f, 0f);
            renderer.DrawRect(glyphPos, new Vector2(glyph, glyph), theme.TextColor, ProceduralIcons.Play32);
        }

        private void PlayAudioPreview(int index)
        {
            if (index < 0 || index >= Items.Count)
                return;
            ContentItem item = Items[index];
            if (!IsPreviewableSound(item) || !GameAudio.IsInitialized)
                return;
            StopAudioPreview();
            _previewItem = index;
            _previewChannel = CurrentScene.PlaySound(item.Path, 0.9f, affectedByTimeTracks: false);
            if (_previewChannel == null)
                _previewItem = -1;
        }

        private void StopAudioPreview()
        {
            if (_previewChannel == null && _previewItem < 0)
                return;
            try
            {
                _previewChannel?.Stop();
                _previewChannel?.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentBrowser] Audio preview stop: {ex.Message}");
            }
            _previewChannel = null;
            _previewItem = -1;
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            
            // Use projection-aware LocalMouseHit for hovered item detection
            _hoveredIndex = GetItemIndexAt(LocalMouseHit);
            if (_previewChannel != null && _hoveredIndex != _previewItem)
                StopAudioPreview();

            TryBeginItemDrag();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = Math.Clamp((float)args.Time, 0f, 0.1f);
            if (_hoveredIndex != _dwellIndex)
            {
                _dwellIndex = _hoveredIndex;
                _hoverDwell = 0f;
            }
            else
                _hoverDwell += dt;
            if (_previewChannel != null && _hoveredIndex != _previewItem)
                StopAudioPreview();
            bool space = GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space);
            _quickLookIndex = !_isDragging && _hoveredIndex >= 0 && (space || _hoverDwell >= 0.45f)
                ? _hoveredIndex
                : -1;
            // Keep drag-start alive after the cursor leaves this grid (OnMouseMove stops).
            TryBeginItemDrag();
        }

        private void TryBeginItemDrag()
        {
            if (!_isDragging || _selectedIndex < 0 || _selectedIndex >= Items.Count)
                return;
            if (!GameInput.IsButtonDown((int)MouseButton.Left) || GameUI.DragData != null)
            {
                if (!GameInput.IsButtonDown((int)MouseButton.Left))
                    _isDragging = false;
                return;
            }

            // Global mouse distance so leaving the grid still counts toward the threshold.
            if (Vector2.Distance(GameInput.MousePosition, _dragStartGlobal) <= 5.0f)
                return;

            ContentItem selectedItem = Items[_selectedIndex];
            if (selectedItem.IsFolder)
                return;

            string dragExt = ParticleFXNode.IsParticleFxPath(selectedItem.Path)
                ? ".particlefx.json"
                : selectedItem.Path.EndsWith(".quest.json", StringComparison.OrdinalIgnoreCase)
                    ? ".quest.json"
                    : System.IO.Path.GetExtension(selectedItem.Path).ToLower();
            Virtual3D.UI.DragContent dragData = new Virtual3D.UI.DragContent
            {
                FilePath = selectedItem.Path,
                Text = selectedItem.Name,
                Extension = dragExt,
                IsFolder = false
            };

            Vector2 itemPos = GetItemPositionAt(_selectedIndex);
            Vector2 panelPad = new Vector2(4, 4);
            Vector2 previewSize = ItemSize + panelPad * 2;
            Vector2 cursorAnchor = panelPad + (_dragStart - itemPos);
            cursorAnchor = new Vector2(
                Math.Clamp(cursorAnchor.X, 8f, previewSize.X - 8f),
                Math.Clamp(cursorAnchor.Y, 8f, previewSize.Y - 8f));

            bool isImage = IsImageExtension(dragData.Extension);
            if (isImage)
            {
                // Compact, always-visible image ghost for the OS drag preview window.
                Vector2 imgPreview = new Vector2(112, 112);
                Tex2D? thumb = selectedItem.Thumbnail;
                GameUI.StartDrag(dragData, this, (r, origin) =>
                {
                    var t = GameUI.CurrentTheme;
                    Vector4 plate = t?.DragPreviewIconPlateColor ?? new Vector4(0.1f, 0.1f, 0.12f, 0.9f);
                    Vector4 border = t?.DragPreviewBorderColor ?? new Vector4(0.45f, 0.55f, 0.85f, 0.95f);
                    r.DrawRect(origin, imgPreview, plate, null);
                    r.DrawRectOutline(origin, imgPreview, border, 1.5f);
                    Vector2 inset = new Vector2(6, 6);
                    if (thumb != null)
                        r.DrawRect(origin + inset, imgPreview - inset * 2, Vector4.One, thumb);
                    else
                    {
                        var icon = ContentBrowserIcons.GetIconForExtension(dragData.Extension);
                        if (icon != null)
                            r.DrawRect(origin + new Vector2(27, 27), new Vector2(58, 58), Vector4.One, icon);
                    }
                }, imgPreview, new Vector2(16, 16));
            }
            else
            {
                GameUI.StartDrag(dragData, this, (r, origin) =>
                {
                    var t = GameUI.CurrentTheme;
                    DrawItemPreview(r, GameUI.CurrentFont, selectedItem, origin, ItemSize,
                        isSelected: true, isHovered: false,
                        textColorOverride: t?.DragPreviewTextColor,
                        iconPlateColor: t?.DragPreviewIconPlateColor);
                }, previewSize, cursorAnchor);
            }
        }

        private static bool IsImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            string e = ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
            return e is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp";
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hoveredIndex = -1;
            StopAudioPreview();
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                if (TryPreviewButtonHit(LocalMouseHit, out int previewIndex))
                {
                    PlayAudioPreview(previewIndex);
                    return;
                }
                if (_hoveredIndex != -1)
                {
                    _selectedIndex = _hoveredIndex;
                    _isDragging = true;
                    _dragStart = LocalMouseHit; // Use local coordinates for distance check
                    _dragStartGlobal = GameInput.MousePosition;
                    OnItemSelected?.Invoke(Items[_selectedIndex]);
                }
                else
                {
                    _isDragging = false;
                }
            }
            else if (button == MouseButton.Right)
            {
                _hoveredIndex = GetItemIndexAt(LocalMouseHit);
                if (_hoveredIndex >= 0 && _hoveredIndex < Items.Count)
                {
                    _selectedIndex = _hoveredIndex;
                    OnItemSelected?.Invoke(Items[_selectedIndex]);
                    OnItemRightClicked?.Invoke(Items[_selectedIndex], GameInput.MousePosition);
                }
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
                _isDragging = false;
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == MouseButton.Left && _hoveredIndex != -1)
            {
                OnItemDoubleClicked?.Invoke(Items[_hoveredIndex]);
            }
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is GameObject || data is GraphNode)
            {
                // Accept 2D map objects (.obj) and 3D scene nodes (.node)
            }
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (string.IsNullOrEmpty(CurrentPath))
                return;

            // GraphNode : GameObject — must handle 3D scene nodes before the 2D prefab path.
            if (data is GraphNode node)
            {
                if (node.IsEditorTransient
                    || string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal)
                    || string.Equals(node.Name, "Translation Gizmo", StringComparison.Ordinal)
                    || string.Equals(node.Name, "Rotation Gizmo", StringComparison.Ordinal)
                    || string.Equals(node.Name, "NavMesh_Debug", StringComparison.Ordinal))
                {
                    Console.WriteLine($"[ContentBrowser] Refusing to save editor/transient node '{node.Name}'.");
                    return;
                }

                string fullPath = MakeUniquePath(CurrentPath, SanitizeFileName(node.Name), ".node");
                try
                {
                    Virtual3D.Core.SceneSerializer.SaveNodeToFile(node, fullPath);
                    OnFolderModified?.Invoke();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ContentBrowser] Failed to save .node: {ex.Message}");
                }
                return;
            }

            if (data is GameObject obj)
            {
                string fullPath = MakeUniquePath(CurrentPath, SanitizeFileName(obj.Name), ".obj");
                Virtual3D.Core.PrefabManager.SavePrefab(obj, fullPath);
                OnFolderModified?.Invoke();
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Node";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.Trim();
            return string.IsNullOrEmpty(name) ? "Node" : name;
        }

        private static string MakeUniquePath(string folder, string baseName, string extension)
        {
            string fullPath = Path.Combine(folder, baseName + extension);
            if (!File.Exists(fullPath))
                return fullPath;

            int i = 1;
            while (File.Exists(Path.Combine(folder, $"{baseName}_{i}{extension}")))
                i++;
            return Path.Combine(folder, $"{baseName}_{i}{extension}");
        }
    }

    /// <summary>
    /// Packs content-browser image thumbnails into one texture so a folder of photos
    /// is one draw instead of one draw per file.
    /// </summary>
    internal static class ContentThumbnailAtlas
    {
        private const int AtlasSize = 2048;
        private const int Cell = 64;
        private const int CellsPerAxis = AtlasSize / Cell;

        private static Tex2D? _atlas;
        private static byte[]? _pixels;
        private static int _next;
        private static readonly Dictionary<Tex2D, Vector4> _uv = new();

        public static bool TryPlace(Tex2D src, out Tex2D atlas, out Vector2 uvMin, out Vector2 uvMax)
        {
            if (_uv.TryGetValue(src, out Vector4 cached) && _atlas != null)
            {
                atlas = _atlas;
                uvMin = new Vector2(cached.X, cached.Y);
                uvMax = new Vector2(cached.Z, cached.W);
                return true;
            }

            byte[]? rgba = src.CopyRgba(out int w, out int h);
            if (rgba == null || _next >= CellsPerAxis * CellsPerAxis)
            {
                atlas = src;
                uvMin = Vector2.Zero;
                uvMax = Vector2.One;
                return false;
            }

            EnsureAtlas();
            int cx = _next % CellsPerAxis;
            int cy = _next / CellsPerAxis;
            BlitCell(rgba, w, h, cx * Cell, cy * Cell);
            _next++;
            float u0 = cx * Cell / (float)AtlasSize;
            float v0 = cy * Cell / (float)AtlasSize;
            float u1 = (cx * Cell + Cell) / (float)AtlasSize;
            float v1 = (cy * Cell + Cell) / (float)AtlasSize;
            _uv[src] = new Vector4(u0, v0, u1, v1);
            _atlas!.UpdateRgba8Pixels(_pixels!);
            atlas = _atlas;
            uvMin = new Vector2(u0, v0);
            uvMax = new Vector2(u1, v1);
            return true;
        }

        private static void EnsureAtlas()
        {
            if (_atlas != null && _pixels != null)
                return;
            _pixels = new byte[AtlasSize * AtlasSize * 4];
            _atlas = new Tex2D(AtlasSize, AtlasSize, _pixels)
            {
                GenerateMipmaps = false,
                IsGuiPreview = true
            };
        }

        private static void BlitCell(byte[] src, int srcW, int srcH, int dstX, int dstY)
        {
            if (_pixels == null) return;
            for (int y = 0; y < Cell; y++)
            {
                int sy = srcH <= 1 ? 0 : y * srcH / Cell;
                if (sy >= srcH) sy = srcH - 1;
                for (int x = 0; x < Cell; x++)
                {
                    int sx = srcW <= 1 ? 0 : x * srcW / Cell;
                    if (sx >= srcW) sx = srcW - 1;
                    int si = (sy * srcW + sx) * 4;
                    int di = ((dstY + y) * AtlasSize + (dstX + x)) * 4;
                    if (si + 3 >= src.Length || di + 3 >= _pixels.Length)
                        continue;
                    _pixels[di] = src[si];
                    _pixels[di + 1] = src[si + 1];
                    _pixels[di + 2] = src[si + 2];
                    _pixels[di + 3] = src[si + 3];
                }
            }
        }
    }
}
