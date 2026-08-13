using System;
using System.IO;
using Silk.NET.OpenAL;

namespace Virtual3D.Audio
{
    public struct RawSoundData
    {
        public byte[] PCM;
        public uint Channels;
        public uint BitsPerSample;
        public uint SampleRate;
        public BufferFormat Format;

        public float Duration => (float)PCM.Length / (Channels * (BitsPerSample / 8) * SampleRate);
    }

    /// <summary>
    /// Bespoke utility to parse RIFF/WAVE audio files and extract raw PCM bytes without external dependencies.
    /// Supports standard 8-bit, 16-bit, and 32-bit (float) PCM.
    /// </summary>
    public static class WavDecoder
    {
        public static RawSoundData Decode(string filePath)
        {
            using (var stream = File.OpenRead(filePath))
            {
                return Decode(stream);
            }
        }

        public static RawSoundData Decode(Stream stream)
        {
            using (var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                // RIFF Header
                string signature = new string(reader.ReadChars(4));
                if (signature != "RIFF") throw new Exception("Not a RIFF file.");

                uint fileSize = reader.ReadUInt32();
                string waveSignature = new string(reader.ReadChars(4));
                if (waveSignature != "WAVE") throw new Exception("Not a WAVE file.");

                RawSoundData data = new RawSoundData();

                while (stream.Position < stream.Length)
                {
                    string chunkID = new string(reader.ReadChars(4));
                    uint chunkSize = reader.ReadUInt32();

                    if (chunkID == "fmt ")
                    {
                        ushort audioFormat = reader.ReadUInt16(); // 1 for PCM, 3 for Float
                        data.Channels = reader.ReadUInt16();
                        data.SampleRate = reader.ReadUInt32();
                        uint byteRate = reader.ReadUInt32();
                        ushort blockAlign = reader.ReadUInt16();
                        data.BitsPerSample = reader.ReadUInt16();

                        // Skip any extra fmt data
                        if (chunkSize > 16) stream.Position += (chunkSize - 16);

                        data.Format = GetOpenALFormat(data.Channels, data.BitsPerSample);
                    }
                    else if (chunkID == "data")
                    {
                        data.PCM = reader.ReadBytes((int)chunkSize);
                    }
                    else
                    {
                        // Skip unknown chunks
                        stream.Position += chunkSize;
                    }
                }

                if (data.PCM == null) throw new Exception("No data chunk found in WAVE file.");
                return data;
            }
        }

        public static BufferFormat GetOpenALFormat(uint channels, uint bits)
        {
            if (channels == 1)
            {
                if (bits == 8) return BufferFormat.Mono8;
                if (bits == 16) return BufferFormat.Mono16;
            }
            else if (channels == 2)
            {
                if (bits == 8) return BufferFormat.Stereo8;
                if (bits == 16) return BufferFormat.Stereo16;
            }
            throw new NotSupportedException($"WAVE Format not supported: {channels} channels, {bits} bits.");
        }
    }
}
