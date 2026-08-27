using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.Video
{
    /// <summary>
    /// Cached 1-second filmstrip thumbnails for cinematic video clips.
    /// Frame index N ≈ N seconds into the file (frame 0 at 0s, frame 1 at 1s, …).
    /// </summary>
    public static unsafe class VideoFilmstripCache
    {
        private sealed class Entry
        {
            public required List<Tex2D?> Frames { get; init; }
            public DateTime LastWriteUtc { get; init; }
            public double DurationSeconds { get; init; }
        }

        private static readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private const int ThumbWidth = 64;
        private const int ThumbHeight = 36;

        public static int GetFrameCount(string? path)
        {
            var entry = GetOrBuild(path);
            return entry?.Frames.Count ?? 0;
        }

        public static Tex2D? GetFrame(string? path, int secondIndex)
        {
            var entry = GetOrBuild(path);
            if (entry == null || secondIndex < 0 || secondIndex >= entry.Frames.Count)
                return null;
            return entry.Frames[secondIndex];
        }

        public static void Invalidate(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string key = ResolvePath(path);
            if (string.IsNullOrEmpty(key)) return;
            if (_cache.TryGetValue(key, out var entry))
            {
                foreach (var tex in entry.Frames)
                    tex?.Dispose();
                _cache.Remove(key);
            }
        }

        private static Entry? GetOrBuild(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string fullPath = ResolvePath(path);
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return null;

            DateTime writeUtc = File.GetLastWriteTimeUtc(fullPath);
            if (_cache.TryGetValue(fullPath, out var cached) && cached.LastWriteUtc == writeUtc)
                return cached;

            if (cached != null)
            {
                foreach (var tex in cached.Frames)
                    tex?.Dispose();
                _cache.Remove(fullPath);
            }

            var frames = ExtractFrames(fullPath, out double duration);
            var entry = new Entry
            {
                Frames = frames,
                LastWriteUtc = writeUtc,
                DurationSeconds = duration
            };
            _cache[fullPath] = entry;
            return entry;
        }

        private static string ResolvePath(string path)
        {
            try
            {
                if (File.Exists(path)) return path;
                return ResourceManager.GetPath(path);
            }
            catch
            {
                return path;
            }
        }

        private static List<Tex2D?> ExtractFrames(string fullPath, out double durationSeconds)
        {
            durationSeconds = 1.0;
            var result = new List<Tex2D?>();

            AVFormatContext* fmt = null;
            AVCodecContext* codec = null;
            SwsContext* sws = null;
            AVPacket* packet = null;
            AVFrame* frame = null;
            AVFrame* rgb = null;

            try
            {
                // ProbeDuration initializes FFmpeg natives.
                durationSeconds = GameVideo.ProbeDurationSeconds(fullPath);
                int count = Math.Max(1, (int)Math.Ceiling(durationSeconds));
                count = Math.Min(count, 600);

                result = new List<Tex2D?>(count);
                for (int i = 0; i < count; i++)
                    result.Add(null);

                if (ffmpeg.avformat_open_input(&fmt, fullPath, null, null) < 0)
                    return result;
                if (ffmpeg.avformat_find_stream_info(fmt, null) < 0)
                    return result;

                int streamIndex = -1;
                for (uint i = 0; i < fmt->nb_streams; i++)
                {
                    if (fmt->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                    {
                        streamIndex = (int)i;
                        break;
                    }
                }
                if (streamIndex < 0) return result;

                var st = fmt->streams[streamIndex];
                var decoder = ffmpeg.avcodec_find_decoder(st->codecpar->codec_id);
                codec = ffmpeg.avcodec_alloc_context3(decoder);
                ffmpeg.avcodec_parameters_to_context(codec, st->codecpar);
                if (ffmpeg.avcodec_open2(codec, decoder, null) < 0)
                    return result;

                double timeBase = ffmpeg.av_q2d(st->time_base);
                int srcW = codec->width;
                int srcH = codec->height;
                if (srcW <= 0 || srcH <= 0) return result;

                sws = ffmpeg.sws_getContext(
                    srcW, srcH, codec->pix_fmt,
                    ThumbWidth, ThumbHeight, AVPixelFormat.AV_PIX_FMT_RGBA,
                    (int)SwsFlags.SWS_BILINEAR, null, null, null);

                packet = ffmpeg.av_packet_alloc();
                frame = ffmpeg.av_frame_alloc();
                rgb = ffmpeg.av_frame_alloc();
                rgb->format = (int)AVPixelFormat.AV_PIX_FMT_RGBA;
                rgb->width = ThumbWidth;
                rgb->height = ThumbHeight;
                ffmpeg.av_frame_get_buffer(rgb, 0);

                for (int second = 0; second < count; second++)
                {
                    long ts = (long)(second / Math.Max(1e-9, timeBase));
                    ffmpeg.av_seek_frame(fmt, streamIndex, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
                    ffmpeg.avcodec_flush_buffers(codec);

                    int safety = 0;
                    bool got = false;
                    while (!got && safety++ < 120)
                    {
                        if (ffmpeg.av_read_frame(fmt, packet) < 0)
                            break;
                        if (packet->stream_index != streamIndex)
                        {
                            ffmpeg.av_packet_unref(packet);
                            continue;
                        }

                        if (ffmpeg.avcodec_send_packet(codec, packet) >= 0)
                        {
                            while (ffmpeg.avcodec_receive_frame(codec, frame) >= 0)
                            {
                                ffmpeg.sws_scale(sws, frame->data, frame->linesize, 0, srcH,
                                    rgb->data, rgb->linesize);

                                int stride = rgb->linesize[0];
                                byte[] rgba = new byte[ThumbWidth * ThumbHeight * 4];
                                for (int y = 0; y < ThumbHeight; y++)
                                {
                                    Marshal.Copy((IntPtr)(rgb->data[0] + y * stride), rgba,
                                        y * ThumbWidth * 4, ThumbWidth * 4);
                                }

                                result[second] = new Tex2D(ThumbWidth, ThumbHeight, rgba)
                                {
                                    GenerateMipmaps = false
                                };
                                got = true;
                                break;
                            }
                        }
                        ffmpeg.av_packet_unref(packet);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VideoFilmstripCache] Extract failed: {ex.Message}");
            }
            finally
            {
                if (rgb != null) ffmpeg.av_frame_free(&rgb);
                if (frame != null) ffmpeg.av_frame_free(&frame);
                if (packet != null) ffmpeg.av_packet_free(&packet);
                if (sws != null) ffmpeg.sws_freeContext(sws);
                if (codec != null) ffmpeg.avcodec_free_context(&codec);
                if (fmt != null) ffmpeg.avformat_close_input(&fmt);
            }

            return result;
        }
    }
}
