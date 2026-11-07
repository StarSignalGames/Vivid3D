using Virtual3D.Video;

namespace EngineTests.Facets;

/// <summary>Video: export settings, output sizes, encoder choice and bitrates.</summary>
public static class VideoTests
{
    private const string Area = "Video";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Default export settings are 1080p30 CPU H.264", () =>
        {
            var s = new CineExportSettings();
            Check.Equal(CineExportResolutionPreset.Hd1080, s.ResolutionPreset, "preset");
            Check.Equal(30, s.FrameRate, "frame rate");
            Check.Equal(CineExportEncoderType.CpuH264, s.EncoderType, "encoder");
        });

        Catalog.Add(compliance, Area, "Output size follows the resolution preset", () =>
        {
            var s = new CineExportSettings();
            s.ResolutionPreset = CineExportResolutionPreset.Hd720;
            s.GetOutputSize(out int w, out int h);
            Check.That(w == 1280 && h == 720, $"720p gave {w}x{h}");
            s.ResolutionPreset = CineExportResolutionPreset.Uhd4K;
            s.GetOutputSize(out w, out h);
            Check.That(w == 3840 && h == 2160, $"4K gave {w}x{h}");
            s.ResolutionPreset = CineExportResolutionPreset.Custom;
            s.CustomWidth = 640;
            s.CustomHeight = 480;
            s.GetOutputSize(out w, out h);
            Check.That(w == 640 && h == 480, $"custom gave {w}x{h}");
        });

        Catalog.Add(compliance, Area, "Only GPU encoders report GPU use", () =>
        {
            Check.That(!CineExportSettings.UsesGpu(CineExportEncoderType.CpuH264), "CPU H.264");
            Check.That(!CineExportSettings.UsesGpu(CineExportEncoderType.CpuH265), "CPU H.265");
            Check.That(CineExportSettings.UsesGpu(CineExportEncoderType.GpuH264), "GPU H.264");
            Check.That(CineExportSettings.UsesGpu(CineExportEncoderType.GpuAv1), "GPU AV1");
        });

        Catalog.Add(integrity, Area, "Higher quality means a higher video bitrate", () =>
        {
            var s = new CineExportSettings();
            s.Quality = CineExportQualityPreset.Low;
            int low = s.GetVideoBitrateKbps(CineExportEncoderType.CpuH264);
            s.Quality = CineExportQualityPreset.High;
            int high = s.GetVideoBitrateKbps(CineExportEncoderType.CpuH264);
            Check.That(high > low && low > 0, $"bitrate low {low} high {high}");
        });

        Catalog.Add(integrity, Area, "Audio bitrate is positive", () =>
        {
            Check.That(new CineExportSettings().GetAudioBitrateKbps() > 0, "audio bitrate");
        });

        Catalog.Add(integrity, Area, "Encoder names are non-empty for every encoder", () =>
        {
            var s = new CineExportSettings();
            foreach (CineExportEncoderType type in Enum.GetValues<CineExportEncoderType>())
                Check.That(!string.IsNullOrWhiteSpace(s.GetVideoEncoderName(type)), $"encoder name for {type}");
        });

        Catalog.Add(benchmarks, Area, "Output size query", () =>
        {
            var s = new CineExportSettings();
            int sink = 0;
            Bench.Measure("Video.GetOutputSize", 1_000_000, () =>
            {
                s.GetOutputSize(out int w, out int h);
                sink ^= w + h;
            });
            GC.KeepAlive(sink);
        });
    }
}
