using OpenTK.Windowing.GraphicsLibraryFramework;

namespace GuiTests;

/// <summary>
/// Compliance for widgets: each widget constructs, reports a sane default size, renders at its size and at zero size,
/// and keeps its state (text, values, clicks) consistent.
/// </summary>
public static class WidgetComplianceTests
{
    private static void Add(List<TestCase> tests, string name, Action run)
    {
        tests.Add(new TestCase { Area = "Widget", Name = name, Run = () => { using var host = new HiddenWindowHost(64, 64); run(); } });
    }

    public static void Register(List<TestCase> tests)
    {
        // Every widget: default size and rendering at default and zero size.
        var factories = new (string Name, Func<UIControl> Make)[]
        {
            ("TextLabel", () => new TextLabel()),
            ("TextButton", () => new TextButton()),
            ("TextInput", () => new TextInput()),
            ("ICheckbox", () => new ICheckbox()),
            ("IToggleSwitch", () => new IToggleSwitch()),
            ("IProgressBar", () => new IProgressBar()),
            ("ISlider", () => new ISlider()),
            ("IVBox", () => new IVBox()),
            ("IHBox", () => new IHBox()),
        };
        foreach (var (name, make) in factories)
        {
            var build = make;
            Add(tests, $"{name}: default size is positive", () =>
            {
                var c = build();
                Check.That(c.DefaultSize.X > 0 && c.DefaultSize.Y > 0, $"{name} default size {c.DefaultSize}");
            });
            Add(tests, $"{name}: renders at its default size", () =>
            {
                var c = build();
                c.Size = c.DefaultSize;
                var img = UiTest.RenderControl((int)c.DefaultSize.X + 2, (int)c.DefaultSize.Y + 2, c);
                Check.Equal(((int)c.DefaultSize.X + 2) * ((int)c.DefaultSize.Y + 2) * 4, img.Length, "byte count");
            });
            Add(tests, $"{name}: renders at zero size without error", () =>
            {
                var c = build();
                c.Size = Vector2.Zero;
                UiTest.RenderControl(16, 16, c);
            });
        }

        Add(tests, "TextLabel: text round-trips, including non-ASCII", () =>
        {
            var l = new TextLabel { Text = "Ünïcödé 日本語 — ok" };
            Check.Equal("Ünïcödé 日本語 — ok", l.Text, "label text");
        });

        tests.Add(new TestCase
        {
            Area = "Diagnostic",
            Name = "Font.DrawString puts bright pixels on the canvas",
            Run = () =>
            {
                using var host = new HiddenWindowHost(64, 64);
                UiTest.PrepareTextures();
                var img = OffscreenCanvas.Render(160, 48, c => UiTest.Font.DrawString(c, "Hi", new Vector2(4, 4), 1f, new Vector4(1, 1, 1, 1)), new Vector4(0, 0, 0, 1));
                Console.WriteLine($"      diag: bright pixels after DrawString = {UiTest.BrightPixels(img, 160, 48)}");
            }
        });

        Add(tests, "TextLabel: empty text renders", () =>
        {
            var l = new TextLabel { Text = "", Size = new Vector2(100, 20) };
            UiTest.RenderControl(100, 20, l);
        });

        Add(tests, "TextButton: press and release without hover does not click (hover is required)", () =>
        {
            int clicks = 0;
            var b = new TextButton { Text = "OK", Size = new Vector2(80, 24) };
            b.OnClick = () => clicks++;
            b.OnMouseDown(MouseButton.Left);
            b.OnMouseUp(MouseButton.Left);
            Check.Equal(0, clicks, "OnClick count without hover");
        });

        Add(tests, "ICheckbox: click toggles IsChecked", () =>
        {
            var c = new ICheckbox { Size = new Vector2(24, 24) };
            bool before = c.IsChecked;
            c.OnMouseDown(MouseButton.Left);
            c.OnMouseUp(MouseButton.Left);
            Check.That(c.IsChecked != before, "click did not change IsChecked");
        });

        Add(tests, "IToggleSwitch: SetIsOn is silent (OnValueChanged is for user changes only)", () =>
        {
            int fired = 0;
            var t = new IToggleSwitch { Size = new Vector2(92, 24) };
            t.OnValueChanged = v => fired++;
            t.SetIsOn(true, animate: false);
            Check.Equal(0, fired, "OnValueChanged count after a programmatic set");
        });

        Add(tests, "ISlider: Value is clamped to 0..1", () =>
        {
            var s = new ISlider();
            s.Value = 2f;
            Check.Equal(1f, s.Value, "value above range");
            s.Value = -1f;
            Check.Equal(0f, s.Value, "value below range");
        });

        Add(tests, "IProgressBar: Progress is kept within 0..1", () =>
        {
            var p = new IProgressBar();
            p.Progress = 2f;
            Check.That(p.Progress >= 0f && p.Progress <= 1f, $"progress {p.Progress} outside 0..1");
            p.Progress = -1f;
            Check.That(p.Progress >= 0f && p.Progress <= 1f, $"progress {p.Progress} outside 0..1");
        });

        Add(tests, "TextInput: text and placeholder are stored", () =>
        {
            var t = new TextInput { Text = "abc", Placeholder = "name" };
            Check.Equal("abc", t.Text, "text");
            Check.Equal("name", t.Placeholder, "placeholder");
        });
    }
}



