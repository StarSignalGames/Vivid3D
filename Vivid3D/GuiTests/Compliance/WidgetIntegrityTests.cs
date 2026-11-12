namespace GuiTests;

/// <summary>
/// Integrity for widgets: each visible state is rendered into a canvas, checked at the pixels that must differ,
/// and saved as a screenshot for review.
/// </summary>
public static class WidgetIntegrityTests
{
    private static void Shot(List<TestCase> tests, string name, string slug, Func<byte[]> render, Action<byte[]>? check = null)
    {
        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = name,
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                var img = render();
                ScreenshotSink.SaveBgra(slug, img, 160, 48);
                check?.Invoke(img);
            }
        });
    }

    /// <summary>Bright pixels in the left half and the right half of a canvas.</summary>
    private static (int Left, int Right) HalfBright(byte[] img, int w, int h)
    {
        int left = 0, right = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var p = OffscreenCanvas.Pixel(img, w, x, y);
                if (p.R + p.G + p.B > 180)
                {
                    if (x < w / 2) left++; else right++;
                }
            }
        return (left, right);
    }

    /// <summary>Pixels within a tolerance of one colour.</summary>
    private static int CountColour(byte[] img, int w, int h, int r, int g, int b, int tol)
        => PixelCheck.Count(img, w, h, r, g, b, tol);

    public static void Register(List<TestCase> tests)
    {
        var size = new Vector2(160, 48);

        Shot(tests, "TextLabel: left and right alignment place the text on opposite sides", "gui_label_left",
            () => UiTest.RenderControl(160, 48, new TextLabel { Text = "Hello", Size = size, HorizontalAlignment = UIAlignment.Left }),
            img => { var (l, r) = HalfBright(img, 160, 48); Check.That(l > r * 3 && l > 0, $"left-aligned text: left {l}, right {r}"); });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "TextLabel: right alignment moves the text to the right half",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                var img = UiTest.RenderControl(160, 48, new TextLabel { Text = "Hello", Size = size, HorizontalAlignment = UIAlignment.Right });
                ScreenshotSink.SaveBgra("gui_label_right", img, 160, 48);
                var (l, r) = HalfBright(img, 160, 48);
                Check.That(r > l * 3 && r > 0, $"right-aligned text: left {l}, right {r}");
            }
        });

        Shot(tests, "TextButton: renders visible content", "gui_button",
            () => UiTest.RenderControl(160, 48, new TextButton { Text = "Play", Size = size }),
            img => Check.That(UiTest.BrightPixels(img, 160, 48) > 0, "button drew nothing"));

        Shot(tests, "TextInput: text makes the field differ from an empty field", "gui_input_text",
            () => UiTest.RenderControl(160, 48, new TextInput { Text = "typed", Size = size }),
            img =>
            {
                var empty = UiTest.RenderControl(160, 48, new TextInput { Text = "", Size = size });
                Check.That(UiTest.Differs(img, empty), "text did not change the field");
            });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "IProgressBar: fill width follows Progress (half against full)",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                var half = new IProgressBar { Size = size, SmoothAnimation = false, ShowPercentage = false, Progress = 0.5f };
                var full = new IProgressBar { Size = size, SmoothAnimation = false, ShowPercentage = false, Progress = 1f };
                var a = UiTest.RenderControl(160, 48, half);
                var b = UiTest.RenderControl(160, 48, full);
                ScreenshotSink.SaveBgra("gui_progress_half", a, 160, 48);
                ScreenshotSink.SaveBgra("gui_progress_full", b, 160, 48);
                // FillColor is (0.2, 0.6, 1.0): roughly (51, 153, 255).
                int fa = CountColour(a, 160, 48, 51, 153, 255, 60);
                int fb = CountColour(b, 160, 48, 51, 153, 255, 60);
                Check.That(fb > 0 && fa > 0.35 * fb && fa < 0.65 * fb, $"half fill {fa} px, full fill {fb} px");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "ICheckbox: checked and unchecked look different",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                // The checkbox animates its check mark in OnUpdate, so one update runs before the first draw.
                var onBox = new ICheckbox { Size = new Vector2(24, 24), IsChecked = true };
                var offBox = new ICheckbox { Size = new Vector2(24, 24), IsChecked = false };
                onBox.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
                offBox.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
                var on = UiTest.RenderControl(160, 48, onBox);
                var off = UiTest.RenderControl(160, 48, offBox);
                ScreenshotSink.SaveBgra("gui_checkbox_on", on, 160, 48);
                ScreenshotSink.SaveBgra("gui_checkbox_off", off, 160, 48);
                Check.That(UiTest.Differs(on, off), "checked state did not change the drawing");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "IToggleSwitch: on and off look different",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                var on = new IToggleSwitch { Size = new Vector2(92, 24) };
                on.SetIsOn(true, animate: false);
                var off = new IToggleSwitch { Size = new Vector2(92, 24) };
                off.SetIsOn(false, animate: false);
                var a = UiTest.RenderControl(160, 48, on);
                var b = UiTest.RenderControl(160, 48, off);
                ScreenshotSink.SaveBgra("gui_toggle_on", a, 160, 48);
                ScreenshotSink.SaveBgra("gui_toggle_off", b, 160, 48);
                Check.That(UiTest.Differs(a, b), "on and off drew the same");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "ISlider: value 0 and value 1 put the knob at opposite ends",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(160, 48);
                var lo = new ISlider { Size = size, Value = 0f };
                var hi = new ISlider { Size = size, Value = 1f };
                var a = UiTest.RenderControl(160, 48, lo);
                var b = UiTest.RenderControl(160, 48, hi);
                ScreenshotSink.SaveBgra("gui_slider_min", a, 160, 48);
                ScreenshotSink.SaveBgra("gui_slider_max", b, 160, 48);
                var (la, ra) = HalfBright(a, 160, 48);
                var (lb, rb) = HalfBright(b, 160, 48);
                Check.That(UiTest.Differs(a, b), "min and max drew the same");
                Check.That(rb > lb || lb > ra, $"knob did not move right: min left/right {la}/{ra}, max {lb}/{rb}");
            }
        });
    }
}


