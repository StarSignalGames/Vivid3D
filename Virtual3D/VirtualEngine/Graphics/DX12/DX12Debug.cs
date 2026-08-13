using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// D3D12 debug layer + InfoQueue helpers. Enable with DEBUG builds or VIRTUAL3D_DX12_DEBUG=1.
    /// Optional GPU validation: VIRTUAL3D_DX12_GPU_VALIDATION=1.
    /// </summary>
    internal static unsafe class DX12Debug
    {
        private static int _dumpCount;
        private static string? _lastDumpReason;
        private static long _lastDumpTicks;

        public static bool WantDebugLayer
        {
            get
            {
#if DEBUG
                return true;
#else
                string? env = Environment.GetEnvironmentVariable("VIRTUAL3D_DX12_DEBUG");
                return string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
#endif
            }
        }

        public static bool WantGpuValidation
        {
            get
            {
                string? env = Environment.GetEnvironmentVariable("VIRTUAL3D_DX12_GPU_VALIDATION");
                return string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void TryEnableDebugLayer(D3D12 d3d12, out bool enabled, ref uint dxgiFactoryFlags)
        {
            enabled = false;
            if (!WantDebugLayer)
                return;

            ComPtr<ID3D12Debug> debug = default;
            try
            {
                int hr = d3d12.GetDebugInterface(out debug);
                if (hr < 0 || debug.Handle == null)
                    return;

                debug.Handle->EnableDebugLayer();
                enabled = true;
                dxgiFactoryFlags |= 0x01; // DXGI_CREATE_FACTORY_DEBUG
                Console.WriteLine("[DX12] Debug layer enabled.");

                if (WantGpuValidation)
                {
                    ComPtr<ID3D12Debug1> debug1 = default;
                    try
                    {
                        if (debug.Handle->QueryInterface(out debug1) >= 0 && debug1.Handle != null)
                        {
                            debug1.Handle->SetEnableGPUBasedValidation(true);
                            Console.WriteLine("[DX12] GPU-based validation enabled (VIRTUAL3D_DX12_GPU_VALIDATION=1).");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[DX12] GPU validation unavailable: {ex.Message}");
                    }
                    finally
                    {
                        debug1.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DX12] Debug layer enable failed: {ex.Message}");
                enabled = false;
            }
            finally
            {
                debug.Dispose();
            }
        }

        public static ComPtr<ID3D12InfoQueue> TryAttachInfoQueue(ID3D12Device10* device, bool breakOnError)
        {
            ComPtr<ID3D12InfoQueue> queue = default;
            if (device == null)
                return queue;

            try
            {
                int hr = device->QueryInterface(out queue);
                if (hr < 0 || queue.Handle == null)
                    return default;

                queue.Handle->SetMuteDebugOutput(false);
                queue.Handle->SetMessageCountLimit(ulong.MaxValue);

                // Break into the debugger on corruption/error by default. Disable with VIRTUAL3D_DX12_BREAK=0.
                string? breakEnv = Environment.GetEnvironmentVariable("VIRTUAL3D_DX12_BREAK");
                bool doBreak = breakOnError && !string.Equals(breakEnv, "0", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(breakEnv, "false", StringComparison.OrdinalIgnoreCase);
                if (doBreak)
                {
                    queue.Handle->SetBreakOnSeverity(MessageSeverity.MessageSeverityCorruption, true);
                    queue.Handle->SetBreakOnSeverity(MessageSeverity.MessageSeverityError, true);
                }

                Console.WriteLine($"[DX12] InfoQueue attached (breakOnError={doBreak}).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DX12] InfoQueue attach failed: {ex.Message}");
                queue.Dispose();
                queue = default;
            }

            return queue;
        }

        public static void DumpInfoQueue(ComPtr<ID3D12InfoQueue> queue, string reason, int maxMessages = 64)
        {
            // At most one full dump per reason every 5s (frame loops otherwise flood the console).
            long now = Environment.TickCount64;
            if (string.Equals(_lastDumpReason, reason, StringComparison.Ordinal)
                && now - _lastDumpTicks < 5000
                && _dumpCount > 0)
            {
                return;
            }

            if (queue.Handle == null)
            {
                Console.WriteLine($"[DX12] InfoQueue dump skipped ({reason}): no queue. Enable DEBUG or VIRTUAL3D_DX12_DEBUG=1.");
                return;
            }

            try
            {
                ulong total = queue.Handle->GetNumStoredMessages();
                Console.WriteLine($"[DX12] === InfoQueue dump ({reason}) stored={total} ===");
                if (total == 0)
                {
                    _lastDumpReason = reason;
                    _lastDumpTicks = now;
                    return;
                }

                ulong start = total > (ulong)maxMessages ? total - (ulong)maxMessages : 0;
                for (ulong i = start; i < total; i++)
                {
                    nuint size = 0;
                    queue.Handle->GetMessageA(i, null, ref size);
                    if (size == 0)
                        continue;

                    IntPtr mem = Marshal.AllocHGlobal((nint)size);
                    try
                    {
                        var msg = (Message*)mem;
                        int hr = queue.Handle->GetMessageA(i, msg, ref size);
                        if (hr < 0)
                            continue;

                        string description = msg->PDescription != null
                            ? Marshal.PtrToStringAnsi((nint)msg->PDescription) ?? ""
                            : "";
                        Console.WriteLine(
                            $"[DX12][{msg->Severity}] cat={msg->Category} id={msg->ID}: {description}");
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(mem);
                    }
                }
                Console.WriteLine("[DX12] === end InfoQueue dump ===");
                queue.Handle->ClearStoredMessages();
                _dumpCount++;
                _lastDumpReason = reason;
                _lastDumpTicks = now;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DX12] InfoQueue dump failed: {ex.Message}");
            }
        }

        public static void ReportDeviceRemoved(ID3D12Device10* device, ComPtr<ID3D12InfoQueue> queue, int presentHr, [CallerMemberName] string? where = null)
        {
            int removed = device != null ? device->GetDeviceRemovedReason() : unchecked((int)0x887A0005);
            Console.WriteLine($"[DX12] DEVICE ISSUE at {where}: hr=0x{presentHr:X8}, DeviceRemovedReason=0x{removed:X8}");
            DumpInfoQueue(queue, where ?? "DeviceRemoved");
        }
    }
}
