using System;
using System.Collections.Concurrent;

namespace VirtualEditor.NES
{
    public class NesApu
    {
        // ── Envelope Unit State ────────────────────────────────────────────────────
        private class EnvelopeUnit
        {
            public bool StartFlag = false;
            public byte DecayCounter = 15;
            public int DividerCounter = 0;
            public byte Volume = 0;
            public bool Loop = false;

            public void Write(byte vol, bool loop)
            {
                Volume = vol;
                Loop = loop;
            }

            public void Trigger()
            {
                StartFlag = true;
            }

            public void Clock()
            {
                if (StartFlag)
                {
                    StartFlag = false;
                    DecayCounter = 15;
                    DividerCounter = Volume;
                }
                else
                {
                    if (DividerCounter > 0)
                    {
                        DividerCounter--;
                    }
                    else
                    {
                        DividerCounter = Volume;
                        if (DecayCounter > 0)
                        {
                            DecayCounter--;
                        }
                        else if (Loop)
                        {
                            DecayCounter = 15;
                        }
                    }
                }
            }

            public byte GetVolume()
            {
                return DecayCounter;
            }

            public void Reset()
            {
                StartFlag = false;
                DecayCounter = 15;
                DividerCounter = 0;
                Volume = 0;
                Loop = false;
            }
        }

        // ── Pulse Channel State ───────────────────────────────────────────────────
        private class PulseChannel
        {
            public bool Enabled = false;
            public byte Duty = 2;         // 0: 12.5%, 1: 25%, 2: 50%, 3: 75%
            public byte Volume = 0;       // 0-15
            public bool ConstantVolume = true;
            public ushort TimerReload = 0; // 11-bit reload
            public ushort TimerValue = 0;
            public byte SequencerStep = 0;
            
            // Length counter and envelope decay
            public byte LengthCounter = 0;
            public bool HaltLength = false;
            public readonly EnvelopeUnit Envelope = new();

            private static readonly byte[][] DutyTable = new byte[4][]
            {
                new byte[] { 0, 1, 0, 0, 0, 0, 0, 0 }, // 12.5%
                new byte[] { 0, 1, 1, 0, 0, 0, 0, 0 }, // 25%
                new byte[] { 0, 1, 1, 1, 1, 0, 0, 0 }, // 50%
                new byte[] { 1, 0, 0, 1, 1, 1, 1, 1 }  // 75%
            };

            public void StepTimer(int cycles)
            {
                int period = (TimerReload + 1) * 2;
                if (period < 16) return;

                if (cycles >= TimerValue)
                {
                    cycles -= TimerValue;
                    TimerValue = (ushort)period;
                    SequencerStep = (byte)((SequencerStep + 1) % 8);

                    int steps = cycles / period;
                    SequencerStep = (byte)((SequencerStep + steps) % 8);
                    TimerValue = (ushort)(period - (cycles % period));
                }
                else
                {
                    TimerValue -= (ushort)cycles;
                }
            }

            public byte GetOutput()
            {
                if (!Enabled || LengthCounter == 0 || TimerReload < 8) return 0;
                
                byte seqVal = DutyTable[Duty][SequencerStep];
                if (seqVal == 0) return 0;
                
                return ConstantVolume ? Volume : Envelope.GetVolume();
            }
        }

        // ── Triangle Channel State ─────────────────────────────────────────────────
        private class TriangleChannel
        {
            public bool Enabled = false;
            public ushort TimerReload = 0;
            public ushort TimerValue = 0;
            public byte SequencerStep = 0;
            public byte LengthCounter = 0;
            public bool ControlFlag = false; // Halts length counter and controls linear counter
            public byte LinearCounter = 0;
            public byte LinearReload = 0;
            public bool LinearReloadFlag = false;

            private static readonly byte[] TriangleTable = new byte[32]
            {
                15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0,
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
            };

            public void StepTimer(int cycles)
            {
                int period = TimerReload + 1;
                if (period < 3) return;

                if (cycles >= TimerValue)
                {
                    cycles -= TimerValue;
                    TimerValue = (ushort)period;

                    bool shouldStep = Enabled && LengthCounter > 0 && LinearCounter > 0;
                    if (shouldStep)
                    {
                        SequencerStep = (byte)((SequencerStep + 1) % 32);
                    }

                    int steps = cycles / period;
                    if (shouldStep)
                    {
                        SequencerStep = (byte)((SequencerStep + steps) % 32);
                    }
                    TimerValue = (ushort)(period - (cycles % period));
                }
                else
                {
                    TimerValue -= (ushort)cycles;
                }
            }

            public byte GetOutput()
            {
                return TriangleTable[SequencerStep];
            }
        }

        // ── Noise Channel State ────────────────────────────────────────────────────
        private class NoiseChannel
        {
            public bool Enabled = false;
            public byte Volume = 0;
            public bool ConstantVolume = true;
            public ushort TimerReload = 0;
            public ushort TimerValue = 0;
            public ushort ShiftRegister = 1;
            public bool ModeFlag = false; // Mode selector (short / long period feedback)
            public byte LengthCounter = 0;
            public bool HaltLength = false;
            public readonly EnvelopeUnit Envelope = new();

            private static readonly ushort[] NoisePeriods = new ushort[16]
            {
                4, 8, 16, 32, 64, 96, 128, 160, 202, 254, 380, 508, 762, 1016, 2034, 4068
            };

            public void SetPeriodIndex(byte index)
            {
                TimerReload = NoisePeriods[index & 0x0F];
            }

            public void StepTimer(int cycles)
            {
                if (TimerReload == 0) return;

                if (cycles >= TimerValue)
                {
                    cycles -= TimerValue;
                    TimerValue = TimerReload;
                    Shift();

                    int steps = cycles / TimerReload;
                    for (int s = 0; s < steps; s++) Shift();
                    TimerValue = (ushort)(TimerReload - (cycles % TimerReload));
                }
                else
                {
                    TimerValue -= (ushort)cycles;
                }
            }

            private void Shift()
            {
                int feedbackBit = ModeFlag ? 6 : 1;
                int feedback = (ShiftRegister & 0x01) ^ ((ShiftRegister >> feedbackBit) & 0x01);
                ShiftRegister = (ushort)((ShiftRegister >> 1) | (feedback << 14));
            }

            public byte GetOutput()
            {
                if (!Enabled || LengthCounter == 0 || (ShiftRegister & 0x01) != 0) return 0;
                return ConstantVolume ? Volume : Envelope.GetVolume();
            }
        }

        private readonly PulseChannel _pulse1 = new();
        private readonly PulseChannel _pulse2 = new();
        private readonly TriangleChannel _triangle = new();
        private readonly NoiseChannel _noise = new();

        // 44100 Hz audio output buffer (circular thread-safe queue)
        public ConcurrentQueue<short> AudioQueue { get; } = new();

        // Accumulator to sample APU output at exact rate
        // NES NTSC CPU Clock: 1,789,773 Hz / 44,100 Hz Sample Rate = 40.5844 CPU cycles per sample
        private double _cycleAccumulator = 0.0;
        private const double CyclesPerSample = 1789773.0 / 44100.0;

        // Audio low pass filter state
        private double _lowPassState = 0.0;

        // Audio high pass filter state (for DC offset removal)
        private double _highPassState = 0.0;
        private double _prevInput = 0.0;

        // Frame counter cycle accumulator (NES length counters clocked at 120Hz / 240Hz)
        private int _frameCounterCycles = 0;
        private int _frameCounter240HzCycles = 0;

        // APU Length Counter Lookup table
        private static readonly byte[] LengthTable = new byte[32]
        {
            10, 254, 20, 2, 40, 4, 80, 6, 160, 8, 30, 10, 14, 12, 26, 14,
            12, 16, 24, 18, 96, 20, 32, 22, 48, 24, 64, 26, 72, 28, 80, 30
        };

        public void Reset()
        {
            AudioQueue.Clear();
            _cycleAccumulator = 0.0;
            _lowPassState = 0.0;
            _highPassState = 0.0;
            _prevInput = 0.0;
            _frameCounterCycles = 0;
            _frameCounter240HzCycles = 0;
            _pulse1.Enabled = false;
            _pulse2.Enabled = false;
            _triangle.Enabled = false;
            _noise.Enabled = false;
            _pulse1.Envelope.Reset();
            _pulse2.Envelope.Reset();
            _noise.Envelope.Reset();
            _triangle.LinearCounter = 0;
            _triangle.LinearReload = 0;
            _triangle.LinearReloadFlag = false;
        }

        // Writes from CPU mapped APU address space
        public void WriteRegister(ushort addr, byte data)
        {
            switch (addr)
            {
                // --- Pulse 1 ---
                case 0x4000:
                    _pulse1.Duty = (byte)((data >> 6) & 0x03);
                    _pulse1.HaltLength = (data & 0x20) != 0;
                    _pulse1.ConstantVolume = (data & 0x10) != 0;
                    _pulse1.Volume = (byte)(data & 0x0F);
                    _pulse1.Envelope.Write(_pulse1.Volume, _pulse1.HaltLength);
                    break;
                case 0x4002:
                    _pulse1.TimerReload = (ushort)((_pulse1.TimerReload & 0x0700) | data);
                    break;
                case 0x4003:
                    _pulse1.TimerReload = (ushort)((_pulse1.TimerReload & 0x00FF) | ((data & 0x07) << 8));
                    _pulse1.LengthCounter = LengthTable[(data >> 3) & 0x1F];
                    _pulse1.SequencerStep = 0;
                    _pulse1.Envelope.Trigger();
                    break;

                // --- Pulse 2 ---
                case 0x4004:
                    _pulse2.Duty = (byte)((data >> 6) & 0x03);
                    _pulse2.HaltLength = (data & 0x20) != 0;
                    _pulse2.ConstantVolume = (data & 0x10) != 0;
                    _pulse2.Volume = (byte)(data & 0x0F);
                    _pulse2.Envelope.Write(_pulse2.Volume, _pulse2.HaltLength);
                    break;
                case 0x4006:
                    _pulse2.TimerReload = (ushort)((_pulse2.TimerReload & 0x0700) | data);
                    break;
                case 0x4007:
                    _pulse2.TimerReload = (ushort)((_pulse2.TimerReload & 0x00FF) | ((data & 0x07) << 8));
                    _pulse2.LengthCounter = LengthTable[(data >> 3) & 0x1F];
                    _pulse2.SequencerStep = 0;
                    _pulse2.Envelope.Trigger();
                    break;

                // --- Triangle ---
                case 0x4008:
                    _triangle.ControlFlag = (data & 0x80) != 0;
                    _triangle.LinearReload = (byte)(data & 0x7F);
                    break;
                case 0x400A:
                    _triangle.TimerReload = (ushort)((_triangle.TimerReload & 0x0700) | data);
                    break;
                case 0x400B:
                    _triangle.TimerReload = (ushort)((_triangle.TimerReload & 0x00FF) | ((data & 0x07) << 8));
                    _triangle.LengthCounter = LengthTable[(data >> 3) & 0x1F];
                    _triangle.LinearReloadFlag = true;
                    break;

                // --- Noise ---
                case 0x400C:
                    _noise.HaltLength = (data & 0x20) != 0;
                    _noise.ConstantVolume = (data & 0x10) != 0;
                    _noise.Volume = (byte)(data & 0x0F);
                    _noise.Envelope.Write(_noise.Volume, _noise.HaltLength);
                    break;
                case 0x400E:
                    _noise.ModeFlag = (data & 0x80) != 0;
                    _noise.SetPeriodIndex((byte)(data & 0x0F));
                    break;
                case 0x400F:
                    _noise.LengthCounter = LengthTable[(data >> 3) & 0x1F];
                    _noise.Envelope.Trigger();
                    break;

                // --- APU Status (Channel Enable) ---
                case 0x4015:
                    _pulse1.Enabled = (data & 0x01) != 0;
                    if (!_pulse1.Enabled) _pulse1.LengthCounter = 0;
                    
                    _pulse2.Enabled = (data & 0x02) != 0;
                    if (!_pulse2.Enabled) _pulse2.LengthCounter = 0;
                    
                    _triangle.Enabled = (data & 0x04) != 0;
                    if (!_triangle.Enabled) _triangle.LengthCounter = 0;
                    
                    _noise.Enabled = (data & 0x08) != 0;
                    if (!_noise.Enabled) _noise.LengthCounter = 0;
                    break;

                case 0x4017:
                    _frameCounterCycles = 0;
                    _frameCounter240HzCycles = 0;
                    break;
            }
        }

        public byte ReadStatus()
        {
            byte status = 0;
            if (_pulse1.LengthCounter > 0) status |= 0x01;
            if (_pulse2.LengthCounter > 0) status |= 0x02;
            if (_triangle.LengthCounter > 0) status |= 0x04;
            if (_noise.LengthCounter > 0) status |= 0x08;
            return status;
        }

        // Steps APU channels and generates audio samples
        public void Step(int cycles)
        {
            _pulse1.StepTimer(cycles);
            _pulse2.StepTimer(cycles);
            _triangle.StepTimer(cycles);
            _noise.StepTimer(cycles);

            // Frame counter 240Hz tick (for linear counter and envelopes)
            _frameCounter240HzCycles += cycles;
            if (_frameCounter240HzCycles >= 7457)
            {
                _frameCounter240HzCycles -= 7457;
                
                // Clock envelopes
                _pulse1.Envelope.Clock();
                _pulse2.Envelope.Clock();
                _noise.Envelope.Clock();

                // Clock Triangle linear counter
                if (_triangle.LinearReloadFlag)
                {
                    _triangle.LinearCounter = _triangle.LinearReload;
                }
                else if (_triangle.LinearCounter > 0)
                {
                    _triangle.LinearCounter--;
                }
                if (!_triangle.ControlFlag)
                {
                    _triangle.LinearReloadFlag = false;
                }
            }

            // Frame counter 120Hz tick (for length counters)
            _frameCounterCycles += cycles;
            if (_frameCounterCycles >= 14914)
            {
                _frameCounterCycles -= 14914;
                if (_pulse1.LengthCounter > 0 && !_pulse1.HaltLength) _pulse1.LengthCounter--;
                if (_pulse2.LengthCounter > 0 && !_pulse2.HaltLength) _pulse2.LengthCounter--;
                if (_triangle.LengthCounter > 0 && !_triangle.ControlFlag) _triangle.LengthCounter--;
                if (_noise.LengthCounter > 0 && !_noise.HaltLength) _noise.LengthCounter--;
            }

            _cycleAccumulator += cycles;
            while (_cycleAccumulator >= CyclesPerSample)
            {
                _cycleAccumulator -= CyclesPerSample;

                // Mix channel outputs
                double pulse1 = _pulse1.GetOutput() / 15.0;
                double pulse2 = _pulse2.GetOutput() / 15.0;
                double triangle = _triangle.GetOutput() / 15.0;
                double noise = _noise.GetOutput() / 15.0;

                // NES APU mixing formula (simplified linear mixer)
                double pulseMix = 0.00752 * (pulse1 + pulse2);
                double tndMix = 0.00851 * triangle + 0.00494 * noise;
                double totalOut = pulseMix + tndMix;

                // First-order Low-Pass Filter (approx 4kHz cutoff at 44.1kHz rate) to remove high frequency crackle
                _lowPassState = _lowPassState + 0.3 * (totalOut - _lowPassState);
                double lpfOut = _lowPassState;

                // First-order High-Pass Filter (approx 90Hz cutoff) to remove DC offset pops/clicks
                double hpfOut = 0.99 * (_highPassState + lpfOut - _prevInput);
                _highPassState = hpfOut;
                _prevInput = lpfOut;

                int rawSample = (int)(hpfOut * 28000.0 * 6.0);
                if (rawSample > 32767) rawSample = 32767;
                else if (rawSample < -32768) rawSample = -32768;
                short sample = (short)rawSample;
                
                // Cap queue size to prevent memory leaks if audio output is blocked
                if (AudioQueue.Count < 8192)
                {
                    AudioQueue.Enqueue(sample);
                }
            }
        }
    }
}
