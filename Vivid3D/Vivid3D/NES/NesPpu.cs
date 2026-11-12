using System;

namespace VirtualEditor.NES
{
    public class NesPpu
    {
        // NES System Palette (RGB values for the 64 standard NES colors)
        private static readonly uint[] Palette = new uint[64]
        {
            0xFF545454, 0xFF001E74, 0xFF081090, 0xFF300088, 0xFF440064, 0xFF5C0030, 0xFF540000, 0xFF3C0E00,
            0xFF202A00, 0xFF083C00, 0xFF004600, 0xFF004014, 0xFF003254, 0xFF000000, 0xFF000000, 0xFF000000,
            0xFF989698, 0xFF084CC4, 0xFF3032EC, 0xFF5C1EE4, 0xFF8814B4, 0xFFA01468, 0xFF9E220C, 0xFF7A3600,
            0xFF485800, 0xFF146A00, 0xFF007400, 0xFF006C34, 0xFF005C8C, 0xFF000000, 0xFF000000, 0xFF000000,
            0xFFECEEEC, 0xFF4C9AEC, 0xFF787CEC, 0xFFB062EC, 0xFFE45CEC, 0xFFEC5CBE, 0xFFEC6E60, 0xFFB48A14,
            0xFF8C9E00, 0xFF4CAD00, 0xFF30C644, 0xFF2EBC8C, 0xFF00B2D4, 0xFF3C3C3C, 0xFF000000, 0xFF000000,
            0xFFECEEEC, 0xFFB4D2EC, 0xFFC2C6EC, 0xFFD4BCEC, 0xFFECC4EC, 0xFFECBEE4, 0xFFECC6C2, 0xFFD8D2A4,
            0xFFC6E2AA, 0xFFB4E8AC, 0xFFAAD0C2, 0xFFA0E4E4, 0xFFAADCF4, 0xFF9C9C9C, 0xFF000000, 0xFF000000
        };

        // Screen Framebuffer (256x240 pixels, ARGB)
        public byte[] FrameBuffer { get; } = new byte[256 * 240 * 4];

        // iNES Cartridge connection
        private NesCartridge? _cartridge;

        // VRAM Nametables (2KB)
        private readonly byte[] _vram = new byte[2048];

        // Palette RAM (32 bytes)
        private readonly byte[] _paletteRam = new byte[32];

        // PPU OAM (Object Attribute Memory)
        private readonly byte[] _oam = new byte[256];
        private byte _oamAddr = 0;

        // PPU Registers
        public byte RegCtrl;     // $2000 (PPUCTRL)
        public byte RegMask;     // $2001 (PPUMASK)
        public byte RegStatus;   // $2002 (PPUSTATUS)
        public byte RegScrollX;
        public byte RegScrollY;
        
        // PPU Address / Data Latches
        private ushort _vramAddr;      // Current VRAM address (15 bits)
        private ushort _tempVramAddr;  // Temporary VRAM address (15 bits)
        private byte   _fineX;         // Fine X scroll (3 bits)
        private byte   _addressLatch;  // First/second write toggle
        private byte   _ppuDataBuffer; // Delayed read buffer

        // Scanline and cycle state counters (cycle-accurate sync)
        public int Scanline { get; private set; } = 0;
        public int Cycle { get; private set; } = 0;

        // Status flags
        public bool TriggerNmi { get; set; } = false;

        private bool _vramAddrWrittenMidFrame = false;
        private int _hudStartScanline = 0;

        public void ConnectCartridge(NesCartridge cartridge)
        {
            _cartridge = cartridge;
        }

        public void Reset()
        {
            Array.Clear(FrameBuffer, 0, FrameBuffer.Length);
            Array.Clear(_vram, 0, _vram.Length);
            Array.Clear(_paletteRam, 0, _paletteRam.Length);
            Array.Clear(_oam, 0, _oam.Length);
            _oamAddr = 0;
            RegCtrl = 0;
            RegMask = 0;
            RegStatus = 0;
            _vramAddr = 0;
            _tempVramAddr = 0;
            _fineX = 0;
            _addressLatch = 0;
            _ppuDataBuffer = 0;
            Scanline = 0;
            Cycle = 0;
            TriggerNmi = false;
            _vramAddrWrittenMidFrame = false;
            _hudStartScanline = 0;
        }

        // CPU Interface reads PPU registers
        public byte CpuRead(ushort addr)
        {
            byte val = 0;
            switch (addr)
            {
                case 0x2002: // PPUSTATUS
                    // Read status clears the address latch and the VBlank bit
                    val = (byte)((RegStatus & 0xE0) | (_ppuDataBuffer & 0x1F));
                    RegStatus &= 0x7F; // Clear VBlank flag
                    _addressLatch = 0;
                    break;
                case 0x2004: // OAMDATA
                    val = _oam[_oamAddr];
                    break;
                case 0x2007: // PPUDATA
                    val = _ppuDataBuffer;
                    _ppuDataBuffer = PpuRead(_vramAddr);
                    // Palettes are read instantly without buffer delay
                    if (_vramAddr >= 0x3F00)
                    {
                        val = _ppuDataBuffer;
                    }
                    _vramAddr += (ushort)((RegCtrl & 0x04) != 0 ? 32 : 1);
                    break;
            }
            return val;
        }

        // CPU Interface writes PPU registers
        public void CpuWrite(ushort addr, byte data)
        {
            switch (addr)
            {
                case 0x2000: // PPUCTRL
                    RegCtrl = data;
                    _tempVramAddr = (ushort)((_tempVramAddr & 0xF3FF) | ((data & 0x03) << 10));
                    break;
                case 0x2001: // PPUMASK
                    RegMask = data;
                    break;
                case 0x2003: // OAMADDR
                    _oamAddr = data;
                    break;
                case 0x2004: // OAMDATA
                    _oam[_oamAddr] = data;
                    _oamAddr++;
                    break;
                case 0x2005: // PPUSCROLL
                    if (_addressLatch == 0)
                    {
                        _fineX = (byte)(data & 0x07);
                        _tempVramAddr = (ushort)((_tempVramAddr & 0xFFE0) | (data >> 3));
                        RegScrollX = data;
                        _addressLatch = 1;
                    }
                    else
                    {
                        _tempVramAddr = (ushort)((_tempVramAddr & 0x8C1F) | ((data & 0x07) << 12) | ((data & 0xF8) << 2));
                        RegScrollY = data;
                        _addressLatch = 0;
                    }
                    break;
                case 0x2006: // PPUADDR
                    if (_addressLatch == 0)
                    {
                        _tempVramAddr = (ushort)((_tempVramAddr & 0x00FF) | ((data & 0x3F) << 8));
                        _addressLatch = 1;
                    }
                    else
                    {
                        _tempVramAddr = (ushort)((_tempVramAddr & 0xFF00) | data);
                        _vramAddr = _tempVramAddr;
                        _addressLatch = 0;

                        if (Scanline >= 0 && Scanline < 240)
                        {
                            _vramAddrWrittenMidFrame = true;
                            _hudStartScanline = Scanline;
                        }
                    }
                    break;
                case 0x2007: // PPUDATA
                    PpuWrite(_vramAddr, data);
                    _vramAddr += (ushort)((RegCtrl & 0x04) != 0 ? 32 : 1);
                    break;
            }
        }

        // Internal PPU Memory Read
        public byte PpuRead(ushort addr)
        {
            addr &= 0x3FFF;
            if (_cartridge != null && _cartridge.PpuRead(addr, out byte data))
            {
                return data;
            }
            else if (addr >= 0x2000 && addr <= 0x3EFF)
            {
                // Nametable RAM with Mirroring
                ushort vramIndex = MapNametableAddress(addr);
                return _vram[vramIndex & 0x7FF];
            }
            else if (addr >= 0x3F00 && addr <= 0x3FFF)
            {
                // Palette RAM
                ushort palIndex = (ushort)(addr & 0x1F);
                // Mirroring index back to transparent background index
                if (palIndex == 0x0010 || palIndex == 0x0014 || palIndex == 0x0018 || palIndex == 0x001C)
                    palIndex -= 0x0010;
                return _paletteRam[palIndex];
            }
            return 0;
        }

        // Internal PPU Memory Write
        public void PpuWrite(ushort addr, byte data)
        {
            addr &= 0x3FFF;
            if (_cartridge != null && _cartridge.PpuWrite(addr, data))
            {
                return;
            }
            else if (addr >= 0x2000 && addr <= 0x3EFF)
            {
                ushort vramIndex = MapNametableAddress(addr);
                _vram[vramIndex & 0x7FF] = data;
            }
            else if (addr >= 0x3F00 && addr <= 0x3FFF)
            {
                ushort palIndex = (ushort)(addr & 0x1F);
                if (palIndex == 0x0010 || palIndex == 0x0014 || palIndex == 0x0018 || palIndex == 0x001C)
                    palIndex -= 0x0010;
                _paletteRam[palIndex] = data;
            }
        }

        // Map Address to VRAM index taking horizontal/vertical/single-screen cartridge mirroring into account
        private ushort MapNametableAddress(ushort addr)
        {
            addr = (ushort)((addr - 0x2000) % 0x1000);
            if (_cartridge == null) return addr;

            if (_cartridge.MapperId == 5)
            {
                int pageIndex = addr / 0x400;
                int pageMode = (_cartridge.Mmc5Mirror >> (pageIndex * 2)) & 0x03;
                if (pageMode == 0) return (ushort)(addr % 0x400);
                else if (pageMode == 1) return (ushort)(0x400 + (addr % 0x400));
                else return (ushort)(addr % 0x400); // Fallback
            }

            switch (_cartridge.Mirror)
            {
                case Mirroring.SingleScreenLower:
                    return (ushort)(addr % 0x400);
                case Mirroring.SingleScreenUpper:
                    return (ushort)(0x400 + (addr % 0x400));
                case Mirroring.Vertical:
                    return (ushort)(addr % 0x800);
                case Mirroring.Horizontal:
                default:
                    if (addr < 0x800)
                    {
                        return (ushort)(addr % 0x400);
                    }
                    else
                    {
                        return (ushort)(0x400 + (addr % 0x400));
                    }
            }
        }

        // PPU steps 3 cycles per 1 CPU cycle
        public void Step(int ppuCycles)
        {
            for (int i = 0; i < ppuCycles; i++)
            {
                // Emulate scanline cycles
                if (Scanline >= 0 && Scanline < 240)
                {
                    if (Cycle >= 1 && Cycle <= 256)
                    {
                        // Render pixels!
                        RenderPixel(Cycle - 1, Scanline);
                    }

                    // Check and trigger Sprite 0 Hit Timing
                    bool renderingEnabled = (RegMask & 0x08) != 0 && (RegMask & 0x10) != 0;
                    if (renderingEnabled && Scanline == _oam[0] + 1 && Cycle == _oam[3])
                    {
                        RegStatus |= 0x40; // Set Sprite 0 Hit flag in status register
                    }

                    // Trigger MMC3 Scanline IRQ at Cycle 260
                    if (renderingEnabled && Cycle == 260)
                    {
                        if (_cartridge?.MapperId == 4)
                        {
                            _cartridge.TickScanline();
                        }
                    }

                    // Trigger MMC5 Scanline IRQ at Cycle 4 (start of scanline)
                    if (renderingEnabled && Cycle == 4)
                    {
                        if (_cartridge?.MapperId == 5)
                        {
                            _cartridge.TickScanline();
                        }
                    }
                }

                Cycle++;
                if (Cycle >= 341)
                {
                    Cycle = 0;
                    Scanline++;

                    if (Scanline == 241)
                    {
                        // Enter VBlank, trigger NMI if enabled
                        RegStatus |= 0x80;
                        if ((RegCtrl & 0x80) != 0)
                        {
                            TriggerNmi = true;
                        }
                    }
                    else if (Scanline >= 261)
                    {
                        // Reset PPU scanline counter
                        Scanline = -1;
                        RegStatus &= 0x1F; // Clear VBlank and sprite overflow flags
                        _cartridge?.ResetScanlineCounter();
                        _vramAddrWrittenMidFrame = false;
                        _hudStartScanline = 0;
                    }
                }
            }
        }

        // Simplified tile renderer for standard background with full scrolling
        private void RenderPixel(int x, int y)
        {
            bool renderBg = (RegMask & 0x08) != 0;
            if (_cartridge != null) _cartridge.Mmc5ChrIsSprite = false;
            if (!renderBg)
            {
                SetPixelColor(x, y, PpuRead(0x3F00));
                return;
            }

            // Resolve virtual screen coordinates based on scroll offsets and nametable base select bits
            int virtualX;
            int virtualY;

            bool isHud = _vramAddrWrittenMidFrame && Scanline >= _hudStartScanline;
            if (isHud)
            {
                // Extract HUD scroll from the active VRAM address (updated via $2006 mid-frame)
                int hudNtX = (_vramAddr >> 10) & 0x01;
                int hudNtY = (_vramAddr >> 11) & 0x01;
                int hudCoarseX = _vramAddr & 0x1F;
                int hudCoarseY = (_vramAddr >> 5) & 0x1F;
                int hudFineY = (_vramAddr >> 12) & 0x07;

                int scrollX = (hudCoarseX * 8) + _fineX;
                int scrollY = (hudCoarseY * 8) + hudFineY;

                virtualX = (hudNtX * 256) + scrollX + x;
                virtualY = (hudNtY * 240) + scrollY + (y - _hudStartScanline);
            }
            else
            {
                int baseNametableX = RegCtrl & 0x01;
                int baseNametableY = (RegCtrl >> 1) & 0x01;

                virtualX = (baseNametableX * 256) + RegScrollX + x;
                virtualY = (baseNametableY * 240) + RegScrollY + y;
            }

            virtualX %= 512;
            virtualY %= 480;

            int ntX = virtualX / 256;
            int ntY = virtualY / 240;

            ushort ntBase = (ushort)(0x2000 + (ntY * 2 + ntX) * 0x400);

            int cellX = (virtualX % 256) / 8;
            int cellY = (virtualY % 240) / 8;
            int fineX = virtualX % 8;
            int fineY = virtualY % 8;

            // Fetch tile index from nametable
            ushort ntAddr = (ushort)(ntBase + (cellY * 32) + cellX);
            byte tileIndex = PpuRead(ntAddr);

            // Fetch pattern tile slice from CHR-ROM (Pattern table base $0000 or $1000 depends on PPUCTRL)
            ushort patBase = (ushort)((RegCtrl & 0x10) != 0 ? 0x1000 : 0x0000);
            ushort patAddr = (ushort)(patBase + (tileIndex * 16) + fineY);

            byte patLow = PpuRead(patAddr);
            byte patHigh = PpuRead((ushort)(patAddr + 8));

            // Extract pixel index (0-3)
            int bitLow = (patLow >> (7 - fineX)) & 0x01;
            int bitHigh = (patHigh >> (7 - fineX)) & 0x01;
            int pixelVal = bitLow | (bitHigh << 1);

            // Fetch attribute block for sub-palette assignment
            int attribX = cellX / 4;
            int attribY = cellY / 4;
            ushort attribAddr = (ushort)(ntBase + 0x3C0 + (attribY * 8) + attribX);
            byte attribVal = PpuRead(attribAddr);

            // Sub-palette calculation
            int quadX = (cellX % 4) / 2;
            int quadY = (cellY % 4) / 2;
            int shift = (quadY * 2 + quadX) * 2;
            int paletteNum = (attribVal >> shift) & 0x03;

            // Resolve palette index
            byte colorIndex;
            if (pixelVal == 0)
            {
                // Universal background color at $3F00 is always displayed for transparent pixels
                colorIndex = (byte)(PpuRead(0x3F00) & 0x3F);
            }
            else
            {
                ushort palAddr = (ushort)(0x3F00 + (paletteNum * 4) + pixelVal);
                colorIndex = (byte)(PpuRead(palAddr) & 0x3F);
            }

            // Render sprites if enabled (PPUMASK bit 4)
            bool renderSprites = (RegMask & 0x10) != 0;
            if (renderSprites)
            {
                if (_cartridge != null) _cartridge.Mmc5ChrIsSprite = true;
                bool is8x16 = (RegCtrl & 0x20) != 0;

                for (int i = 0; i < 64; i++)
                {
                    int oamIdx = i * 4;
                    int spriteY = _oam[oamIdx] + 1;
                    int spriteX = _oam[oamIdx + 3];

                    int height = is8x16 ? 16 : 8;
                    if (y >= spriteY && y < spriteY + height && x >= spriteX && x < spriteX + 8)
                    {
                        int sprFineY = y - spriteY;
                        int sprFineX = x - spriteX;

                        byte attr = _oam[oamIdx + 2];
                        bool flipV = (attr & 0x80) != 0;
                        bool flipH = (attr & 0x40) != 0;
                        bool priority = (attr & 0x20) != 0; // behind background
                        byte sprPaletteNum = (byte)(attr & 0x03);

                        if (flipV) sprFineY = (height - 1) - sprFineY;
                        if (flipH) sprFineX = 7 - sprFineX;

                        byte sprTileIndex = _oam[oamIdx + 1];
                        ushort sprPatBase = 0;
                        ushort sprPatAddr = 0;

                        if (is8x16)
                        {
                            sprPatBase = (ushort)((sprTileIndex & 0x01) != 0 ? 0x1000 : 0x0000);
                            byte realTile = (byte)(sprTileIndex & 0xFE);
                            if (sprFineY >= 8)
                            {
                                realTile += 1;
                                sprFineY -= 8;
                            }
                            sprPatAddr = (ushort)(sprPatBase + (realTile * 16) + sprFineY);
                        }
                        else
                        {
                            sprPatBase = (ushort)((RegCtrl & 0x08) != 0 ? 0x1000 : 0x0000);
                            sprPatAddr = (ushort)(sprPatBase + (sprTileIndex * 16) + sprFineY);
                        }

                        byte sprPatLow = PpuRead(sprPatAddr);
                        byte sprPatHigh = PpuRead((ushort)(sprPatAddr + 8));

                        int sprBitLow = (sprPatLow >> (7 - sprFineX)) & 0x01;
                        int sprBitHigh = (sprPatHigh >> (7 - sprFineX)) & 0x01;
                        int sprPixelVal = sprBitLow | (sprBitHigh << 1);

                        if (sprPixelVal != 0) // Non-transparent sprite pixel
                        {
                            // If priority is true (behind background), only draw if background pixel was transparent (pixelVal == 0)
                            if (!priority || pixelVal == 0)
                            {
                                ushort sprPalAddr = (ushort)(0x3F10 + (sprPaletteNum * 4) + sprPixelVal);
                                colorIndex = (byte)(PpuRead(sprPalAddr) & 0x3F);
                            }
                            break; // Done, lower sprite indexes have priority
                        }
                    }
                }
            }

            SetPixelColor(x, y, colorIndex);
        }

        private void SetPixelColor(int x, int y, byte paletteIndex)
        {
            uint argb = Palette[paletteIndex];
            int offset = (y * 256 + x) * 4;
            
            // RGBA buffer ordering
            FrameBuffer[offset + 0] = (byte)((argb >> 16) & 0xFF); // R
            FrameBuffer[offset + 1] = (byte)((argb >> 8) & 0xFF);  // G
            FrameBuffer[offset + 2] = (byte)(argb & 0xFF);         // B
            FrameBuffer[offset + 3] = (byte)((argb >> 24) & 0xFF); // A
        }
    }
}
