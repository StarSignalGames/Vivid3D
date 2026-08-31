using System;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Virtual3D.Video
{
    /// <summary>Probes bundled FFmpeg for AMD AMF (and other) hardware video encoders.</summary>
    public static unsafe class CineExportGpuProbe
    {
        private static bool _probed;
        private static bool _h264Amf;
        private static bool _hevcAmf;
        private static bool _av1Amf;
        private static string _detail = "";

        public static bool GpuAccelerationAvailable
        {
            get
            {
                EnsureProbed();
                return _h264Amf || _hevcAmf || _av1Amf;
            }
        }

        public static string StatusLine
        {
            get
            {
                EnsureProbed();
                return GpuAccelerationAvailable
                    ? "GPU Accel: Yes"
                    : "GPU Accel: No";
            }
        }

        public static string ProbeDetail
        {
            get
            {
                EnsureProbed();
                return _detail;
            }
        }

        public static void EnsureProbed()
        {
            if (_probed)
                return;

            _probed = true;
            _h264Amf = false;
            _hevcAmf = false;
            _av1Amf = false;
            _detail = "";

            try
            {
                GameVideo.EnsureFfmpegInitialized();

                bool h264Compiled = ffmpeg.avcodec_find_encoder_by_name("h264_amf") != null;
                bool hevcCompiled = ffmpeg.avcodec_find_encoder_by_name("hevc_amf") != null;
                bool av1Compiled = ffmpeg.avcodec_find_encoder_by_name("av1_amf") != null;

                _h264Amf = TryOpenEncoder("h264_amf");
                _hevcAmf = TryOpenEncoder("hevc_amf");
                _av1Amf = TryOpenEncoder("av1_amf");

                _detail =
                    $"h264_amf: compiled={(h264Compiled ? "yes" : "no")}, open={(_h264Amf ? "ok" : "fail")}; " +
                    $"hevc_amf: compiled={(hevcCompiled ? "yes" : "no")}, open={(_hevcAmf ? "ok" : "fail")}; " +
                    $"av1_amf: compiled={(av1Compiled ? "yes" : "no")}, open={(_av1Amf ? "ok" : "fail")}";

                Console.WriteLine($"[CineExportGpuProbe] {_detail}");
            }
            catch (Exception ex)
            {
                _detail = ex.Message;
                Console.WriteLine($"[CineExportGpuProbe] Probe failed: {ex.Message}");
            }
        }

        public static void Invalidate() => _probed = false;

        public static bool IsEncoderAvailable(CineExportEncoderType encoderType)
        {
            EnsureProbed();
            return encoderType switch
            {
                CineExportEncoderType.GpuH264 => _h264Amf,
                CineExportEncoderType.GpuH265 => _hevcAmf,
                CineExportEncoderType.GpuAv1 => _av1Amf,
                _ => true
            };
        }

        private static bool TryOpenEncoder(string name)
        {
            AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(name);
            if (codec == null)
                return false;

            AVCodecContext* ctx = ffmpeg.avcodec_alloc_context3(codec);
            if (ctx == null)
                return false;

            try
            {
                ctx->width = 640;
                ctx->height = 360;
                ctx->pix_fmt = PickPixelFormat(codec);
                ctx->time_base = new AVRational { num = 1, den = 30 };
                ctx->framerate = new AVRational { num = 30, den = 1 };
                ctx->gop_size = 30;

                if (name.EndsWith("_amf", StringComparison.Ordinal))
                {
                    ffmpeg.av_opt_set(ctx->priv_data, "usage", "transcoding", 0);
                    ffmpeg.av_opt_set(ctx->priv_data, "quality", "balanced", 0);
                    ffmpeg.av_opt_set(ctx->priv_data, "rc", "vbr_peak", 0);
                }

                int ret = ffmpeg.avcodec_open2(ctx, codec, null);
                return ret >= 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineExportGpuProbe] {name} open test failed: {ex.Message}");
                return false;
            }
            finally
            {
                AVCodecContext* freeCtx = ctx;
                ffmpeg.avcodec_free_context(&freeCtx);
            }
        }

        private static AVPixelFormat PickPixelFormat(AVCodec* codec)
        {
            if (codec->pix_fmts != null)
            {
                for (int i = 0; codec->pix_fmts[i] != AVPixelFormat.AV_PIX_FMT_NONE; i++)
                {
                    if (codec->pix_fmts[i] == AVPixelFormat.AV_PIX_FMT_YUV420P)
                        return AVPixelFormat.AV_PIX_FMT_YUV420P;
                }
                return codec->pix_fmts[0];
            }
            return AVPixelFormat.AV_PIX_FMT_YUV420P;
        }
    }
}
