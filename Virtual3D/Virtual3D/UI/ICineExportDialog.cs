using System;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.Video;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>Settings and progress UI for exporting a cinematic to MP4.</summary>
    public class ICineExportDialog : IWindow
    {
        /// <summary>Opened on demand from the cinematic editor; never restore from dock layout.</summary>
        public override bool PersistInLayout => false;

        public Action<CineExportSettings>? OnBeginExport { get; set; }

        public Action? OnCancelExport { get; set; }

        private readonly CineExportSettings _settings = new();
        private TextLabel _lblGpuAccel = null!;
        private EnumSelector _resolutionSelector = null!;
        private EnumSelector _encoderSelector = null!;
        private EnumSelector _qualitySelector = null!;
        private NumberInput _txtWidth = null!;
        private NumberInput _txtHeight = null!;
        private NumberInput _txtFrameRate = null!;
        private IHBox _customSizeRow = null!;
        private TextLabel _lblStatus = null!;
        private IProgressBar _progressBar = null!;
        private IButton _btnExport = null!;
        private IButton _btnCancel = null!;

        public ICineExportDialog()
        {
            Title = Loc.T("Export Cinematic to Video");
            ShowCloseButton = true;
            IsResizable = false;
            Size = new Vector2(420, 390);
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1f);

            var root = new IVBox
            {
                Padding = new Vector4(15, 12, 15, 15),
                Interval = 10,
                AutoSizeChildren = false
            };
            root.Size = new Vector2(390, 360);

            _lblGpuAccel = new TextLabel
            {
                Text = Loc.T("GPU Accel: No"),
                Size = new Vector2(390, 22),
                TextScale = 0.72f
            };
            root.AddChild(_lblGpuAccel);
            RefreshGpuAccelStatus();

            root.AddChild(CreateEnumRow(Loc.T("Resolution"), out _resolutionSelector, typeof(CineExportResolutionPreset), CineExportResolutionPreset.Hd1080));
            _resolutionSelector.OnValueChanged = _ => SyncCustomSizeVisibility();

            _customSizeRow = new IHBox { Size = new Vector2(390, 24), Interval = 10, AutoSizeChildren = false };
            _customSizeRow.AddChild(new TextLabel { Text = Loc.T("Custom Size"), Size = new Vector2(110, 24), TextScale = 0.7f });
            _txtWidth = new NumberInput { Text = "1920", Size = new Vector2(90, 24), TextScale = 0.75f, DefaultValue = 1920, Min = 320, Max = 7680 };
            _customSizeRow.AddChild(_txtWidth);
            _customSizeRow.AddChild(new TextLabel { Text = "×", Size = new Vector2(16, 24), TextScale = 0.7f });
            _txtHeight = new NumberInput { Text = "1080", Size = new Vector2(90, 24), TextScale = 0.75f, DefaultValue = 1080, Min = 240, Max = 4320 };
            _customSizeRow.AddChild(_txtHeight);
            root.AddChild(_customSizeRow);

            _txtFrameRate = AddNumericField(root, Loc.T("Frame Rate"), 30, 1, 120);
            root.AddChild(CreateEnumRow(Loc.T("Output Encoder"), out _encoderSelector, typeof(CineExportEncoderType), CineExportEncoderType.CpuH264));
            root.AddChild(CreateEnumRow(Loc.T("Quality"), out _qualitySelector, typeof(CineExportQualityPreset), CineExportQualityPreset.Medium));

            _lblStatus = new TextLabel
            {
                Text = Loc.T("Render the cinematic offline at the chosen resolution and encode MP4 with FFmpeg."),
                Size = new Vector2(390, 36),
                TextScale = 0.65f,
                WordWrap = true
            };
            root.AddChild(_lblStatus);

            _progressBar = new IProgressBar { Size = new Vector2(390, 8), Progress = 0f, IsVisible = false };
            root.AddChild(_progressBar);

            var btnRow = new IHBox { Size = new Vector2(390, 30), Interval = 10, AutoSizeChildren = false };
            btnRow.AddChild(new UIControl { Size = new Vector2(160, 1) });
            _btnCancel = new IButton { Text = Loc.T("Cancel"), Size = new Vector2(100, 26) };
            _btnCancel.OnClick = () =>
            {
                if (_progressBar.IsVisible)
                    OnCancelExport?.Invoke();
                CloseWindow();
            };
            _btnExport = new IButton { Text = Loc.T("Export"), Size = new Vector2(110, 26), Color = new Vector4(0.2f, 0.45f, 0.85f, 1f) };
            _btnExport.OnClick = BeginExport;
            btnRow.AddChild(_btnCancel);
            btnRow.AddChild(_btnExport);
            root.AddChild(btnRow);

            AddChild(root);
            SyncCustomSizeVisibility();
        }

        public void RefreshGpuAccelStatus()
        {
            CineExportGpuProbe.EnsureProbed();
            bool yes = CineExportGpuProbe.GpuAccelerationAvailable;
            _lblGpuAccel.Text = yes ? Loc.T("GPU Accel: Yes") : Loc.T("GPU Accel: No");
            _lblGpuAccel.TextColor = yes
                ? new Vector4(0.45f, 0.95f, 0.55f, 1f)
                : new Vector4(0.95f, 0.65f, 0.35f, 1f);
        }

        public void ResetProgress()
        {
            RefreshGpuAccelStatus();
            _progressBar.Progress = 0f;
            _progressBar.IsVisible = false;
            _lblStatus.Text = Loc.T("Render the cinematic offline at the chosen resolution and encode MP4 with FFmpeg.");
            SetBusy(false);
        }

        public void ReportProgress(float progress, string status)
        {
            _progressBar.IsVisible = true;
            _progressBar.Progress = Math.Clamp(progress, 0f, 1f);
            _lblStatus.Text = status;
        }

        public void SetBusy(bool busy)
        {
            _btnExport.IsEnabled = !busy;
            _resolutionSelector.IsEnabled = !busy;
            _encoderSelector.IsEnabled = !busy;
            _qualitySelector.IsEnabled = !busy;
            _txtWidth.IsEnabled = !busy;
            _txtHeight.IsEnabled = !busy;
            _txtFrameRate.IsEnabled = !busy;
        }

        private void BeginExport()
        {
            if (!TryReadSettings(out var settings))
                return;

            SetBusy(true);
            _progressBar.IsVisible = true;
            _progressBar.Progress = 0f;
            _lblStatus.Text = Loc.T("Preparing export…");

            if (settings.WillFallbackFromGpu())
                _lblStatus.Text = Loc.T("GPU encoder unavailable — falling back to CPU for this export.");

            OnBeginExport?.Invoke(settings);
        }

        private bool TryReadSettings(out CineExportSettings settings)
        {
            settings = _settings;
            settings.ResolutionPreset = (CineExportResolutionPreset)(_resolutionSelector.SelectedValue ?? CineExportResolutionPreset.Hd1080);
            settings.EncoderType = (CineExportEncoderType)(_encoderSelector.SelectedValue ?? CineExportEncoderType.CpuH264);
            settings.Quality = (CineExportQualityPreset)(_qualitySelector.SelectedValue ?? CineExportQualityPreset.Medium);

            if (!float.TryParse(_txtFrameRate.Text, out float fps))
            {
                _lblStatus.Text = Loc.T("Invalid frame rate.");
                return false;
            }
            settings.FrameRate = (int)Math.Clamp(fps, 1, 120);

            if (settings.ResolutionPreset == CineExportResolutionPreset.Custom)
            {
                if (!float.TryParse(_txtWidth.Text, out float w) || !float.TryParse(_txtHeight.Text, out float h))
                {
                    _lblStatus.Text = Loc.T("Invalid custom resolution.");
                    return false;
                }
                settings.CustomWidth = (int)w;
                settings.CustomHeight = (int)h;
            }

            return true;
        }

        private void SyncCustomSizeVisibility()
        {
            bool custom = _resolutionSelector.SelectedValue is CineExportResolutionPreset p && p == CineExportResolutionPreset.Custom;
            _customSizeRow.IsVisible = custom;
            _customSizeRow.IsEnabled = custom;
        }

        private static IHBox CreateEnumRow(string label, out EnumSelector selector, Type enumType, object defaultValue)
        {
            var row = new IHBox { Size = new Vector2(390, 24), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(110, 24), TextScale = 0.7f });
            selector = new EnumSelector(enumType)
            {
                Size = new Vector2(260, 24),
                SelectedValue = defaultValue,
                ShowTypePrefix = false
            };
            row.AddChild(selector);
            return row;
        }

        private static NumberInput AddNumericField(IVBox root, string label, float defaultValue, float min, float max)
        {
            var row = new IHBox { Size = new Vector2(390, 24), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(110, 24), TextScale = 0.7f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString("0.###"),
                Size = new Vector2(130, 24),
                TextScale = 0.75f,
                DefaultValue = defaultValue,
                Min = min,
                Max = max
            };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}
