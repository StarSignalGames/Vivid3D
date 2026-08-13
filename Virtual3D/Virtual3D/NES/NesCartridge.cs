using System;
using System.IO;

namespace VirtualEditor.NES
{
    public enum Mirroring
    {
        Horizontal,
        Vertical,
        SingleScreenLower,
        SingleScreenUpper
    }

    public class NesCartridge
    {
        public byte[] PrgRom { get; private set; } = Array.Empty<byte>();
        public byte[] ChrRom { get; private set; } = Array.Empty<byte>();
        public byte MapperId { get; private set; }
        
        private Mirroring _initialMirror;
        private readonly byte[] _wram = new byte[8192];

        // MMC1 (Mapper 1) registers and state variables
        private byte _shiftRegister = 0x10;
        private byte _regControl = 0x1C; // Default: PRG mode 3 (switch $8000, fix $C000), 8KB CHR mode
        private byte _regChr0 = 0x00;
        private byte _regChr1 = 0x00;
        private byte _regPrg = 0x00;

        // Mapper 2 (UxROM) and Mapper 3 (CNROM) registers
        private byte _uxromPrgBank = 0;
        private byte _cnromChrBank = 0;

        // MMC3 (Mapper 4) registers and variables
        private byte _mmc3RegSelect = 0;
        private bool _mmc3PrgMode = false;
        private bool _mmc3ChrMode = false;
        private readonly byte[] _mmc3Registers = new byte[8];
        private byte _mmc3Mirror = 0;
        private byte _mmc3IrqLatch = 0;
        private byte _mmc3IrqCounter = 0;
        private bool _mmc3IrqEnabled = false;
        private bool _mmc3IrqReload = false;
        public bool Mmc3IrqActive { get; set; } = false;

        // MMC5 (Mapper 5) registers and variables
        private byte _mmc5PrgModeSelect = 3; // Default to Mode 3
        private byte _mmc5ChrModeSelect = 0;
        private byte _mmc5Mirror = 0;
        private byte _mmc5ChrHigh = 0;
        private readonly byte[] _mmc5PrgRegs = new byte[4] { 0, 0, 0, 0xFF }; // Initialize last bank to 0xFF
        private readonly byte[] _mmc5SpriteChrRegs = new byte[8];
        private readonly byte[] _mmc5BgChrRegs = new byte[4];
        private byte _mmc5IrqLatch = 0;
        private bool _mmc5IrqEnabled = false;
        private bool _mmc5IrqPending = false;
        private int _mmc5ScanlineCounter = 0;
        public bool Mmc5ChrIsSprite { get; set; } = false;
        public byte Mmc5Mirror => _mmc5Mirror;

        public Mirroring Mirror
        {
            get
            {
                if (MapperId == 4)
                {
                    return (_mmc3Mirror & 0x01) == 0 ? Mirroring.Vertical : Mirroring.Horizontal;
                }
                if (MapperId == 1)
                {
                    int m = _regControl & 0x03;
                    switch (m)
                    {
                        case 0: return Mirroring.SingleScreenLower;
                        case 1: return Mirroring.SingleScreenUpper;
                        case 2: return Mirroring.Vertical;
                        case 3: return Mirroring.Horizontal;
                    }
                }
                return _initialMirror;
            }
        }

        public bool IsValid { get; private set; }

        public NesCartridge(string path)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < 16) return;

                if (data[0] != 0x4E || data[1] != 0x45 || data[2] != 0x53 || data[3] != 0x1A)
                {
                    Console.WriteLine("[NES] Invalid ROM Header.");
                    return;
                }

                byte prgBanks = data[4];
                byte chrBanks = data[5];
                byte control1 = data[6];
                byte control2 = data[7];

                _initialMirror = (control1 & 0x01) != 0 ? Mirroring.Vertical : Mirroring.Horizontal;

                MapperId = (byte)((control1 >> 4) | (control2 & 0xF0));

                int prgSize = prgBanks * 16384;
                int chrSize = chrBanks * 8192;

                int offset = 16;
                if ((control1 & 0x04) != 0)
                {
                    offset += 512;
                }

                if (data.Length < offset + prgSize) return;

                PrgRom = new byte[prgSize];
                Array.Copy(data, offset, PrgRom, 0, prgSize);
                offset += prgSize;

                if (chrSize > 0 && data.Length >= offset + chrSize)
                {
                    ChrRom = new byte[chrSize];
                    Array.Copy(data, offset, ChrRom, 0, chrSize);
                }
                else
                {
                    ChrRom = new byte[8192]; // Use CHR RAM
                }

                IsValid = true;
                Console.WriteLine($"[NES] ROM Loaded: Mapper {MapperId}, PRG: {prgSize} bytes, CHR: {ChrRom.Length} bytes");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NES] Failed to load ROM: {ex.Message}");
            }
        }

        public bool CpuRead(ushort addr, out byte data)
        {
            data = 0;
            if (addr >= 0x6000 && addr <= 0x7FFF)
            {
                if (MapperId == 1 || MapperId == 4 || MapperId == 5)
                {
                    data = _wram[addr - 0x6000];
                    return true;
                }
            }
            if (addr >= 0x8000)
            {
                if (MapperId == 5) // MMC5
                {
                    int mapped = GetMmc5PrgOffset(addr);
                    data = PrgRom[mapped];
                    return true;
                }
                if (MapperId == 1) // MMC1
                {
                    int prgMode = (_regControl >> 2) & 0x03;
                    int lastBankIndex = (PrgRom.Length / 16384) - 1;
                    
                    if (addr <= 0xBFFF)
                    {
                        int bank = 0;
                        if (prgMode == 0 || prgMode == 1) bank = _regPrg & 0x0E;
                        else if (prgMode == 2)            bank = 0;
                        else if (prgMode == 3)            bank = _regPrg;

                        int mapped = ((bank * 16384) + (addr - 0x8000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                    else // $C000-$FFFF
                    {
                        int bank = 0;
                        if (prgMode == 0 || prgMode == 1) bank = (_regPrg & 0x0E) + 1;
                        else if (prgMode == 2)            bank = _regPrg;
                        else if (prgMode == 3)            bank = lastBankIndex;

                        int mapped = ((bank * 16384) + (addr - 0xC000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                }
                else if (MapperId == 4) // MMC3
                {
                    int totalBanks = PrgRom.Length / 8192;
                    int secondToLastBank = totalBanks - 2;
                    int lastBank = totalBanks - 1;
                    int bank = 0;

                    if (addr >= 0x8000 && addr <= 0x9FFF)
                    {
                        bank = _mmc3PrgMode ? secondToLastBank : _mmc3Registers[6];
                        int mapped = ((bank * 8192) + (addr - 0x8000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                    else if (addr >= 0xA000 && addr <= 0xBFFF)
                    {
                        bank = _mmc3Registers[7];
                        int mapped = ((bank * 8192) + (addr - 0xA000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                    else if (addr >= 0xC000 && addr <= 0xDFFF)
                    {
                        bank = _mmc3PrgMode ? _mmc3Registers[6] : secondToLastBank;
                        int mapped = ((bank * 8192) + (addr - 0xC000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                    else if (addr >= 0xE000 && addr <= 0xFFFF)
                    {
                        bank = lastBank;
                        int mapped = ((bank * 8192) + (addr - 0xE000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                }
                else if (MapperId == 2) // UxROM
                {
                    if (addr <= 0xBFFF)
                    {
                        int mapped = ((_uxromPrgBank * 16384) + (addr - 0x8000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                    else // $C000-$FFFF: Fixed to last 16KB PRG ROM bank
                    {
                        int lastBank = (PrgRom.Length / 16384) - 1;
                        int mapped = ((lastBank * 16384) + (addr - 0xC000)) % PrgRom.Length;
                        data = PrgRom[mapped];
                        return true;
                    }
                }
                else // Mapper 0 (NROM) / Mapper 3 (CNROM PRG mapping)
                {
                    int mapped = addr - 0x8000;
                    if (PrgRom.Length == 16384) mapped %= 16384;
                    if (mapped < PrgRom.Length)
                    {
                        data = PrgRom[mapped];
                        return true;
                    }
                }
            }
            else if (addr >= 0x5000 && addr <= 0x5FFF)
            {
                if (MapperId == 5)
                {
                    if (addr == 0x5204)
                    {
                        byte status = 0;
                        if (Mmc3IrqActive) status |= 0x80;
                        data = status;
                        Mmc3IrqActive = false;
                        return true;
                    }
                }
            }
            return false;
        }

        public bool CpuWrite(ushort addr, byte data)
        {
            if (addr >= 0x6000 && addr <= 0x7FFF)
            {
                if (MapperId == 1 || MapperId == 4 || MapperId == 5)
                {
                    _wram[addr - 0x6000] = data;
                    return true;
                }
            }
            if (addr >= 0x8000)
            {
                if (MapperId == 1) // MMC1 Write
                {
                    if ((data & 0x80) != 0)
                    {
                        // Reset shift register
                        _shiftRegister = 0x10;
                        _regControl |= 0x0C;
                    }
                    else
                    {
                        bool completed = (_shiftRegister & 0x01) != 0;
                        _shiftRegister >>= 1;
                        _shiftRegister |= (byte)((data & 0x01) << 4);

                        if (completed)
                        {
                            byte regIndex = (byte)((addr >> 13) & 0x03);
                            byte val = _shiftRegister;

                            switch (regIndex)
                            {
                                case 0: _regControl = val; break;
                                case 1: _regChr0 = val; break;
                                case 2: _regChr1 = val; break;
                                case 3: _regPrg = (byte)(val & 0x0F); break;
                            }
                            _shiftRegister = 0x10;
                        }
                    }
                    return true;
                }
                else if (MapperId == 4) // MMC3 Write
                {
                    ushort reg = (ushort)(addr & 0xE001);

                    if (reg == 0x8000)
                    {
                        _mmc3RegSelect = (byte)(data & 0x07);
                        _mmc3PrgMode = (data & 0x40) != 0;
                        _mmc3ChrMode = (data & 0x80) != 0;
                    }
                    else if (reg == 0x8001)
                    {
                        _mmc3Registers[_mmc3RegSelect] = data;
                    }
                    else if (reg == 0xA000)
                    {
                        _mmc3Mirror = data;
                    }
                    else if (reg == 0xC000)
                    {
                        _mmc3IrqLatch = data;
                    }
                    else if (reg == 0xC001)
                    {
                        _mmc3IrqReload = true;
                    }
                    else if (reg == 0xE000)
                    {
                        _mmc3IrqEnabled = false;
                        Mmc3IrqActive = false;
                    }
                    else if (reg == 0xE001)
                    {
                        _mmc3IrqEnabled = true;
                    }
                    return true;
                }
                else if (MapperId == 2) // UxROM Write
                {
                    _uxromPrgBank = (byte)(data & 0x0F);
                    return true;
                }
                else if (MapperId == 3) // CNROM Write
                {
                    _cnromChrBank = (byte)(data & 0x03);
                    return true;
                }
            }
            else if (addr >= 0x5000 && addr <= 0x5FFF)
            {
                if (MapperId == 5)
                {
                    if (addr == 0x5100) _mmc5PrgModeSelect = data;
                    else if (addr == 0x5101) _mmc5ChrModeSelect = data;
                    else if (addr == 0x5105) _mmc5Mirror = data;
                    else if (addr >= 0x5114 && addr <= 0x5117) _mmc5PrgRegs[addr - 0x5114] = data;
                    else if (addr >= 0x5120 && addr <= 0x5127) _mmc5SpriteChrRegs[addr - 0x5120] = data;
                    else if (addr >= 0x5128 && addr <= 0x512B) _mmc5BgChrRegs[addr - 0x5128] = data;
                    else if (addr == 0x5130) _mmc5ChrHigh = (byte)(data & 0x03);
                    else if (addr == 0x5203) _mmc5IrqLatch = data;
                    else if (addr == 0x5204) _mmc5IrqEnabled = (data & 0x80) != 0;
                    return true;
                }
            }
            return false;
        }

        public bool PpuRead(ushort addr, out byte data)
        {
            data = 0;
            if (addr <= 0x1FFF)
            {
                if (MapperId == 5) // MMC5 CHR read
                {
                    int bankIndex = 0;
                    if (Mmc5ChrIsSprite)
                    {
                        // Sprite reads use $5120-$5127 based on 1KB blocks
                        int block = addr / 1024;
                        bankIndex = _mmc5SpriteChrRegs[block & 0x07];
                    }
                    else
                    {
                        // Background reads use $5128-$512B based on 1KB blocks mapped to $0000-$0FFF and $1000-$1FFF
                        int block = (addr % 4096) / 1024;
                        bankIndex = _mmc5BgChrRegs[block & 0x03];
                    }

                    int finalBank = (_mmc5ChrHigh << 8) | bankIndex;
                    int mapped = ((finalBank * 1024) + (addr % 1024)) % ChrRom.Length;
                    data = ChrRom[mapped];
                    return true;
                }
                if (MapperId == 1) // MMC1 CHR read
                {
                    bool chrMode4KB = (_regControl & 0x10) != 0;
                    if (chrMode4KB)
                    {
                        if (addr <= 0x0FFF)
                        {
                            int mapped = ((_regChr0 * 4096) + addr) % ChrRom.Length;
                            data = ChrRom[mapped];
                            return true;
                        }
                        else // $1000-$1FFF
                        {
                            int mapped = ((_regChr1 * 4096) + (addr - 0x1000)) % ChrRom.Length;
                            data = ChrRom[mapped];
                            return true;
                        }
                    }
                    else
                    {
                        int bank = _regChr0 & 0x1E;
                        int mapped = ((bank * 4096) + addr) % ChrRom.Length;
                        data = ChrRom[mapped];
                        return true;
                    }
                }
                else if (MapperId == 3) // CNROM CHR read
                {
                    int mapped = ((_cnromChrBank * 8192) + addr) % ChrRom.Length;
                    data = ChrRom[mapped];
                    return true;
                }
                else if (MapperId == 4) // MMC3 CHR read
                {
                    int bank = 0;
                    int offset = 0;

                    if (!_mmc3ChrMode)
                    {
                        if (addr <= 0x07FF)
                        {
                            bank = _mmc3Registers[0] & 0xFE;
                            offset = addr;
                        }
                        else if (addr <= 0x0FFF)
                        {
                            bank = _mmc3Registers[1] & 0xFE;
                            offset = addr - 0x0800;
                        }
                        else if (addr <= 0x13FF)
                        {
                            bank = _mmc3Registers[2];
                            offset = addr - 0x1000;
                        }
                        else if (addr <= 0x17FF)
                        {
                            bank = _mmc3Registers[3];
                            offset = addr - 0x1400;
                        }
                        else if (addr <= 0x1BFF)
                        {
                            bank = _mmc3Registers[4];
                            offset = addr - 0x1800;
                        }
                        else // $1C00-$1FFF
                        {
                            bank = _mmc3Registers[5];
                            offset = addr - 0x1C00;
                        }
                    }
                    else
                    {
                        if (addr <= 0x03FF)
                        {
                            bank = _mmc3Registers[2];
                            offset = addr;
                        }
                        else if (addr <= 0x07FF)
                        {
                            bank = _mmc3Registers[3];
                            offset = addr - 0x0400;
                        }
                        else if (addr <= 0x0BFF)
                        {
                            bank = _mmc3Registers[4];
                            offset = addr - 0x0800;
                        }
                        else if (addr <= 0x0FFF)
                        {
                            bank = _mmc3Registers[5];
                            offset = addr - 0x0C00;
                        }
                        else if (addr <= 0x17FF)
                        {
                            bank = _mmc3Registers[0] & 0xFE;
                            offset = addr - 0x1000;
                        }
                        else // $1800-$1FFF
                        {
                            bank = _mmc3Registers[1] & 0xFE;
                            offset = addr - 0x1800;
                        }
                    }

                    int mapped = ((bank * 1024) + offset) % ChrRom.Length;
                    data = ChrRom[mapped];
                    return true;
                }
                else // Mapper 0 (NROM) / Mapper 2 (UxROM CHR RAM)
                {
                    if (ChrRom.Length > 0)
                    {
                        data = ChrRom[addr % ChrRom.Length];
                        return true;
                    }
                }
            }
            return false;
        }

        public bool PpuWrite(ushort addr, byte data)
        {
            if (addr <= 0x1FFF)
            {
                if (ChrRom.Length > 0)
                {
                    if (MapperId == 1)
                    {
                        bool chrMode4KB = (_regControl & 0x10) != 0;
                        int mapped = 0;
                        if (chrMode4KB)
                        {
                            if (addr <= 0x0FFF) mapped = (_regChr0 * 4096) + addr;
                            else                mapped = (_regChr1 * 4096) + (addr - 0x1000);
                        }
                        else
                        {
                            mapped = ((_regChr0 & 0x1E) * 4096) + addr;
                        }
                        ChrRom[mapped % ChrRom.Length] = data;
                        return true;
                    }
                    else if (MapperId == 4) // MMC3 CHR write
                    {
                        int bank = 0;
                        int offset = 0;

                        if (!_mmc3ChrMode)
                        {
                            if (addr <= 0x07FF)
                            {
                                bank = _mmc3Registers[0] & 0xFE;
                                offset = addr;
                            }
                            else if (addr <= 0x0FFF)
                            {
                                bank = _mmc3Registers[1] & 0xFE;
                                offset = addr - 0x0800;
                            }
                            else if (addr <= 0x13FF)
                            {
                                bank = _mmc3Registers[2];
                                offset = addr - 0x1000;
                            }
                            else if (addr <= 0x17FF)
                            {
                                bank = _mmc3Registers[3];
                                offset = addr - 0x1400;
                            }
                            else if (addr <= 0x1BFF)
                            {
                                bank = _mmc3Registers[4];
                                offset = addr - 0x1800;
                            }
                            else // $1C00-$1FFF
                            {
                                bank = _mmc3Registers[5];
                                offset = addr - 0x1C00;
                            }
                        }
                        else
                        {
                            if (addr <= 0x03FF)
                            {
                                bank = _mmc3Registers[2];
                                offset = addr;
                            }
                            else if (addr <= 0x07FF)
                            {
                                bank = _mmc3Registers[3];
                                offset = addr - 0x0400;
                            }
                            else if (addr <= 0x0BFF)
                            {
                                bank = _mmc3Registers[4];
                                offset = addr - 0x0800;
                            }
                            else if (addr <= 0x0FFF)
                            {
                                bank = _mmc3Registers[5];
                                offset = addr - 0x0C00;
                            }
                            else if (addr <= 0x17FF)
                            {
                                bank = _mmc3Registers[0] & 0xFE;
                                offset = addr - 0x1000;
                            }
                            else // $1800-$1FFF
                            {
                                bank = _mmc3Registers[1] & 0xFE;
                                offset = addr - 0x1800;
                            }
                        }

                        int mapped = ((bank * 1024) + offset) % ChrRom.Length;
                        ChrRom[mapped] = data;
                        return true;
                    }
                    else
                    {
                        ChrRom[addr % ChrRom.Length] = data;
                        return true;
                    }
                }
            }
            return false;
        }
        public void TickScanline()
        {
            if (MapperId == 5)
            {
                _mmc5ScanlineCounter++;
                if (_mmc5ScanlineCounter == _mmc5IrqLatch)
                {
                    _mmc5IrqPending = true;
                    if (_mmc5IrqEnabled)
                    {
                        Mmc3IrqActive = true;
                    }
                }
                return;
            }

            if (MapperId != 4) return;

            if (_mmc3IrqCounter == 0 || _mmc3IrqReload)
            {
                _mmc3IrqCounter = _mmc3IrqLatch;
                _mmc3IrqReload = false;
            }
            else
            {
                _mmc3IrqCounter--;
            }

            if (_mmc3IrqCounter == 0 && _mmc3IrqEnabled)
            {
                Mmc3IrqActive = true;
            }
        }

        public void ResetScanlineCounter()
        {
            _mmc5ScanlineCounter = 0;
            _mmc5IrqPending = false;
        }

        private int GetMmc5PrgOffset(ushort addr)
        {
            byte mode = (byte)(_mmc5PrgModeSelect & 0x03);
            int bank = 0;
            int offset = 0;

            if (addr >= 0x8000 && addr <= 0x9FFF)
            {
                if (mode == 3)
                {
                    bank = _mmc5PrgRegs[0] & 0x7F; // $5114
                    offset = addr - 0x8000;
                }
                else // Mode 0, 1, 2: $8000 is part of 16KB or 32KB bank
                {
                    if (mode == 0) // 32KB
                    {
                        bank = _mmc5PrgRegs[3] & 0x7C; // $5117
                        offset = addr - 0x8000;
                    }
                    else // Mode 1, 2: 16KB
                    {
                        bank = _mmc5PrgRegs[1] & 0x7E; // $5115
                        offset = addr - 0x8000;
                    }
                }
            }
            else if (addr >= 0xA000 && addr <= 0xBFFF)
            {
                if (mode == 3)
                {
                    bank = _mmc5PrgRegs[1] & 0x7F; // $5115
                    offset = addr - 0xA000;
                }
                else if (mode == 2 || mode == 1) // 16KB
                {
                    bank = _mmc5PrgRegs[1] & 0x7E; // $5115
                    offset = addr - 0x8000; // offset relative to $8000
                }
                else // Mode 0: 32KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7C; // $5117
                    offset = addr - 0x8000;
                }
            }
            else if (addr >= 0xC000 && addr <= 0xDFFF)
            {
                if (mode == 3 || mode == 2) // 8KB
                {
                    bank = _mmc5PrgRegs[2] & 0x7F; // $5116
                    offset = addr - 0xC000;
                }
                else if (mode == 1) // 16KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7E; // $5117
                    offset = addr - 0xC000;
                }
                else // Mode 0: 32KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7C; // $5117
                    offset = addr - 0x8000;
                }
            }
            else // $E000-$FFFF
            {
                if (mode == 3 || mode == 2) // 8KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7F; // $5117
                    offset = addr - 0xE000;
                }
                else if (mode == 1) // 16KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7E; // $5117
                    offset = addr - 0xC000;
                }
                else // Mode 0: 32KB
                {
                    bank = _mmc5PrgRegs[3] & 0x7C; // $5117
                    offset = addr - 0x8000;
                }
            }

            return ((bank * 8192) + offset) % PrgRom.Length;
        }
    }
}
