using System;

namespace VirtualEditor.NES
{
    public class NesCpu
    {
        // Registers
        public ushort PC;      // Program Counter
        public byte   SP;      // Stack Pointer
        public byte   A;       // Accumulator
        public byte   X;       // X Register
        public byte   Y;       // Y Register
        public byte   Status;  // Status Register (Flags)

        // Flags Enum
        public const byte FlagC = 1 << 0; // Carry
        public const byte FlagZ = 1 << 1; // Zero
        public const byte FlagI = 1 << 2; // Interrupt Disable
        public const byte FlagD = 1 << 3; // Decimal (not used on NES, but register holds flag)
        public const byte FlagB = 1 << 4; // Break
        public const byte FlagU = 1 << 5; // Unused (always 1)
        public const byte FlagV = 1 << 6; // Overflow
        public const byte FlagN = 1 << 7; // Negative

        private NesBus? _bus;

        // Current cycle count for timing synchronization
        public int Cycles { get; set; } = 0;

        // Standard 6502 Opcode Sizes (bytes) lookup table for instruction alignment fallback
        private static readonly byte[] OpcodeSizes = new byte[256]
        {
            2, 2, 1, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0x00 - 0x0F
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0x10 - 0x1F
            3, 2, 1, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0x20 - 0x2F
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0x30 - 0x3F
            1, 2, 1, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0x40 - 0x4F
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0x50 - 0x5F
            1, 2, 1, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0x60 - 0x6F
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0x70 - 0x7F
            2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0x80 - 0x8F
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0x90 - 0x9F
            2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0xA0 - 0xAF
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0xB0 - 0xBF
            2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0xC0 - 0xCF
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3, // 0xD0 - 0xDF
            2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 1, 2, 3, 3, 3, 3, // 0xE0 - 0xEF
            2, 2, 1, 2, 2, 2, 2, 2, 1, 3, 1, 3, 3, 3, 3, 3  // 0xF0 - 0xFF
        };

        public void ConnectBus(NesBus bus)
        {
            _bus = bus;
        }

        private byte Read(ushort addr)
        {
            return _bus != null ? _bus.CpuRead(addr) : (byte)0;
        }

        private void Write(ushort addr, byte data)
        {
            _bus?.CpuWrite(addr, data);
        }

        private void SetFlag(byte flag, bool value)
        {
            if (value) Status |= flag;
            else Status &= (byte)(~flag);
        }

        private bool GetFlag(byte flag)
        {
            return (Status & flag) != 0;
        }

        public void Reset()
        {
            A = 0;
            X = 0;
            Y = 0;
            SP = 0xFD;
            Status = FlagU | FlagI;

            // Load Reset vector
            ushort lo = Read(0xFFFC);
            ushort hi = Read(0xFFFD);
            PC = (ushort)((hi << 8) | lo);

            Cycles = 7;
        }

        public void Nmi()
        {
            // Push PC to stack
            Write((ushort)(0x0100 + SP), (byte)((PC >> 8) & 0xFF));
            SP--;
            Write((ushort)(0x0100 + SP), (byte)(PC & 0xFF));
            SP--;

            // Push status with Break=0, Unused=1
            byte statusPush = (byte)((Status | FlagU) & ~FlagB);
            Write((ushort)(0x0100 + SP), statusPush);
            SP--;

            Status |= FlagI;

            // Load NMI vector
            ushort lo = Read(0xFFFA);
            ushort hi = Read(0xFFFB);
            PC = (ushort)((hi << 8) | lo);

            Cycles = 8;
        }

        public void Irq()
        {
            if (GetFlag(FlagI)) return;

            // Push PC to stack
            Write((ushort)(0x0100 + SP), (byte)((PC >> 8) & 0xFF));
            SP--;
            Write((ushort)(0x0100 + SP), (byte)(PC & 0xFF));
            SP--;

            // Push status with Break=0, Unused=1
            byte statusPush = (byte)((Status | FlagU) & ~FlagB);
            Write((ushort)(0x0100 + SP), statusPush);
            SP--;

            Status |= FlagI;

            // Load IRQ vector
            ushort lo = Read(0xFFFE);
            ushort hi = Read(0xFFFF);
            PC = (ushort)((hi << 8) | lo);

            Cycles = 7;
        }

        // Single instruction step
        public int Step()
        {
            int startCycles = Cycles;

            byte opcode = Read(PC);
            ushort prevPc = PC;
            PC++;

            bool handled = ExecuteOpcode(opcode);
            if (!handled)
            {
                // Fallback size lookup to maintain instruction stream alignment
                byte size = OpcodeSizes[opcode];
                if (size == 0) size = 1;
                
                PC = (ushort)(prevPc + size);
                Cycles += 2; // Add default cycle penalty
            }

            return Cycles - startCycles;
        }

        // Opcode decoder returning true if opcode was handled, false otherwise
        private bool ExecuteOpcode(byte opcode)
        {
            ushort addr = 0;
            byte tempVal = 0;
            bool pageCrossed = false;

            switch (opcode)
            {
                // --- BRK (Force Break) ---
                case 0x00:
                    PC++; // BRK is a 2-byte instruction (second byte is padding)
                    Write((ushort)(0x0100 + SP), (byte)((PC >> 8) & 0xFF)); SP--;
                    Write((ushort)(0x0100 + SP), (byte)(PC & 0xFF)); SP--;
                    Write((ushort)(0x0100 + SP), (byte)(Status | FlagB | FlagU)); SP--;
                    SetFlag(FlagI, true);
                    ushort brkLo = Read(0xFFFE);
                    ushort brkHi = Read(0xFFFF);
                    PC = (ushort)((brkHi << 8) | brkLo);
                    Cycles += 7;
                    return true;

                // --- LDA (Load Accumulator) ---
                case 0xA9: A = Read(PC++); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0xA5: addr = Read(PC++); A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 3; return true;
                case 0xB5: addr = (byte)(Read(PC++) + X); A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0xAD: addr = Read16(PC); PC += 2; A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0xBD: addr = ReadAbsoluteIndexed(PC, X, out pageCrossed); PC += 2; A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xB9: addr = ReadAbsoluteIndexed(PC, Y, out pageCrossed); PC += 2; A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xA1: addr = ReadIndirectX(PC); PC++; A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 6; return true;
                case 0xB1: addr = ReadIndirectY(PC, out pageCrossed); PC++; A = Read(addr); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // --- LDX (Load X) ---
                case 0xA2: X = Read(PC++); SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 2; return true;
                case 0xA6: addr = Read(PC++); X = Read(addr); SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 3; return true;
                case 0xB6: addr = (byte)(Read(PC++) + Y); X = Read(addr); SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 4; return true;
                case 0xAE: addr = Read16(PC); PC += 2; X = Read(addr); SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 4; return true;
                case 0xBE: addr = ReadAbsoluteIndexed(PC, Y, out pageCrossed); PC += 2; X = Read(addr); SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;

                // --- LDY (Load Y) ---
                case 0xA0: Y = Read(PC++); SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 2; return true;
                case 0xA4: addr = Read(PC++); Y = Read(addr); SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 3; return true;
                case 0xB4: addr = (byte)(Read(PC++) + X); Y = Read(addr); SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 4; return true;
                case 0xAC: addr = Read16(PC); PC += 2; Y = Read(addr); SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 4; return true;
                case 0xBC: addr = ReadAbsoluteIndexed(PC, X, out pageCrossed); PC += 2; Y = Read(addr); SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;

                // --- STA (Store Accumulator) ---
                case 0x85: addr = Read(PC++); Write(addr, A); Cycles += 3; return true;
                case 0x95: addr = (byte)(Read(PC++) + X); Write(addr, A); Cycles += 4; return true;
                case 0x8D: addr = Read16(PC); PC += 2; Write(addr, A); Cycles += 4; return true;
                case 0x9D: addr = (ushort)(Read16(PC) + X); PC += 2; Write(addr, A); Cycles += 5; return true;
                case 0x99: addr = (ushort)(Read16(PC) + Y); PC += 2; Write(addr, A); Cycles += 5; return true;
                case 0x81: addr = ReadIndirectX(PC); PC++; Write(addr, A); Cycles += 6; return true;
                case 0x91: addr = (ushort)(ReadIndirectYBase(PC) + Y); PC++; Write(addr, A); Cycles += 6; return true;

                // --- STX (Store X) ---
                case 0x86: addr = Read(PC++); Write(addr, X); Cycles += 3; return true;
                case 0x96: addr = (byte)(Read(PC++) + Y); Write(addr, X); Cycles += 4; return true;
                case 0x8E: addr = Read16(PC); PC += 2; Write(addr, X); Cycles += 4; return true;

                // --- STY (Store Y) ---
                case 0x84: addr = Read(PC++); Write(addr, Y); Cycles += 3; return true;
                case 0x94: addr = (byte)(Read(PC++) + X); Write(addr, Y); Cycles += 4; return true;
                case 0x8C: addr = Read16(PC); PC += 2; Write(addr, Y); Cycles += 4; return true;

                // --- JMP (Jump) ---
                case 0x4C: PC = Read16(PC); Cycles += 3; return true;
                case 0x6C:
                    addr = Read16(PC);
                    ushort loAddr = addr;
                    ushort hiAddr = (ushort)((addr & 0xFF00) | ((addr + 1) & 0x00FF));
                    PC = (ushort)(Read(loAddr) | (Read(hiAddr) << 8));
                    Cycles += 5;
                    return true;

                // --- JSR / RTS ---
                case 0x20:
                    addr = Read16(PC); PC += 1;
                    Write((ushort)(0x0100 + SP), (byte)((PC >> 8) & 0xFF)); SP--;
                    Write((ushort)(0x0100 + SP), (byte)(PC & 0xFF)); SP--;
                    PC = addr; Cycles += 6;
                    return true;
                case 0x60:
                    SP++; ushort rtsLo = Read((ushort)(0x0100 + SP));
                    SP++; ushort rtsHi = Read((ushort)(0x0100 + SP));
                    PC = (ushort)(((rtsHi << 8) | rtsLo) + 1); Cycles += 6;
                    return true;

                // --- Branches ---
                case 0xF0: ExecuteBranch(GetFlag(FlagZ)); return true; // BEQ
                case 0xD0: ExecuteBranch(!GetFlag(FlagZ)); return true; // BNE
                case 0xB0: ExecuteBranch(GetFlag(FlagC)); return true; // BCS
                case 0x90: ExecuteBranch(!GetFlag(FlagC)); return true; // BCC
                case 0x30: ExecuteBranch(GetFlag(FlagN)); return true; // BMI
                case 0x10: ExecuteBranch(!GetFlag(FlagN)); return true; // BPL
                case 0x50: ExecuteBranch(!GetFlag(FlagV)); return true; // BVC
                case 0x70: ExecuteBranch(GetFlag(FlagV)); return true; // BVS

                // --- BIT (Bit Test) ---
                case 0x24: // Zero Page
                    addr = Read(PC++); tempVal = Read(addr);
                    SetFlag(FlagZ, (A & tempVal) == 0);
                    SetFlag(FlagN, (tempVal & 0x80) != 0);
                    SetFlag(FlagV, (tempVal & 0x40) != 0);
                    Cycles += 3;
                    return true;
                case 0x2C: // Absolute
                    addr = Read16(PC); PC += 2; tempVal = Read(addr);
                    SetFlag(FlagZ, (A & tempVal) == 0);
                    SetFlag(FlagN, (tempVal & 0x80) != 0);
                    SetFlag(FlagV, (tempVal & 0x40) != 0);
                    Cycles += 4;
                    return true;

                // --- Register Transfers / Stack ---
                case 0xAA: X = A; SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 2; return true; // TAX
                case 0x8A: A = X; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true; // TXA
                case 0xA8: Y = A; SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 2; return true; // TAY
                case 0x98: A = Y; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true; // TYA
                case 0x9A: SP = X; Cycles += 2; return true; // TXS
                case 0xBA: X = SP; SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 2; return true; // TSX
                case 0x48: Write((ushort)(0x0100 + SP), A); SP--; Cycles += 3; return true; // PHA
                case 0x68: SP++; A = Read((ushort)(0x0100 + SP)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true; // PLA
                case 0x08: Write((ushort)(0x0100 + SP), (byte)(Status | FlagB | FlagU)); SP--; Cycles += 3; return true; // PHP
                case 0x28: SP++; Status = (byte)((Read((ushort)(0x0100 + SP)) & ~FlagB) | FlagU); Cycles += 4; return true; // PLP
                case 0x40: // RTI
                    SP++; Status = (byte)((Read((ushort)(0x0100 + SP)) & ~FlagB) | FlagU);
                    SP++; ushort rtiLo = Read((ushort)(0x0100 + SP));
                    SP++; ushort rtiHi = Read((ushort)(0x0100 + SP));
                    PC = (ushort)((rtiHi << 8) | rtiLo);
                    Cycles += 6;
                    return true;

                // --- Arithmetic / Logic ---
                // ADC
                case 0x69: ExecuteAdc(Read(PC++)); Cycles += 2; return true;
                case 0x65: ExecuteAdc(Read(Read(PC++))); Cycles += 3; return true;
                case 0x75: ExecuteAdc(Read((byte)(Read(PC++) + X))); Cycles += 4; return true;
                case 0x6D: ExecuteAdc(Read(Read16(PC))); PC += 2; Cycles += 4; return true;
                case 0x7D: ExecuteAdc(Read(ReadAbsoluteIndexed(PC, X, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x79: ExecuteAdc(Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x61: ExecuteAdc(Read(ReadIndirectX(PC))); PC++; Cycles += 6; return true;
                case 0x71: ExecuteAdc(Read(ReadIndirectY(PC, out pageCrossed))); PC++; Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // SBC
                case 0xE9: ExecuteSbc(Read(PC++)); Cycles += 2; return true;
                case 0xE5: ExecuteSbc(Read(Read(PC++))); Cycles += 3; return true;
                case 0xF5: ExecuteSbc(Read((byte)(Read(PC++) + X))); Cycles += 4; return true;
                case 0xED: ExecuteSbc(Read(Read16(PC))); PC += 2; Cycles += 4; return true;
                case 0xFD: ExecuteSbc(Read(ReadAbsoluteIndexed(PC, X, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xF9: ExecuteSbc(Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xE1: ExecuteSbc(Read(ReadIndirectX(PC))); PC++; Cycles += 6; return true;
                case 0xF1: ExecuteSbc(Read(ReadIndirectY(PC, out pageCrossed))); PC++; Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // AND
                case 0x29: A &= Read(PC++); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x25: A &= Read(Read(PC++)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 3; return true;
                case 0x35: A &= Read((byte)(Read(PC++) + X)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x2D: A &= Read(Read16(PC)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x3D: A &= Read(ReadAbsoluteIndexed(PC, X, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x39: A &= Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x21: A &= Read(ReadIndirectX(PC)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 6; return true;
                case 0x31: A &= Read(ReadIndirectY(PC, out pageCrossed)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // ORA
                case 0x09: A |= Read(PC++); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x05: A |= Read(Read(PC++)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 3; return true;
                case 0x15: A |= Read((byte)(Read(PC++) + X)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x0D: A |= Read(Read16(PC)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x1D: A |= Read(ReadAbsoluteIndexed(PC, X, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x19: A |= Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x01: A |= Read(ReadIndirectX(PC)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 6; return true;
                case 0x11: A |= Read(ReadIndirectY(PC, out pageCrossed)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // EOR
                case 0x49: A ^= Read(PC++); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x45: A ^= Read(Read(PC++)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 3; return true;
                case 0x55: A ^= Read((byte)(Read(PC++) + X)); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x4D: A ^= Read(Read16(PC)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4; return true;
                case 0x5D: A ^= Read(ReadAbsoluteIndexed(PC, X, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x59: A ^= Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed)); PC += 2; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0x41: A ^= Read(ReadIndirectX(PC)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 6; return true;
                case 0x51: A ^= Read(ReadIndirectY(PC, out pageCrossed)); PC++; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                // --- Shifts and Rotates ---
                // ASL
                case 0x0A: SetFlag(FlagC, (A & 0x80) != 0); A <<= 1; SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x06: addr = Read(PC++); tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal <<= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 5; return true;
                case 0x16: addr = (byte)(Read(PC++) + X); tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal <<= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x0E: addr = Read16(PC); PC += 2; tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal <<= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x1E: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal <<= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 7; return true;

                // LSR
                case 0x4A: SetFlag(FlagC, (A & 0x01) != 0); A >>= 1; SetFlag(FlagZ, A == 0); SetFlag(FlagN, false); Cycles += 2; return true;
                case 0x46: addr = Read(PC++); tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal >>= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, false); Cycles += 5; return true;
                case 0x56: addr = (byte)(Read(PC++) + X); tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal >>= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, false); Cycles += 6; return true;
                case 0x4E: addr = Read16(PC); PC += 2; tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal >>= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, false); Cycles += 6; return true;
                case 0x5E: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = Read(addr); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal >>= 1; Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, false); Cycles += 7; return true;

                // ROL
                case 0x2A: tempVal = (byte)(GetFlag(FlagC) ? 1 : 0); SetFlag(FlagC, (A & 0x80) != 0); A = (byte)((A << 1) | tempVal); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x26: addr = Read(PC++); tempVal = Read(addr); byte cVal = (byte)(GetFlag(FlagC) ? 1 : 0); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal = (byte)((tempVal << 1) | cVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 5; return true;
                case 0x36: addr = (byte)(Read(PC++) + X); tempVal = Read(addr); byte cxVal = (byte)(GetFlag(FlagC) ? 1 : 0); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal = (byte)((tempVal << 1) | cxVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x2E: addr = Read16(PC); PC += 2; tempVal = Read(addr); byte caVal = (byte)(GetFlag(FlagC) ? 1 : 0); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal = (byte)((tempVal << 1) | caVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x3E: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = Read(addr); byte caxVal = (byte)(GetFlag(FlagC) ? 1 : 0); SetFlag(FlagC, (tempVal & 0x80) != 0); tempVal = (byte)((tempVal << 1) | caxVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 7; return true;

                // ROR
                case 0x6A: tempVal = (byte)(GetFlag(FlagC) ? 0x80 : 0); SetFlag(FlagC, (A & 0x01) != 0); A = (byte)((A >> 1) | tempVal); SetFlag(FlagZ, A == 0); SetFlag(FlagN, (A & 0x80) != 0); Cycles += 2; return true;
                case 0x66: addr = Read(PC++); tempVal = Read(addr); byte crVal = (byte)(GetFlag(FlagC) ? 0x80 : 0); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal = (byte)((tempVal >> 1) | crVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 5; return true;
                case 0x76: addr = (byte)(Read(PC++) + X); tempVal = Read(addr); byte crxVal = (byte)(GetFlag(FlagC) ? 0x80 : 0); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal = (byte)((tempVal >> 1) | crxVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x6E: addr = Read16(PC); PC += 2; tempVal = Read(addr); byte craVal = (byte)(GetFlag(FlagC) ? 0x80 : 0); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal = (byte)((tempVal >> 1) | craVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0x7E: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = Read(addr); byte craxVal = (byte)(GetFlag(FlagC) ? 0x80 : 0); SetFlag(FlagC, (tempVal & 0x01) != 0); tempVal = (byte)((tempVal >> 1) | craxVal); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 7; return true;

                // --- Increments / Decrements ---
                case 0xE8: X++; SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 2; return true; // INX
                case 0xCA: X--; SetFlag(FlagZ, X == 0); SetFlag(FlagN, (X & 0x80) != 0); Cycles += 2; return true; // DEX
                case 0xC8: Y++; SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 2; return true; // INY
                case 0x88: Y--; SetFlag(FlagZ, Y == 0); SetFlag(FlagN, (Y & 0x80) != 0); Cycles += 2; return true; // DEY
                
                case 0xC6: addr = Read(PC++); tempVal = (byte)(Read(addr) - 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 5; return true;
                case 0xD6: addr = (byte)(Read(PC++) + X); tempVal = (byte)(Read(addr) - 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0xCE: addr = Read16(PC); PC += 2; tempVal = (byte)(Read(addr) - 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0xDE: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = (byte)(Read(addr) - 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 7; return true;

                case 0xE6: addr = Read(PC++); tempVal = (byte)(Read(addr) + 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 5; return true;
                case 0xF6: addr = (byte)(Read(PC++) + X); tempVal = (byte)(Read(addr) + 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0xEE: addr = Read16(PC); PC += 2; tempVal = (byte)(Read(addr) + 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 6; return true;
                case 0xFE: addr = (ushort)(Read16(PC) + X); PC += 2; tempVal = (byte)(Read(addr) + 1); Write(addr, tempVal); SetFlag(FlagZ, tempVal == 0); SetFlag(FlagN, (tempVal & 0x80) != 0); Cycles += 7; return true;

                // --- Comparisons ---
                case 0xC9: ExecuteCompare(A, Read(PC++)); Cycles += 2; return true;
                case 0xC5: ExecuteCompare(A, Read(Read(PC++))); Cycles += 3; return true;
                case 0xD5: ExecuteCompare(A, Read((byte)(Read(PC++) + X))); Cycles += 4; return true;
                case 0xCD: ExecuteCompare(A, Read(Read16(PC))); PC += 2; Cycles += 4; return true;
                case 0xDD: ExecuteCompare(A, Read(ReadAbsoluteIndexed(PC, X, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xD9: ExecuteCompare(A, Read(ReadAbsoluteIndexed(PC, Y, out pageCrossed))); PC += 2; Cycles += 4 + (pageCrossed ? 1 : 0); return true;
                case 0xC1: ExecuteCompare(A, Read(ReadIndirectX(PC))); PC++; Cycles += 6; return true;
                case 0xD1: ExecuteCompare(A, Read(ReadIndirectY(PC, out pageCrossed))); PC++; Cycles += 5 + (pageCrossed ? 1 : 0); return true;

                case 0xE0: ExecuteCompare(X, Read(PC++)); Cycles += 2; return true; // CPX Imm
                case 0xE4: ExecuteCompare(X, Read(Read(PC++))); Cycles += 3; return true; // CPX ZP
                case 0xEC: ExecuteCompare(X, Read(Read16(PC))); PC += 2; Cycles += 4; return true; // CPX Abs

                case 0xC0: ExecuteCompare(Y, Read(PC++)); Cycles += 2; return true; // CPY Imm
                case 0xC4: ExecuteCompare(Y, Read(Read(PC++))); Cycles += 3; return true; // CPY ZP
                case 0xCC: ExecuteCompare(Y, Read(Read16(PC))); PC += 2; Cycles += 4; return true; // CPY Abs

                // --- Flag Clears / Sets / NOP ---
                case 0xEA: Cycles += 2; return true; // NOP
                case 0x18: SetFlag(FlagC, false); Cycles += 2; return true;
                case 0x38: SetFlag(FlagC, true); Cycles += 2; return true;
                case 0x58: SetFlag(FlagI, false); Cycles += 2; return true;
                case 0x78: SetFlag(FlagI, true); Cycles += 2; return true;
                case 0xD8: SetFlag(FlagD, false); Cycles += 2; return true;
                case 0xF8: SetFlag(FlagD, true); Cycles += 2; return true;
                case 0xB8: SetFlag(FlagV, false); Cycles += 2; return true;
            }
            return false;
        }

        private void ExecuteBranch(bool condition)
        {
            sbyte offset = (sbyte)Read(PC++);
            Cycles += 2;
            if (condition)
            {
                Cycles++;
                ushort newPc = (ushort)(PC + offset);
                if ((newPc & 0xFF00) != (PC & 0xFF00))
                {
                    Cycles++;
                }
                PC = newPc;
            }
        }

        private void ExecuteAdc(byte val)
        {
            int temp = A + val + (GetFlag(FlagC) ? 1 : 0);
            SetFlag(FlagC, temp > 255);
            SetFlag(FlagZ, (byte)temp == 0);
            bool overflow = ((~(A ^ val) & (A ^ (byte)temp)) & 0x80) != 0;
            SetFlag(FlagV, overflow);
            A = (byte)temp;
            SetFlag(FlagN, (A & 0x80) != 0);
        }

        private void ExecuteSbc(byte val)
        {
            ExecuteAdc((byte)(~val));
        }

        private void ExecuteCompare(byte reg, byte val)
        {
            SetFlag(FlagC, reg >= val);
            byte temp = (byte)(reg - val);
            SetFlag(FlagZ, temp == 0);
            SetFlag(FlagN, (temp & 0x80) != 0);
        }

        private ushort Read16(ushort addr)
        {
            ushort lo = Read(addr);
            ushort hi = Read((ushort)(addr + 1));
            return (ushort)((hi << 8) | lo);
        }

        private ushort ReadAbsoluteIndexed(ushort pc, byte index, out bool pageCrossed)
        {
            ushort baseAddr = Read16(pc);
            ushort target = (ushort)(baseAddr + index);
            pageCrossed = (baseAddr & 0xFF00) != (target & 0xFF00);
            return target;
        }

        private ushort ReadIndirectX(ushort pc)
        {
            byte val = Read(pc);
            byte loAddr = (byte)(val + X);
            byte hiAddr = (byte)(val + X + 1);
            ushort lo = Read(loAddr);
            ushort hi = Read(hiAddr);
            return (ushort)((hi << 8) | lo);
        }

        private ushort ReadIndirectY(ushort pc, out bool pageCrossed)
        {
            byte val = Read(pc);
            ushort lo = Read(val);
            ushort hi = Read((ushort)((val + 1) & 0xFF));
            ushort baseAddr = (ushort)((hi << 8) | lo);
            ushort target = (ushort)(baseAddr + Y);
            pageCrossed = (baseAddr & 0xFF00) != (target & 0xFF00);
            return target;
        }

        private ushort ReadIndirectYBase(ushort pc)
        {
            byte val = Read(pc);
            ushort lo = Read(val);
            ushort hi = Read((ushort)((val + 1) & 0xFF));
            return (ushort)((hi << 8) | lo);
        }
    }
}
