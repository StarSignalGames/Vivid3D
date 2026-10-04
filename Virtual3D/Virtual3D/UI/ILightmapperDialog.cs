using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using System;
using System.Threading.Tasks;

namespace VirtualEditor.UI
{
    public class ILightmapperDialog : IWindow
    {
        public Action<LightmapperQuality, bool>? OnCreate { get; set; }

        private EnumSelector _qualitySelector;
        private ICheckbox _chkGlobalIllum;
        private ICheckbox _chkShadows;
        private ICheckbox _chkNormalMaps;
        private NumberInput _txtShadowSamples;
        private NumberInput _txtTexelDensity;
        private NumberInput _txtGiBounces;
        private NumberInput _txtGiSamples;
        private NumberInput _txtGiIntensity;

        private TextLabel _lblStatus;
        private IButton _btnCreate;
        private IButton _btnCancel;

        public ILightmapperDialog()
        {
            Title = Loc.T("Lightmapper");
            ShowCloseButton = true;
            IsResizable = false;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);

            var root = new IVBox
            {
                Padding = new Vector4(15, 15, 15, 15),
                Interval = 10,
                AutoSizeChildren = false,
                StretchWidth = true
            };

            var qualityRow = CreateFieldRow(24);
            qualityRow.AddChild(new TextLabel { Text = Loc.T("Quality"), Size = new Vector2(110, 24), TextScale = 0.7f });
            _qualitySelector = new EnumSelector(typeof(LightmapperQuality))
            {
                Size = new Vector2(0, 24),
                SelectedValue = LightmapperQuality.Mid,
                ShowTypePrefix = false
            };
            qualityRow.AddChild(_qualitySelector);
            root.AddChild(qualityRow);

            var shadowRow = new IHBox { Size = new Vector2(0, 24), Interval = 10, AutoSizeChildren = false };
            _chkShadows = new ICheckbox
            {
                Text = Loc.T("Enable Shadows"),
                Size = new Vector2(200, 24),
                IsChecked = true,
                TextScale = 0.7f
            };
            shadowRow.AddChild(_chkShadows);
            root.AddChild(shadowRow);

            _txtShadowSamples = AddNumericField(root, Loc.T("Shadow Samples"), 16, 1, 256);
            // Optional boost. Large meshes auto-chunk to fit ~2 atlas pages at quality tpu.
            _txtTexelDensity = AddNumericField(root, Loc.T("Texel Density"), 1.0f, 1.0f, 4.0f);
            root.AddChild(new TextLabel
            {
                Text = Loc.T("Bakes IsStatic meshes only — leave Density at 1 (one atlas / mesh)"),
                Size = new Vector2(0, 18),
                TextScale = 0.55f,
                LabelTextStyle = LabelTextStyle.Hint
            });

            var giRow = new IHBox { Size = new Vector2(0, 24), Interval = 10, AutoSizeChildren = false };
            _chkGlobalIllum = new ICheckbox
            {
                Text = Loc.T("Enable Global Illumination"),
                Size = new Vector2(220, 24),
                IsChecked = true,
                TextScale = 0.7f
            };
            giRow.AddChild(_chkGlobalIllum);
            root.AddChild(giRow);

            _txtGiBounces = AddNumericField(root, Loc.T("GI Bounces"), 1, 0, 8);
            _txtGiSamples = AddNumericField(root, Loc.T("GI Samples"), 64, 1, 1024);
            _txtGiIntensity = AddNumericField(root, Loc.T("GI Intensity"), 1.0f, 0.0f, 10.0f);

            var normalMapRow = new IHBox { Size = new Vector2(0, 24), Interval = 10, AutoSizeChildren = false };
            _chkNormalMaps = new ICheckbox
            {
                Text = Loc.T("Enable Normal Mapping"),
                Size = new Vector2(220, 24),
                IsChecked = true,
                TextScale = 0.7f
            };
            normalMapRow.AddChild(_chkNormalMaps);
            root.AddChild(normalMapRow);

            _lblStatus = new TextLabel { Text = Loc.T("Idle"), Size = new Vector2(0, 20), TextScale = 0.65f };
            root.AddChild(_lblStatus);

            var btnRow = new IHBox { Interval = 10, Size = new Vector2(0, 26), AutoSizeChildren = false, HorizontalAlignment = HAlignment.Center };
            _btnCancel = new IButton { Text = Loc.T("Close"), Size = new Vector2(100, 26) };
            _btnCancel.OnClick = CloseWindow;
            _btnCreate = new IButton { Text = Loc.T("Bake"), Size = new Vector2(100, 26), Color = new Vector4(0.2f, 0.4f, 0.8f, 1.0f) };
            _btnCreate.OnClick = StartBake;
            btnRow.AddChild(_btnCancel);
            btnRow.AddChild(_btnCreate);
            root.AddChild(btnRow);

            AddChild(root);

            float contentHeight = root.GetContentHeight();
            Size = new Vector2(320, TitleBarHeight + contentHeight + 4);
            DisableScrollbar = true;
        }

        private static IHBox CreateFieldRow(float height)
        {
            return new IHBox
            {
                Size = new Vector2(0, height),
                Interval = 10,
                AutoSizeChildren = false,
                StretchLastChild = true
            };
        }

        private NumberInput AddNumericField(IVBox root, string label, float defaultValue, float min, float max)
        {
            var row = CreateFieldRow(22);
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(110, 22), TextScale = 0.7f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString(),
                Size = new Vector2(0, 22),
                TextScale = 0.75f,
                DefaultValue = defaultValue,
                Min = min,
                Max = max
            };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private void StartBake()
        {
            var quality = (LightmapperQuality)_qualitySelector.SelectedValue;
            bool useGI = _chkGlobalIllum.IsChecked;
            bool enableShadows = _chkShadows.IsChecked;
            bool useNormalMaps = _chkNormalMaps.IsChecked;
            int shadowSamples = (int)_txtShadowSamples.DefaultValue;
            float texelDensity = _txtTexelDensity.DefaultValue;
            int giBounces = (int)_txtGiBounces.DefaultValue;
            int giSamples = (int)_txtGiSamples.DefaultValue;
            float giIntensity = _txtGiIntensity.DefaultValue;

            float.TryParse(_txtShadowSamples.Text, out float sS);
            float.TryParse(_txtTexelDensity.Text, out float tD);
            float.TryParse(_txtGiBounces.Text, out float gB);
            float.TryParse(_txtGiSamples.Text, out float gS);
            float.TryParse(_txtGiIntensity.Text, out float gI);

            shadowSamples = (int)sS;
            texelDensity = tD > 0f ? tD : texelDensity;
            giBounces = (int)gB;
            giSamples = (int)gS;
            giIntensity = gI;

            _btnCreate.IsEnabled = false;
            _btnCancel.IsEnabled = false;
            _lblStatus.Text = Loc.T("Baking… (see status bar)");

            var mapper = new NGLightMapper();
            var graph = EditorGlobals.CurrentGraph;
            if (graph != null)
            {
                Virtual3D.Core.EngineDiagnostics.Log(
                    $"[Lightmapper] Start baking: Quality={quality}, GI={useGI}, TexelDensity={texelDensity:F1}",
                    0.55f, 0.9f, 0.65f);
                OnCreate?.Invoke(quality, useGI);
                string lastStatus = "";
                Task.Run(async () =>
                {
                    try
                    {
                        await mapper.BakeSceneAsync(
                            graph,
                            quality,
                            useGI,
                            shadowSamples,
                            enableShadows,
                            giBounces,
                            giSamples,
                            giIntensity,
                            useNormalMaps,
                            (progress, status) =>
                            {
                                lastStatus = status ?? "";
                                // Progress lives on the editor jobs status bar.
                                if (lastStatus.StartsWith("Error", StringComparison.Ordinal))
                                    _lblStatus.Text = lastStatus;
                            },
                            texelDensity);
                        if (lastStatus.StartsWith("Error", StringComparison.Ordinal))
                            _lblStatus.Text = lastStatus;
                        else if (lastStatus.StartsWith("Baking completed", StringComparison.Ordinal)
                                 || lastStatus.StartsWith("Done", StringComparison.Ordinal))
                            _lblStatus.Text = Loc.T("Done");
                        else if (!string.IsNullOrEmpty(lastStatus))
                            _lblStatus.Text = lastStatus;
                        else
                            _lblStatus.Text = Loc.T("Done");
                    }
                    catch (Exception ex)
                    {
                        _lblStatus.Text = Loc.T("Error") + ": " + ex.Message;
                    }
                    finally
                    {
                        _btnCreate.IsEnabled = true;
                        _btnCancel.IsEnabled = true;
                    }
                });
            }
            else
            {
                _lblStatus.Text = Loc.T("Error: No active scene or graph found");
                _btnCreate.IsEnabled = true;
                _btnCancel.IsEnabled = true;
            }
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}
