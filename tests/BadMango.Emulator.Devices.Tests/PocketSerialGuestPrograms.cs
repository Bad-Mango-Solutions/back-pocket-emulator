// <copyright file="PocketSerialGuestPrograms.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Shared PocketSerial guest-program bytes, parameterized by slot.
/// </summary>
internal static class PocketSerialGuestPrograms
{
    /// <summary>
    /// Guest program load address.
    /// </summary>
    public const ushort ProgramAddress = 0x0800;

    /// <summary>
    /// IRQ dispatcher address.
    /// </summary>
    public const ushort DispatcherAddress = 0x0300;

    /// <summary>
    /// Default receive handler address.
    /// </summary>
    public const ushort HandlerAddress = 0x0320;

    /// <summary>
    /// Slot 2 handler address used by the dual-handler chain.
    /// </summary>
    public const ushort Slot2HandlerAddress = 0x0360;

    /// <summary>
    /// Dual-handler chain address.
    /// </summary>
    public const ushort HandlerChainAddress = 0x0600;

    /// <summary>
    /// Address of <c>JMP ($03FE)</c>.
    /// </summary>
    public const ushort JmpIndirectAddress = 0x0350;

    /// <summary>
    /// Ring head written by the default handler.
    /// </summary>
    public const ushort RingHeadAddress = 0x0200;

    /// <summary>
    /// Ring tail written by the main loop.
    /// </summary>
    public const ushort RingTailAddress = 0x0201;

    /// <summary>
    /// Handler status saved by the dispatcher.
    /// </summary>
    public const ushort HandlerStatusAddress = 0x0202;

    /// <summary>
    /// Flow-control paused flag.
    /// </summary>
    public const ushort PausedFlagAddress = 0x0204;

    /// <summary>
    /// Second ring head used by case 10.
    /// </summary>
    public const ushort SecondRingHeadAddress = 0x0206;

    /// <summary>
    /// Second ring tail used by case 10.
    /// </summary>
    public const ushort SecondRingTailAddress = 0x0207;

    /// <summary>
    /// Setup-done flag.
    /// </summary>
    public const ushort SetupFlagAddress = 0x0210;

    /// <summary>
    /// DTR hangup active flag.
    /// </summary>
    public const ushort HangupFlagAddress = 0x0211;

    /// <summary>
    /// DTR hangup resume flag written by the test.
    /// </summary>
    public const ushort HangupResumeAddress = 0x0212;

    /// <summary>
    /// Status-recording command byte.
    /// </summary>
    public const ushort StatusCommandAddress = 0x0213;

    /// <summary>
    /// Status-recording acknowledge byte.
    /// </summary>
    public const ushort StatusAckAddress = 0x0214;

    /// <summary>
    /// Slot 1 transmit index scratch.
    /// </summary>
    public const ushort Slot1TxIndexAddress = 0x0215;

    /// <summary>
    /// Slot 1 receive index scratch.
    /// </summary>
    public const ushort Slot1RxIndexAddress = 0x0216;

    /// <summary>
    /// Slot 2 transmit index scratch.
    /// </summary>
    public const ushort Slot2TxIndexAddress = 0x0217;

    /// <summary>
    /// Slot 2 receive index scratch.
    /// </summary>
    public const ushort Slot2RxIndexAddress = 0x0218;

    /// <summary>
    /// Idle status snapshot.
    /// </summary>
    public const ushort IdleStatusAddress = 0x0280;

    /// <summary>
    /// Status before the data read.
    /// </summary>
    public const ushort StatusBeforeDataAddress = 0x0281;

    /// <summary>
    /// Status after the data read.
    /// </summary>
    public const ushort StatusAfterDataAddress = 0x0282;

    /// <summary>
    /// Slot 1 received-byte store.
    /// </summary>
    public const ushort Slot1StoreAddress = 0x0290;

    /// <summary>
    /// Slot 2 received-byte store.
    /// </summary>
    public const ushort Slot2StoreAddress = 0x02A0;

    /// <summary>
    /// Default 256-byte receive ring.
    /// </summary>
    public const ushort RingAddress = 0x0400;

    /// <summary>
    /// Second 256-byte receive ring.
    /// </summary>
    public const ushort SecondRingAddress = 0x0500;

    /// <summary>
    /// Setup-done flag value.
    /// </summary>
    public const byte SetupDone = 0xA5;

    /// <summary>
    /// Dispatcher: save A/X/Y, JSR $0350 (JMP ($03FE)), record handler P, restore, RTI.
    /// </summary>
    public static readonly byte[] DispatcherBytes =
    [
        0x48,                         // PHA
        0x8A,                         // TXA
        0x48,                         // PHA
        0x98,                         // TYA
        0x48,                         // PHA
        0x20, 0x50, 0x03,             // JSR $0350
        0x08,                         // PHP
        0x68,                         // PLA
        0x8D, 0x02, 0x02,             // STA $0202
        0x68,                         // PLA
        0xA8,                         // TAY
        0x68,                         // PLA
        0xAA,                         // TAX
        0x68,                         // PLA
        0x40,                         // RTI
    ];

    /// <summary>
    /// Indirect jump through the ProDOS IRQ vector.
    /// </summary>
    public static readonly byte[] JmpIndirectBytes =
    [
        0x6C, 0xFE, 0x03,             // JMP ($03FE)
    ];

    /// <summary>
    /// Builds the ProDOS-style receive handler.
    /// </summary>
    /// <param name="slot">The slot whose ACIA is serviced.</param>
    /// <param name="ringHead">The ring-head address.</param>
    /// <param name="ringPage">The high byte of the 256-byte ring.</param>
    /// <returns>The handler bytes.</returns>
    public static byte[] Handler(int slot, ushort ringHead = RingHeadAddress, byte ringPage = 0x04)
    {
        ushort status = StatusAddress(slot);
        ushort data = DataAddress(slot);
        var asm = new GuestAssembler();
        asm.Emit(0xD8);                                   // CLD
        asm.Emit(0x48);                                   // PHA
        asm.Emit(0x8A);                                   // TXA
        asm.Emit(0x48);                                   // PHA
        asm.Emit(0x98);                                   // TYA
        asm.Emit(0x48);                                   // PHA
        asm.EmitAbs(0xAD, status);                        // LDA status
        asm.Bpl("foreign");                               // BPL foreign
        asm.Emit(0x29, 0x08);                             // AND #$08
        asm.Beq("foreign");                               // BEQ foreign
        asm.EmitAbs(0xAD, data);                          // LDA data
        asm.EmitAbs(0xAE, ringHead);                      // LDX head
        asm.Emit(0x9D, 0x00, ringPage);                   // STA ring,X
        asm.EmitAbs(0xEE, ringHead);                      // INC head
        Restore(asm);
        asm.Emit(0x18);                                   // CLC
        asm.Emit(0x60);                                   // RTS
        asm.Label("foreign");
        Restore(asm);
        asm.Emit(0x38);                                   // SEC
        asm.Emit(0x60);                                   // RTS
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the dual-handler chain that tries slot 1 and then slot 2.
    /// </summary>
    /// <returns>The chain bytes.</returns>
    public static byte[] HandlerChain()
    {
        var asm = new GuestAssembler();
        asm.EmitAbs(0x20, HandlerAddress);                // JSR slot 1 handler
        asm.Bcs("slot2");                                 // BCS slot2
        asm.Emit(0x60);                                   // RTS
        asm.Label("slot2");
        asm.EmitAbs(0x20, Slot2HandlerAddress);           // JSR slot 2 handler
        asm.Emit(0x60);                                   // RTS
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the polled echo program.
    /// </summary>
    /// <param name="slot">The slot to service.</param>
    /// <returns>The program bytes.</returns>
    public static byte[] PolledEcho(int slot)
    {
        var asm = new GuestAssembler();
        Setup(asm, slot, command: 0x0B, interrupt: false);
        asm.Label("loop");
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x08);                             // AND #$08
        asm.Beq("loop");                                  // BEQ loop
        asm.EmitAbs(0xAD, DataAddress(slot));             // LDA data
        asm.Emit(0x48);                                   // PHA
        asm.Label("tdre");
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x10);                             // AND #$10
        asm.Beq("tdre");                                  // BEQ tdre
        asm.Emit(0x68);                                   // PLA
        asm.EmitAbs(0x8D, DataAddress(slot));             // STA data
        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the interrupt-driven echo program.
    /// </summary>
    /// <param name="slot">The slot to service.</param>
    /// <param name="slow">Whether to delay after each echoed byte.</param>
    /// <param name="rtsFlow">Whether to apply RTS occupancy flow control.</param>
    /// <param name="xonFlow">Whether to apply XON/XOFF occupancy flow control.</param>
    /// <returns>The program bytes.</returns>
    public static byte[] InterruptEcho(int slot, bool slow = false, bool rtsFlow = false, bool xonFlow = false)
    {
        var asm = new GuestAssembler();
        Setup(asm, slot, command: 0x09, interrupt: true);
        asm.Label("loop");
        if (rtsFlow || xonFlow)
        {
            EmitFlowControl(asm, slot, rtsFlow);
        }

        asm.EmitAbs(0xAD, RingTailAddress);               // LDA tail
        asm.EmitAbs(0xCD, RingHeadAddress);               // CMP head
        asm.Beq("loop");                                  // BEQ loop
        if (rtsFlow)
        {
            asm.EmitAbs(0xAD, PausedFlagAddress);         // LDA paused
            asm.Beq("tdre");                              // BEQ tdre
            asm.Emit(0xA9, 0x09);                         // LDA #$09
            asm.EmitAbs(0x8D, CommandAddress(slot));      // STA command
        }

        asm.Label("tdre");
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x10);                             // AND #$10
        asm.Beq("loop");                                  // BEQ loop
        asm.EmitAbs(0xAE, RingTailAddress);               // LDX tail
        asm.Emit(0xBD, 0x00, 0x04);                       // LDA $0400,X
        asm.EmitAbs(0x8D, DataAddress(slot));             // STA data
        asm.EmitAbs(0xEE, RingTailAddress);               // INC tail
        if (rtsFlow)
        {
            asm.EmitAbs(0xAD, PausedFlagAddress);         // LDA paused
            asm.Beq("after");                             // BEQ after
            EmitOccupancy(asm);
            asm.Emit(0xC9, 64);                           // CMP #64
            asm.Bcc("after");                             // BCC after
            asm.Emit(0xA9, 0x03);                         // LDA #$03
            asm.EmitAbs(0x8D, CommandAddress(slot));      // STA command
        }

        asm.Label("after");
        if (slow)
        {
            asm.Emit(0xA2, 0x00);                         // LDX #0
            asm.Label("delay");
            asm.Emit(0xCA);                               // DEX
            asm.Bne("delay");                             // BNE delay
        }

        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the DTR hangup program.
    /// </summary>
    /// <param name="slot">The slot to service.</param>
    /// <returns>The program bytes.</returns>
    public static byte[] DtrHangup(int slot)
    {
        var asm = new GuestAssembler();
        Setup(asm, slot, command: 0x0B, interrupt: false);
        asm.Label("loop");
        asm.EmitAbs(0xAD, HangupFlagAddress);             // LDA $0211
        asm.Beq("poll");                                  // BEQ poll
        asm.EmitAbs(0xAD, HangupResumeAddress);           // LDA $0212
        asm.Emit(0xC9, 0x01);                             // CMP #$01
        asm.Bne("loop");                                  // BNE loop
        asm.Emit(0xA9, 0x0B);                             // LDA #$0B
        asm.EmitAbs(0x8D, CommandAddress(slot));          // STA command
        asm.Emit(0xA9, 0x00);                             // LDA #$00
        asm.EmitAbs(0x8D, HangupFlagAddress);             // STA $0211
        asm.Jmp("loop");                                  // JMP loop
        asm.Label("poll");
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x08);                             // AND #$08
        asm.Beq("loop");                                  // BEQ loop
        asm.EmitAbs(0xAD, DataAddress(slot));             // LDA data
        asm.Emit(0xC9, 0x04);                             // CMP #$04
        asm.Bne("echo");                                  // BNE echo
        asm.Emit(0xA9, 0x00);                             // LDA #$00
        asm.EmitAbs(0x8D, CommandAddress(slot));          // STA command
        asm.Emit(0xA9, 0x01);                             // LDA #$01
        asm.EmitAbs(0x8D, HangupFlagAddress);             // STA $0211
        asm.Jmp("loop");                                  // JMP loop
        asm.Label("echo");
        asm.Emit(0x48);                                   // PHA
        asm.Label("tdre");
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x10);                             // AND #$10
        asm.Beq("tdre");                                  // BEQ tdre
        asm.Emit(0x68);                                   // PLA
        asm.EmitAbs(0x8D, DataAddress(slot));             // STA data
        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the status-recording program.
    /// </summary>
    /// <param name="slot">The slot to service.</param>
    /// <returns>The program bytes.</returns>
    public static byte[] StatusRecording(int slot)
    {
        var asm = new GuestAssembler();
        Setup(asm, slot, command: 0x0B, interrupt: false);
        asm.Label("loop");
        asm.EmitAbs(0xAD, StatusCommandAddress);          // LDA $0213
        asm.Beq("loop");                                  // BEQ loop
        asm.Emit(0xC9, 0x01);                             // CMP #$01
        asm.Bne("cmd2");                                  // BNE cmd2
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.EmitAbs(0x8D, IdleStatusAddress);             // STA $0280
        asm.Jmp("ack");                                   // JMP ack
        asm.Label("cmd2");
        asm.Emit(0xC9, 0x02);                             // CMP #$02
        asm.Bne("ack");                                   // BNE ack
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.EmitAbs(0x8D, StatusBeforeDataAddress);       // STA $0281
        asm.EmitAbs(0xAD, DataAddress(slot));             // LDA data
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.EmitAbs(0x8D, StatusAfterDataAddress);        // STA $0282
        asm.Label("ack");
        asm.EmitAbs(0xAD, StatusCommandAddress);          // LDA $0213
        asm.Emit(0x48);                                   // PHA
        asm.Emit(0xA9, 0x00);                             // LDA #$00
        asm.EmitAbs(0x8D, StatusCommandAddress);          // STA $0213
        asm.Emit(0x68);                                   // PLA
        asm.EmitAbs(0x8D, StatusAckAddress);              // STA $0214
        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the dual-slot isolation program.
    /// </summary>
    /// <returns>The program bytes.</returns>
    public static byte[] DualSlot()
    {
        var asm = new GuestAssembler();
        SetupDual(asm, slot1Command: 0x0B, slot2Command: 0x09, interrupt: true);
        asm.Label("loop");
        EmitTransmitOnce(asm, slot: 1, Slot1TxIndexAddress, [0xA1, 0xA2, 0xA3]);
        EmitStoreReceive(asm, slot: 1, Slot1RxIndexAddress, Slot1StoreAddress);
        asm.EmitAbs(0xAD, RingTailAddress);               // LDA tail
        asm.EmitAbs(0xCD, RingHeadAddress);               // CMP head
        asm.Beq("loop");                                  // BEQ loop
        asm.EmitAbs(0xAD, StatusAddress(2));              // LDA slot 2 status
        asm.Emit(0x29, 0x10);                             // AND #$10
        asm.Beq("loop");                                  // BEQ loop
        asm.EmitAbs(0xAE, RingTailAddress);               // LDX tail
        asm.Emit(0xBD, 0x00, 0x04);                       // LDA $0400,X
        asm.EmitAbs(0x8D, DataAddress(2));                // STA slot 2 data
        asm.EmitAbs(0xEE, RingTailAddress);               // INC tail
        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Builds the cross-wired slot 1 to slot 2 program.
    /// </summary>
    /// <param name="interrupt">Whether both slots receive through interrupt rings.</param>
    /// <returns>The program bytes.</returns>
    public static byte[] CrossWired(bool interrupt)
    {
        var asm = new GuestAssembler();
        byte command = interrupt ? (byte)0x09 : (byte)0x0B;
        SetupDual(asm, command, command, interrupt);
        asm.Label("loop");
        EmitTransmitOnce(asm, slot: 1, Slot1TxIndexAddress, [0xA1, 0xA2, 0xA3]);
        EmitTransmitOnce(asm, slot: 2, Slot2TxIndexAddress, [0xB1, 0xB2, 0xB3]);
        if (interrupt)
        {
            EmitDrainRing(asm, RingTailAddress, RingHeadAddress, 0x04, Slot1RxIndexAddress, Slot1StoreAddress);
            EmitDrainRing(asm, SecondRingTailAddress, SecondRingHeadAddress, 0x05, Slot2RxIndexAddress, Slot2StoreAddress);
        }
        else
        {
            EmitStoreReceive(asm, slot: 1, Slot1RxIndexAddress, Slot1StoreAddress);
            EmitStoreReceive(asm, slot: 2, Slot2RxIndexAddress, Slot2StoreAddress);
        }

        asm.Jmp("loop");                                  // JMP loop
        return asm.ToArray();
    }

    /// <summary>
    /// Returns the ACIA data-register address for <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The <c>$C0n8</c> address.</returns>
    public static ushort DataAddress(int slot) => (ushort)(0xC088 + (slot << 4));

    /// <summary>
    /// Returns the ACIA status-register address for <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The <c>$C0n9</c> address.</returns>
    public static ushort StatusAddress(int slot) => (ushort)(DataAddress(slot) + 1);

    /// <summary>
    /// Returns the ACIA command-register address for <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The <c>$C0nA</c> address.</returns>
    public static ushort CommandAddress(int slot) => (ushort)(DataAddress(slot) + 2);

    /// <summary>
    /// Returns the ACIA control-register address for <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The <c>$C0nB</c> address.</returns>
    public static ushort ControlAddress(int slot) => (ushort)(DataAddress(slot) + 3);

    /// <summary>
    /// Returns the SW2 DIP address for <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The <c>$C0n2</c> address.</returns>
    public static ushort DipSw2Address(int slot) => (ushort)(0xC082 + (slot << 4));

    private static void Restore(GuestAssembler asm)
    {
        asm.Emit(0x68);                                   // PLA
        asm.Emit(0xA8);                                   // TAY
        asm.Emit(0x68);                                   // PLA
        asm.Emit(0xAA);                                   // TAX
        asm.Emit(0x68);                                   // PLA
    }

    private static void Setup(GuestAssembler asm, int slot, byte command, bool interrupt)
    {
        asm.Emit(0x78);                                   // SEI
        asm.Emit(0xA9, 0x1E);                             // LDA #$1E
        asm.EmitAbs(0x8D, ControlAddress(slot));          // STA control
        asm.Emit(0xA9, command);                          // LDA #command
        asm.EmitAbs(0x8D, CommandAddress(slot));          // STA command
        ZeroState(asm);
        asm.Emit(0xA9, SetupDone);                        // LDA #$A5
        asm.EmitAbs(0x8D, SetupFlagAddress);              // STA $0210
        if (interrupt)
        {
            asm.Emit(0x58);                               // CLI
        }
    }

    private static void SetupDual(GuestAssembler asm, byte slot1Command, byte slot2Command, bool interrupt)
    {
        asm.Emit(0x78);                                   // SEI
        asm.Emit(0xA9, 0x1E);                             // LDA #$1E
        asm.EmitAbs(0x8D, ControlAddress(1));             // STA slot 1 control
        asm.EmitAbs(0x8D, ControlAddress(2));             // STA slot 2 control
        asm.Emit(0xA9, slot1Command);                     // LDA #slot1Command
        asm.EmitAbs(0x8D, CommandAddress(1));             // STA slot 1 command
        asm.Emit(0xA9, slot2Command);                     // LDA #slot2Command
        asm.EmitAbs(0x8D, CommandAddress(2));             // STA slot 2 command
        ZeroState(asm);
        asm.Emit(0xA9, SetupDone);                        // LDA #$A5
        asm.EmitAbs(0x8D, SetupFlagAddress);              // STA $0210
        if (interrupt)
        {
            asm.Emit(0x58);                               // CLI
        }
    }

    private static void ZeroState(GuestAssembler asm)
    {
        asm.Emit(0xA9, 0x00);                             // LDA #$00
        asm.EmitAbs(0x8D, RingHeadAddress);               // STA $0200
        asm.EmitAbs(0x8D, RingTailAddress);               // STA $0201
        asm.EmitAbs(0x8D, PausedFlagAddress);             // STA $0204
        asm.EmitAbs(0x8D, SecondRingHeadAddress);         // STA $0206
        asm.EmitAbs(0x8D, SecondRingTailAddress);         // STA $0207
        asm.EmitAbs(0x8D, HangupFlagAddress);             // STA $0211
        asm.EmitAbs(0x8D, HangupResumeAddress);           // STA $0212
        asm.EmitAbs(0x8D, StatusCommandAddress);          // STA $0213
        asm.EmitAbs(0x8D, StatusAckAddress);              // STA $0214
        asm.EmitAbs(0x8D, Slot1TxIndexAddress);           // STA $0215
        asm.EmitAbs(0x8D, Slot1RxIndexAddress);           // STA $0216
        asm.EmitAbs(0x8D, Slot2TxIndexAddress);           // STA $0217
        asm.EmitAbs(0x8D, Slot2RxIndexAddress);           // STA $0218
    }

    private static void EmitFlowControl(GuestAssembler asm, int slot, bool rtsFlow)
    {
        EmitOccupancy(asm);
        asm.Emit(0xC9, 193);                              // CMP #193
        asm.Bcc("resume");                                // BCC resume
        asm.EmitAbs(0xAD, PausedFlagAddress);             // LDA paused
        asm.Bne("resume");                                // BNE resume
        asm.Emit(0xA9, 0x01);                             // LDA #$01
        asm.EmitAbs(0x8D, PausedFlagAddress);             // STA paused
        if (rtsFlow)
        {
            asm.Emit(0xA9, 0x03);                         // LDA #$03
            asm.EmitAbs(0x8D, CommandAddress(slot));      // STA command
        }
        else
        {
            asm.Label("xoff_tdre");
            asm.EmitAbs(0xAD, StatusAddress(slot));       // LDA status
            asm.Emit(0x29, 0x10);                         // AND #$10
            asm.Beq("xoff_tdre");                         // BEQ xoff_tdre
            asm.Emit(0xA9, 0x13);                         // LDA #$13
            asm.EmitAbs(0x8D, DataAddress(slot));         // STA data
        }

        asm.Label("resume");
        EmitOccupancy(asm);
        asm.Emit(0xC9, 64);                               // CMP #64
        asm.Bcs("flow_done");                             // BCS flow_done
        asm.EmitAbs(0xAD, PausedFlagAddress);             // LDA paused
        asm.Beq("flow_done");                             // BEQ flow_done
        asm.Emit(0xA9, 0x00);                             // LDA #$00
        asm.EmitAbs(0x8D, PausedFlagAddress);             // STA paused
        if (rtsFlow)
        {
            asm.Emit(0xA9, 0x09);                         // LDA #$09
            asm.EmitAbs(0x8D, CommandAddress(slot));      // STA command
        }
        else
        {
            asm.Label("xon_tdre");
            asm.EmitAbs(0xAD, StatusAddress(slot));       // LDA status
            asm.Emit(0x29, 0x10);                         // AND #$10
            asm.Beq("xon_tdre");                          // BEQ xon_tdre
            asm.Emit(0xA9, 0x11);                         // LDA #$11
            asm.EmitAbs(0x8D, DataAddress(slot));         // STA data
        }

        asm.Label("flow_done");
    }

    private static void EmitOccupancy(GuestAssembler asm)
    {
        asm.EmitAbs(0xAD, RingHeadAddress);               // LDA head
        asm.Emit(0x38);                                   // SEC
        asm.EmitAbs(0xED, RingTailAddress);               // SBC tail
    }

    private static void EmitTransmitOnce(GuestAssembler asm, int slot, ushort indexAddress, byte[] payload)
    {
        string skip = $"txskip{slot}";
        asm.EmitAbs(0xAD, indexAddress);                  // LDA index
        asm.Emit(0xC9, (byte)payload.Length);             // CMP #count
        asm.Bcs(skip);                                    // BCS skip
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x10);                             // AND #$10
        asm.Beq(skip);                                    // BEQ skip
        for (int i = 0; i < payload.Length; i++)
        {
            string next = $"txn{slot}_{i}";
            asm.EmitAbs(0xAD, indexAddress);              // LDA index
            asm.Emit(0xC9, (byte)i);                      // CMP #i
            asm.Bne(next);                                // BNE next
            asm.Emit(0xA9, payload[i]);                   // LDA #byte
            asm.EmitAbs(0x8D, DataAddress(slot));         // STA data
            asm.EmitAbs(0xEE, indexAddress);              // INC index
            asm.Jmp(skip);                                // JMP skip
            asm.Label(next);
        }

        asm.Label(skip);
    }

    private static void EmitStoreReceive(GuestAssembler asm, int slot, ushort indexAddress, ushort storeAddress)
    {
        string skip = $"rxskip{slot}";
        asm.EmitAbs(0xAD, indexAddress);                  // LDA index
        asm.Emit(0xC9, 0x03);                             // CMP #$03
        asm.Bcs(skip);                                    // BCS skip
        asm.EmitAbs(0xAD, StatusAddress(slot));           // LDA status
        asm.Emit(0x29, 0x08);                             // AND #$08
        asm.Beq(skip);                                    // BEQ skip
        asm.EmitAbs(0xAD, DataAddress(slot));             // LDA data
        asm.EmitAbs(0xAE, indexAddress);                  // LDX index
        asm.EmitAbs(0x9D, storeAddress);                  // STA store,X
        asm.EmitAbs(0xEE, indexAddress);                  // INC index
        asm.Label(skip);
    }

    private static void EmitDrainRing(
        GuestAssembler asm,
        ushort tailAddress,
        ushort headAddress,
        byte ringPage,
        ushort indexAddress,
        ushort storeAddress)
    {
        string skip = $"drain{ringPage:X2}";
        asm.EmitAbs(0xAD, indexAddress);                  // LDA index
        asm.Emit(0xC9, 0x03);                             // CMP #$03
        asm.Bcs(skip);                                    // BCS skip
        asm.EmitAbs(0xAD, tailAddress);                   // LDA tail
        asm.EmitAbs(0xCD, headAddress);                   // CMP head
        asm.Beq(skip);                                    // BEQ skip
        asm.EmitAbs(0xAE, tailAddress);                   // LDX tail
        asm.Emit(0xBD, 0x00, ringPage);                   // LDA ring,X
        asm.EmitAbs(0xAE, indexAddress);                  // LDX index
        asm.EmitAbs(0x9D, storeAddress);                  // STA store,X
        asm.EmitAbs(0xEE, tailAddress);                   // INC tail
        asm.EmitAbs(0xEE, indexAddress);                  // INC index
        asm.Label(skip);
    }

    private sealed class GuestAssembler
    {
        private readonly List<byte> bytes = [];
        private readonly Dictionary<string, int> labels = new(StringComparer.Ordinal);
        private readonly List<(int Offset, string Label, bool Relative)> patches = [];

        public void Emit(params byte[] values) => bytes.AddRange(values);

        public void EmitAbs(byte opcode, ushort address)
        {
            bytes.Add(opcode);
            bytes.Add((byte)(address & 0xFF));
            bytes.Add((byte)(address >> 8));
        }

        public void Label(string name) => labels[name] = bytes.Count;

        public void Bpl(string label) => Branch(0x10, label);

        public void Beq(string label) => Branch(0xF0, label);

        public void Bne(string label) => Branch(0xD0, label);

        public void Bcc(string label) => Branch(0x90, label);

        public void Bcs(string label) => Branch(0xB0, label);

        public void Jmp(string label)
        {
            bytes.Add(0x4C);
            patches.Add((bytes.Count, label, false));
            bytes.Add(0);
            bytes.Add(0);
        }

        public byte[] ToArray()
        {
            foreach ((int offset, string label, bool relative) in patches)
            {
                int target = labels[label];
                if (relative)
                {
                    int displacement = target - (offset + 1);
                    bytes[offset] = (byte)displacement;
                }
                else
                {
                    ushort address = (ushort)(ProgramAddress + target);
                    bytes[offset] = (byte)(address & 0xFF);
                    bytes[offset + 1] = (byte)(address >> 8);
                }
            }

            return [.. bytes];
        }

        private void Branch(byte opcode, string label)
        {
            bytes.Add(opcode);
            patches.Add((bytes.Count, label, true));
            bytes.Add(0);
        }
    }
}