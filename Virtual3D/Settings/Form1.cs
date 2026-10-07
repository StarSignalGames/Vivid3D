using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Settings
{
    public partial class Form1 : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public short dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmNup;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

        private readonly Color _labelColor = Color.FromArgb(190, 190, 200);
        private readonly Color _comboBack = Color.FromArgb(36, 36, 40);
        private readonly Color _sectionColor = Color.FromArgb(120, 170, 220);

        private string _gameFolder = "";
        private EngineSettingsData _data = EngineSettingsData.CreateDefault();
        private bool _suppressUi;

        private ComboBox _cmbPreset = null!;
        private ComboBox _cmbResolution = null!;
        private CheckBox _chkFullscreen = null!;
        private ComboBox _cmbAiScaling = null!;
        private ComboBox _cmbRenderScale = null!;
        private ComboBox _cmbTexture = null!;
        private ComboBox _cmbShader = null!;
        private ComboBox _cmbShadow = null!;
        private ComboBox _cmbSceneAa = null!;
        private ComboBox _cmbGuiAa = null!;
        private ComboBox _cmbBloom = null!;
        private ComboBox _cmbLensFlare = null!;
        private ComboBox _cmbVolumetric = null!;

        public Form1()
        {
            InitializeComponent();
            BuildUi();
        }

        private void Form1_Load(object? sender, EventArgs e)
        {
            _gameFolder = EngineSettingsStore.ResolveGameFolder(AppDomain.CurrentDomain.BaseDirectory);
            _data = EngineSettingsStore.Load(_gameFolder);
            PopulateResolutions();
            BindFromData();
            RefreshRenderScaleEnabled();
        }

        private void BuildUi()
        {
            var header = new Label
            {
                Text = "Graphics Configuration",
                Font = new Font("Segoe UI Semibold", 15.75f, FontStyle.Bold),
                ForeColor = Color.FromArgb(220, 220, 230),
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top,
                Height = 48
            };
            Controls.Add(header);

            var bottom = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 64,
                Padding = new Padding(20, 12, 20, 12),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };
            var btnRun = MakeButton("Run Game", Color.FromArgb(30, 115, 190));
            btnRun.Width = 140;
            btnRun.Click += (_, _) => RunGame();
            var btnSave = MakeButton("Save", Color.FromArgb(40, 90, 70));
            btnSave.Width = 110;
            btnSave.Click += (_, _) =>
            {
                SaveToDisk();
                MessageBox.Show(this, "Settings saved to game/engineSettings.json", "Saved",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            var btnClose = MakeButton("Close", Color.FromArgb(50, 50, 56));
            btnClose.Width = 110;
            btnClose.Click += (_, _) => Application.Exit();
            bottom.Controls.Add(btnRun);
            bottom.Controls.Add(btnSave);
            bottom.Controls.Add(btnClose);
            Controls.Add(bottom);

            var scroll = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(28, 8, 28, 8)
            };
            Controls.Add(scroll);
            scroll.BringToFront();

            var table = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 0, 12, 0)
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            scroll.Controls.Add(table);

            int row = 0;
            void Section(string title)
            {
                var lbl = new Label
                {
                    Text = title,
                    Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                    ForeColor = _sectionColor,
                    AutoSize = true,
                    Margin = new Padding(0, row == 0 ? 4 : 14, 0, 6)
                };
                table.Controls.Add(lbl, 0, row);
                table.SetColumnSpan(lbl, 2);
                row++;
            }

            ComboBox AddCombo(string label, EventHandler? onChange = null)
            {
                table.Controls.Add(MakeLabel(label), 0, row);
                var cmb = MakeCombo();
                if (onChange != null)
                    cmb.SelectedIndexChanged += onChange;
                table.Controls.Add(cmb, 1, row);
                row++;
                return cmb;
            }

            CheckBox AddCheck(string label, EventHandler? onChange = null)
            {
                table.Controls.Add(MakeLabel(label), 0, row);
                var chk = new CheckBox
                {
                    ForeColor = _labelColor,
                    Font = new Font("Segoe UI", 9.75f),
                    AutoSize = true,
                    Margin = new Padding(0, 6, 0, 6)
                };
                if (onChange != null)
                    chk.CheckedChanged += onChange;
                table.Controls.Add(chk, 1, row);
                row++;
                return chk;
            }

            Section("Preset");
            _cmbPreset = AddCombo("Graphics Preset", OnPresetChanged);
            FillEnum(_cmbPreset, Enum.GetValues<GraphicsPreset>());

            Section("Display");
            _cmbResolution = AddCombo("Resolution", OnFieldChanged);
            _chkFullscreen = AddCheck("Fullscreen", OnFieldChanged);
            _cmbAiScaling = AddCombo("AI Scaling", OnAiChanged);
            FillLabeled(_cmbAiScaling, Enum.GetValues<AiScalingMode>(), EngineSettingsStore.FormatAi);
            _cmbRenderScale = AddCombo("Render Resolution", OnFieldChanged);
            foreach (float s in EngineSettingsStore.RenderScalePresets)
                _cmbRenderScale.Items.Add(EngineSettingsStore.FormatRenderScale(s));

            Section("Graphics Quality");
            _cmbTexture = AddCombo("Texture Quality", OnFieldChanged);
            FillEnum(_cmbTexture, Enum.GetValues<TextureQuality>());
            _cmbShader = AddCombo("Shader Quality", OnFieldChanged);
            FillEnum(_cmbShader, Enum.GetValues<ShaderQuality>());
            _cmbShadow = AddCombo("Shadow Quality", OnFieldChanged);
            FillEnum(_cmbShadow, Enum.GetValues<ShadowQuality>());

            Section("Anti-Aliasing");
            _cmbSceneAa = AddCombo("3D Anti-Aliasing", OnFieldChanged);
            FillLabeled(_cmbSceneAa, Enum.GetValues<AntiAliasingQuality>(), EngineSettingsStore.FormatAa);
            _cmbGuiAa = AddCombo("GUI Anti-Aliasing", OnFieldChanged);
            FillLabeled(_cmbGuiAa, Enum.GetValues<AntiAliasingQuality>(), EngineSettingsStore.FormatAa);

            Section("Post Processing");
            _cmbBloom = AddCombo("Bloom", OnFieldChanged);
            FillLabeled(_cmbBloom, Enum.GetValues<PostEffectQuality>(), EngineSettingsStore.FormatPost);
            _cmbLensFlare = AddCombo("Lens Flare", OnFieldChanged);
            FillLabeled(_cmbLensFlare, Enum.GetValues<PostEffectQuality>(), EngineSettingsStore.FormatPost);
            _cmbVolumetric = AddCombo("Volumetric Lighting", OnFieldChanged);
            _cmbVolumetric.Items.AddRange(new object[] { "On", "Off" });
        }

        private Label MakeLabel(string text) => new()
        {
            Text = text,
            ForeColor = _labelColor,
            Font = new Font("Segoe UI", 9.75f),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 8, 8, 8)
        };

        private ComboBox MakeCombo() => new()
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = _comboBack,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.75f),
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 4)
        };

        private static Button MakeButton(string text, Color back) => new()
        {
            Text = text,
            BackColor = back,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI Semibold", 9.75f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Height = 36
        };

        private static void FillEnum<T>(ComboBox cmb, T[] values) where T : struct, Enum
        {
            cmb.Items.Clear();
            foreach (T v in values)
                cmb.Items.Add(v.ToString());
        }

        private static void FillLabeled<T>(ComboBox cmb, T[] values, Func<T, string> format) where T : struct, Enum
        {
            cmb.Items.Clear();
            foreach (T v in values)
                cmb.Items.Add(format(v));
        }

        private void PopulateResolutions()
        {
            var resolutions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (w, h) in EngineSettingsStore.ResolutionPresets)
                resolutions.Add($"{w}x{h}");

            DEVMODE dm = new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            try
            {
                for (int i = 0; EnumDisplaySettings(null, i, ref dm); i++)
                {
                    if (dm.dmPelsWidth >= 1024 && dm.dmPelsHeight >= 720)
                        resolutions.Add($"{dm.dmPelsWidth}x{dm.dmPelsHeight}");
                }
            }
            catch { /* keep presets */ }

            var sorted = resolutions
                .Select(r =>
                {
                    string[] p = r.Split('x');
                    return new { W = int.Parse(p[0]), H = int.Parse(p[1]), Raw = r };
                })
                .OrderByDescending(r => r.W).ThenByDescending(r => r.H)
                .Select(r => r.Raw)
                .ToList();

            _cmbResolution.Items.Clear();
            foreach (string r in sorted)
                _cmbResolution.Items.Add(r);
        }

        private void BindFromData()
        {
            _suppressUi = true;
            try
            {
                SelectEnum(_cmbPreset, _data.GraphicsPreset);
                string res = $"{_data.ResolutionWidth}x{_data.ResolutionHeight}";
                int resIdx = _cmbResolution.Items.IndexOf(res);
                if (resIdx < 0)
                {
                    _cmbResolution.Items.Insert(0, res);
                    resIdx = 0;
                }
                _cmbResolution.SelectedIndex = resIdx;
                _chkFullscreen.Checked = _data.Fullscreen;
                SelectLabeled(_cmbAiScaling, Enum.GetValues<AiScalingMode>(), _data.AiScaling, EngineSettingsStore.FormatAi);
                SelectNearestRenderScale(_data.RenderScale);
                SelectEnum(_cmbTexture, _data.TextureQuality);
                SelectEnum(_cmbShader, _data.ShaderQuality);
                SelectEnum(_cmbShadow, _data.ShadowQuality);
                SelectLabeled(_cmbSceneAa, Enum.GetValues<AntiAliasingQuality>(), _data.SceneAntiAliasing, EngineSettingsStore.FormatAa);
                SelectLabeled(_cmbGuiAa, Enum.GetValues<AntiAliasingQuality>(), _data.GuiAntiAliasing, EngineSettingsStore.FormatAa);
                SelectLabeled(_cmbBloom, Enum.GetValues<PostEffectQuality>(), _data.BloomQuality, EngineSettingsStore.FormatPost);
                SelectLabeled(_cmbLensFlare, Enum.GetValues<PostEffectQuality>(), _data.LensFlareQuality, EngineSettingsStore.FormatPost);
                _cmbVolumetric.SelectedIndex = _data.VolumetricLighting ? 0 : 1;
            }
            finally
            {
                _suppressUi = false;
            }
        }

        private static void SelectEnum<T>(ComboBox cmb, T value) where T : struct, Enum
        {
            int idx = Array.IndexOf(Enum.GetValues<T>(), value);
            if (idx >= 0 && idx < cmb.Items.Count)
                cmb.SelectedIndex = idx;
            else if (cmb.Items.Count > 0)
                cmb.SelectedIndex = 0;
        }

        private static void SelectLabeled<T>(ComboBox cmb, T[] values, T value, Func<T, string> format) where T : struct, Enum
        {
            string want = format(value);
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                if (string.Equals(cmb.Items[i]?.ToString(), want, StringComparison.Ordinal))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0)
                cmb.SelectedIndex = 0;
        }

        private void SelectNearestRenderScale(float scale)
        {
            int best = 0;
            float bestDiff = float.MaxValue;
            for (int i = 0; i < EngineSettingsStore.RenderScalePresets.Length; i++)
            {
                float d = Math.Abs(EngineSettingsStore.RenderScalePresets[i] - scale);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            if (best < _cmbRenderScale.Items.Count)
                _cmbRenderScale.SelectedIndex = best;
        }

        private void OnPresetChanged(object? sender, EventArgs e)
        {
            if (_suppressUi) return;
            if (_cmbPreset.SelectedIndex < 0) return;
            var preset = Enum.GetValues<GraphicsPreset>()[_cmbPreset.SelectedIndex];
            EngineSettingsStore.ApplyPreset(_data, preset);
            BindFromData();
            RefreshRenderScaleEnabled();
        }

        private void OnAiChanged(object? sender, EventArgs e)
        {
            if (_suppressUi) return;
            PullIntoData();
            RefreshRenderScaleEnabled();
            MarkCustomIfNeeded();
        }

        private void OnFieldChanged(object? sender, EventArgs e)
        {
            if (_suppressUi) return;
            PullIntoData();
            MarkCustomIfNeeded();
        }

        private void RefreshRenderScaleEnabled()
        {
            bool aiOn = _data.AiScaling != AiScalingMode.None;
            _cmbRenderScale.Enabled = aiOn;
        }

        private void MarkCustomIfNeeded()
        {
            if (_data.GraphicsPreset != GraphicsPreset.Custom
                && !EngineSettingsStore.MatchesPreset(_data, _data.GraphicsPreset))
            {
                _data.GraphicsPreset = GraphicsPreset.Custom;
                _suppressUi = true;
                SelectEnum(_cmbPreset, GraphicsPreset.Custom);
                _suppressUi = false;
            }
        }

        private void PullIntoData()
        {
            if (_cmbPreset.SelectedIndex >= 0)
                _data.GraphicsPreset = Enum.GetValues<GraphicsPreset>()[_cmbPreset.SelectedIndex];

            string res = _cmbResolution.SelectedItem?.ToString() ?? "1920x1080";
            string[] parts = res.Split('x');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int w)
                && int.TryParse(parts[1], out int h))
            {
                _data.ResolutionWidth = Math.Max(320, w);
                _data.ResolutionHeight = Math.Max(240, h);
            }

            _data.Fullscreen = _chkFullscreen.Checked;

            if (_cmbAiScaling.SelectedIndex >= 0)
                _data.AiScaling = Enum.GetValues<AiScalingMode>()[_cmbAiScaling.SelectedIndex];
            if (_cmbRenderScale.SelectedIndex >= 0
                && _cmbRenderScale.SelectedIndex < EngineSettingsStore.RenderScalePresets.Length)
                _data.RenderScale = EngineSettingsStore.RenderScalePresets[_cmbRenderScale.SelectedIndex];

            if (_cmbTexture.SelectedIndex >= 0)
                _data.TextureQuality = Enum.GetValues<TextureQuality>()[_cmbTexture.SelectedIndex];
            if (_cmbShader.SelectedIndex >= 0)
                _data.ShaderQuality = Enum.GetValues<ShaderQuality>()[_cmbShader.SelectedIndex];
            if (_cmbShadow.SelectedIndex >= 0)
                _data.ShadowQuality = Enum.GetValues<ShadowQuality>()[_cmbShadow.SelectedIndex];
            if (_cmbSceneAa.SelectedIndex >= 0)
                _data.SceneAntiAliasing = Enum.GetValues<AntiAliasingQuality>()[_cmbSceneAa.SelectedIndex];
            if (_cmbGuiAa.SelectedIndex >= 0)
                _data.GuiAntiAliasing = Enum.GetValues<AntiAliasingQuality>()[_cmbGuiAa.SelectedIndex];
            if (_cmbBloom.SelectedIndex >= 0)
                _data.BloomQuality = Enum.GetValues<PostEffectQuality>()[_cmbBloom.SelectedIndex];
            if (_cmbLensFlare.SelectedIndex >= 0)
                _data.LensFlareQuality = Enum.GetValues<PostEffectQuality>()[_cmbLensFlare.SelectedIndex];
            if (_cmbVolumetric.SelectedIndex >= 0)
                _data.VolumetricLighting = _cmbVolumetric.SelectedIndex == 0;
        }

        private void SaveToDisk()
        {
            PullIntoData();
            MarkCustomIfNeeded();
            EngineSettingsStore.Save(_gameFolder, _data);
        }

        private void RunGame()
        {
            SaveToDisk();

            string currentDir = AppDomain.CurrentDomain.BaseDirectory;
            string launcherPath = "";
            foreach (string exe in Directory.GetFiles(currentDir, "*.exe"))
            {
                string name = Path.GetFileName(exe);
                if (!name.Equals("Settings.exe", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("Settings.IntelliPlay.exe", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("vshost", StringComparison.OrdinalIgnoreCase))
                {
                    launcherPath = exe;
                    break;
                }
            }

            if (string.IsNullOrEmpty(launcherPath) || !File.Exists(launcherPath))
            {
                MessageBox.Show(this,
                    "Could not find the game launcher executable beside Settings.exe.",
                    "Launcher Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = launcherPath,
                    WorkingDirectory = currentDir,
                    UseShellExecute = true
                });
                Application.Exit();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    $"Failed to launch '{Path.GetFileName(launcherPath)}':\n{ex.Message}",
                    "Launch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
