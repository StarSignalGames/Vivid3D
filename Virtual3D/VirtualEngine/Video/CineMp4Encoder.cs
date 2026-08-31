using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Virtual3D.Video
{
    /// <summary>H.264/H.265 + AAC MP4 muxer using FFmpeg.AutoGen (matches in-engine FFmpeg).</summary>
    public sealed unsafe class CineMp4Encoder : IDisposable
    {
        private AVFormatContext* _fmt;
        private AVCodecContext* _videoCodec;
        private AVCodecContext* _audioCodec;
        private SwsContext* _sws;
        private AVFrame* _videoFrame;
        private AVFrame* _audioFrame;
        private AVPacket* _pkt;
        private int _videoStreamIdx = -1;
        private int _audioStreamIdx = -1;
        private long _videoPts;
        private long _audioPts;
        private bool _opened;
        private int _width;
        private int _height;
        private int _fps;

        public void Open(string outputPath, CineExportSettings settings, bool includeAudio)
        {
            if (_opened)
                throw new InvalidOperationException("Encoder already open.");

            GameVideo.EnsureFfmpegInitialized();
            settings.GetOutputSize(out _width, out _height);
            _fps = Math.Clamp(settings.FrameRate, 1, 120);

            fixed (AVFormatContext** fmtOut = &_fmt)
            {
                ffmpeg.avformat_alloc_output_context2(fmtOut, null, null, outputPath);
            }
            if (_fmt == null)
                throw new IOException("Failed to allocate output format context.");

            SetupVideo(settings);
            if (includeAudio)
                SetupAudio(settings.GetAudioBitrateKbps() * 1000);

            if ((_fmt->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
            {
                if (ffmpeg.avio_open(&_fmt->pb, outputPath, ffmpeg.AVIO_FLAG_WRITE) < 0)
                    throw new IOException($"Failed to open output file: {outputPath}");
            }

            if (ffmpeg.avformat_write_header(_fmt, null) < 0)
                throw new IOException("Failed to write MP4 header.");

            _videoFrame = ffmpeg.av_frame_alloc();
            _audioFrame = includeAudio ? ffmpeg.av_frame_alloc() : null;
            _pkt = ffmpeg.av_packet_alloc();
            _opened = true;
        }

        private bool _videoFrameBufferReady;

        public void WriteVideoFrameBgra(byte[] bgra, int width, int height)
        {
            if (!_opened || _videoCodec == null || _videoFrame == null)
                return;

            if (width != _width || height != _height)
                throw new ArgumentException("Frame size mismatch.");

            if (_sws == null)
            {
                _sws = ffmpeg.sws_getContext(
                    width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                    _width, _height, _videoCodec->pix_fmt,
                    (int)SwsFlags.SWS_BILINEAR, null, null, null);
            }

            _videoFrame->format = (int)_videoCodec->pix_fmt;
            _videoFrame->width = _width;
            _videoFrame->height = _height;
            if (!_videoFrameBufferReady)
            {
                if (ffmpeg.av_frame_get_buffer(_videoFrame, 32) < 0)
                    throw new InvalidOperationException("av_frame_get_buffer failed.");
                _videoFrameBufferReady = true;
            }

            fixed (byte* srcPtr = bgra)
            {
                byte*[] srcData = { srcPtr };
                int[] srcLinesize = { width * 4 };
                ffmpeg.sws_scale(_sws, srcData, srcLinesize, 0, height, _videoFrame->data, _videoFrame->linesize);
            }

            _videoFrame->pts = _videoPts++;
            EncodeVideoFrame(_videoFrame);
        }

        public void WriteAudioFloatInterleaved(float[] samples, int sampleRate)
        {
            if (!_opened || _audioCodec == null || _audioFrame == null || samples == null || samples.Length == 0)
                return;

            int frameSize = _audioCodec->frame_size > 0 ? _audioCodec->frame_size : 1024;
            int totalFrames = samples.Length / 2;

            for (int offset = 0; offset < totalFrames; offset += frameSize)
            {
                int chunk = Math.Min(frameSize, totalFrames - offset);
                _audioFrame->nb_samples = chunk;
                _audioFrame->format = (int)_audioCodec->sample_fmt;
                ffmpeg.av_channel_layout_copy(&_audioFrame->ch_layout, &_audioCodec->ch_layout);
                _audioFrame->sample_rate = sampleRate;
                if (ffmpeg.av_frame_get_buffer(_audioFrame, 0) < 0)
                    break;

                WriteAudioSamplesToFrame(samples, offset, chunk);

                _audioFrame->pts = _audioPts;
                _audioPts += chunk;
                EncodeAudioFrame(_audioFrame);
                ffmpeg.av_frame_unref(_audioFrame);
            }
        }

        public void Close()
        {
            if (!_opened)
                return;

            FlushEncoder(_videoCodec, _videoStreamIdx);
            if (_audioCodec != null)
                FlushEncoder(_audioCodec, _audioStreamIdx);

            ffmpeg.av_write_trailer(_fmt);

            if (_pkt != null)
            {
                AVPacket* p = _pkt;
                ffmpeg.av_packet_free(&p);
                _pkt = null;
            }

            if (_videoFrame != null)
            {
                AVFrame* f = _videoFrame;
                ffmpeg.av_frame_free(&f);
                _videoFrame = null;
            }

            if (_audioFrame != null)
            {
                AVFrame* f = _audioFrame;
                ffmpeg.av_frame_free(&f);
                _audioFrame = null;
            }

            if (_sws != null)
            {
                SwsContext* s = _sws;
                ffmpeg.sws_freeContext(s);
                _sws = null;
            }

            if (_videoCodec != null)
            {
                AVCodecContext* c = _videoCodec;
                ffmpeg.avcodec_free_context(&c);
                _videoCodec = null;
            }

            if (_audioCodec != null)
            {
                AVCodecContext* c = _audioCodec;
                ffmpeg.avcodec_free_context(&c);
                _audioCodec = null;
            }

            if (_fmt != null)
            {
                if ((_fmt->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
                    ffmpeg.avio_closep(&_fmt->pb);
                AVFormatContext* f = _fmt;
                ffmpeg.avformat_free_context(f);
                _fmt = null;
            }

            _opened = false;
            _videoFrameBufferReady = false;
        }

        public void Dispose() => Close();

        private void SetupVideo(CineExportSettings settings)
        {
            var effectiveType = settings.GetEffectiveEncoderType();
            string encoderName = settings.GetVideoEncoderName(effectiveType);
            bool useAmf = CineExportSettings.UsesGpu(effectiveType);

            if (settings.WillFallbackFromGpu())
            {
                Console.WriteLine(
                    $"[CineMp4Encoder] GPU encoder unavailable ({settings.EncoderType}); falling back to {effectiveType}. " +
                    CineExportGpuProbe.ProbeDetail);
            }

            AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(encoderName);
            if (codec == null && useAmf)
            {
                effectiveType = settings.EncoderType switch
                {
                    CineExportEncoderType.GpuH264 => CineExportEncoderType.CpuH264,
                    CineExportEncoderType.GpuH265 => CineExportEncoderType.CpuH265,
                    _ => CineExportEncoderType.CpuH264
                };
                encoderName = settings.GetVideoEncoderName(effectiveType);
                useAmf = false;
                codec = ffmpeg.avcodec_find_encoder_by_name(encoderName);
            }

            if (codec == null)
            {
                AVCodecID codecId = effectiveType is CineExportEncoderType.CpuH265 or CineExportEncoderType.GpuH265
                    ? AVCodecID.AV_CODEC_ID_HEVC
                    : effectiveType == CineExportEncoderType.GpuAv1
                        ? AVCodecID.AV_CODEC_ID_AV1
                        : AVCodecID.AV_CODEC_ID_H264;
                codec = ffmpeg.avcodec_find_encoder(codecId);
            }

            if (codec == null)
                throw new NotSupportedException($"Video encoder not found: {encoderName}");

            AVStream* stream = ffmpeg.avformat_new_stream(_fmt, null);
            if (stream == null)
                throw new IOException("Failed to create video stream.");
            _videoStreamIdx = stream->index;

            _videoCodec = ffmpeg.avcodec_alloc_context3(codec);
            _videoCodec->codec_id = codec->id;
            _videoCodec->width = _width;
            _videoCodec->height = _height;
            _videoCodec->pix_fmt = PickVideoPixelFormat(codec);
            _videoCodec->time_base = new AVRational { num = 1, den = _fps };
            _videoCodec->framerate = new AVRational { num = _fps, den = 1 };
            _videoCodec->gop_size = _fps * 2;
            _videoCodec->max_b_frames = useAmf ? 0 : 2;

            if ((_fmt->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
                _videoCodec->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;

            ApplyVideoBitrateSettings(settings, effectiveType, useAmf);

            if (ffmpeg.avcodec_open2(_videoCodec, codec, null) < 0)
                throw new IOException($"Failed to open video encoder: {encoderName}");

            ffmpeg.avcodec_parameters_from_context(stream->codecpar, _videoCodec);
        }

        /// <summary>Constrained VBR so Low/Medium/High produce predictable file sizes on CPU and GPU.</summary>
        private void ApplyVideoBitrateSettings(CineExportSettings settings, CineExportEncoderType effectiveType, bool useAmf)
        {
            long bitRate = settings.GetVideoBitrateKbps(effectiveType) * 1000L;
            long maxRate = bitRate * 12 / 10; // 20% peak headroom
            int bufSize = (int)Math.Min(int.MaxValue, bitRate * 2);

            _videoCodec->bit_rate = bitRate;
            _videoCodec->rc_max_rate = maxRate;
            _videoCodec->rc_buffer_size = bufSize;

            if (useAmf)
            {
                settings.GetAmfQualityOptions(out string usage, out string quality);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "usage", usage, 0);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "quality", quality, 0);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "rc", "vbr_peak", 0);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "preanalysis", "0", 0);
            }
            else
            {
                ffmpeg.av_opt_set(_videoCodec->priv_data, "preset", settings.GetCpuEncoderPreset(), 0);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "maxrate", maxRate.ToString(), 0);
                ffmpeg.av_opt_set(_videoCodec->priv_data, "bufsize", bufSize.ToString(), 0);
            }
        }

        private static AVPixelFormat PickVideoPixelFormat(AVCodec* codec)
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

        private void SetupAudio(int bitRate)
        {
            AVCodec* codec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_AAC);
            if (codec == null)
                throw new NotSupportedException("AAC encoder not found.");

            AVStream* stream = ffmpeg.avformat_new_stream(_fmt, null);
            if (stream == null)
                throw new IOException("Failed to create audio stream.");
            _audioStreamIdx = stream->index;

            _audioCodec = ffmpeg.avcodec_alloc_context3(codec);
            _audioCodec->codec_id = AVCodecID.AV_CODEC_ID_AAC;
            _audioCodec->bit_rate = bitRate;
            _audioCodec->sample_rate = CineExportAudioMixer.ExportSampleRate;
            ffmpeg.av_channel_layout_default(&_audioCodec->ch_layout, 2);
            _audioCodec->sample_fmt = PickAudioSampleFmt(codec);
            _audioCodec->time_base = new AVRational { num = 1, den = _audioCodec->sample_rate };

            if ((_fmt->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
                _audioCodec->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;

            if (ffmpeg.avcodec_open2(_audioCodec, codec, null) < 0)
                throw new IOException("Failed to open AAC encoder.");

            ffmpeg.avcodec_parameters_from_context(stream->codecpar, _audioCodec);
        }

        private void WriteAudioSamplesToFrame(float[] samples, int offsetFrames, int frameSize)
        {
            if (_audioCodec == null || _audioFrame == null)
                return;

            var fmt = (AVSampleFormat)_audioCodec->sample_fmt;
            if (fmt == AVSampleFormat.AV_SAMPLE_FMT_FLTP)
            {
                float* left = (float*)_audioFrame->data[0];
                float* right = (float*)_audioFrame->data[1];
                for (int i = 0; i < frameSize; i++)
                {
                    float l = i < frameSize ? Math.Clamp(samples[((offsetFrames + i) * 2)], -1f, 1f) : 0f;
                    float r = i < frameSize ? Math.Clamp(samples[((offsetFrames + i) * 2) + 1], -1f, 1f) : 0f;
                    left[i] = l;
                    right[i] = r;
                }
                return;
            }

            short* dst = (short*)_audioFrame->data[0];
            for (int i = 0; i < frameSize * 2; i++)
            {
                float s = Math.Clamp(samples[(offsetFrames * 2) + i], -1f, 1f);
                dst[i] = (short)(s * 32767f);
            }
        }

        private static AVSampleFormat PickAudioSampleFmt(AVCodec* codec)
        {
            var fmt = codec->sample_fmts;
            if (fmt == null)
                return AVSampleFormat.AV_SAMPLE_FMT_FLTP;
            return fmt[0];
        }

        private void EncodeVideoFrame(AVFrame* frame)
        {
            if (_videoCodec == null)
                return;

            if (ffmpeg.avcodec_send_frame(_videoCodec, frame) < 0)
                return;

            while (ffmpeg.avcodec_receive_packet(_videoCodec, _pkt) >= 0)
            {
                ffmpeg.av_packet_rescale_ts(_pkt, _videoCodec->time_base, _fmt->streams[_videoStreamIdx]->time_base);
                _pkt->stream_index = _videoStreamIdx;
                ffmpeg.av_interleaved_write_frame(_fmt, _pkt);
                ffmpeg.av_packet_unref(_pkt);
            }
        }

        private void EncodeAudioFrame(AVFrame* frame)
        {
            if (_audioCodec == null)
                return;

            if (ffmpeg.avcodec_send_frame(_audioCodec, frame) < 0)
                return;

            while (ffmpeg.avcodec_receive_packet(_audioCodec, _pkt) >= 0)
            {
                ffmpeg.av_packet_rescale_ts(_pkt, _audioCodec->time_base, _fmt->streams[_audioStreamIdx]->time_base);
                _pkt->stream_index = _audioStreamIdx;
                ffmpeg.av_interleaved_write_frame(_fmt, _pkt);
                ffmpeg.av_packet_unref(_pkt);
            }
        }

        private void FlushEncoder(AVCodecContext* codec, int streamIdx)
        {
            if (codec == null || streamIdx < 0)
                return;

            ffmpeg.avcodec_send_frame(codec, null);
            while (ffmpeg.avcodec_receive_packet(codec, _pkt) >= 0)
            {
                ffmpeg.av_packet_rescale_ts(_pkt, codec->time_base, _fmt->streams[streamIdx]->time_base);
                _pkt->stream_index = streamIdx;
                ffmpeg.av_interleaved_write_frame(_fmt, _pkt);
                ffmpeg.av_packet_unref(_pkt);
            }
        }
    }
}
