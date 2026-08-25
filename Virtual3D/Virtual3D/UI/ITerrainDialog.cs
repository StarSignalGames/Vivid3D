using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using System;
using System.IO;

namespace VirtualEditor.UI
{
    // =========================================================================
    // Flat Terrain
    // =========================================================================

    /// <summary>Creates a zero-height terrain — a blank canvas for sculpting and painting.</summary>
    public class ITerrainFlatDialog : IWindow
    {
        public Action<int, int, float, float, float>? OnCreate;

        private const float W = 480f;
        private const float H = 430f;

        private NumberInput _worldW;
        private NumberInput _worldD;
        private NumberInput _resX;
        private NumberInput _resZ;
        private NumberInput _heightScale;
        private ICheckbox _linkSquare;
        private ILabel _summary;

        public ITerrainFlatDialog()
        {
            TerrainDialogKit.ApplyChrome(this, "Flat Terrain", new Vector2(W, H), noDockingAllowed: true);

            var root = new IVBox
            {
                Padding = new Vector4(18, 14, 18, 16),
                Interval = 10,
                AutoSizeChildren = false,
                Size = new Vector2(W, H - 30)
            };

            root.AddChild(TerrainDialogKit.Subtitle(
                "Start with a level heightmap — perfect for manual sculpting, texture painting, or importing layers later.",
                W - 36));

            root.AddChild(TerrainDialogKit.SectionTitle("Quick Presets", W - 36));
            TerrainDialogKit.AddPresetRow(root, W - 36, new (string, Action)[]
            {
                ("Compact 64m", () => ApplyPreset(64, 65, 30)),
                ("Standard 256m", () => ApplyPreset(256, 129, 50)),
                ("Large 512m", () => ApplyPreset(512, 257, 80)),
            });

            root.AddChild(TerrainDialogKit.Divider(W - 36));

            var columns = new IHBox { Size = new Vector2(W - 36, 196), Interval = 12, AutoSizeChildren = false };

            var sizeSection = new IVBox { Size = new Vector2(214, 176), Interval = 6, AutoSizeChildren = false };
            sizeSection.AddChild(TerrainDialogKit.SectionTitle("World Size", 214));
            _worldW = TerrainDialogKit.AddNumberField(sizeSection, "Width", 256, 8, 65536, rowWidth: 214, suffix: "m");
            _worldD = TerrainDialogKit.AddNumberField(sizeSection, "Depth", 256, 8, 65536, rowWidth: 214, suffix: "m");
            _heightScale = TerrainDialogKit.AddNumberField(sizeSection, "Height Scale", 50, 0, 8192, rowWidth: 214, suffix: "m");
            _linkSquare = TerrainDialogKit.AddCheckboxField(sizeSection, "Square terrain (link W × D)", true, 214);

            var meshSection = new IVBox { Size = new Vector2(214, 176), Interval = 6, AutoSizeChildren = false };
            meshSection.AddChild(TerrainDialogKit.SectionTitle("Mesh Detail", 214));
            _resX = TerrainDialogKit.AddNumberField(meshSection, "Verts X", 129, 3, 2049, integerMode: true, rowWidth: 214);
            _resZ = TerrainDialogKit.AddNumberField(meshSection, "Verts Z", 129, 3, 2049, integerMode: true, rowWidth: 214);

            columns.AddChild(TerrainDialogKit.WrapSection(218, 184, sizeSection));
            columns.AddChild(TerrainDialogKit.WrapSection(218, 184, meshSection));
            root.AddChild(columns);

            _summary = TerrainDialogKit.Summary("", W - 36);
            root.AddChild(_summary);

            var actions = TerrainDialogKit.CreateActionBar(W - 36, CloseWindow, () =>
            {
                if (!TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs)) return;
                OnCreate?.Invoke(rx, rz, ww, wd, hs);
                CloseWindow();
            }, "Create Flat Terrain");
            root.AddChild(actions);

            AddChild(root);

            TerrainDialogKit.LinkSquare(_worldW, _worldD, _linkSquare, linkResolution: true, resPrimary: _resX, resSecondary: _resZ);
            foreach (var input in new[] { _worldW, _worldD, _resX, _resZ, _heightScale })
                input.OnTextChanged += _ => RefreshSummary();

            RefreshSummary();
        }

        private void ApplyPreset(float world, int res, float height)
        {
            _worldW.SetValue(world, notify: true);
            _worldD.SetValue(world, notify: true);
            _resX.SetValue(res, notify: true);
            _resZ.SetValue(res, notify: true);
            _heightScale.SetValue(height, notify: true);
            RefreshSummary();
        }

        private void RefreshSummary()
        {
            if (TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs))
                _summary.Text = Loc.Tf("→ {0}×{1} heightmap over {2:0}×{3:0} m  ·  max elevation {4:0} m  ·  {5} vertices", rx, rz, ww, wd, hs, (rx * rz).ToString("N0"));
            else
                _summary.Text = Loc.T("Enter valid dimensions to see mesh summary.");
        }

        private bool TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs)
        {
            rx = rz = 0;
            ww = wd = hs = 0;
            if (!TerrainDialogKit.TryParseInt(_resX, out rx)) return false;
            if (!TerrainDialogKit.TryParseInt(_resZ, out rz)) return false;
            if (!TerrainDialogKit.TryParseFloat(_worldW, out ww)) return false;
            if (!TerrainDialogKit.TryParseFloat(_worldD, out wd)) return false;
            if (!TerrainDialogKit.TryParseFloat(_heightScale, out hs)) return false;
            rx = Math.Clamp(rx, 3, 2049);
            rz = Math.Clamp(rz, 3, 2049);
            return true;
        }

        private void CloseWindow() { IsVisible = false; IsEnabled = false; OnClose?.Invoke(); }
    }

    // =========================================================================
    // Height Map Terrain
    // =========================================================================

    /// <summary>Creates terrain from a grayscale image height map.</summary>
    public class ITerrainHeightMapDialog : IWindow
    {
        public Action<float[], int, int, float, float, float, TerrainData.TerrainHeightmapQuality, bool>? OnCreate;

        // Layout (content area = dialog minus 20px horizontal padding each side)
        private const float W = 685f;
        private const float TitleBarH = 30f;
        private const float PadH = 20f;
        private const float PadTop = 8f;
        private const float PadBottom = 6f;   // 6px below action buttons
        private const float ContentW = W - PadH * 2f;          // 645
        private const float ColGap = 12f;
        private const float LeftPanelW = 296f;
        private const float RightPanelW = ContentW - LeftPanelW - ColGap; // 337
        // Left column content ≈421px; + panel inset ×2
        private const float BodyH = 445f;
        private const float InnerW = LeftPanelW - TerrainDialogKit.PanelInset * 2f; // 272
        private const float SettingsInnerH = BodyH - TerrainDialogKit.PanelInset * 2f; // 421
        // root: padTop + subtitle(22) + gap(4) + body + gap(12) + summary(18) + gap(8) + actions(32) + padBottom
        private const float H = TitleBarH + PadTop + 22f + 4f + BodyH + 12f + 18f + 8f + 32f + PadBottom; // 585

        private NumberInput _worldW;
        private NumberInput _worldD;
        private NumberInput _heightScale;
        private ICheckbox _linkSquare;
        private EnumSelector _quality;
        private ICheckbox _smoothTerrain;
        private ILabel _fileLabel;
        private ILabel _fileMeta;
        private ILabel _summary;
        private TerrainPreviewControl _preview;
        private HeightmapImportZone _importZone;

        private float[]? _loadedData;
        private int _loadedW, _loadedH;

        public ITerrainHeightMapDialog()
        {
            TerrainDialogKit.ApplyChrome(this, "Height Map Terrain", new Vector2(W, H), noDockingAllowed: true, noResizing: true);

            var root = new IVBox
            {
                Padding = new Vector4(PadH, PadTop, PadH, PadBottom),
                Interval = 0,
                AutoSizeChildren = false,
                Size = new Vector2(W, H - TitleBarH)
            };

            root.AddChild(new ILabel(Loc.T(
                "Import a grayscale image where brightness encodes elevation. Dark is low, bright is high."))
            {
                Size = new Vector2(ContentW, 22),
                TextScale = 0.64f,
                Muted = true,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 2)
            });
            root.AddChild(TerrainDialogKit.VGap(4));

            var body = new IHBox { Size = new Vector2(ContentW, BodyH), Interval = ColGap, AutoSizeChildren = false };

            // --- Left panel
            var settings = new IVBox
            {
                Size = new Vector2(InnerW, SettingsInnerH),
                Interval = 0,
                AutoSizeChildren = false,
                CanBeEdited = false
            };

            settings.AddChild(TerrainDialogKit.SectionTitle("Source Image", InnerW));
            settings.AddChild(TerrainDialogKit.VGap(8));

            _importZone = new HeightmapImportZone { Size = new Vector2(InnerW, 80) };
            _importZone.OnBrowse = OnBrowse;
            settings.AddChild(_importZone);

            settings.AddChild(TerrainDialogKit.VGap(8));
            _fileLabel = new ILabel(Loc.T("No file selected"))
            {
                Size = new Vector2(InnerW, 18),
                TextScale = 0.72f,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 6)
            };
            settings.AddChild(_fileLabel);

            settings.AddChild(TerrainDialogKit.VGap(4));
            _fileMeta = new ILabel("")
            {
                Size = new Vector2(InnerW, 16),
                TextScale = 0.60f,
                Muted = true,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 0)
            };
            settings.AddChild(_fileMeta);

            settings.AddChild(TerrainDialogKit.VGap(14));
            settings.AddChild(TerrainDialogKit.Divider(InnerW));
            settings.AddChild(TerrainDialogKit.VGap(12));

            settings.AddChild(TerrainDialogKit.SectionTitle("Terrain Settings", InnerW));
            settings.AddChild(TerrainDialogKit.VGap(10));

            _worldW = TerrainDialogKit.AddNumberField(settings, "World Width", 256, 8, 65536, rowWidth: InnerW, suffix: "m");
            settings.AddChild(TerrainDialogKit.VGap(10));
            _worldD = TerrainDialogKit.AddNumberField(settings, "World Depth", 256, 8, 65536, rowWidth: InnerW, suffix: "m");
            settings.AddChild(TerrainDialogKit.VGap(10));
            _heightScale = TerrainDialogKit.AddNumberField(settings, "Height Scale", 50, 0, 8192, rowWidth: InnerW, suffix: "m");
            settings.AddChild(TerrainDialogKit.VGap(10));
            _quality = TerrainDialogKit.AddEnumField(
                settings, "Quality", typeof(TerrainData.TerrainHeightmapQuality),
                TerrainData.TerrainHeightmapQuality.Mid, InnerW);
            settings.AddChild(TerrainDialogKit.VGap(10));
            _smoothTerrain = TerrainDialogKit.AddCheckboxField(settings, "Smooth terrain", true, InnerW);
            settings.AddChild(TerrainDialogKit.VGap(10));
            _linkSquare = TerrainDialogKit.AddCheckboxField(settings, "Square terrain (link W × D)", true, InnerW);
            settings.AddChild(TerrainDialogKit.VGap(8));

            body.AddChild(TerrainDialogKit.WrapSection(LeftPanelW, BodyH, settings));

            // --- Right panel — matched header baseline, preview fills remaining height
            float previewInnerW = RightPanelW - TerrainDialogKit.PanelInset * 2f;
            float previewInnerH = BodyH - TerrainDialogKit.PanelInset * 2f;
            const float previewHeaderH = 16f;
            const float previewHeaderGap = 8f;
            float previewH = previewInnerH - previewHeaderH - previewHeaderGap;

            var previewCol = new IVBox { Size = new Vector2(previewInnerW, previewInnerH), Interval = 0, AutoSizeChildren = false };
            previewCol.AddChild(TerrainDialogKit.SectionTitle("Height Preview", previewInnerW));
            previewCol.AddChild(TerrainDialogKit.VGap(previewHeaderGap));
            _preview = new TerrainPreviewControl { Size = new Vector2(previewInnerW, previewH) };
            _preview.Clear(Loc.T("Import an image to preview"));
            previewCol.AddChild(_preview);
            body.AddChild(TerrainDialogKit.WrapSection(RightPanelW, BodyH, previewCol));

            root.AddChild(body);
            root.AddChild(TerrainDialogKit.VGap(12));

            _summary = TerrainDialogKit.Summary("Select a height map to continue.", ContentW);
            root.AddChild(_summary);
            root.AddChild(TerrainDialogKit.VGap(8));

            var actions = TerrainDialogKit.CreateActionBar(ContentW, CloseWindow, () =>
            {
                if (_loadedData == null)
                {
                    _fileLabel.Text = Loc.T("Please import a height map first");
                    _fileLabel.TextColor = new Vector4(0.95f, 0.45f, 0.40f, 1f);
                    return;
                }
                if (!TerrainDialogKit.TryParseFloat(_worldW, out float ww)) return;
                if (!TerrainDialogKit.TryParseFloat(_worldD, out float wd)) return;
                if (!TerrainDialogKit.TryParseFloat(_heightScale, out float hs)) return;
                var quality = GetSelectedQuality();
                OnCreate?.Invoke(_loadedData, _loadedW, _loadedH, ww, wd, hs, quality, _smoothTerrain.IsChecked);
                CloseWindow();
            }, "Create from Height Map");
            root.AddChild(actions);

            AddChild(root);

            TerrainDialogKit.LinkSquare(_worldW, _worldD, _linkSquare);
            _worldW.OnTextChanged += _ => RefreshSummary();
            _worldD.OnTextChanged += _ => RefreshSummary();
            _heightScale.OnTextChanged += _ => RefreshSummary();
            _quality.OnValueChanged = _ => RefreshSummary();
            _smoothTerrain.OnValueChanged = _ => RefreshSummary();
        }

        private TerrainData.TerrainHeightmapQuality GetSelectedQuality()
        {
            if (_quality.SelectedValue is TerrainData.TerrainHeightmapQuality q)
                return q;
            return TerrainData.TerrainHeightmapQuality.Mid;
        }

        private void OnBrowse()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "ITerrainDialog.SelectHeightMap",
                Title = Loc.T("Select Height Map Image"),
                Mode = FileBrowserMode.Open,
                Filter = "*.png;*.jpg;*.jpeg;*.bmp;*.tga",
                FilterDisplayName = Loc.T("Image Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                try
                {
                    _loadedData = TerrainData.LoadHeightmapFromFile(path, out _loadedW, out _loadedH);
                    _fileLabel.Text = Path.GetFileName(path);
                    _fileLabel.TextColor = Vector4.One;
                    _fileMeta.Text = Loc.Tf("{0} × {1} px  ·  {2}", _loadedW, _loadedH, FormatBytes(new FileInfo(path).Length));

                    var preview = BuildScaledPreview(_loadedData, _loadedW, _loadedH, TerrainDialogKit.PreviewPixels, TerrainDialogKit.PreviewPixels);
                    _preview.SetPreviewData(preview, TerrainDialogKit.PreviewPixels, TerrainDialogKit.PreviewPixels,
                        Loc.T("Height Map"), Loc.Tf("{0}×{1}", _loadedW, _loadedH));
                    RefreshSummary();
                }
                catch (Exception ex)
                {
                    _loadedData = null;
                    _fileLabel.Text = Loc.T("Import failed");
                    _fileLabel.TextColor = new Vector4(0.95f, 0.45f, 0.40f, 1f);
                    _fileMeta.Text = ex.Message;
                    _preview.Clear(Loc.T("Import failed"));
                    RefreshSummary();
                }
            });
        }

        private void RefreshSummary()
        {
            if (_loadedData == null)
            {
                _summary.Text = Loc.T("Select a height map to continue.");
                return;
            }
            if (TerrainDialogKit.TryParseFloat(_worldW, out float ww) &&
                TerrainDialogKit.TryParseFloat(_worldD, out float wd) &&
                TerrainDialogKit.TryParseFloat(_heightScale, out float hs))
            {
                var quality = GetSelectedQuality();
                int res = TerrainData.TerrainHeightmapSettings.GridResolution(quality);
                int tris = TerrainData.ComputeTriangleCount(res, res);
                bool smooth = _smoothTerrain.IsChecked;
                string smoothNote = smooth
                    ? Loc.Tf(" ·  {0}", Loc.T(TerrainData.TerrainHeightmapSettings.SmoothDescription(quality)))
                    : "";
                _summary.Text = Loc.Tf("→ {0}×{1} grid ({2} tris) over {3:0}×{4:0} m  ·  vertical {5:0} m{6}",
                    res, res, tris.ToString("N0"), ww, wd, hs, smoothNote);
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return Loc.Tf("{0} B", bytes);
            if (bytes < 1024 * 1024) return Loc.Tf("{0:0.#} KB", bytes / 1024.0);
            return Loc.Tf("{0:0.#} MB", bytes / (1024.0 * 1024.0));
        }

        private static byte[] BuildScaledPreview(float[] src, int srcW, int srcH, int dstW, int dstH)
        {
            var tmp = new float[dstW * dstH];
            for (int z = 0; z < dstH; z++)
            {
                for (int x = 0; x < dstW; x++)
                {
                    float u = (float)x / Math.Max(dstW - 1, 1) * (srcW - 1);
                    float v = (float)z / Math.Max(dstH - 1, 1) * (srcH - 1);
                    int x0 = Math.Clamp((int)u, 0, srcW - 1);
                    int x1 = Math.Clamp((int)u + 1, 0, srcW - 1);
                    int z0 = Math.Clamp((int)v, 0, srcH - 1);
                    int z1 = Math.Clamp((int)v + 1, 0, srcH - 1);
                    float fu = u - (int)u;
                    float fv = v - (int)v;
                    float h00 = src[z0 * srcW + x0];
                    float h10 = src[z0 * srcW + x1];
                    float h01 = src[z1 * srcW + x0];
                    float h11 = src[z1 * srcW + x1];
                    tmp[z * dstW + x] =
                        h00 * (1f - fu) * (1f - fv) +
                        h10 * fu * (1f - fv) +
                        h01 * (1f - fu) * fv +
                        h11 * fu * fv;
                }
            }
            return TerrainData.HeightmapToPreviewRGBA(tmp, dstW, dstH);
        }

        private void CloseWindow() { IsVisible = false; IsEnabled = false; OnClose?.Invoke(); }
    }

    // =========================================================================
    // Noise Terrain
    // =========================================================================

    /// <summary>Creates procedural fBm Perlin noise terrain.</summary>
    public class ITerrainNoiseDialog : IWindow
    {
        public Action<int, int, float, float, float, TerrainNoiseSettings>? OnCreate;

        private const float W = 680f;
        private const float H = 560f;

        private NumberInput _worldW;
        private NumberInput _worldD;
        private NumberInput _resX;
        private NumberInput _resZ;
        private NumberInput _heightScale;
        private NumberInput _seed;
        private NumberInput _offsetX;
        private NumberInput _offsetZ;
        private RangedSliderRow _scale;
        private RangedSliderRow _octaves;
        private RangedSliderRow _persistence;
        private RangedSliderRow _lacunarity;
        private ICheckbox _linkSquare;
        private ILabel _summary;
        private TerrainPreviewControl _preview;
        private bool _previewQueued;

        public ITerrainNoiseDialog()
        {
            TerrainDialogKit.ApplyChrome(this, "Procedural Noise Terrain", new Vector2(W, H), noDockingAllowed: true);

            var root = new IVBox
            {
                Padding = new Vector4(18, 14, 18, 16),
                Interval = 10,
                AutoSizeChildren = false,
                Size = new Vector2(W, H - 30)
            };

            root.AddChild(TerrainDialogKit.Subtitle(
                "Generate organic landscapes with layered Perlin noise. Tweak parameters and watch the preview update live.",
                W - 36));

            var body = new IHBox { Size = new Vector2(W - 36, 410), Interval = 14, AutoSizeChildren = false };

            // --- Left: controls (scrollable)
            var controls = new IVBox { Size = new Vector2(310, 520), Interval = 6, AutoSizeChildren = false };

            controls.AddChild(TerrainDialogKit.SectionTitle("Terrain Presets", 310));
            TerrainDialogKit.AddPresetRow(controls, 310, new (string, Action)[]
            {
                ("Rolling Hills", () => ApplyNoisePreset(42, 180, 4, 0.45f, 2.0f)),
                ("Mountains", () => ApplyNoisePreset(7, 80, 6, 0.55f, 2.2f)),
                ("Plains", () => ApplyNoisePreset(123, 300, 3, 0.30f, 2.0f)),
                ("Islands", () => ApplyNoisePreset(999, 120, 5, 0.60f, 2.5f)),
            });

            controls.AddChild(TerrainDialogKit.Divider(310));
            controls.AddChild(TerrainDialogKit.SectionTitle("World & Mesh", 310));
            _worldW = TerrainDialogKit.AddNumberField(controls, "Width", 256, 8, 65536, rowWidth: 310, suffix: "m");
            _worldD = TerrainDialogKit.AddNumberField(controls, "Depth", 256, 8, 65536, rowWidth: 310, suffix: "m");
            _resX = TerrainDialogKit.AddNumberField(controls, "Verts X", 129, 3, 2049, integerMode: true, rowWidth: 310);
            _resZ = TerrainDialogKit.AddNumberField(controls, "Verts Z", 129, 3, 2049, integerMode: true, rowWidth: 310);
            _heightScale = TerrainDialogKit.AddNumberField(controls, "Height Scale", 50, 0, 8192, rowWidth: 310, suffix: "m");
            _linkSquare = TerrainDialogKit.AddCheckboxField(controls, "Square terrain (link W × D)", true, 310);

            controls.AddChild(TerrainDialogKit.Divider(310));
            controls.AddChild(TerrainDialogKit.SectionTitle("Noise Parameters", 310));

            _seed = TerrainDialogKit.AddNumberField(controls, "Seed", 42, -1_000_000, 1_000_000, integerMode: true, rowWidth: 310);
            var seedRow = new IHBox { Size = new Vector2(310, 28), Interval = 8, AutoSizeChildren = false };
            seedRow.AddChild(new UIControl { Size = new Vector2(126, 1) });
            var btnRandom = new IButton
            {
                Text = "Randomize Seed",
                Size = new Vector2(120, 26),
                TextScale = 0.70f,
                Color = TerrainDialogKit.ChipNormal,
                HoverColor = TerrainDialogKit.ChipHover
            };
            btnRandom.OnClick = () => { _seed.SetValue(Random.Shared.Next(0, 999999), notify: true); QueuePreview(); };
            seedRow.AddChild(btnRandom);
            controls.AddChild(seedRow);

            _scale = TerrainDialogKit.AddSliderField(controls, "Feature Scale", 100, 10, 500, _ => QueuePreview(), rowWidth: 310);
            _octaves = TerrainDialogKit.AddSliderField(controls, "Octaves", 4, 1, 8, _ => QueuePreview(), rowWidth: 310, integerDisplay: true);
            _persistence = TerrainDialogKit.AddSliderField(controls, "Persistence", 0.5f, 0.05f, 1f, _ => QueuePreview(), rowWidth: 310);
            _lacunarity = TerrainDialogKit.AddSliderField(controls, "Lacunarity", 2f, 1f, 4f, _ => QueuePreview(), rowWidth: 310);
            _offsetX = TerrainDialogKit.AddNumberField(controls, "Offset X", 0, -100000, 100000, rowWidth: 310);
            _offsetZ = TerrainDialogKit.AddNumberField(controls, "Offset Z", 0, -100000, 100000, rowWidth: 310);

            var scroll = new IScrollContainer
            {
                Size = new Vector2(310, 390),
                Content = controls,
                AllowScrolling = true
            };
            body.AddChild(TerrainDialogKit.WrapSection(318, 398, scroll, inset: 4));

            // --- Right: preview
            var previewCol = new IVBox { Size = new Vector2(310, 390), Interval = 6, AutoSizeChildren = false };
            previewCol.AddChild(TerrainDialogKit.SectionTitle("Live Preview", 310));
            _preview = new TerrainPreviewControl { Size = new Vector2(310, 370) };
            previewCol.AddChild(_preview);
            body.AddChild(TerrainDialogKit.WrapSection(318, 398, previewCol, inset: 8));

            root.AddChild(body);

            _summary = TerrainDialogKit.Summary("", W - 36);
            root.AddChild(_summary);

            var actions = TerrainDialogKit.CreateActionBar(W - 36, CloseWindow, () =>
            {
                if (!TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs)) return;
                OnCreate?.Invoke(rx, rz, ww, wd, hs, BuildSettings());
                CloseWindow();
            }, "Create Noise Terrain");
            root.AddChild(actions);

            AddChild(root);

            TerrainDialogKit.LinkSquare(_worldW, _worldD, _linkSquare, linkResolution: true, resPrimary: _resX, resSecondary: _resZ);
            HookPreview(_worldW); HookPreview(_worldD); HookPreview(_resX); HookPreview(_resZ);
            HookPreview(_heightScale); HookPreview(_seed); HookPreview(_offsetX); HookPreview(_offsetZ);

            root.OnUpdateAction = _ =>
            {
                if (_previewQueued) { _previewQueued = false; RefreshPreview(); }
            };

            RefreshPreview();
            RefreshSummary();
        }

        private void HookPreview(NumberInput input) => input.OnTextChanged += _ => { QueuePreview(); RefreshSummary(); };

        private void QueuePreview() => _previewQueued = true;

        private void ApplyNoisePreset(int seed, float scale, int octaves, float persistence, float lacunarity)
        {
            _seed.SetValue(seed, notify: true);
            _scale.SetValue(scale, notify: false);
            _octaves.SetValue(octaves, notify: false);
            _persistence.SetValue(persistence, notify: false);
            _lacunarity.SetValue(lacunarity, notify: false);
            QueuePreview();
            RefreshSummary();
        }

        private void RefreshPreview()
        {
            try
            {
                var s = BuildSettings();
                int px = TerrainDialogKit.PreviewPixels;
                var rgba = TerrainNoise.GeneratePreviewRGBA(px, px, s);
                _preview.SetPreviewData(rgba, px, px, Loc.T("Noise Preview"), Loc.Tf("seed {0}  ·  {1} oct", s.Seed, s.Octaves));
            }
            catch { /* mid-edit invalid input */ }
        }

        private void RefreshSummary()
        {
            if (TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs))
                _summary.Text = Loc.Tf("→ {0}×{1} mesh over {2:0}×{3:0} m  ·  max elevation {4:0} m  ·  {5} vertices", rx, rz, ww, wd, hs, (rx * rz).ToString("N0"));
            else
                _summary.Text = Loc.T("Adjust parameters — preview updates automatically.");
        }

        private TerrainNoiseSettings BuildSettings()
        {
            TerrainDialogKit.TryParseFloat(_scale.Input, out float scale);
            TerrainDialogKit.TryParseFloat(_persistence.Input, out float persistence);
            TerrainDialogKit.TryParseFloat(_lacunarity.Input, out float lacunarity);
            TerrainDialogKit.TryParseFloat(_offsetX, out float offX);
            TerrainDialogKit.TryParseFloat(_offsetZ, out float offZ);
            TerrainDialogKit.TryParseInt(_seed, out int seed);
            TerrainDialogKit.TryParseFloat(_octaves.Input, out float octavesF);
            int octaves = (int)MathF.Round(octavesF);

            return new TerrainNoiseSettings
            {
                Seed = seed,
                Scale = Math.Max(scale, 0.01f),
                Octaves = Math.Clamp(octaves, 1, 8),
                Persistence = Math.Clamp(persistence, 0.001f, 1f),
                Lacunarity = Math.Clamp(lacunarity, 1f, 8f),
                OffsetX = offX,
                OffsetZ = offZ
            };
        }

        private bool TryGetValues(out int rx, out int rz, out float ww, out float wd, out float hs)
        {
            rx = rz = 0; ww = wd = hs = 0;
            if (!TerrainDialogKit.TryParseInt(_resX, out rx)) return false;
            if (!TerrainDialogKit.TryParseInt(_resZ, out rz)) return false;
            if (!TerrainDialogKit.TryParseFloat(_worldW, out ww)) return false;
            if (!TerrainDialogKit.TryParseFloat(_worldD, out wd)) return false;
            if (!TerrainDialogKit.TryParseFloat(_heightScale, out hs)) return false;
            rx = Math.Clamp(rx, 3, 2049);
            rz = Math.Clamp(rz, 3, 2049);
            return true;
        }

        private void CloseWindow() { IsVisible = false; IsEnabled = false; OnClose?.Invoke(); }
    }
}
