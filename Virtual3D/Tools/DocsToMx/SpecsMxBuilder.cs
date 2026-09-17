using Virtual3D.Documents;

namespace DocsToMx;

/// <summary>
/// Standalone system-requirements MX (exactly three index pages) built with
/// <see cref="MX"/> — the same engine document API used by Project Audit.
/// </summary>
internal static class SpecsMxBuilder
{
    public static MX Build()
    {
        var mx = new MX
        {
            Title = "Virtual3D System Requirements",
            Author = "Virtual3D",
            Summary = "Minimum, recommended, and ray/path-tracing hardware for the Virtual3D engine and editor.",
            Created = DateTime.Now,
            Modified = DateTime.Now
        };
        mx.Properties["kind"] = "system-requirements";
        mx.Properties["product"] = "Virtual3D";

        var min = mx.AddPage("min-specs", "Min Specs");
        mx.AddIndex("min-specs", "Min Specs", min.Id);
        FillMin(mx, min);

        var rec = mx.AddPage("recommended-specs", "Recommended Specs");
        mx.AddIndex("recommended-specs", "Recommended Specs", rec.Id);
        FillRecommended(mx, rec);

        var rt = mx.AddPage("recommended-specs-ray-path-tracing", "Recommended Specs for Ray/Path tracing");
        mx.AddIndex("recommended-specs-ray-path-tracing", "Recommended Specs for Ray/Path tracing", rt.Id);
        FillRayPath(mx, rt);

        return mx;
    }

    private static void FillMin(MX mx, MxPage page)
    {
        mx.AddHeading(page, 1, "Min Specs", "title");
        mx.AddParagraph(page,
            "Lowest hardware that can start the Vulkan engine, open the editor, and run a packaged game. " +
            "Expect 1080p at reduced quality, the Performance ray-tracing preset, and no editor AI workers.");

        mx.AddCallout(page, "warning",
            "Vulkan device selection requires hardware ray tracing. Without VK_KHR_ray_tracing_pipeline and " +
            "VK_KHR_acceleration_structure the engine throws \"No suitable Ray Tracing GPU found.\" GTX 10/16-series, " +
            "RX 500/5000, and RX 6500 XT cannot run the current Vulkan path.");

        mx.AddHeading(page, 2, "Hardware", "hardware");
        mx.AddTable(page,
            new[] { "Item", "Minimum" },
            new IReadOnlyList<string>[]
            {
                new[] { "OS", "Windows 10 2004 (build 19041) 64-bit, or Windows 11" },
                new[] { "CPU", "x64, 4 cores (Intel Core i5-8400 / AMD Ryzen 5 2600 class)" },
                new[] { "System RAM", "8 GB for GamePlayer; 16 GB for the editor" },
                new[] { "GPU", "Hardware RT GPU with Vulkan 1.3 (see examples below)" },
                new[] { "VRAM", "6 GB dedicated" },
                new[] { "Storage", "SSD, ~8 GB for the editor plus project files" },
                new[] { "Display", "1920 x 1080" },
                new[] { "Runtime", ".NET 11, x64 only" },
                new[] { "Audio", "OpenAL-capable output" }
            });

        mx.AddHeading(page, 2, "Example GPUs", "gpus");
        mx.AddParagraph(page,
            "Any GPU in this class must expose Vulkan 1.3 plus ray-tracing pipeline and acceleration-structure extensions, with current vendor drivers.");
        mx.AddTable(page,
            new[] { "Vendor", "Example (minimum class)" },
            new IReadOnlyList<string>[]
            {
                new[] { "NVIDIA", "GeForce RTX 2060 6 GB, RTX 3050 8 GB" },
                new[] { "AMD", "Radeon RX 6600 8 GB, RX 7600 8 GB" },
                new[] { "Intel", "Arc A750 8 GB" }
            });

        mx.AddHeading(page, 2, "What the engine actually requires", "engine");
        mx.AddParagraph(page,
            "The Vulkan instance requests API version 1.3. Logical-device creation enables ray tracing, acceleration structures, " +
            "buffer device address, descriptor indexing, 16-bit storage, shader float16, timeline semaphores, dynamic rendering, " +
            "synchronization2, geometry shaders, anisotropy, and the swapchain. Deferred host operations are required to build BLAS/TLAS.");
        mx.AddList(page, new (string, string?)[]
        {
            ("Shipped games always use Vulkan. DX12 is editor-only and has no ray tracing.", null),
            ("Physics is Jolt on the CPU; audio is OpenAL; video decode is FFmpeg.", null),
            ("Optional extras (mesh shaders, VRS, FSR3, unified image layouts) are probed and skipped when missing.", null)
        });

        mx.AddHeading(page, 2, "Engine vs editor vs game", "products");
        mx.AddTable(page,
            new[] { "Product", "At this tier" },
            new IReadOnlyList<string>[]
            {
                new[] { "GamePlayer", "Vulkan only. 1080p, TSR or native, Performance RT (1 bounce, 2 denoise passes)." },
                new[] { "Editor / S3DEditor", "Same GPU gate. Close unused views; skip AI Chat and image gen." },
                new[] { "DX12 editor path", "Feature Level 11.0+ if you force DX12. Raster only; not used for packaged games." }
            });

        mx.AddParagraph(page, "Also see:", bold: true);
        mx.AddList(page, new (string, string?)[]
        {
            ("Recommended Specs", MX.PageHref("recommended-specs")),
            ("Recommended Specs for Ray/Path tracing", MX.PageHref("recommended-specs-ray-path-tracing"))
        });
    }

    private static void FillRecommended(MX mx, MxPage page)
    {
        mx.AddHeading(page, 1, "Recommended Specs", "title");
        mx.AddParagraph(page,
            "Comfortable 1080p to 1440p for the editor and packaged games: deferred raster, default ray-tracing setup " +
            "(2 bounces, 4 denoise passes, shadows and reflections), post-process, and FSR3 or TSR when you need extra headroom.");

        mx.AddHeading(page, 2, "Hardware", "hardware");
        mx.AddTable(page,
            new[] { "Item", "Recommended" },
            new IReadOnlyList<string>[]
            {
                new[] { "OS", "Windows 11 64-bit (Windows 10 2004+ still works)" },
                new[] { "CPU", "x64, 6 to 8 cores (Intel Core i5-12400 / AMD Ryzen 5 5600 class)" },
                new[] { "System RAM", "32 GB" },
                new[] { "GPU", "RTX 4060 Ti / RTX 4070 12 GB, RX 7700 XT 12 GB, or Arc B580 12 GB" },
                new[] { "VRAM", "12 GB dedicated" },
                new[] { "Storage", "NVMe SSD; 20 GB+ free for the editor, caches, and a mid-size project" },
                new[] { "Display", "2560 x 1440" },
                new[] { "Runtime", ".NET 11, x64" }
            });

        mx.AddHeading(page, 2, "Why this tier", "why");
        mx.AddList(page, new (string, string?)[]
        {
            ("G-buffer, hybrid HDR, RT denoise ping-pong, and UI views share VRAM. 12 GB keeps 1440p stable.", null),
            ("The editor compiles C# (Roslyn), runs Jolt, FFmpeg, and several Scene Views; 8 GB system RAM is tight.", null),
            ("FSR3 is skipped in the editor to cut GPU load; packaged games can use FSR3 or TSR.", null),
            ("Mesh shaders, VRS, and present-wait are optional speedups when the driver exposes them.", null)
        });

        mx.AddHeading(page, 2, "Editor extras (optional)", "editor");
        mx.AddCallout(page, "info",
            "AI Chat loads Qwen3-8B Q4_K_M through LLamaSharp Vulkan (~5 GB extra VRAM). Image gen is a separate SdWorker " +
            "(sd.cpp Vulkan, DreamShaper). Closing Chat unloads GPU workers; LLM and SD stay mutually exclusive so they do not heap-crash.");
        mx.AddParagraph(page,
            "Treat AI Chat as an add-on: stay on the 12 GB card for scene work, or use 16 GB+ VRAM and 32 GB RAM if you keep the LLM resident.");

        mx.AddHeading(page, 2, "Target quality", "quality");
        mx.AddTable(page,
            new[] { "Setting", "Value" },
            new IReadOnlyList<string>[]
            {
                new[] { "Resolution", "1080p native or 1440p with TSR/FSR3 in game" },
                new[] { "Ray tracing setup", "Default (2 bounces, temporal + spatial denoise)" },
                new[] { "Shadows / reflections", "On" },
                new[] { "Upscale", "TSR in editor; FSR3 or TSR in GamePlayer" }
            });

        mx.AddParagraph(page, "Also see:", bold: true);
        mx.AddList(page, new (string, string?)[]
        {
            ("Min Specs", MX.PageHref("min-specs")),
            ("Recommended Specs for Ray/Path tracing", MX.PageHref("recommended-specs-ray-path-tracing"))
        });
    }

    private static void FillRayPath(MX mx, MxPage page)
    {
        mx.AddHeading(page, 1, "Recommended Specs for Ray/Path tracing", "title");
        mx.AddParagraph(page,
            "Virtual3D traces with Vulkan ray-tracing pipelines (VK_KHR_ray_tracing_pipeline), not an offline CPU path tracer. " +
            "\"Path tracing\" here means the high-bounce editor setups: Cinematic (4 bounces), Soft Indirect (5), and High Quality (6), " +
            "with 4 denoise passes, firefly clamp, and hybrid HDR compose. Pipeline recursion depth is 2; bounce count in RtSettings is 1 to 8.");

        mx.AddCallout(page, "info",
            "Hardware RT is already a minimum Vulkan requirement. This page is the GPU/VRAM you want so High Quality, Cinematic, " +
            "and Soft Indirect stay interactive at 1440p instead of collapsing to the Performance (1 bounce) preset.");

        mx.AddHeading(page, 2, "Hardware", "hardware");
        mx.AddTable(page,
            new[] { "Item", "Recommended for RT / high-bounce" },
            new IReadOnlyList<string>[]
            {
                new[] { "OS", "Windows 11 64-bit" },
                new[] { "CPU", "x64, 8+ cores (Intel Core i7-12700 / AMD Ryzen 7 5800X class)" },
                new[] { "System RAM", "32 GB (64 GB if you also run editor AI + large scenes)" },
                new[] { "GPU", "RTX 4070 Ti Super / RTX 4080 / RTX 5070 Ti 16 GB; RX 7900 XT / 7900 XTX / 9070 XT 16-24 GB" },
                new[] { "VRAM", "16 GB dedicated (24 GB for 4K or High Quality + heavy textures)" },
                new[] { "Storage", "NVMe SSD" },
                new[] { "Display", "2560 x 1440 native, or 3840 x 2160 with FSR3/TSR in game" }
            });

        mx.AddHeading(page, 2, "Ray-tracing setups vs cost", "presets");
        mx.AddParagraph(page,
            "Named packs in Render Settings > Ray Tracing. They change bounces, denoise, and environment intensity; reflection lobe is a separate quality enum.");
        mx.AddTable(page,
            new[] { "Setup", "Bounces", "Notes" },
            new IReadOnlyList<string>[]
            {
                new[] { "Performance", "1", "Min-spec RT. Short ray distance, 2 denoise passes." },
                new[] { "Default", "2", "Shadows + reflections, 4 denoise passes. Recommended-spec target." },
                new[] { "Interior / glossy / wet / studio", "3", "More indirect; keep 12 GB+ VRAM." },
                new[] { "Cinematic", "4", "Heavier indirect + denoise. Prefer 16 GB." },
                new[] { "Soft Indirect", "5", "Path-like multi-bounce; 16 GB+ at 1440p." },
                new[] { "High Quality", "6", "Highest bounce pack (max in UI is 8). 16-24 GB VRAM." },
                new[] { "Raw Noisy", "2", "Denoise and temporal off. Debug / look-dev only." }
            });

        mx.AddHeading(page, 2, "Features that burn RT time", "features");
        mx.AddList(page, new (string, string?)[]
        {
            ("RT shadows and reflections (billboard particles can appear in reflection bounces).", null),
            ("Dielectric / wet-floor reflections (Fresnel), extra bounce energy (Indirect Scale), IBL env intensity.", null),
            ("Spatial denoise (up to 4 passes) plus temporal history; firefly clamp on HDR hits.", null),
            ("Hybrid HDR compose of raster particles over the ray image; G-buffer and linear depth for TSR/FSR3.", null),
            ("A dedicated compute queue is used when the GPU exposes one (async compute family).", null)
        });

        mx.AddHeading(page, 2, "Practical targets", "targets");
        mx.AddTable(page,
            new[] { "Goal", "Advice" },
            new IReadOnlyList<string>[]
            {
                new[] { "1440p interactive High Quality", "16 GB RT GPU, reduce other views, keep texture sizes reasonable." },
                new[] { "4K game", "Same GPU with FSR3 or TSR; native 4K High Quality wants 24 GB class." },
                new[] { "Editor + LLM", "Unload Chat before heavy RT; Qwen3-8B Q4 needs ~5 GB extra VRAM." }
            });

        mx.AddParagraph(page, "Also see:", bold: true);
        mx.AddList(page, new (string, string?)[]
        {
            ("Min Specs", MX.PageHref("min-specs")),
            ("Recommended Specs", MX.PageHref("recommended-specs"))
        });
    }
}
