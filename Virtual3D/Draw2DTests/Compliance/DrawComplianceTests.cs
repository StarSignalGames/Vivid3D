using Virtual3D.World;

namespace Draw2DTests;

/// <summary>
/// Compliance: Draw2D accepts every documented call without errors, keeps its state stacks balanced,
/// and produces the same pixels for the same input. These tests fail on exceptions, not on appearance.
/// Appearance is checked in the integrity set.
/// </summary>
public static class DrawComplianceTests
{
    private const int S = PixelCheck.Size;

    private static void Add(List<TestCase> tests, string name, Action<Draw2D> draw, Action<byte[]>? check = null, int w = S, int h = S)
    {
        tests.Add(new TestCase
        {
            Area = "Compliance",
            Name = name,
            Run = () =>
            {
                using var host = new HiddenWindowHost(Math.Max(w, 1), Math.Max(h, 1));
                TestTextures.Prepare();
                var img = OffscreenCanvas.Render(w, h, draw, new Vector4(0f, 0f, 0f, 1f));
                Check.Equal(w * h * 4, img.Length, "byte count");
                check?.Invoke(img);
            }
        });
    }

    public static void Register(List<TestCase> tests)
    {
        Add(tests, "Empty frame returns a background-coloured canvas", _ => { }, img =>
        {
            PixelCheck.Rgb(img, S, 0, 0, 0, 0, 0, 1, "corner");
            PixelCheck.Rgb(img, S, S - 1, S - 1, 0, 0, 0, 1, "far corner");
        });

        Add(tests, "Degenerate sizes and radii do not throw", c =>
        {
            c.DrawRect(new Vector2(4, 4), Vector2.Zero, new Vector4(1, 1, 1, 1), null, BlendMode.Alpha);
            c.DrawRect(new Vector2(4, 4), new Vector2(-8, -8), new Vector4(1, 1, 1, 1), null, BlendMode.Alpha);
            c.DrawRoundedRect(new Vector2(4, 4), Vector2.Zero, new Vector4(1, 1, 1, 1), 4f, BlendMode.Alpha);
            c.DrawRoundedRect(new Vector2(4, 4), new Vector2(16, 16), new Vector4(1, 1, 1, 1), 100f, BlendMode.Alpha);
            c.DrawRoundedRectOutline(new Vector2(4, 4), new Vector2(16, 16), new Vector4(1, 1, 1, 1), 4f, 0f, BlendMode.Alpha);
            c.DrawRectOutline(new Vector2(4, 4), new Vector2(16, 16), new Vector4(1, 1, 1, 1), 0f);
            c.DrawLine(new Vector2(10, 10), new Vector2(10, 10), new Vector4(1, 1, 1, 1), 2f);
            c.DrawLine(new Vector2(10, 10), new Vector2(20, 20), new Vector4(1, 1, 1, 1), 0f);
            c.DrawCircle(new Vector2(32, 32), 0f, new Vector4(1, 1, 1, 1));
            c.DrawCircleOutline(new Vector2(32, 32), 0f, new Vector4(1, 1, 1, 1), 1f);
            c.DrawQuad(new Vector2(5, 5), new Vector2(5, 5), new Vector2(5, 5), new Vector2(5, 5), new Vector4(1, 1, 1, 1));
            c.DrawStreak(new Vector2(9, 9), new Vector2(9, 9), 3f, new Vector4(1, 1, 1, 1));
            c.DrawRectRotated(new Vector2(32, 32), Vector2.Zero, new Vector4(1, 1, 1, 1), 0.5f, Vector2.Zero);
        });

        Add(tests, "Draws far outside the canvas are clipped without error", c =>
        {
            c.DrawRect(new Vector2(-1000, -1000), new Vector2(10, 10), new Vector4(1, 0, 0, 1), null, BlendMode.Alpha);
            c.DrawRect(new Vector2(5000, 5000), new Vector2(10, 10), new Vector4(1, 0, 0, 1), null, BlendMode.Alpha);
            c.DrawCircle(new Vector2(-5000, 0), 10f, new Vector4(1, 0, 0, 1));
        }, img => PixelCheck.Rgb(img, S, S / 2, S / 2, 0, 0, 0, 1, "centre untouched"));

        Add(tests, "Push/pop state stacks unwind to a clean state", c =>
        {
            for (int i = 0; i < 3; i++)
            {
                c.PushScissor(new Vector2(0, 0), new Vector2(8, 8));
                c.PushAlpha(0.5f);
                c.PushTransform(Matrix4.CreateTranslation(3, 3, 0));
            }
            c.DrawRect(new Vector2(0, 0), new Vector2(4, 4), new Vector4(1, 1, 1, 1), null, BlendMode.Alpha);
            for (int i = 0; i < 3; i++)
            {
                c.PopTransform();
                c.PopAlpha();
                c.PopScissor();
            }
            c.DrawRect(new Vector2(0, 0), new Vector2(S, S), new Vector4(1, 1, 1, 1), null, BlendMode.Alpha);
        }, img =>
        {
            PixelCheck.Rgb(img, S, 0, 0, 255, 255, 255, 2, "top-left after unwinding");
            PixelCheck.Rgb(img, S, S - 1, S - 1, 255, 255, 255, 2, "bottom-right after unwinding");
        });

        Add(tests, "Alternating blend modes 500 times does not throw", c =>
        {
            for (int i = 0; i < 500; i++)
            {
                var mode = (i & 1) == 0 ? BlendMode.Solid : BlendMode.Alpha;
                c.DrawRect(new Vector2(i % S, (i * 7) % S), new Vector2(4, 4), new Vector4(0, 1, 0, 1), null, mode);
            }
        });

        foreach (var (w, h) in new[] { (1, 1), (7, 3), (512, 8) })
        {
            int cw = w, ch = h;
            Add(tests, $"Odd canvas size {cw}x{ch} renders", c =>
            {
                c.DrawRect(Vector2.Zero, new Vector2(cw, ch), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
            }, img => PixelCheck.Rgb(img, cw, 0, 0, 0, 255, 0, 2, "fill"), cw, ch);
        }

        tests.Add(new TestCase
        {
            Area = "Compliance",
            Name = "Identical draw lists produce identical pixels",
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                void Draw(Draw2D c)
                {
                    c.DrawRoundedRect(new Vector2(4, 4), new Vector2(40, 40), new Vector4(1, 0.5f, 0, 1), 8f, BlendMode.Alpha);
                    c.DrawCircleOutline(new Vector2(32, 32), 20f, new Vector4(0, 1, 1, 1), 2f);
                    c.DrawLine(new Vector2(0, 0), new Vector2(S, S), new Vector4(1, 1, 1, 1), 1f);
                }
                var a = OffscreenCanvas.Render(S, S, Draw, new Vector4(0, 0, 0, 1));
                var b = OffscreenCanvas.Render(S, S, Draw, new Vector4(0, 0, 0, 1));
                Check.That(a.AsSpan().SequenceEqual(b), "two renders of the same draw list differ");
            }
        });

        RegisterEveryMethod(tests);
    }

    /// <summary>One test per public drawing method, called with valid arguments. A failure names the method.</summary>
    private static void RegisterEveryMethod(List<TestCase> tests)
    {
        var white = new Vector4(1, 1, 1, 1);
        var red = new Vector4(1, 0, 0, 1);
        var blue = new Vector4(0, 0, 1, 1);
        var p = new Vector2(10, 10);
        var s = new Vector2(20, 20);
        var calls = new (string Name, Action<Draw2D> Draw)[]
        {
            ("Clear", c => c.Clear(red)),
            ("DrawRect", c => c.DrawRect(p, s, red, null)),
            ("DrawRect textured", c => c.DrawRect(p, s, red, TestTextures.WhiteTex)),
            ("DrawRect textured UV", c => c.DrawRect(p, s, red, TestTextures.GridTex, Vector2.Zero, Vector2.One)),
            ("DrawRectGradient", c => c.DrawRectGradient(p, s, red, blue, null)),
            ("DrawRectGradient textured UV", c => c.DrawRectGradient(p, s, red, blue, TestTextures.GridTex, Vector2.Zero, Vector2.One)),
            ("DrawRectGradientVertical", c => c.DrawRectGradientVertical(p, s, red, blue, null)),
            ("DrawRectGradientVertical textured UV", c => c.DrawRectGradientVertical(p, s, red, blue, TestTextures.GridTex, Vector2.Zero, Vector2.One)),
            ("DrawRectGradientVertical3", c => c.DrawRectGradientVertical3(p, s, red, white, blue)),
            ("DrawRectVerticalGradient", c => c.DrawRectVerticalGradient(p, s, red, blue, null)),
            ("DrawRectOutline", c => c.DrawRectOutline(p, s, red, 2f)),
            ("DrawRectRotated", c => c.DrawRectRotated(p, s, red, 0.3f, new Vector2(0.5f, 0.5f))),
            ("DrawRectRotated textured", c => c.DrawRectRotated(p, s, red, 0.3f, new Vector2(0.5f, 0.5f), TestTextures.WhiteTex)),
            ("DrawRectOutlineRotated", c => c.DrawRectOutlineRotated(p, s, red, 0.3f, new Vector2(0.5f, 0.5f), 2f)),
            ("DrawRoundedRect", c => c.DrawRoundedRect(p, s, red, 4f)),
            ("DrawRoundedRect textured", c => c.DrawRoundedRect(p, s, red, TestTextures.WhiteTex, 4f)),
            ("DrawRoundedRect textured UV", c => c.DrawRoundedRect(p, s, red, TestTextures.GridTex, Vector2.Zero, Vector2.One, 4f)),
            ("DrawRoundedRect blurred", c => c.DrawRoundedRect(p, s, red, null, 4f, 2f, 1f)),
            ("DrawRoundedRectOutline", c => c.DrawRoundedRectOutline(p, s, red, 4f, 2f)),
            ("DrawRoundedRectGradientVertical", c => c.DrawRoundedRectGradientVertical(p, s, red, blue, 4f)),
            ("DrawChamferBox", c => c.DrawChamferBox(10, 10, 60, 24, 8, red, blue)),
            ("DrawCompassChrome", c => c.DrawCompassChrome(200, 40)),
            ("DrawCompassTicks", c => c.DrawCompassTicks(200, 40, 90f)),
            ("DrawCompassPip", c => c.DrawCompassPip(200, 40)),
            ("DrawQuad", c => c.DrawQuad(p, p + new Vector2(20, 0), p + new Vector2(20, 20), p + new Vector2(0, 20), red)),
            ("DrawQuad textured UV", c => c.DrawQuad(p, p + new Vector2(20, 0), p + new Vector2(20, 20), p + new Vector2(0, 20), red, TestTextures.GridTex, Vector2.Zero, Vector2.One)),
            ("DrawQuadOutline", c => c.DrawQuadOutline(p, p + new Vector2(20, 0), p + new Vector2(20, 20), p + new Vector2(0, 20), red, 2f)),
            ("DrawLine", c => c.DrawLine(p, p + s, red, 2f)),
            ("DrawLineRaw", c => c.DrawLineRaw(p, p + s, red, 2f)),
            ("DrawStreak", c => c.DrawStreak(p, p + s, 4f, red)),
            ("DrawStreak tapered", c => c.DrawStreak(p, p + s, 6f, 1f, red)),
            ("DrawCircle", c => c.DrawCircle(p, 8f, red)),
            ("DrawCircleOutline", c => c.DrawCircleOutline(p, 8f, red, 2f)),
            ("DrawBlurred", c => c.DrawBlurred(p, s, red, null, 4f)),
            ("DrawBlurred textured", c => c.DrawBlurred(p, s, red, TestTextures.WhiteTex, 4f, 0.5f, BlendMode.Alpha, 4f)),
            ("DrawGlitched", c => c.DrawGlitched(p, s, TestTextures.GridTex, 0.5f, 1f)),
            ("PushScissor rect", c => { c.PushScissor(p, s); c.PopScissor(); }),
            ("PushScissor vector", c => { c.PushScissor(new Vector4(0, 0, 32, 32)); c.PopScissor(); }),
            ("PushAlpha", c => { c.PushAlpha(0.5f); c.PopAlpha(); }),
            ("PushTransform", c => { c.PushTransform(Matrix4.CreateTranslation(4, 4, 0)); c.PopTransform(); }),
            ("PushScreenSpace", c => { c.PushScreenSpace(); c.PopTransform(); }),
        };

        foreach (var (name, draw) in calls)
        {
            var action = draw;
            tests.Add(new TestCase
            {
                Area = "Compliance",
                Name = $"Records without error: {name}",
                Run = () =>
                {
                    using var host = new HiddenWindowHost(S, S);
                    TestTextures.Prepare();
                    var img = OffscreenCanvas.Render(S, S, action, new Vector4(0f, 0f, 0f, 1f));
                    Check.Equal(S * S * 4, img.Length, "byte count");
                }
            });
        }
    }
}
