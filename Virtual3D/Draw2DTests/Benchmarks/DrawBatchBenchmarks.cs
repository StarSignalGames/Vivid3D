namespace Draw2DTests;

/// <summary>
/// Batch benchmarks: one Draw2D output type per test, many instances per frame. Each sample reports two
/// times (see <see cref="OffscreenCanvas.DrawTiming"/>): record (CPU, Draw2D command recording) and total
/// (record + submit + GPU execution + wait). The runner prints min, median, mean and p90 of each.
/// Each sample draws N = 10,000 items. Compare one test before and after a change; do not compare across output types.
/// </summary>
public static class DrawBatchBenchmarks
{
    private const int W = 1280;
    private const int H = 720;
    private const int N = 10000;
    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);
    private static readonly Vector2[] Points = MakePoints(N, 1);
    private static HiddenWindowHost? _host;
    private static Font? _font;
    private static RenderTarget2D? _renderTarget;

    /// <summary>Font used by the text benchmarks, loaded once from the test assets.</summary>
    private static Font TestFont => _font ??= new Font(Path.Combine(AppContext.BaseDirectory, "Assets", "Inter-Regular.ttf"), 16f);

    /// <summary>Offscreen target for the render-target benchmark, created once inside the running engine.</summary>
    private static RenderTarget2D TestRenderTarget => _renderTarget ??= new RenderTarget2D(256, 256);
    private static OffscreenCanvas.Target? _target;
    /// <summary>Timing of the most recent benchmark sample. Read by the runner after each <c>Run</c>.</summary>
    public static OffscreenCanvas.DrawTiming LastTiming { get; private set; }

    private static HiddenWindowHost Host => _host ??= new HiddenWindowHost(W, H);

    private static Vector2[] MakePoints(int n, int seed)
    {
        var rng = new Random(seed);
        var pts = new Vector2[n];
        for (int i = 0; i < n; i++)
            pts[i] = new Vector2(rng.Next(0, W - 40), rng.Next(0, H - 40));
        return pts;
    }

    private static Vector4 Colour(int i) => new((i * 37 % 255) / 255f, (i * 91 % 255) / 255f, (i * 53 % 255) / 255f, 1f);

    /// <summary>Like Bench, with the SDF ring path switched on for the duration of the sample.</summary>
    private static void BenchSdf(List<TestCase> tests, string name, Action<Draw2D> body)
    {
        tests.Add(new TestCase
        {
            Area = "Batch",
            Name = name,
            Run = () =>
            {
                _ = Host;
                _target ??= new OffscreenCanvas.Target(W, H);
                Draw2D.SdfCircleOutlines = true;
                try { TestTextures.Prepare(); LastTiming = _target.Draw(body, Black); }
                finally { Draw2D.SdfCircleOutlines = true; }
            }
        });
    }

    /// <summary>Like Bench, with the segment ring forced on (the SDF ring is the default).</summary>
    private static void BenchSegments(List<TestCase> tests, string name, Action<Draw2D> body)
    {
        tests.Add(new TestCase
        {
            Area = "Batch",
            Name = name,
            Run = () =>
            {
                _ = Host;
                _target ??= new OffscreenCanvas.Target(W, H);
                Draw2D.SdfCircleOutlines = false;
                try { TestTextures.Prepare(); LastTiming = _target.Draw(body, Black); }
                finally { Draw2D.SdfCircleOutlines = true; }
            }
        });
    }

    private static void Bench(List<TestCase> tests, string name, Action<Draw2D> body)
    {
        tests.Add(new TestCase
        {
            Area = "Batch",
            Name = name,
            Run = () =>
            {
                _ = Host;
                _target ??= new OffscreenCanvas.Target(W, H);
                TestTextures.Prepare();
                LastTiming = _target.Draw(body, Black);
            }
        });
    }

    public static void Register(List<TestCase> tests)
    {
        Bench(tests, "Baseline: empty canvas", _ => { });

        // Rectangles
        Bench(tests, "Solid rects, Solid blend", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), null, BlendMode.Solid);
        });
        Bench(tests, "Solid rects, Alpha blend", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), null, BlendMode.Alpha);
        });
        Bench(tests, "Textured rects (white texture)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), TestTextures.WhiteTex, BlendMode.Alpha);
        });
        Bench(tests, "Textured rects (grid texture, UV sub-rect)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), TestTextures.GridTex, new Vector2(0.25f, 0.25f), new Vector2(0.75f, 0.75f), BlendMode.Alpha);
        });
        Bench(tests, "Rect outlines", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectOutline(Points[i], new Vector2(20, 20), Colour(i), 1f);
        });
        Bench(tests, "Horizontal gradient rects", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectGradient(Points[i], new Vector2(20, 20), Colour(i), Colour(i + 1), null);
        });
        Bench(tests, "Vertical gradient rects", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectGradientVertical(Points[i], new Vector2(20, 20), Colour(i), Colour(i + 1), null);
        });
        Bench(tests, "Three-stop vertical gradient rects", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectGradientVertical3(Points[i], new Vector2(20, 20), Colour(i), Colour(i + 1), Colour(i + 2));
        });
        Bench(tests, "Rotated rects", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectRotated(Points[i], new Vector2(20, 20), Colour(i), i * 0.01f, new Vector2(0.5f, 0.5f));
        });
        Bench(tests, "Rotated rect outlines", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectOutlineRotated(Points[i], new Vector2(20, 20), Colour(i), i * 0.01f, new Vector2(0.5f, 0.5f), 1f);
        });
        Bench(tests, "Quads", c =>
        {
            for (int i = 0; i < N; i++)
            {
                var p = Points[i];
                c.DrawQuad(p, p + new Vector2(20, 0), p + new Vector2(20, 20), p + new Vector2(0, 20), Colour(i));
            }
        });
        Bench(tests, "Quad outlines", c =>
        {
            for (int i = 0; i < N; i++)
            {
                var p = Points[i];
                c.DrawQuadOutline(p, p + new Vector2(20, 0), p + new Vector2(20, 20), p + new Vector2(0, 20), Colour(i), 1f);
            }
        });

        // Rounded
        Bench(tests, "Rounded fills", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRoundedRect(Points[i], new Vector2(20, 20), Colour(i), 6f, BlendMode.Alpha);
        });
        Bench(tests, "Rounded fills (textured)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRoundedRect(Points[i], new Vector2(20, 20), Colour(i), TestTextures.WhiteTex, 6f, 0f, 1f, BlendMode.Alpha);
        });
        Bench(tests, "Rounded outlines", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRoundedRectOutline(Points[i], new Vector2(20, 20), Colour(i), 6f, 2f);
        });
        Bench(tests, "Rounded vertical gradient", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRoundedRectGradientVertical(Points[i], new Vector2(20, 20), Colour(i), Colour(i + 1), 6f);
        });
        tests.Add(new TestCase
        {
            Area = "Batch",
            Name = "Chamfer boxes (SDF, one quad each)",
            Run = () =>
            {
                _ = Host;
                _target ??= new OffscreenCanvas.Target(W, H);
                Draw2D.SdfChamfers = true;
                try
                {
                    TestTextures.Prepare();
                    LastTiming = _target.Draw(c =>
                    {
                        for (int i = 0; i < N; i++)
                            c.DrawChamferBox(Points[i].X, Points[i].Y, 60, 24, 8, Colour(i), Colour(i + 1));
                    }, Black);
                }
                finally { Draw2D.SdfChamfers = true; }
            }
        });
        Bench(tests, "Chamfer boxes", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawChamferBox(Points[i].X, Points[i].Y, 60, 24, 8, Colour(i), Colour(i + 1));
        });

        // Lines and circles
        Bench(tests, "Lines", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawLine(Points[i], Points[i] + new Vector2(30, 10), Colour(i), 1f);
        });
        Bench(tests, "Raw lines", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawLineRaw(Points[i], Points[i] + new Vector2(30, 10), Colour(i), 1.5f);
        });
        Bench(tests, "Streaks", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawStreak(Points[i], Points[i] + new Vector2(30, 10), 3f, Colour(i));
        });
        Bench(tests, "Filled circles (8 segments)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawCircle(Points[i], 8f, Colour(i), 8);
        });
        Bench(tests, "Filled circles (32 segments)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawCircle(Points[i], 8f, Colour(i));
        });
        BenchSdf(tests, "Circle outlines (SDF ring, one quad each)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawCircleOutline(Points[i], 8f, Colour(i), 1f);
        });
        BenchSegments(tests, "Circle outlines (32 segments)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawCircleOutline(Points[i], 8f, Colour(i), 1f);
        });

        // State churn
        Bench(tests, "Scissor push/pop around each rect", c =>
        {
            for (int i = 0; i < N; i++)
            {
                c.PushScissor(Points[i], new Vector2(30, 30));
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), null, BlendMode.Alpha);
                c.PopScissor();
            }
        });
        Bench(tests, "Alpha push/pop around each rect", c =>
        {
            for (int i = 0; i < N; i++)
            {
                c.PushAlpha(0.8f);
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), null, BlendMode.Alpha);
                c.PopAlpha();
            }
        });
        Bench(tests, "Transform push/pop around each rect", c =>
        {
            for (int i = 0; i < N; i++)
            {
                c.PushTransform(Matrix4.CreateTranslation(Points[i].X, Points[i].Y, 0));
                c.DrawRect(Vector2.Zero, new Vector2(20, 20), Colour(i), null, BlendMode.Alpha);
                c.PopTransform();
            }
        });

        // Effects
        Bench(tests, "Blurred rects (radius 4)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawBlurred(Points[i], new Vector2(40, 20), Colour(i), TestTextures.WhiteTex, 4f);
        });
        Bench(tests, "Glitched textures", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawGlitched(Points[i], new Vector2(40, 20), TestTextures.GridTex, 0.5f, i * 0.1f);
        });
        Bench(tests, "Compass chrome", c => c.DrawCompassChrome(300, 40));

        // Text: Font.DrawString, 19 glyphs per string, N / 10 strings (19,000 glyphs per frame)
        Bench(tests, "Text: 1,000 strings of 19 glyphs", c =>
        {
            var font = TestFont;
            for (int i = 0; i < N / 10; i++)
                font.DrawString(c, "The quick brown fox", Points[i], 1f, Colour(i));
        });
        Bench(tests, "Text: same strings, 4 pt scale (sub-pixel)", c =>
        {
            var font = TestFont;
            for (int i = 0; i < N / 10; i++)
                font.DrawString(c, "The quick brown fox", Points[i], 0.25f, Colour(i));
        });

        // Render targets: push/pop round trip around 100 small rects, 100 times (N / 100 round trips)
        Bench(tests, "Render target push/pop (100 rects per target)", c =>
        {
            var rt = TestRenderTarget;
            for (int i = 0; i < N / 100; i++)
            {
                c.PushRenderTarget(rt);
                for (int j = 0; j < 100; j++)
                    c.DrawRect(Points[i * 100 + j], new Vector2(4, 4), Colour(j), null, BlendMode.Solid);
                c.PopRenderTarget();
            }
        });

        // Isolation benchmarks: split the costs of the scissor and chamfer rows into their parts.
        Bench(tests, "Isolate: scissor push/pop only (no draws)", c =>
        {
            for (int i = 0; i < N; i++)
            {
                c.PushScissor(Points[i], new Vector2(30, 30));
                c.PopScissor();
            }
        });
        Bench(tests, "Isolate: N rects inside one scissor", c =>
        {
            c.PushScissor(new Vector2(0, 0), new Vector2(W, H));
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(20, 20), Colour(i), null, BlendMode.Alpha);
            c.PopScissor();
        });
        Bench(tests, "Isolate: N rotated strokes (DrawLine-free)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRectRotated(Points[i], new Vector2(60, 2), Colour(i), 0.0f, new Vector2(0f, 1f));
        });
        Bench(tests, "Isolate: N axis-aligned quads (same geometry as chamfer body)", c =>
        {
            for (int i = 0; i < N; i++)
                c.DrawRect(Points[i], new Vector2(60, 2), Colour(i), null, BlendMode.Alpha);
        });

        // Mixed
        Bench(tests, "Mixed HUD-like frame", c =>
        {
            for (int i = 0; i < N / 6; i++)
            {
                c.DrawRoundedRect(Points[i], new Vector2(120, 24), Colour(i), 6f, BlendMode.Alpha);
                c.DrawRoundedRectOutline(Points[i], new Vector2(120, 24), Colour(i + 1), 6f, 1f);
                c.DrawRectGradientVertical(Points[i] + new Vector2(4, 4), new Vector2(60, 6), Colour(i + 2), Colour(i + 3), null);
                c.DrawLine(Points[i], Points[i] + new Vector2(60, 0), Colour(i + 4), 1f);
                c.DrawCircle(Points[i] + new Vector2(10, 10), 4f, Colour(i + 5));
                c.DrawRectRotated(Points[i], new Vector2(10, 10), Colour(i + 6), 0.3f, new Vector2(0.5f, 0.5f));
            }
        });
    }
}
