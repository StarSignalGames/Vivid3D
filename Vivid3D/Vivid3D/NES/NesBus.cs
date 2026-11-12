using System;

namespace VirtualEditor.NES
{
    public class NesBus
    {
        // CPU, PPU and APU references
        public NesCpu Cpu { get; private set; }
        public NesPpu Ppu { get; private set; }
        public NesApu Apu { get; private set; }
        public NesCartridge? Cartridge { get; private set; }

        // 2KB Internal RAM
        private readonly byte[] _ram = new byte[2048];

        // Controller input state registers
        public byte Controller1State = 0;
        public byte Controller2State = 0;
        private byte _controller1Strobe = 0;
        private byte _controller1Shift = 0;
        private byte _controller2Shift = 0;

        public NesBus(NesCpu cpu, NesPpu ppu, NesApu apu)
        {
            Cpu = cpu;
            Ppu = ppu;
            Apu = apu;
            Cpu.ConnectBus(this);
        }

        public void ConnectCartridge(NesCartridge cartridge)
        {
            Cartridge = cartridge;
            Ppu.ConnectCartridge(cartridge);
        }

        public void Reset()
        {
            Array.Clear(_ram, 0, _ram.Length);
            Controller1State = 0;
            Controller2State = 0;
            _controller1Strobe = 0;
            _controller1Shift = 0;
            _controller2Shift = 0;
            Cpu.Reset();
            Ppu.Reset();
            Apu.Reset();
        }

        // CPU Read Address Space Mapping
        public byte CpuRead(ushort addr)
        {
            if (Cartridge != null && Cartridge.CpuRead(addr, out byte data))
            {
                return data;
            }
            else if (addr <= 0x1FFF)
            {
                // System RAM (2KB mirrored every 2KB up to $1FFF)
                return _ram[addr & 0x07FF];
            }
            else if (addr >= 0x2000 && addr <= 0x3FFF)
            {
                // PPU Registers (8 registers mirrored every 8 bytes)
                return Ppu.CpuRead((ushort)(0x2000 + (addr & 0x0007)));
            }
            else if (addr == 0x4015)
            {
                return Apu.ReadStatus();
            }
            else if (addr == 0x4016)
            {
                byte val = (byte)(_controller1Shift & 0x01);
                if (_controller1Strobe == 0)
                {
                    _controller1Shift >>= 1;
                    _controller1Shift |= 0x80;
                }
                return val;
            }
            else if (addr == 0x4017)
            {
                byte val = (byte)(_controller2Shift & 0x01);
                if (_controller1Strobe == 0)
                {
                    _controller2Shift >>= 1;
                    _controller2Shift |= 0x80;
                }
                return val;
            }

            return 0x00;
        }

        // CPU Write Address Space Mapping
        public void CpuWrite(ushort addr, byte data)
        {
            if (Cartridge != null && Cartridge.CpuWrite(addr, data))
            {
                return;
            }
            else if (addr <= 0x1FFF)
            {
                // System RAM
                _ram[addr & 0x07FF] = data;
            }
            else if (addr >= 0x2000 && addr <= 0x3FFF)
            {
                // PPU Registers
                Ppu.CpuWrite((ushort)(0x2000 + (addr & 0x0007)), data);
            }
            else if (addr >= 0x4000 && addr <= 0x4013 || addr == 0x4015 || addr == 0x4017)
            {
                // APU Registers
                Apu.WriteRegister(addr, data);
            }
            else if (addr == 0x4016)
            {
                _controller1Strobe = (byte)(data & 0x01);
                if (_controller1Strobe == 1)
                {
                    _controller1Shift = Controller1State;
                    _controller2Shift = Controller2State;
                }
            }
            else if (addr == 0x4014)
            {
                // OAM DMA (Direct Memory Access copy of 256 bytes from RAM to PPU OAM)
                // Writing to $4014 halts the CPU and copies 256 bytes from CPU address (data * $100) to PPU OAM
                ushort dmaAddr = (ushort)(data << 8);
                for (int i = 0; i < 256; i++)
                {
                    byte oamVal = CpuRead((ushort)(dmaAddr + i));
                    // Write to PPU OAM registers or directly handle
                    Ppu.CpuWrite(0x2004, oamVal); // Write OAMDATA
                }
                // Halt CPU cycles for DMA: 513 or 514 cycles depending on alignment
                Cpu.Cycles += 513; 
            }
        }
    }
}
