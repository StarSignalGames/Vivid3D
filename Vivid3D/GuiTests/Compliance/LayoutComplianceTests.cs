namespace GuiTests;

/// <summary>
/// Layout compliance for the box containers: children are placed in order, spacing and padding apply, changes
/// re-flow the children, and nothing overlaps.
/// </summary>
public static class LayoutComplianceTests
{
    private static UIControl Child(float w, float h)
    {
        var c = new TextPanel { Size = new Vector2(w, h) };
        return c;
    }

    private static void Add(List<TestCase> tests, string name, Action run)
    {
        tests.Add(new TestCase { Area = "Layout", Name = name, Run = () => { using var host = new HiddenWindowHost(64, 64); run(); } });
    }

    public static void Register(List<TestCase> tests)
    {
        Add(tests, "IVBox: children stack in order with spacing", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 200), Interval = 5f, AutoSizeChildren = false };
            for (int i = 0; i < 5; i++) box.AddChild(Child(50, 20));
            box.RecalculateLayout();
            for (int i = 0; i < 5; i++)
                Check.Equal(i * 25f, box.Children[i].Position.Y, $"child {i} Y");
        });

        Add(tests, "IHBox: children stack in order with spacing", () =>
        {
            var box = new IHBox { Size = new Vector2(300, 40), Interval = 5f, AutoSizeChildren = false };
            for (int i = 0; i < 5; i++) box.AddChild(Child(50, 20));
            box.RecalculateLayout();
            for (int i = 0; i < 5; i++)
                Check.Equal(i * 55f, box.Children[i].Position.X, $"child {i} X");
        });

        Add(tests, "IVBox: no two children overlap vertically", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 400), Interval = 3f, AutoSizeChildren = false };
            for (int i = 0; i < 12; i++) box.AddChild(Child(60, 17 + (i % 3)));
            box.RecalculateLayout();
            for (int i = 1; i < 12; i++)
            {
                float prevBottom = box.Children[i - 1].Position.Y + box.Children[i - 1].Size.Y;
                Check.That(box.Children[i].Position.Y >= prevBottom, $"child {i} overlaps child {i - 1}");
            }
        });

        Add(tests, "IVBox: changing Spacing re-flows the children", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 200), Interval = 0f, AutoSizeChildren = false };
            for (int i = 0; i < 3; i++) box.AddChild(Child(50, 20));
            box.RecalculateLayout();
            Check.Equal(20f, box.Children[1].Position.Y, "spacing 0 second child");
            box.Interval = 10f;
            box.RecalculateLayout();
            Check.Equal(30f, box.Children[1].Position.Y, "spacing 10 second child");
        });

        Add(tests, "IVBox: padding offsets the first child", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 200), Interval = 0f, AutoSizeChildren = false, Padding = new Vector4(10, 8, 10, 8) };
            box.AddChild(Child(50, 20));
            box.RecalculateLayout();
            Check.Equal(10f, box.Children[0].Position.X, "padding left");
            Check.Equal(8f, box.Children[0].Position.Y, "padding top");
        });

        Add(tests, "IVBox: empty container lays out without error", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 200) };
            box.RecalculateLayout();
            Check.Equal(0, box.Children.Count, "child count");
        });

        Add(tests, "IHBox: empty container lays out without error", () =>
        {
            var box = new IHBox { Size = new Vector2(200, 40) };
            box.RecalculateLayout();
            Check.Equal(0, box.Children.Count, "child count");
        });

        Add(tests, "IVBox: removing a child keeps the rest in order", () =>
        {
            var box = new IVBox { Size = new Vector2(200, 200), Interval = 0f, AutoSizeChildren = false };
            var kids = new List<UIControl>();
            for (int i = 0; i < 4; i++) { var k = Child(50, 20); kids.Add(k); box.AddChild(k); }
            box.RemoveChild(kids[1]);
            box.RecalculateLayout();
            Check.Equal(3, box.Children.Count, "child count after removal");
            Check.Equal(20f, box.Children[1].Position.Y, "former third child moves up");
        });

        Add(tests, "IVBox: AutoSizeChildren divides the height evenly between visible children", () =>
        {
            // Default mode: children share the box height after the gaps (200 - 2 * 10) / 3 = 60 each.
            var box = new IVBox { Size = new Vector2(200, 200), Interval = 10f };
            for (int i = 0; i < 3; i++) box.AddChild(Child(50, 20));
            box.RecalculateLayout();
            Check.Equal(60f, box.Children[0].Size.Y, "child height");
            Check.Equal(70f, box.Children[1].Position.Y, "second child Y");
        });
    }
}

