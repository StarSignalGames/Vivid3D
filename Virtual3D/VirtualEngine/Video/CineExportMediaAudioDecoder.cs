using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Silk.NET.OpenAL;
using Virtual3D.Audio;

namespace Virtual3D.Video
{
    /// <summary>FFmpeg audio decode for media files (mp4/mov video audio, etc.).</summary>
    internal static unsafe class CineExportMediaAudioDecoder
    {
        public static bool TryDecode(string path, out RawSoundData raw)
        {
            raw = default;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".wav" or ".ogg" or ".mp3")
                return false;

            GameVideo.EnsureFfmpegInitialized();

            AVFormatContext* fmt = null;
            AVCodecContext* dec = null;
            SwrContext* swr = null;
            AVFrame* frame = null;
            AVPacket* pkt = null;

            try
            {
                if (ffmpeg.avformat_open_input(&fmt, path, null, null) != 0)
                    return false;
                if (ffmpeg.avformat_find_stream_info(fmt, null) < 0)
                    return false;

                int streamIdx = ffmpeg.av_find_best_stream(fmt, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
                if (streamIdx < 0)
                    return false;

                AVStream* stream = fmt->streams[streamIdx];
                AVCodec* codec = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
                if (codec == null)
                    return false;

                dec = ffmpeg.avcodec_alloc_context3(codec);
                ffmpeg.avcodec_parameters_to_context(dec, stream->codecpar);
                if (ffmpeg.avcodec_open2(dec, codec, null) < 0)
                    return false;

                AVChannelLayout outLayout;
                ffmpeg.av_channel_layout_default(&outLayout, 2);
                int swrRet = ffmpeg.swr_alloc_set_opts2(
                    &swr,
                    &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, CineExportAudioMixer.ExportSampleRate,
                    &dec->ch_layout, dec->sample_fmt, dec->sample_rate,
                    0, null);
                ffmpeg.av_channel_layout_uninit(&outLayout);
                if (swrRet < 0 || swr == null)
                    return false;
                if (ffmpeg.swr_init(swr) < 0)
                    return false;

                frame = ffmpeg.av_frame_alloc();
                pkt = ffmpeg.av_packet_alloc();

                using var ms = new MemoryStream();
                while (ffmpeg.av_read_frame(fmt, pkt) >= 0)
                {
                    if (pkt->stream_index != streamIdx)
                    {
                        ffmpeg.av_packet_unref(pkt);
                        continue;
                    }

                    if (ffmpeg.avcodec_send_packet(dec, pkt) < 0)
                    {
                        ffmpeg.av_packet_unref(pkt);
                        continue;
                    }

                    while (ffmpeg.avcodec_receive_frame(dec, frame) >= 0)
                    {
                        int outSamples = (int)ffmpeg.av_rescale_rnd(
                            ffmpeg.swr_get_delay(swr, dec->sample_rate) + frame->nb_samples,
                            CineExportAudioMixer.ExportSampleRate,
                            dec->sample_rate,
                            AVRounding.AV_ROUND_UP);

                        byte[] buf = new byte[outSamples * 2 * 2];
                        fixed (byte* outPtr = buf)
                        {
                            byte* outData = outPtr;
                            int converted = ffmpeg.swr_convert(swr, &outData, outSamples, frame->extended_data, frame->nb_samples);
                            if (converted > 0)
                                ms.Write(buf, 0, converted * 2 * 2);
                        }
                    }

                    ffmpeg.av_packet_unref(pkt);
                }

                byte[] pcm = ms.ToArray();
                if (pcm.Length == 0)
                    return false;

                raw = new RawSoundData
                {
                    PCM = pcm,
                    Channels = 2,
                    BitsPerSample = 16,
                    SampleRate = (uint)CineExportAudioMixer.ExportSampleRate,
                    Format = BufferFormat.Stereo16
                };
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineExportMediaAudioDecoder] {path}: {ex.Message}");
                return false;
            }
            finally
            {
                if (pkt != null)
                {
                    ffmpeg.av_packet_free(&pkt);
                }
                if (frame != null)
                {
                    ffmpeg.av_frame_free(&frame);
                }
                if (swr != null)
                {
                    SwrContext* swrPtr = swr;
                    ffmpeg.swr_free(&swrPtr);
                }
                if (dec != null)
                {
                    ffmpeg.avcodec_free_context(&dec);
                }
                if (fmt != null)
                {
                    ffmpeg.avformat_close_input(&fmt);
                }
            }
        }
    }
}
