using System;

namespace Virtual3D.Video
{
    public enum CineExportResolutionPreset
    {
        Hd720,
        Hd1080,
        Uhd4K,
        Custom
    }

    public enum CineExportEncoderType
    {
        CpuH264,
        GpuH264,
        CpuH265,
        GpuH265,
        GpuAv1
    }

    public enum CineExportQualityPreset
    {
        Low,
        Medium,
        High
    }

    /// <summary>User-selected cinematic export options.</summary>
    public sealed class CineExportSettings
    {
        public CineExportResolutionPreset ResolutionPreset { get; set; } = CineExportResolutionPreset.Hd1080;
        public int CustomWidth { get; set; } = 1920;
        public int CustomHeight { get; set; } = 1080;
        public int FrameRate { get; set; } = 30;
        public CineExportEncoderType EncoderType { get; set; } = CineExportEncoderType.CpuH264;
        public CineExportQualityPreset Quality { get; set; } = CineExportQualityPreset.Medium;

        public static bool UsesGpu(CineExportEncoderType type)
            => type is CineExportEncoderType.GpuH264
                or CineExportEncoderType.GpuH265
                or CineExportEncoderType.GpuAv1;

        public void GetOutputSize(out int width, out int height)
        {
            switch (ResolutionPreset)
            {
                case CineExportResolutionPreset.Hd720:
                    width = 1280;
                    height = 720;
                    break;
                case CineExportResolutionPreset.Uhd4K:
                    width = 3840;
                    height = 2160;
                    break;
                case CineExportResolutionPreset.Custom:
                    width = Math.Clamp(CustomWidth, 320, 7680);
                    height = Math.Clamp(CustomHeight, 240, 4320);
                    break;
                default:
                    width = 1920;
                    height = 1080;
                    break;
            }

            width = Math.Max(2, width / 2 * 2);
            height = Math.Max(2, height / 2 * 2);
        }

        /// <summary>Maps requested encoder to an available one (GPU → CPU fallback when AMF unavailable).</summary>
        public CineExportEncoderType GetEffectiveEncoderType()
        {
            CineExportGpuProbe.EnsureProbed();
            if (!UsesGpu(EncoderType) || CineExportGpuProbe.IsEncoderAvailable(EncoderType))
                return EncoderType;

            return EncoderType switch
            {
                CineExportEncoderType.GpuH264 => CineExportEncoderType.CpuH264,
                CineExportEncoderType.GpuH265 => CineExportEncoderType.CpuH265,
                CineExportEncoderType.GpuAv1 => CineExportGpuProbe.IsEncoderAvailable(CineExportEncoderType.GpuH265)
                    ? CineExportEncoderType.GpuH265
                    : CineExportEncoderType.CpuH264,
                _ => EncoderType
            };
        }

        public bool WillFallbackFromGpu()
            => UsesGpu(EncoderType) && GetEffectiveEncoderType() != EncoderType;

        public string GetVideoEncoderName(CineExportEncoderType effectiveType)
        {
            return effectiveType switch
            {
                CineExportEncoderType.GpuH264 => "h264_amf",
                CineExportEncoderType.GpuH265 => "hevc_amf",
                CineExportEncoderType.GpuAv1 => "av1_amf",
                CineExportEncoderType.CpuH265 => "libx265",
                _ => "libx264"
            };
        }

        /// <summary>
        /// Target video bitrate in kbps (H.264 baseline, scaled down for HEVC/AV1).
        /// Tuned for roughly: 1080p Low ~15–20 MB / 4 min, Medium ~70 MB, High ~180 MB.
        /// </summary>
        public int GetVideoBitrateKbps(CineExportEncoderType effectiveType)
        {
            GetOutputSize(out int w, out int h);
            long pixels = (long)w * h;

            int h264Kbps = pixels switch
            {
                <= 1280L * 720 => Quality switch
                {
                    CineExportQualityPreset.Low => 450,
                    CineExportQualityPreset.High => 4_500,
                    _ => 1_500
                },
                <= 1920L * 1080 => Quality switch
                {
                    CineExportQualityPreset.Low => 600,
                    CineExportQualityPreset.High => 6_500,
                    _ => 2_500
                },
                _ => Quality switch
                {
                    CineExportQualityPreset.Low => 2_000,
                    CineExportQualityPreset.High => 18_000,
                    _ => 8_000
                }
            };

            float codecFactor = effectiveType switch
            {
                CineExportEncoderType.CpuH265 or CineExportEncoderType.GpuH265 => 0.65f,
                CineExportEncoderType.GpuAv1 => 0.5f,
                _ => 1f
            };

            return Math.Max(250, (int)MathF.Round(h264Kbps * codecFactor));
        }

        public int GetAudioBitrateKbps()
        {
            return Quality switch
            {
                CineExportQualityPreset.Low => 64,
                CineExportQualityPreset.High => 160,
                _ => 128
            };
        }

        public void GetAmfQualityOptions(out string usage, out string quality)
        {
            switch (Quality)
            {
                case CineExportQualityPreset.Low:
                    usage = "transcoding";
                    quality = "speed";
                    break;
                case CineExportQualityPreset.High:
                    usage = "transcoding";
                    quality = "balanced";
                    break;
                default:
                    usage = "transcoding";
                    quality = "speed";
                    break;
            }
        }

        public string GetCpuEncoderPreset()
        {
            return Quality switch
            {
                CineExportQualityPreset.Low => "faster",
                CineExportQualityPreset.High => "slow",
                _ => "medium"
            };
        }
    }
}
