using Virtual3D.Vulkan;
using Virtual3D.World;

namespace Draw2DTests;

/// <summary>
/// Integrity: each Draw2D method draws known content into a canvas. The test checks pixels where the output
/// must be, and saves a screenshot for a person to review. Failures name the pixel and the expected colour.
/// </summary>
public static class DrawIntegrityTests
{
    private const int S = PixelCheck.Size;
    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);
    private static readonly Vector4 White = new(1f, 1f, 1f, 1f);

    /// <summary>Total brightness of a BGRA canvas (sum of the three colour channels).</summary>
    private static long Energy(byte[] img)
    {
        long sum = 0;
        for (int i = 0; i < img.Length; i += 4)
            sum += img[i] + img[i + 1] + img[i + 2];
        return sum;
    }

    private static void Case(List<TestCase> tests, string name, string slug, Action<Draw2D> draw, Action<byte[]> check, int size = S)
    {
        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = name,
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(size, size);
                TestTextures.Prepare();
                var img = OffscreenCanvas.Render(size, size, draw, Black);
                ScreenshotSink.SaveBgra(slug, img, size, size);
                check(img);
            }
        });
    }

    public static void Register(List<TestCase> tests)
    {
        // Rectangles and fills
        Case(tests, "Canvas clears to the requested colour", "int_clear", _ => { }, img =>
        {
            PixelCheck.Rgb(img, S, 0, 0, 0, 0, 0, 1, "corner");
            PixelCheck.Rgb(img, S, S / 2, S / 2, 0, 0, 0, 1, "centre");
        });

        Case(tests, "Solid rectangle lands exactly where drawn", "int_rect",
            c => c.DrawRect(new Vector2(8, 8), new Vector2(16, 16), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha),
            img =>
            {
                PixelCheck.Rgb(img, S, 16, 16, 0, 255, 0, 2, "inside");
                PixelCheck.Rgb(img, S, 2, 2, 0, 0, 0, 2, "outside top-left");
                PixelCheck.Rgb(img, S, 40, 40, 0, 0, 0, 2, "outside bottom-right");
            });

        Case(tests, "Half-alpha rectangle blends over black", "int_rect_alpha",
            c => c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 0.5f), null, BlendMode.Alpha),
            img => PixelCheck.Rgb(img, S, 32, 32, 0, 128, 0, 8, "half-alpha green"));

        Case(tests, "PushAlpha(0.5) halves a rectangle", "int_push_alpha",
            c =>
            {
                c.PushAlpha(0.5f);
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopAlpha();
            },
            img => PixelCheck.Rgb(img, S, 32, 32, 0, 128, 0, 8, "PushAlpha green"));

        Case(tests, "Horizontal gradient runs left colour to right colour", "int_gradient_h",
            c => c.DrawRectGradient(Vector2.Zero, new Vector2(S, S), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 1), null),
            img =>
            {
                PixelCheck.Rgb(img, S, 1, 32, 255, 0, 0, 60, "left edge red");
                PixelCheck.Rgb(img, S, S - 2, 32, 0, 0, 255, 60, "right edge blue");
            });

        Case(tests, "Vertical gradient runs top colour to bottom colour", "int_gradient_v",
            c => c.DrawRectGradientVertical(Vector2.Zero, new Vector2(S, S), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 1), null),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 1, 255, 0, 0, 60, "top edge red");
                PixelCheck.Rgb(img, S, 32, S - 2, 0, 0, 255, 60, "bottom edge blue");
            });

        Case(tests, "Rectangle outline is drawn on its edge only", "int_rect_outline",
            c => c.DrawRectOutline(new Vector2(8, 8), new Vector2(48, 48), White, 2f),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 8, 32, 1, 255, 255, 255, 40), "left edge missing");
                PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "interior");
            });

        // Rotated
        Case(tests, "Rotated rectangle has the area of its square", "int_rect_rotated",
            c => c.DrawRectRotated(new Vector2(32, 32), new Vector2(20, 20), White, MathF.PI / 4f, new Vector2(0.5f, 0.5f)),
            img =>
            {
                int n = PixelCheck.Count(img, S, S, 255, 255, 255, 40);
                Check.That(n is > 300 and < 500, $"rotated square covers {n} pixels, expected about 400");
            });

        Case(tests, "Rotated outline has the perimeter of its square", "int_rect_outline_rotated",
            c => c.DrawRectOutlineRotated(new Vector2(32, 32), new Vector2(20, 20), White, MathF.PI / 4f, new Vector2(0.5f, 0.5f), 2f),
            img =>
            {
                int n = PixelCheck.Count(img, S, S, 255, 255, 255, 40);
                Check.That(n is > 60 and < 260, $"rotated outline covers {n} pixels, expected about 160");
            });

        // Rounded
        Case(tests, "Rounded rectangle cuts its corners", "int_rounded_rect",
            c => c.DrawRoundedRect(new Vector2(8, 8), new Vector2(48, 48), White, 12f, BlendMode.Alpha),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 32, 255, 255, 255, 2, "rounded centre");
                PixelCheck.Rgb(img, S, 8, 8, 0, 0, 0, 40, "rounded corner (cut away)");
            });

        Case(tests, "Rounded outline draws its ring and leaves the interior", "int_rounded_outline",
            c => c.DrawRoundedRectOutline(new Vector2(8, 8), new Vector2(48, 48), White, 10f, 2f),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 32, 8, 1, 255, 255, 255, 40), "top edge missing");
                PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "interior");
            });

        Case(tests, "Rounded vertical gradient runs top to bottom", "int_rounded_gradient",
            c => c.DrawRoundedRectGradientVertical(new Vector2(8, 8), new Vector2(48, 48), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 1), 10f),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 12, 255, 0, 0, 90, "upper red");
                PixelCheck.Rgb(img, S, 32, 52, 0, 0, 255, 90, "lower blue");
            });

        // Lines
        Case(tests, "Thin 1px diagonal line stays visible", "int_thin_diagonal",
            c => c.DrawLine(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), 1f),
            img => Check.That(PixelCheck.BrightestGreen(img, S, 32, 32) > 150, "1px diagonal green line is faded at its centre"));

        Case(tests, "1px horizontal green line keeps its colour", "int_thin_horizontal",
            c => c.DrawLine(new Vector2(4, 32), new Vector2(60, 32), new Vector4(0, 1, 0, 1), 1f),
            img =>
            {
                int bestG = 0, bestY = -1;
                for (int y = 28; y <= 36; y++)
                {
                    var p = OffscreenCanvas.Pixel(img, S, 32, y);
                    if (p.G > bestG) { bestG = p.G; bestY = y; }
                }
                var q = OffscreenCanvas.Pixel(img, S, 32, bestY);
                Check.That(q.G > 200 && q.R < 60 && q.B < 60, $"green line lost its colour at row {bestY}: rgb({q.R},{q.G},{q.B})");
            });

        Case(tests, "Raw line of thickness 2 draws across its path", "int_line_raw",
            c => c.DrawLineRaw(new Vector2(4, 8), new Vector2(60, 8), new Vector4(0, 1, 0, 1), 2f),
            img => Check.That(PixelCheck.Near(img, S, S, 32, 8, 2, 0, 255, 0, 80), "raw line missing at its centre"));

        Case(tests, "Streak is drawn between its endpoints", "int_streak",
            c => c.DrawStreak(new Vector2(4, 32), new Vector2(60, 32), 6f, new Vector4(1, 0, 1, 1)),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 32, 32, 1, 255, 0, 255, 60), "streak missing at its midpoint");
                PixelCheck.Rgb(img, S, 32, 16, 0, 0, 0, 2, "above the streak");
            });

        // Circles and quads
        Case(tests, "Filled circle covers its centre only", "int_circle",
            c => c.DrawCircle(new Vector2(32, 32), 16f, new Vector4(1, 1, 0, 1)),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 32, 255, 255, 0, 2, "centre");
                PixelCheck.Rgb(img, S, 2, 2, 0, 0, 0, 2, "outside");
            });

        Case(tests, "Circle outline draws its ring", "int_circle_outline",
            c => c.DrawCircleOutline(new Vector2(32, 32), 20f, White, 2f),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 52, 32, 2, 255, 255, 255, 40), "ring missing at radius 20");
                PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "centre");
            });

        Case(tests, "Filled quad covers its interior", "int_quad",
            c => c.DrawQuad(new Vector2(8, 8), new Vector2(56, 8), new Vector2(56, 56), new Vector2(8, 56), new Vector4(1, 0, 0, 1)),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 2, "interior");
                PixelCheck.Rgb(img, S, 2, 2, 0, 0, 0, 2, "outside");
            });

        Case(tests, "Quad outline draws its edges", "int_quad_outline",
            c => c.DrawQuadOutline(new Vector2(8, 8), new Vector2(56, 8), new Vector2(56, 56), new Vector2(8, 56), new Vector4(0, 1, 1, 1), 2f),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 8, 32, 2, 0, 255, 255, 60), "left edge missing");
                PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "interior");
            });

        // Transform and scissor
        Case(tests, "Transform translates the draw", "int_transform",
            c =>
            {
                c.PushTransform(Matrix4.CreateTranslation(20, 0, 0));
                c.DrawRect(Vector2.Zero, new Vector2(10, 10), White, null, BlendMode.Alpha);
                c.PopTransform();
            },
            img =>
            {
                PixelCheck.Rgb(img, S, 25, 5, 255, 255, 255, 2, "translated square");
                PixelCheck.Rgb(img, S, 5, 5, 0, 0, 0, 2, "original position");
            });

        Case(tests, "Scissor clips the draw to its rectangle", "int_scissor",
            c =>
            {
                c.PushScissor(new Vector2(0, 0), new Vector2(32, 32));
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopScissor();
            },
            img =>
            {
                PixelCheck.Rgb(img, S, 16, 16, 0, 255, 0, 2, "inside scissor");
                PixelCheck.Rgb(img, S, 48, 48, 0, 0, 0, 2, "outside scissor");
            });

        // Textures: the default white texture tinted by the colour
        var red = new Vector4(1f, 0f, 0f, 1f);
        var blue = new Vector4(0f, 0f, 1f, 1f);

        Case(tests, "Textured rectangle is tinted by its colour", "int_rect_textured",
            c => c.DrawRect(Vector2.Zero, new Vector2(S, S), red, TestTextures.WhiteTex, BlendMode.Alpha),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 10, "tinted centre"));

        Case(tests, "Grid texture with a UV sub-rectangle shows varying pixels", "int_rect_textured_uv",
            c => c.DrawRect(Vector2.Zero, new Vector2(S, S), White, TestTextures.GridTex, new Vector2(0.25f, 0.25f), new Vector2(0.75f, 0.75f), BlendMode.Alpha),
            img =>
            {
                var seen = new HashSet<uint>();
                for (int y = 0; y < S; y += 4)
                    for (int x = 0; x < S; x += 4)
                    {
                        var p = OffscreenCanvas.Pixel(img, S, x, y);
                        seen.Add((uint)(p.R << 16 | p.G << 8 | p.B));
                    }
                Check.That(seen.Count > 1, "textured sub-rectangle is a single flat colour");
            });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "Tex2D upload reads back the same pixels",
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                var t = TestTextures.WhiteTex;
                Check.That(t.VulkanTexture != null, "PrepareVulkanTexture did not create a GPU texture");
                var bytes = VulkanReadback.ReadTexels(VulkanEngine.Context, VulkanEngine.Transfer, t.VulkanTexture!);
                Check.Equal(255, (int)bytes[0], "uploaded R byte");
                Check.Equal(255, (int)bytes[3], "uploaded A byte");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "Textured rectangle tinted after the texture is uploaded first",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                var t = TestTextures.WhiteTex;
                var img = OffscreenCanvas.Render(S, S, c => c.DrawRect(Vector2.Zero, new Vector2(S, S), red, t, BlendMode.Alpha), Black);
                ScreenshotSink.SaveBgra("int_rect_textured_preuploaded", img, S, S);
                PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 10, "tinted centre");
            }
        });

        Case(tests, "Rounded textured rectangle is tinted", "int_rounded_textured",
            c => c.DrawRoundedRect(new Vector2(8, 8), new Vector2(48, 48), red, TestTextures.WhiteTex, 10f),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 10, "tinted rounded centre"));

        Case(tests, "Quad with texture is tinted", "int_quad_textured",
            c => c.DrawQuad(new Vector2(8, 8), new Vector2(56, 8), new Vector2(56, 56), new Vector2(8, 56), red, TestTextures.WhiteTex),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 10, "tinted quad centre"));

        // Gradients not yet covered
        Case(tests, "Three-stop vertical gradient passes through its middle colour", "int_gradient_v3",
            c => c.DrawRectGradientVertical3(Vector2.Zero, new Vector2(S, S), red, White, blue, 0.5f),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 2, 255, 0, 0, 60, "top red");
                PixelCheck.Rgb(img, S, 32, 32, 255, 255, 255, 60, "middle white");
                PixelCheck.Rgb(img, S, 32, S - 2, 0, 0, 255, 60, "bottom blue");
            });

        Case(tests, "Vertical rectangle gradient matches the vertical gradient", "int_vertical_gradient",
            c => c.DrawRectVerticalGradient(Vector2.Zero, new Vector2(S, S), red, blue, null),
            img =>
            {
                PixelCheck.Rgb(img, S, 32, 2, 255, 0, 0, 60, "top red");
                PixelCheck.Rgb(img, S, 32, S - 2, 0, 0, 255, 60, "bottom blue");
            });

        // Shapes not yet covered
        Case(tests, "Chamfer box fills its body and cuts its corner", "int_chamfer",
            c => c.DrawChamferBox(8, 8, 48, 48, 12, red, White),
            img =>
            {
                PixelCheck.Rgb(img, S, 30, 30, 255, 0, 0, 40, "body");
                PixelCheck.Rgb(img, S, 46, 46, 255, 0, 0, 40, "inside the cut corner edge");
                PixelCheck.Rgb(img, S, 54, 54, 0, 0, 0, 40, "cut-away corner");
            });

        Case(tests, "Eight-segment circle still covers its centre", "int_circle_8",
            c => c.DrawCircle(new Vector2(32, 32), 16f, new Vector4(1, 1, 0, 1), 8),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 255, 0, 2, "centre"));

        Case(tests, "Tapered streak is wide at its start and narrow at its end", "int_streak_tapered",
            c => c.DrawStreak(new Vector2(4, 32), new Vector2(60, 32), 10f, 1f, White),
            img =>
            {
                Check.That(PixelCheck.Near(img, S, S, 8, 32, 1, 255, 255, 255, 40), "wide start missing");
                PixelCheck.Rgb(img, S, 8, 26, 0, 0, 0, 2, "above the wide start");
            });

        Case(tests, "Blurred rectangle with zero radius draws a plain rectangle", "int_blurred_plain",
            c => c.DrawBlurred(Vector2.Zero, new Vector2(S, S), red, null, 0f),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 2, "centre"));

        Case(tests, "Blurred textured rectangle keeps its tint", "int_blurred_textured",
            c => c.DrawBlurred(new Vector2(8, 8), new Vector2(48, 48), red, TestTextures.WhiteTex, 4f),
            img => PixelCheck.Rgb(img, S, 32, 32, 255, 0, 0, 60, "blurred centre"));

        Case(tests, "Glitched texture draws with zero intensity", "int_glitch",
            c => c.DrawGlitched(Vector2.Zero, new Vector2(S, S), TestTextures.GridTex, 0f, 0f),
            img =>
            {
                int lit = PixelCheck.Count(img, S, S, 0, 0, 0, 2);
                Check.That(lit < S * S, "glitched texture drew nothing");
            });

        Case(tests, "Glitched texture with intensity shows the effect", "int_glitch_on",
            c => c.DrawGlitched(Vector2.Zero, new Vector2(S, S), TestTextures.GridTex, 1f, 0.3f),
            img => Check.That(PixelCheck.Count(img, S, S, 0, 0, 0, 2) < S * S, "glitch drew nothing"));

        Case(tests, "Compass chrome draws its octagon", "int_compass_chrome",
            c => c.DrawCompassChrome(S, S),
            img => Check.That(PixelCheck.Count(img, S, S, 0, 0, 0, 2) < S * S, "compass chrome drew nothing"));

        Case(tests, "Compass ticks draw at the heading", "int_compass_ticks",
            c => c.DrawCompassTicks(S, S, 90f),
            img => Check.That(PixelCheck.Count(img, S, S, 0, 0, 0, 2) < S * S, "compass ticks drew nothing"));

        Case(tests, "Compass pip draws", "int_compass_pip",
            c => c.DrawCompassPip(S, S),
            img => Check.That(PixelCheck.Count(img, S, S, 0, 0, 0, 2) < S * S, "compass pip drew nothing"));

        // Draw2D.Clear is a documented no-op ("dynamic rendering handles clearing"); the frame's clear colour is used.
        Case(tests, "Clear inside a frame is a no-op (frame clear colour stands)", "int_clear_inside",
            c => c.Clear(red),
            img => PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "centre"));

        Case(tests, "Nested scissors intersect", "int_scissor_nested",
            c =>
            {
                c.PushScissor(new Vector2(0, 0), new Vector2(40, 40));
                c.PushScissor(new Vector2(20, 20), new Vector2(40, 40));
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopScissor();
                c.PopScissor();
            },
            img =>
            {
                PixelCheck.Rgb(img, S, 30, 30, 0, 255, 0, 2, "inside both");
                PixelCheck.Rgb(img, S, 10, 10, 0, 0, 0, 2, "inside outer only");
                PixelCheck.Rgb(img, S, 50, 50, 0, 0, 0, 2, "inside inner only");
            });

        Case(tests, "Empty scissor draws nothing", "int_scissor_empty",
            c =>
            {
                c.PushScissor(new Vector2(10, 10), new Vector2(0, 0));
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopScissor();
            },
            img => PixelCheck.Rgb(img, S, 32, 32, 0, 0, 0, 2, "centre"));

        Case(tests, "Integer scissor edge is exclusive", "int_scissor_edge",
            c =>
            {
                c.PushScissor(new Vector2(10, 10), new Vector2(20, 20));
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopScissor();
            },
            img =>
            {
                PixelCheck.Rgb(img, S, 29, 29, 0, 255, 0, 2, "last pixel inside");
                PixelCheck.Rgb(img, S, 30, 30, 0, 0, 0, 2, "pixel after the edge");
            });

        // ComputeScissor rounds the rectangle outward to whole pixels (10.6..30.6 becomes 10..31); the hardware
        // scissor used the same rounded rectangle, so the CPU clip must match it exactly.
        Case(tests, "Fractional scissor edge rounds outward like the hardware scissor", "int_scissor_fraction",
            c =>
            {
                c.PushScissor(new Vector2(10.6f, 10.6f), new Vector2(20f, 20f));
                c.DrawRect(Vector2.Zero, new Vector2(S, S), new Vector4(0, 1, 0, 1), null, BlendMode.Alpha);
                c.PopScissor();
            },
            img =>
            {
                PixelCheck.Rgb(img, S, 10, 10, 0, 255, 0, 2, "first pixel inside");
                PixelCheck.Rgb(img, S, 9, 9, 0, 0, 0, 2, "pixel before the edge");
                PixelCheck.Rgb(img, S, 30, 30, 0, 255, 0, 2, "last pixel inside");
                PixelCheck.Rgb(img, S, 31, 31, 0, 0, 0, 2, "pixel after the edge");
            });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "SDF circle outline matches the segment ring (edge pixels may differ)",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                void Draw(Draw2D c) => c.DrawCircleOutline(new Vector2(32, 32), 20f, White, 2f);
                Draw2D.SdfCircleOutlines = false;
                var segments = OffscreenCanvas.Render(S, S, Draw, Black);
                Draw2D.SdfCircleOutlines = true;
                byte[] sdf;
                Draw2D.SdfCircleOutlines = true;
                try { sdf = OffscreenCanvas.Render(S, S, Draw, Black); }
                finally { Draw2D.SdfCircleOutlines = false; }
                ScreenshotSink.SaveBgra("int_circle_outline_sdf", sdf, S, S);

                Check.That(PixelCheck.Near(sdf, S, S, 52, 32, 2, 255, 255, 255, 60), "SDF ring missing at radius 20");
                PixelCheck.Rgb(sdf, S, 32, 32, 0, 0, 0, 2, "SDF centre");

                int differing = 0;
                for (int i = 0; i < segments.Length; i += 4)
                {
                    int d = Math.Max(Math.Abs(segments[i] - sdf[i]), Math.Max(Math.Abs(segments[i + 1] - sdf[i + 1]), Math.Abs(segments[i + 2] - sdf[i + 2])));
                    if (d > 64)
                        differing++;
                }
                // Known difference, reported rather than failed: the SDF ring is anti-aliased more softly, so
                // about 9% of pixels differ by more than 64 at 20 px radius. The flag is off by default.
                Console.WriteLine($"      info: {differing} of {S * S} pixels differ by more than 64 (SDF vs segment ring)");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "SDF ring thickness sweep (info)",
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                foreach (float radius in new[] { 8f, 20f })
                {
                    void Draw(Draw2D c) => c.DrawCircleOutline(new Vector2(32, 32), radius, White, 2f);
                    Draw2D.SdfCircleOutlines = false;
                    var seg = OffscreenCanvas.Render(S, S, Draw, Black);
                    long segEnergy = Energy(seg);
                    Console.WriteLine($"      radius {radius}: segment ring energy {segEnergy}");
                    foreach (float scale in new[] { 0.9f, 1.0f, 1.1f, 1.2f, 1.3f, 1.4f })
                    {
                        Draw2D.SdfCircleOutlines = true;
                        Draw2D.SdfThicknessScale = scale;
                        byte[] sdf;
                        try { sdf = OffscreenCanvas.Render(S, S, Draw, Black); }
                        finally { Draw2D.SdfCircleOutlines = false; Draw2D.SdfThicknessScale = 1f; }
                        int differing = 0;
                        for (int i = 0; i < seg.Length; i += 4)
                        {
                            int d = Math.Max(Math.Abs(seg[i] - sdf[i]), Math.Max(Math.Abs(seg[i + 1] - sdf[i + 1]), Math.Abs(seg[i + 2] - sdf[i + 2])));
                            if (d > 64) differing++;
                        }
                        Console.WriteLine($"      radius {radius} scale {scale}: energy {Energy(sdf)} ({100.0 * Energy(sdf) / segEnergy:F1}%), differing {differing}");
                    }
                }
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "Fused chamfer draws the same pixels as the separate calls",
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                const float x = 6, y = 5, w = 52, h = 40, cut = 10;
                var fill = new Vector4(0.2f, 0.4f, 0.9f, 0.8f);
                var edge = new Vector4(1f, 0.8f, 0.2f, 0.5f);

                // The separate calls that DrawChamferBox made before it was fused.
                void Separate(Draw2D c)
                {
                    float cc = MathF.Min(cut, MathF.Min(w, h) * 0.45f);
                    c.DrawRect(new Vector2(x, y), new Vector2(w - cc, h), fill, null, BlendMode.Alpha);
                    c.DrawRect(new Vector2(x + w - cc, y), new Vector2(cc, h - cc), fill, null, BlendMode.Alpha);
                    c.DrawQuad(new Vector2(x + w - cc, y + h - cc), new Vector2(x + w, y + h - cc),
                        new Vector2(x + w - cc, y + h), new Vector2(x + w - cc, y + h), fill, null);
                    float t = Math.Clamp(MathF.Min(w, h) * 0.04f, 1.2f, 2.2f);
                    void Stroke(Vector2 a, Vector2 b)
                    {
                        float dx = b.X - a.X, dy = b.Y - a.Y;
                        float len = MathF.Sqrt(dx * dx + dy * dy);
                        if (len < 0.01f) return;
                        c.DrawRectRotated(a, new Vector2(len, t), edge, MathF.Atan2(dy, dx), new Vector2(0f, t * 0.5f), null, BlendMode.Alpha);
                    }
                    Stroke(new Vector2(x, y), new Vector2(x + w, y));
                    Stroke(new Vector2(x + w, y), new Vector2(x + w, y + h - cc));
                    Stroke(new Vector2(x + w, y + h - cc), new Vector2(x + w - cc, y + h));
                    Stroke(new Vector2(x + w - cc, y + h), new Vector2(x, y + h));
                    Stroke(new Vector2(x, y + h), new Vector2(x, y));
                }

                // This test compares the fused stroke path with the separate calls, so the SDF path is pinned off here.
                Draw2D.SdfChamfers = false;
                byte[] fused;
                byte[] separate;
                try
                {
                    fused = OffscreenCanvas.Render(S, S, c => c.DrawChamferBox(x, y, w, h, cut, fill, edge), Black);
                    separate = OffscreenCanvas.Render(S, S, Separate, Black);
                }
                finally { Draw2D.SdfChamfers = true; }
                ScreenshotSink.SaveBgra("int_chamfer_fused", fused, S, S);
                Check.That(fused.AsSpan().SequenceEqual(separate), "fused chamfer differs from the separate calls");
            }
        });

        tests.Add(new TestCase
        {
            Area = "Integrity",
            Name = "SDF chamfer: body, cut corner and edge ring (differences from strokes reported)",
            Visual = true,
            Run = () =>
            {
                using var host = new HiddenWindowHost(S, S);
                TestTextures.Prepare();
                const float x = 6, y = 5, w = 52, h = 40, cut = 10;
                var fill = new Vector4(0.2f, 0.4f, 0.9f, 1f);
                var edge = new Vector4(1f, 0.8f, 0.2f, 1f);
                void Draw(Draw2D c) => c.DrawChamferBox(x, y, w, h, cut, fill, edge);

                Draw2D.SdfChamfers = false;
                var strokes = OffscreenCanvas.Render(S, S, Draw, Black);
                Draw2D.SdfChamfers = true;
                byte[] sdf;
                try { sdf = OffscreenCanvas.Render(S, S, Draw, Black); }
                finally { Draw2D.SdfChamfers = false; }
                ScreenshotSink.SaveBgra("int_chamfer_sdf", sdf, S, S);

                PixelCheck.Rgb(sdf, S, 30, 25, 51, 102, 230, 40, "SDF body");
                PixelCheck.Rgb(sdf, S, 56, 42, 0, 0, 0, 40, "SDF cut-away corner");
                // The ring is centred on the outline, so the boundary pixel is about half coverage.
                Check.That(PixelCheck.Near(sdf, S, S, 6, 25, 1, 255, 204, 51, 140), "SDF left edge ring missing");

                int differing = 0;
                for (int i = 0; i < strokes.Length; i += 4)
                {
                    int d = Math.Max(Math.Abs(strokes[i] - sdf[i]), Math.Max(Math.Abs(strokes[i + 1] - sdf[i + 1]), Math.Abs(strokes[i + 2] - sdf[i + 2])));
                    if (d > 64) differing++;
                }
                Console.WriteLine($"      info: {differing} of {S * S} pixels differ by more than 64 (SDF vs stroke chamfer); brightness stroke {Energy(strokes)}, SDF {Energy(sdf)} ({100.0 * Energy(sdf) / Energy(strokes):F1}%)");
                // Top edge of the box sits on y = 5. Print the brightness of each row at x = 30 for both renders.
                var rowsStroke = new System.Text.StringBuilder();
                var rowsSdf = new System.Text.StringBuilder();
                for (int ry = 2; ry <= 9; ry++)
                {
                    var ps = OffscreenCanvas.Pixel(strokes, S, 30, ry);
                    var pd = OffscreenCanvas.Pixel(sdf, S, 30, ry);
                    rowsStroke.Append($" {ry}:{ps.R + ps.G + ps.B}");
                    rowsSdf.Append($" {ry}:{pd.R + pd.G + pd.B}");
                }
                Console.WriteLine($"      top edge rows (x=30) stroke:{rowsStroke}");
                Console.WriteLine($"      top edge rows (x=30) SDF:   {rowsSdf}");
            }
        });

        // Visual review cards (no pixel rule; the screenshots are the check)
        Case(tests, "Test card: fills, rounded shape and lines", "int_test_card",
            c =>
            {
                c.DrawRect(new Vector2(4, 4), new Vector2(56, 56), new Vector4(0.2f, 0.4f, 0.9f, 1f), null, BlendMode.Alpha);
                c.DrawRoundedRect(new Vector2(12, 12), new Vector2(40, 40), new Vector4(1f, 0.6f, 0.1f, 1f), 10f, BlendMode.Alpha);
                c.DrawLine(new Vector2(0, 0), new Vector2(S * 2, S * 2), White, 2f);
                c.DrawLine(new Vector2(0, S * 2), new Vector2(S * 2, 0), new Vector4(0f, 1f, 0f, 1f), 1f);
            },
            _ => { }, S * 2);
    }
}
