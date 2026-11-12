using System;
using System.Diagnostics;
using System.Threading;

namespace VirtualEditor.NES
{
    public class NesEmulator : IDisposable
    {
        public NesCpu Cpu { get; }
        public NesPpu Ppu { get; }
        public NesApu Apu { get; }
        public NesBus Bus { get; }
        public NesCartridge? Cartridge { get; private set; }

        private Thread? _emuThread;
        private volatile bool _isRunning = false;

        // Frame buffer for thread-safe access
        private readonly byte[] _backBuffer = new byte[256 * 240 * 4];
        private readonly byte[] _frontBuffer = new byte[256 * 240 * 4];
        private readonly object _frameLock = new object();
        private volatile bool _newFrameAvailable = false;

        public NesEmulator()
        {
            Cpu = new NesCpu();
            Ppu = new NesPpu();
            Apu = new NesApu();
            Bus = new NesBus(Cpu, Ppu, Apu);
        }

        public bool LoadRom(string path)
        {
            Stop();

            var cartridge = new NesCartridge(path);
            if (!cartridge.IsValid)
            {
                return false;
            }

            Cartridge = cartridge;
            Bus.ConnectCartridge(cartridge);
            Bus.Reset();

            return true;
        }

        public void Start()
        {
            if (_isRunning) return;

            _isRunning = true;
            _emuThread = new Thread(EmulatorLoop)
            {
                Name = "NES Emulation Thread",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _emuThread.Start();
        }

        public void Stop()
        {
            _isRunning = false;
            if (_emuThread != null)
            {
                if (_emuThread.IsAlive)
                {
                    _emuThread.Join(500);
                }
                _emuThread = null;
            }
        }

        // Retrieves the latest screen buffer (RGBA, 256x240) if a new frame has been generated.
        public bool GetLatestFrame(byte[] destBuffer)
        {
            if (!_newFrameAvailable) return false;

            lock (_frameLock)
            {
                Buffer.BlockCopy(_frontBuffer, 0, destBuffer, 0, _frontBuffer.Length);
                _newFrameAvailable = false;
                return true;
            }
        }

        private void EmulatorLoop()
        {
            // Frame timing targets 60.0988 Hz (NES NTSC standard frequency)
            // 1 frame = 29780.5 CPU cycles = 16.63 milliseconds
            const double targetFrameTimeMs = 1000.0 / 60.0988;
            var stopwatch = Stopwatch.StartNew();

            long totalCpuCycles = 0;

            while (_isRunning)
            {
                double frameStart = stopwatch.Elapsed.TotalMilliseconds;

                // Emulate cycles equivalent to 1 frame (~29780 CPU cycles)
                int cyclesThisFrame = 0;
                while (cyclesThisFrame < 29780 && _isRunning)
                {
                    int cpuCycles = Cpu.Step();
                    
                    // PPU runs exactly 3 cycles for every 1 CPU cycle
                    Ppu.Step(cpuCycles * 3);

                    // Step the APU
                    Apu.Step(cpuCycles);

                    if (Ppu.TriggerNmi)
                    {
                        Ppu.TriggerNmi = false;
                        Cpu.Nmi();
                    }

                    if (Cartridge != null && Cartridge.Mmc3IrqActive)
                    {
                        Cpu.Irq();
                    }

                    cyclesThisFrame += cpuCycles;
                    totalCpuCycles += cpuCycles;
                }

                // Copy generated PPU FrameBuffer to thread-safe double buffer
                lock (_frameLock)
                {
                    Buffer.BlockCopy(Ppu.FrameBuffer, 0, _frontBuffer, 0, Ppu.FrameBuffer.Length);
                    _newFrameAvailable = true;
                }

                // Precise 60fps frame rate limiter
                double elapsed = stopwatch.Elapsed.TotalMilliseconds - frameStart;
                double sleepTime = targetFrameTimeMs - elapsed;
                if (sleepTime > 1.0)
                {
                    Thread.Sleep((int)Math.Floor(sleepTime));
                }
                
                // Spin-wait for sub-millisecond precision
                while (stopwatch.Elapsed.TotalMilliseconds - frameStart < targetFrameTimeMs)
                {
                    Thread.Yield();
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
