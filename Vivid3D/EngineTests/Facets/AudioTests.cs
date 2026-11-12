using System.IO;
using System.Text;
using Virtual3D.Audio;

namespace EngineTests.Facets;

/// <summary>Audio: WAV decoding and sound format selection, on synthetic files built in memory.</summary>
public static class AudioTests
{
    private const string Area = "Audio";

    /// <summary>Builds a 16-bit PCM WAV file with the given samples (interleaved when stereo).</summary>
    public static byte[] MakeWav(int channels, int sampleRate, short[] samples)
    {
        int dataBytes = samples.Length * 2;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + dataBytes);
            w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt "));
            w.Write(16);
            w.Write((short)1);                                  // PCM
            w.Write((short)channels);
            w.Write(sampleRate);
            w.Write(sampleRate * channels * 2);                 // byte rate
            w.Write((short)(channels * 2));                     // block align
            w.Write((short)16);                                 // bits per sample
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(dataBytes);
            foreach (short s in samples)
                w.Write(s);
        }
        return ms.ToArray();
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "WavDecoder reads channels, rate and bit depth", () =>
        {
            var wav = MakeWav(1, 8000, new short[100]);
            var raw = WavDecoder.Decode(new MemoryStream(wav));
            Check.Equal(1, (int)raw.Channels, "channels");
            Check.Equal(8000, (int)raw.SampleRate, "sample rate");
            Check.Equal(16, (int)raw.BitsPerSample, "bits per sample");
        });

        Catalog.Add(compliance, Area, "WavDecoder duration matches sample count", () =>
        {
            var wav = MakeWav(2, 44100, new short[44100 * 2]); // one second, stereo
            var raw = WavDecoder.Decode(new MemoryStream(wav));
            Check.That(Math.Abs(raw.Duration - 1f) < 1e-3f, $"duration {raw.Duration}");
        });

        Catalog.Add(compliance, Area, "GetOpenALFormat distinguishes mono from stereo", () =>
        {
            var mono = WavDecoder.GetOpenALFormat(1, 16);
            var stereo = WavDecoder.GetOpenALFormat(2, 16);
            Check.That(mono != stereo, "mono and stereo formats differ");
        });

        Catalog.Add(integrity, Area, "WavDecoder PCM payload matches the file bytes", () =>
        {
            var samples = new short[] { 0, 1, -1, short.MaxValue, short.MinValue, 1234, -4321, 42 };
            var raw = WavDecoder.Decode(new MemoryStream(MakeWav(1, 22050, samples)));
            var expected = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, expected, 0, expected.Length);
            Check.SequenceEqual(expected, raw.PCM, "decoded PCM");
        });

        Catalog.Add(integrity, Area, "WavDecoder decodes the same file from disk and from a stream", () =>
        {
            var wav = MakeWav(1, 16000, Enumerable.Range(0, 320).Select(i => (short)(i * 97)).ToArray());
            string path = Path.Combine(Path.GetTempPath(), $"enginetests_{Guid.NewGuid():N}.wav");
            try
            {
                File.WriteAllBytes(path, wav);
                var fromFile = WavDecoder.Decode(path);
                var fromStream = WavDecoder.Decode(new MemoryStream(wav));
                Check.SequenceEqual(fromStream.PCM, fromFile.PCM, "file vs stream PCM");
            }
            finally
            {
                File.Delete(path);
            }
        });

        Catalog.Add(benchmarks, Area, "WavDecoder decode of 1 s stereo 44.1 kHz", () =>
        {
            var wav = MakeWav(2, 44100, new short[44100 * 2]);
            Bench.Measure("Audio.WavDecoder.Decode.1s", 50, () => WavDecoder.Decode(new MemoryStream(wav)), batches: 9);
        });
    }
}
