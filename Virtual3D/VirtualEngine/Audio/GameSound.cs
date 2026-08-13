using System;
using System.IO;
using Silk.NET.OpenAL;
using NAudio.Wave;

namespace Virtual3D.Audio
{
    /// <summary>
    /// Represents a static audio buffer stored in memory or on the sound hardware.
    /// Supports loading from .wav and .mp3 (via NAudio).
    /// </summary>
    public class GameSound : IDisposable
    {
        private uint _bufferId;
        public uint BufferId => _bufferId;

        public float Duration { get; private set; }
        public string SourcePath { get; private set; } = "";
        
        public RawSoundData CurrentData { get; private set; }


        public GameSound()
        {
            _bufferId = GameAudio.AL.GenBuffer();
            GameAudio.CheckError("GenBuffer");
        }

        /// <summary>
        /// Decodes audio to PCM without uploading to OpenAL. Safe for background precaching.
        /// </summary>
        public static RawSoundData DecodeFile(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLower();

            byte[]? fileData = Virtual3D.Core.ResourceManager.LoadVFileData(filePath);
            if (fileData == null)
                throw new FileNotFoundException($"Audio file not found: {filePath}");

            using var ms = new MemoryStream(fileData);
            if (ext == ".wav")
                return WavDecoder.Decode(ms);
            if (ext == ".mp3")
                return DecodeMp3WithNAudio(ms);

            throw new NotSupportedException($"Audio format not supported: {ext}");
        }

        /// <summary>
        /// Loads audio data from a file into this buffer.
        /// </summary>
        public unsafe void Load(string filePath)
        {
            SourcePath = filePath;
            var data = DecodeFile(filePath);

            Duration = data.Duration;
            CurrentData = data;

            fixed (byte* ptr = data.PCM)
            {
                GameAudio.AL.BufferData(_bufferId, data.Format, ptr, data.PCM.Length, (int)data.SampleRate);
            }
            GameAudio.CheckError("BufferData");
        }

        private static RawSoundData DecodeMp3WithNAudio(Stream stream)
        {
            using (var reader = new Mp3FileReader(stream))
            {
                var format = reader.WaveFormat;

                using (var pcmStream = new MemoryStream())
                {
                    reader.CopyTo(pcmStream);
                    byte[] pcm = pcmStream.ToArray();

                    BufferFormat alFormat = WavDecoder.GetOpenALFormat((uint)format.Channels, (uint)format.BitsPerSample);

                    return new RawSoundData
                    {
                        PCM = pcm,
                        Channels = (uint)format.Channels,
                        BitsPerSample = (uint)format.BitsPerSample,
                        SampleRate = (uint)format.SampleRate,
                        Format = alFormat
                    };
                }
            }
        }

        public void Dispose()
        {
            if (_bufferId != 0)
            {
                GameAudio.AL.DeleteBuffer(_bufferId);
                _bufferId = 0;
            }
        }

        /// <summary>
        /// Static factory method to load a sound from a file.
        /// </summary>
        public static GameSound FromFile(string path)
        {
            var sound = new GameSound();
            sound.Load(path);
            return sound;
        }
    }
}
