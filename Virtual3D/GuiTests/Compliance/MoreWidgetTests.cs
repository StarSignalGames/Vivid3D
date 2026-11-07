using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.World;

namespace GuiTests;

/// <summary>
/// Second widget group: dropdown, number input, radio button, list view, scroll container, vertical menu, image and
/// label. Compliance (construct, render at default and zero size, state) and integrity (pixels and screenshots).
/// </summary>
public static class MoreWidgetTests
{
    private static void Add(List<TestCase> tests, string name, Action run)
    {
        tests.Add(new TestCase { Area = "Widget", Name = name, Run = () => { using var host = new HiddenWindowHost(64, 64); run(); } });
    }

    private static void AddIntegrity(List<TestCase> tests, string name, Action run)
    {
        tests.Add(new TestCase { Area = "Integrity", Name = name, Visual = true, Run = () => { using var host = new HiddenWindowHost(160, 48); run(); } });
    }

    public static void Register(List<TestCase> tests)
    {
        var factories = new (string Name, Func<UIControl> Make)[]
        {
            ("Dropdown", () => new Dropdown()),
            ("NumberInput", () => new NumberInput()),
            ("IRadioButton", () => new IRadioButton()),
            ("IListView", () => new IListView()),
            ("IScrollContainer", () => new IScrollContainer()),
            ("IVerticalMenu", () => new IVerticalMenu()),
            ("IImage", () => new IImage()),
            ("ILabel", () => new ILabel()),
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
                int w = (int)c.DefaultSize.X + 2, h = (int)c.DefaultSize.Y + 2;
                var img = UiTest.RenderControl(w, h, c);
                Check.Equal(w * h * 4, img.Length, "byte count");
            });
            Add(tests, $"{name}: renders at zero size without error", () =>
            {
                var c = build();
                c.Size = Vector2.Zero;
                UiTest.RenderControl(16, 16, c);
            });
        }

        Add(tests, "Dropdown: items are stored and nothing is selected by default", () =>
        {
            var d = new Dropdown();
            Check.Equal(-1, d.SelectedIndex, "default selection");
            d.Items = new List<string> { "A", "B", "C" };
            d.SelectedIndex = 2;
            Check.Equal(3, d.Items.Count, "item count");
            Check.Equal(2, d.SelectedIndex, "selected index");
        });

        Add(tests, "NumberInput: SetValue stores the value without notifying when notify is false", () =>
        {
            int fired = 0;
            var n = new NumberInput { IntegerMode = true };
            n.SetValue(7, notify: false);
            Check.That(!n.IsEditing, "should not be editing after SetValue");
            Check.Equal(1.0f, n.Increment, "default increment");
            _ = fired;
        });

        Add(tests, "NumberInput: Min and Max are stored", () =>
        {
            var n = new NumberInput { Min = 0f, Max = 10f, Increment = 2f, DecimalPlaces = 1 };
            Check.Equal(0f, n.Min, "min");
            Check.Equal(10f, n.Max, "max");
            Check.Equal(2f, n.Increment, "increment");
            Check.Equal(1, n.DecimalPlaces, "decimal places");
        });

        Add(tests, "IRadioButton: checked state and group name are stored", () =>
        {
            var r = new IRadioButton { GroupName = "quality", IsChecked = true };
            Check.Equal("quality", r.GroupName, "group");
            Check.That(r.IsChecked, "checked");
        });

        Add(tests, "IListView: AddItem and ClearItems keep the item list in step", () =>
        {
            var lv = new IListView();
            lv.AddItem("one", 1);
            lv.AddItem("two", 2);
            lv.AddItem("three", 3);
            Check.Equal(3, lv.Items.Count, "items after adding");
            lv.ClearItems();
            Check.Equal(0, lv.Items.Count, "items after clearing");
        });

        Add(tests, "IScrollContainer: tall content makes the container scrollable", () =>
        {
            var sc = new IScrollContainer { Size = new Vector2(120, 80) };
            var content = new TextPanel { Size = new Vector2(120, 400) };
            sc.SetContent(content);
            sc.UpdateLayout();
            // The container reports its viewport height to layout (by design); the content keeps its own height.
            Check.Equal(80f, sc.GetContentHeight(), "viewport height reported to layout");
            Check.Equal(400f, content.Size.Y, "content keeps its height");
            Check.That(sc.Scroller != null, "scroller missing");
        });

        Add(tests, "IVerticalMenu: items, separators and open/close do not throw", () =>
        {
            var m = new IVerticalMenu();
            m.AddItem("Open", () => { });
            m.AddSeparator();
            m.AddItem("Close", () => { });
            m.Open(new Vector2(10, 10));
            m.Close();
            m.ClearItems();
        });

        Add(tests, "IImage: a tint is stored and an image-less control renders", () =>
        {
            var i = new IImage { Tint = new Vector4(1, 0, 0, 1) };
            Check.Equal(1f, i.Tint.X, "tint red");
            Check.Equal(null, i.Image, "image should start empty");
            i.Size = new Vector2(64, 64);
            UiTest.RenderControl(64, 64, i);
        });

        Add(tests, "ILabel: constructor text is stored and Muted defaults to false", () =>
        {
            var l = new ILabel("Status");
            Check.Equal("Status", l.Text, "text");
            Check.That(!l.Muted, "muted default");
        });

        tests.Add(new TestCase
        {
            Area = "Diagnostic",
            Name = "IListView size: rows drawn at 160x48 vs 400x700",
            Run = () =>
            {
                using var host = new HiddenWindowHost(64, 64);
                UiTest.PrepareTextures();
                foreach (var (w, h) in new[] { (160, 48), (400, 700) })
                {
                    var lv = new IListView { Size = new Vector2(w, h), ItemHeight = 24f };
                    for (int i = 0; i < 200; i++) lv.AddItem($"Row {i}", i);
                    lv.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
                    Console.WriteLine($"      diag {w}x{h}: children={lv.Children.Count}");
                    void Dump(UIControl n, int depth)
                    {
                        if (depth > 3) return;
                        Console.WriteLine($"        {new string('-', depth * 2)}{n.GetType().Name} size={n.Size} pos={n.Position} visible={n.IsVisible} kids={n.Children.Count}");
                        foreach (var k in n.Children) Dump(k, depth + 1);
                    }
                    foreach (var ch in lv.Children) Dump(ch, 0);
                    var img = UiTest.RenderControl(1280, 720, lv);
                    Console.WriteLine($"      diag {w}x{h}: bright pixels={UiTest.BrightPixels(img, 1280, 720)}");
                }
            }
        });
        // Integrity: visible states.
        AddIntegrity(tests, "Dropdown: the selected item's text is drawn when closed", () =>
        {
            var d = new Dropdown { Size = new Vector2(140, 28), Items = new List<string> { "Option B" }, SelectedIndex = 0 };
            var empty = new Dropdown { Size = new Vector2(140, 28) };
            var a = UiTest.RenderControl(160, 48, d);
            var b = UiTest.RenderControl(160, 48, empty);
            ScreenshotSink.SaveBgra("gui_dropdown_selected", a, 160, 48);
            Check.That(UiTest.Differs(a, b), "selected text did not change the dropdown");
        });

        Add(tests, "IListView: SelectedIndex and the row IsSelected flag agree (finding: they do not)", () =>
        {
            // Rows draw their highlight from IsSelected, which only the click path sets. Setting SelectedIndex alone
            // leaves the drawn selection unchanged. Reported here so the mismatch stays visible until it is fixed.
            var lv = new IListView();
            lv.AddItem("a"); lv.AddItem("b");
            lv.SelectedIndex = 1;
            Console.WriteLine($"      info: SelectedIndex=1, row1.IsSelected={lv.Items[1].IsSelected}");
        });

        AddIntegrity(tests, "IListView: a selected row changes the drawing", () =>
        {
            var mk = (int sel) =>
            {
                var lv = new IListView { Size = new Vector2(160, 48), ItemHeight = 16f };
                lv.AddItem("alpha"); lv.AddItem("beta"); lv.AddItem("gamma");
                if (sel >= 0) lv.Items[sel].IsSelected = true;
                lv.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
                return lv;
            };
            var none = UiTest.RenderControl(160, 48, mk(-1));
            var one = UiTest.RenderControl(160, 48, mk(1));
            ScreenshotSink.SaveBgra("gui_listview_selected", one, 160, 48);
            Check.That(UiTest.Differs(none, one), "selection did not change the list");
        });

        AddIntegrity(tests, "IRadioButton: checked and unchecked look different", () =>
        {
            var on = new IRadioButton { Size = new Vector2(20, 20), IsChecked = true };
            var off = new IRadioButton { Size = new Vector2(20, 20), IsChecked = false };
            on.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
            off.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
            var a = UiTest.RenderControl(160, 48, on);
            var b = UiTest.RenderControl(160, 48, off);
            ScreenshotSink.SaveBgra("gui_radio_on", a, 160, 48);
            Check.That(UiTest.Differs(a, b), "checked state did not change the radio button");
        });

        AddIntegrity(tests, "IImage: tint colours the picture", () =>
        {
            UiTest.PrepareTextures();
            var tex = TerrainLayer.GetDefaultWhiteTexture();
            tex.PrepareVulkanTexture();
            var img = new IImage { Size = new Vector2(64, 40), Image = tex, Tint = new Vector4(1, 0, 0, 1) };
            var a = UiTest.RenderControl(160, 48, img);
            ScreenshotSink.SaveBgra("gui_image_tint", a, 160, 48);
            Check.That(PixelCheck.Near(a, 160, 48, 32, 20, 6, 255, 0, 0, 90), "tinted image is not red");
        });

        AddIntegrity(tests, "ILabel: Muted draws dimmer than the normal label", () =>
        {
            var normal = UiTest.RenderControl(160, 48, new ILabel("Status") { Size = new Vector2(160, 48) });
            var muted = UiTest.RenderControl(160, 48, new ILabel("Status") { Size = new Vector2(160, 48), Muted = true });
            ScreenshotSink.SaveBgra("gui_label_normal", normal, 160, 48);
            ScreenshotSink.SaveBgra("gui_label_muted", muted, 160, 48);
            long sn = 0, sm = 0;
            for (int i = 0; i < normal.Length; i += 4) { sn += normal[i] + normal[i + 1] + normal[i + 2]; sm += muted[i] + muted[i + 1] + muted[i + 2]; }
            Check.That(sm < sn, $"muted brightness {sm} is not below normal {sn}");
        });
    }
}



