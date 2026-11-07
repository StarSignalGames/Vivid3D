using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Silk.NET.Core.Native;
using Silk.NET.DXGI;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Global discrete GPU VRAM: PDH "Dedicated Usage" (system-wide) over DXGI DedicatedVideoMemory (adapter capacity).
    /// Init and periodic PDH samples run off the UI/render thread — <see cref="PerformanceCounter.NextValue"/>
    /// on the present path caused a ~1 Hz one-frame hitch while moving in play.
    /// </summary>
    // Not an unsafe class: async sampler + unsafe class triggers CS8652 (preview memory rules).
    public static class GpuVramMonitor
    {
        private static readonly object Gate = new();
        private static int _initState; // 0 = idle, 1 = starting, 2 = ready, 3 = failed
        private static ulong _totalBytes;
        private static PerformanceCounter? _usageCounter;
        private static double _cachedUsedBytes;
        private static int _samplerStarted;
        private static CancellationTokenSource? _samplerCts;

        public static bool TryGet(out ulong usedBytes, out ulong totalBytes)
        {
            usedBytes = 0;
            totalBytes = 0;
            if (!OperatingSystem.IsWindows())
                return false;

            EnsureInitializedAsync();
            if (Volatile.Read(ref _initState) != 2 || _totalBytes == 0)
                return false;

            // Read cache only — never call PerformanceCounter on the UI/present thread.
            usedBytes = (ulong)Math.Max(0, Math.Round(Volatile.Read(ref _cachedUsedBytes)));
            totalBytes = _totalBytes;
            return true;
        }

        private static string? _cachedOverlayLine;
        private static ulong _cachedOverlayUsed;
        private static ulong _cachedOverlayTotal;

        /// <summary>e.g. "VRAM Total: 4.2/12.0 GB" (system-wide dedicated used / adapter capacity)</summary>
        public static string? TryFormatOverlayLine()
        {
            if (!TryGet(out ulong used, out ulong total) || total == 0)
                return null;

            // Rebuild only when the ~1 Hz sample changes (avoid per-frame string.Format).
            if (_cachedOverlayLine != null && used == _cachedOverlayUsed && total == _cachedOverlayTotal)
                return _cachedOverlayLine;

            double usedGb = used / (1024.0 * 1024.0 * 1024.0);
            double totalGb = total / (1024.0 * 1024.0 * 1024.0);
            _cachedOverlayUsed = used;
            _cachedOverlayTotal = total;
            _cachedOverlayLine = string.Format(CultureInfo.InvariantCulture, "VRAM Total: {0:0.0}/{1:0.0} GB", usedGb, totalGb);
            return _cachedOverlayLine;
        }

        private static void EnsureInitializedAsync()
        {
            if (Volatile.Read(ref _initState) != 0)
                return;

            if (Interlocked.CompareExchange(ref _initState, 1, 0) != 0)
                return;

            Task.Run(static () =>
            {
                try
                {
                    if (!TryPickDiscreteAdapter(out ulong dedicated, out int luidHigh, out uint luidLow))
                    {
                        Volatile.Write(ref _initState, 3);
                        return;
                    }

                    string preferredInstance = string.Format(
                        CultureInfo.InvariantCulture,
                        "luid_0x{0:x8}_0x{1:x8}_phys_0",
                        (uint)luidHigh,
                        luidLow);

#pragma warning disable CA1416
                    if (!PerformanceCounterCategory.Exists("GPU Adapter Memory"))
                    {
                        Volatile.Write(ref _initState, 3);
                        return;
                    }

                    var cat = new PerformanceCounterCategory("GPU Adapter Memory");
                    string[] instances = cat.GetInstanceNames();
                    string? match = null;
                    foreach (string name in instances)
                    {
                        if (string.Equals(name, preferredInstance, StringComparison.OrdinalIgnoreCase))
                        {
                            match = name;
                            break;
                        }
                    }

                    if (match == null)
                    {
                        double best = -1;
                        foreach (string name in instances)
                        {
                            try
                            {
                                using var probe = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", name, readOnly: true);
                                probe.NextValue();
                                Thread.Sleep(30);
                                double v = probe.NextValue();
                                if (v > best)
                                {
                                    best = v;
                                    match = name;
                                }
                            }
                            catch { }
                        }
                    }

                    if (match == null)
                    {
                        Volatile.Write(ref _initState, 3);
                        return;
                    }

                    var counter = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", match, readOnly: true);
                    float first = counter.NextValue(); // warm first sample
                    Thread.Sleep(50);
                    float second = counter.NextValue();
#pragma warning restore CA1416

                    lock (Gate)
                    {
                        _totalBytes = dedicated;
                        _usageCounter = counter;
                        _cachedUsedBytes = second > 0 ? second : first;
                    }

                    Volatile.Write(ref _initState, 2);
                    EnsureBackgroundSampler();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GpuVramMonitor] Init failed: {ex.Message}");
                    Volatile.Write(ref _initState, 3);
                }
            });
        }

        private static void EnsureBackgroundSampler()
        {
            if (Interlocked.CompareExchange(ref _samplerStarted, 1, 0) != 0)
                return;

            var cts = new CancellationTokenSource();
            _samplerCts = cts;
            var token = cts.Token;
            Task.Run(async () =>
            {
                // PDH NextValue is blocking and can take several ms — keep it off present/UI.
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(1000, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    PerformanceCounter? counter;
                    lock (Gate)
                        counter = _usageCounter;
                    if (counter == null)
                        continue;

                    try
                    {
#pragma warning disable CA1416
                        float value = counter.NextValue();
#pragma warning restore CA1416
                        Volatile.Write(ref _cachedUsedBytes, value);
                    }
                    catch
                    {
                        // Leave last good sample; overlay keeps showing it.
                    }
                }
            }, token);
        }

        private static unsafe bool TryPickDiscreteAdapter(out ulong dedicatedVideoMemory, out int luidHigh, out uint luidLow)
        {
            dedicatedVideoMemory = 0;
            luidHigh = 0;
            luidLow = 0;

            DXGI? dxgi = null;
            ComPtr<IDXGIFactory1> factory = default;
            try
            {
                dxgi = DXGI.GetApi();
                int hr = dxgi.CreateDXGIFactory1(out factory);
                if (hr < 0)
                    return false;

                ulong bestDedicated = 0;
                int bestHigh = 0;
                uint bestLow = 0;
                bool found = false;

                for (uint i = 0; ; i++)
                {
                    ComPtr<IDXGIAdapter1> adapter = default;
                    hr = factory.Handle->EnumAdapters1(i, ref adapter);
                    if (hr < 0)
                        break;

                    try
                    {
                        AdapterDesc1 desc;
                        adapter.Handle->GetDesc1(&desc);
                        bool isSoftware = ((AdapterFlag)desc.Flags & AdapterFlag.Software) != 0;
                        if (isSoftware)
                            continue;

                        ulong dedicated = desc.DedicatedVideoMemory;
                        if (dedicated > bestDedicated)
                        {
                            bestDedicated = dedicated;
                            bestHigh = desc.AdapterLuid.High;
                            bestLow = desc.AdapterLuid.Low;
                            found = true;
                        }
                    }
                    finally
                    {
                        adapter.Dispose();
                    }
                }

                if (!found || bestDedicated == 0)
                    return false;

                dedicatedVideoMemory = bestDedicated;
                luidHigh = bestHigh;
                luidLow = bestLow;
                return true;
            }
            finally
            {
                factory.Dispose();
                dxgi?.Dispose();
            }
        }
    }
}
