using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>Preferred HDR output encoding when display HDR is enabled.</summary>
    public enum HdrOutputMode
    {
        /// <summary>Prefer scRGB (FP16 linear) for editor SceneView; else HDR10; else SDR.</summary>
        Auto = 0,
        /// <summary>Extended sRGB linear (scRGB) — best fit for SceneView + UI chrome.</summary>
        Scrgb = 1,
        /// <summary>HDR10 ST.2084 PQ (10-bit). UI chrome is approximate on this path.</summary>
        Hdr10 = 2,
    }

    /// <summary>Resolved present path after capability checks.</summary>
    public enum HdrPresentKind
    {
        Sdr = 0,
        Scrgb = 1,
        Hdr10 = 2,
    }

    /// <summary>
    /// Editor-global display-HDR settings (Vulkan). Scene lighting is already HDR float;
    /// this controls the final present encoding / swapchain color space for the editor
    /// window (SceneView + UI chrome). Persisted in editor_config.json, not the scene.
    /// </summary>
    public static class HdrDisplay
    {
        public static bool Enable { get; set; } = false;
        public static HdrOutputMode PreferredMode { get; set; } = HdrOutputMode.Auto;
        public static float PaperWhiteNits { get; set; } = 200f;
        public static float MaxNits { get; set; } = 1000f;
        /// <summary>Scales SDR UI chrome when the swapchain is HDR (scRGB reference ≈ 80 nits).</summary>
        public static float UiBrightness { get; set; } = 1.0f;

        public static HdrPresentKind ActiveKind { get; private set; } = HdrPresentKind.Sdr;
        public static Format PresentColorFormat { get; private set; } = Format.R8G8B8A8Unorm;
        public static ColorSpaceKHR PresentColorSpace { get; private set; } = ColorSpaceKHR.SpaceSrgbNonlinearKhr;
        public static bool IsHdrActive => ActiveKind != HdrPresentKind.Sdr;
        public static string StatusText { get; private set; } = "SDR";

        /// <summary>Fired after swapchain preference / present format may have changed.</summary>
        public static event Action? OnPresentModeChanged;

        public static float DefaultPaperWhiteNits => 200f; // Windows typical SDR reference white on HDR displays
        public static float DefaultMaxNits => 1000f;       // Common HDR peak / Narkowicz curve target
        public static float DefaultUiBrightness => 1f;     // 1 = paper white (MS: UI *= paper/80)
        public static HdrOutputMode DefaultPreferredMode => HdrOutputMode.Auto;

        public static void ResetToDefaults()
        {
            Enable = false;
            PreferredMode = DefaultPreferredMode;
            PaperWhiteNits = DefaultPaperWhiteNits;
            MaxNits = DefaultMaxNits;
            UiBrightness = DefaultUiBrightness;
            ClampSettings();
        }

        public static void ClampSettings()
        {
            PaperWhiteNits = Math.Clamp(PaperWhiteNits, 80f, 1000f);
            MaxNits = Math.Clamp(MaxNits, PaperWhiteNits, 10000f);
            UiBrightness = Math.Clamp(UiBrightness, 0.25f, 1.5f);
        }

        /// <summary>
        /// Query surface support and optionally apply PreferHdr on the live swapchain.
        /// Call after toggling settings or loading a scene.
        /// </summary>
        public static void Apply(bool recreateSwapchain = true)
        {
            ClampSettings();

            var prevKind = ActiveKind;
            var prevFormat = PresentColorFormat;

            ResolveActiveMode(out var kind, out var format, out var colorSpace, out var status);
            ActiveKind = kind;
            PresentColorFormat = format;
            PresentColorSpace = colorSpace;
            StatusText = status;

            bool wantHdr = Enable && kind != HdrPresentKind.Sdr;
            var swap = VulkanEngine.Swapchain;
            if (swap != null)
            {
                bool changed = swap.PreferHdr != wantHdr
                    || (wantHdr && (swap.PreferredHdrFormat != format || swap.PreferredHdrColorSpace != colorSpace));
                swap.PreferHdr = wantHdr;
                swap.PreferredHdrFormat = format;
                swap.PreferredHdrColorSpace = colorSpace;
                if (recreateSwapchain && changed)
                {
                    try
                    {
                        var ext = swap.Extent;
                        if (ext.Width > 0 && ext.Height > 0)
                            swap.Recreate(ext.Width, ext.Height);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[HdrDisplay] Swapchain recreate failed: {ex.Message}");
                        ActiveKind = HdrPresentKind.Sdr;
                        PresentColorFormat = Format.R8G8B8A8Unorm;
                        PresentColorSpace = ColorSpaceKHR.SpaceSrgbNonlinearKhr;
                        StatusText = "HDR requested — swapchain recreate failed (SDR)";
                        swap.PreferHdr = false;
                    }
                }
            }

            if (prevKind != ActiveKind || prevFormat != PresentColorFormat)
            {
                try { OnPresentModeChanged?.Invoke(); }
                catch (Exception ex) { Console.WriteLine($"[HdrDisplay] OnPresentModeChanged: {ex.Message}"); }
            }
        }

        public static void RefreshStatusOnly()
        {
            ResolveActiveMode(out var kind, out var format, out var colorSpace, out var status);
            if (!Enable)
            {
                StatusText = ProbeSupportSummary() + " (HDR off)";
                return;
            }
            ActiveKind = kind;
            PresentColorFormat = format;
            PresentColorSpace = colorSpace;
            StatusText = status;
        }

        private static string ProbeSupportSummary()
        {
            var swap = VulkanEngine.Swapchain;
            if (swap == null) return "No swapchain";
            bool scrgb = swap.SupportsHdrFormat(Format.R16G16B16A16Sfloat, ColorSpaceKHR.SpaceExtendedSrgbLinearExt);
            bool hdr10 = swap.SupportsHdrFormat(Format.A2B10G10R10UnormPack32, ColorSpaceKHR.SpaceHdr10ST2084Ext)
                      || swap.SupportsHdrFormat(Format.A2R10G10B10UnormPack32, ColorSpaceKHR.SpaceHdr10ST2084Ext);
            if (scrgb && hdr10) return "Display supports scRGB + HDR10";
            if (scrgb) return "Display supports scRGB";
            if (hdr10) return "Display supports HDR10";
            return "Display HDR formats unavailable";
        }

        private static void ResolveActiveMode(out HdrPresentKind kind, out Format format, out ColorSpaceKHR colorSpace, out string status)
        {
            kind = HdrPresentKind.Sdr;
            format = Format.R8G8B8A8Unorm;
            colorSpace = ColorSpaceKHR.SpaceSrgbNonlinearKhr;
            status = "SDR";

            if (!Enable)
            {
                status = ProbeSupportSummary() + " (HDR off)";
                return;
            }

            var swap = VulkanEngine.Swapchain;
            if (swap == null)
            {
                status = "HDR on — waiting for swapchain";
                return;
            }

            bool Want(HdrOutputMode mode) =>
                PreferredMode == mode || PreferredMode == HdrOutputMode.Auto;

            // scRGB first for SceneView + UI.
            if (Want(HdrOutputMode.Scrgb) || PreferredMode == HdrOutputMode.Auto)
            {
                if (swap.SupportsHdrFormat(Format.R16G16B16A16Sfloat, ColorSpaceKHR.SpaceExtendedSrgbLinearExt))
                {
                    kind = HdrPresentKind.Scrgb;
                    format = Format.R16G16B16A16Sfloat;
                    colorSpace = ColorSpaceKHR.SpaceExtendedSrgbLinearExt;
                    status = $"HDR active (scRGB) — paper {PaperWhiteNits:0} nits / max {MaxNits:0}";
                    return;
                }
                if (PreferredMode == HdrOutputMode.Scrgb)
                {
                    status = "HDR on — scRGB not supported (SDR fallback)";
                    return;
                }
            }

            if (Want(HdrOutputMode.Hdr10) || PreferredMode == HdrOutputMode.Auto)
            {
                if (swap.SupportsHdrFormat(Format.A2B10G10R10UnormPack32, ColorSpaceKHR.SpaceHdr10ST2084Ext))
                {
                    kind = HdrPresentKind.Hdr10;
                    format = Format.A2B10G10R10UnormPack32;
                    colorSpace = ColorSpaceKHR.SpaceHdr10ST2084Ext;
                    status = $"HDR active (HDR10 PQ) — paper {PaperWhiteNits:0} nits / max {MaxNits:0}";
                    return;
                }
                if (swap.SupportsHdrFormat(Format.A2R10G10B10UnormPack32, ColorSpaceKHR.SpaceHdr10ST2084Ext))
                {
                    kind = HdrPresentKind.Hdr10;
                    format = Format.A2R10G10B10UnormPack32;
                    colorSpace = ColorSpaceKHR.SpaceHdr10ST2084Ext;
                    status = $"HDR active (HDR10 PQ) — paper {PaperWhiteNits:0} nits / max {MaxNits:0}";
                    return;
                }
                if (PreferredMode == HdrOutputMode.Hdr10)
                {
                    status = "HDR on — HDR10 not supported (SDR fallback)";
                    return;
                }
            }

            status = "HDR on — no supported HDR surface format (SDR fallback)";
        }

        /// <summary>Tonemap output mode pushed to the shader: 0 SDR, 1 scRGB, 2 HDR10.</summary>
        public static int TonemapOutputMode => ActiveKind switch
        {
            HdrPresentKind.Scrgb => 1,
            HdrPresentKind.Hdr10 => 2,
            _ => 0
        };
    }
}
