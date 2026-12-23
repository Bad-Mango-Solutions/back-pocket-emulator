// <copyright file="Pocket2VideoScanner.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Replays a captured Pocket2 frame into a <see cref="ScanFrame"/>.
/// </summary>
/// <remarks>
/// <para>
/// The scanner reads only the captured frame: main and auxiliary memory, the effective glyph
/// table, the switches at the window start, flash phase, and the switch and write logs.
/// It never reads live RAM or live switches. <see cref="Scan"/> allocates nothing.
/// </para>
/// <para>
/// ALTGLYPH is already applied in the captured glyph table (<c>CopyEffectiveGlyphs</c> selects
/// glyph RAM or ROM per bank at capture). ALTCHAR selects which 2 KB bank of that table a fetch
/// uses. A mid-frame ALTGLYPH toggle cannot swap the other source, because the snapshot holds
/// one effective table.
/// </para>
/// <para>
/// Double-width graphics follow the IIe: 80COL and AN3 off (<see cref="DisplaySwitch.DoubleHiRes"/>
/// set). 80-column text needs only 80COL. Without captured auxiliary memory those modes fall
/// back to the 40-column sibling, so a later output can render them from <see cref="ScanMode"/> alone.
/// Each fetch also carries the replayed AN3 level and RGB mode-register bits, including on
/// 40-column fetches, so a later RGB output can read both per fetch. Composite output ignores
/// those fields. Foreground/background 40-column text and foreground/background hi-res run
/// with 80COL off and AN3 off, so those fetches carry the raw auxiliary color byte, both
/// nibbles, including bit 7 of a hi-res auxiliary byte. Composite output ignores that byte.
/// Double hi-res fetches keep the full auxiliary byte, including bit 7, so RGB mixed and
/// 160-mode can read it. Composite output masks double hi-res aux bits with bits 0–6.
/// </para>
/// <para>
/// <see cref="ScanlineFlags.ColorBurst"/> follows <c>TEXT</c> at the burst sample and stays set on
/// mixed text rows. <see cref="ScanlineFlags.Text"/> is set for a full text line and for a mixed
/// text row, using that same switch snapshot. <see cref="ScanlineFlags.LoRes"/> is set from that
/// same snapshot on a row that is neither full text nor a mixed text row and has <c>HIRES</c> off.
/// </para>
/// </remarks>
public sealed class Pocket2VideoScanner : IVideoScanner<Pocket2CapturedState>
{
    private const int GlyphRowCount = 8;
    private const byte SevenBitMask = 0x7F;
    private const byte HiResDelayBit = 0x80;
    private const byte FlashCodeMask = 0xC0;
    private const byte FlashCodeValue = 0x40;

    private readonly byte[] mainWorkspace = new byte[Pocket2CapturedState.MemorySize];
    private readonly byte[] auxWorkspace = new byte[Pocket2CapturedState.MemorySize];

    /// <summary>
    /// Replays <paramref name="frame"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="frame">The captured frame. It is the only input.</param>
    /// <param name="destination">The scan buffer to fill. Reused across scans.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="frame"/> or <paramref name="destination"/> is <see langword="null"/>.
    /// </exception>
    public void Scan(CapturedFrame<Pocket2CapturedState> frame, ScanFrame destination)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(destination);

        Pocket2CapturedState state = frame.State;
        ReadOnlySpan<byte> main = state.Main;
        ReadOnlySpan<byte> aux = state.Aux;
        ReadOnlySpan<byte> glyphs = state.Glyphs;
        ReadOnlySpan<DisplaySwitchEvent> switchLog = frame.SwitchLog;
        ReadOnlySpan<VideoWriteEvent> writeLog = frame.WriteLog;
        bool hasAux = state.HasAux;
        bool flashOn = state.FlashOn;
        bool logOverflowed = frame.LogOverflowed;
        DisplaySwitchState endSwitches = frame.EndSwitches;
        uint firstDroppedCycle = frame.FirstDroppedCycleInFrame;
        DisplaySwitchState switches = state.StartSwitches;
        int switchIndex = 0;
        int writeIndex = 0;
        bool workspaceReady = false;
        bool overflowApplied = false;
        uint nextEvent = NextCycle(switchLog, switchIndex, writeLog, writeIndex);
        Span<ScanFetch> fetches = destination.Fetches;
        Span<ScanlineFlags> flags = destination.LineFlagBuffer;

        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            uint lineStart = (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine);
            uint burstCycle = lineStart + ScannerAddress.ColorBurstCycle;
            if (burstCycle >= nextEvent || (logOverflowed && !overflowApplied && burstCycle >= firstDroppedCycle))
            {
                Advance(
                    burstCycle,
                    ref switchIndex,
                    ref writeIndex,
                    ref switches,
                    ref workspaceReady,
                    switchLog,
                    writeLog,
                    logOverflowed,
                    firstDroppedCycle,
                    endSwitches,
                    main,
                    aux,
                    mainWorkspace,
                    auxWorkspace);
                nextEvent = NextCycle(switchLog, switchIndex, writeLog, writeIndex);
                overflowApplied = logOverflowed && burstCycle >= firstDroppedCycle;
            }

            bool mixedTextRow = ScannerAddress.IsMixedTextLine(y);
            ScanlineFlags lineFlags = switches[DisplaySwitch.Text] ? ScanlineFlags.None : ScanlineFlags.ColorBurst;
            if (switches[DisplaySwitch.Text] || (switches[DisplaySwitch.Mixed] && mixedTextRow))
            {
                lineFlags |= ScanlineFlags.Text;
            }
            else if (!switches[DisplaySwitch.HiRes])
            {
                lineFlags |= ScanlineFlags.LoRes;
            }

            flags[y] = lineFlags;

            int glyphRow = y % GlyphRowCount;
            int lineOffset = y * ScannerAddress.FetchesPerLine;
            uint lastFetch = lineStart + (uint)ScannerAddress.HorizontalBlankCycles + (uint)(ScannerAddress.FetchesPerLine - 1);
            bool lineStable = nextEvent > lastFetch
                && (!logOverflowed || overflowApplied || lastFetch < firstDroppedCycle);
            if (lineStable)
            {
                ScanStableLine(
                    y,
                    lineOffset,
                    switches,
                    mixedTextRow,
                    hasAux,
                    flashOn,
                    glyphs,
                    workspaceReady,
                    main,
                    aux,
                    mainWorkspace,
                    auxWorkspace,
                    fetches);
                continue;
            }

            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                uint fetchCycle = lineStart + (uint)ScannerAddress.HorizontalBlankCycles + (uint)column;
                if (fetchCycle >= nextEvent || (logOverflowed && !overflowApplied && fetchCycle >= firstDroppedCycle))
                {
                    Advance(
                        fetchCycle,
                        ref switchIndex,
                        ref writeIndex,
                        ref switches,
                        ref workspaceReady,
                        switchLog,
                        writeLog,
                        logOverflowed,
                        firstDroppedCycle,
                        endSwitches,
                        main,
                        aux,
                        mainWorkspace,
                        auxWorkspace);
                    nextEvent = NextCycle(switchLog, switchIndex, writeLog, writeIndex);
                    overflowApplied = logOverflowed && fetchCycle >= firstDroppedCycle;
                }

                bool mixedTextLine = switches[DisplaySwitch.Mixed] && mixedTextRow;
                ushort address = ScannerAddress.ComputeFetch(y, column, switches);
                fetches[lineOffset + column] = ReadFetch(
                    switches,
                    mixedTextLine,
                    hasAux,
                    flashOn,
                    address,
                    glyphRow,
                    glyphs,
                    workspaceReady,
                    main,
                    aux,
                    mainWorkspace,
                    auxWorkspace);
            }
        }
    }

    private static void ScanStableLine(
        int y,
        int lineOffset,
        DisplaySwitchState switches,
        bool mixedTextRow,
        bool hasAux,
        bool flashOn,
        ReadOnlySpan<byte> glyphs,
        bool workspaceReady,
        ReadOnlySpan<byte> main,
        ReadOnlySpan<byte> aux,
        ReadOnlySpan<byte> mainWorkspace,
        ReadOnlySpan<byte> auxWorkspace,
        Span<ScanFetch> fetches)
    {
        bool text = switches[DisplaySwitch.Text] || (switches[DisplaySwitch.Mixed] && mixedTextRow);
        bool wide = hasAux && switches[DisplaySwitch.Col80] && (text || switches[DisplaySwitch.DoubleHiRes]);
        bool foregroundBackground = CarryForegroundBackgroundAux(hasAux, switches);
        bool hires = !text && switches[DisplaySwitch.HiRes];
        ScanMode mode = text
            ? (wide ? ScanMode.Text80 : ScanMode.Text40)
            : (hires
                ? (wide ? ScanMode.DoubleHiRes : ScanMode.HiRes)
                : (wide ? ScanMode.DoubleLoRes : ScanMode.LoRes));
        bool page2 = switches[DisplaySwitch.Page2] && !switches[DisplaySwitch.Store80];
        int videoBase = hires ? (page2 ? 0x4000 : 0x2000) : (page2 ? 0x0800 : 0x0400);
        ReadOnlySpan<ushort> offsets = hires ? ScannerAddress.GetDisplayedHiresOffsets() : ScannerAddress.GetDisplayedTextOffsets();
        ReadOnlySpan<byte> mainBank = workspaceReady ? mainWorkspace : main;
        ReadOnlySpan<byte> auxBank = workspaceReady ? auxWorkspace : aux;
        int glyphRow = y % GlyphRowCount;

        if (text)
        {
            bool altChar = switches[DisplaySwitch.AltCharSet];
            bool noFlash = altChar ? switches[DisplaySwitch.NoFlash2] : switches[DisplaySwitch.NoFlash1];
            int bank = altChar ? CharacterDevice.CharacterSetSize : 0;
            bool invertFlash = flashOn && !noFlash;
            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                int index = lineOffset + column;
                ushort address = (ushort)(videoBase + offsets[index]);
                byte mainBits = GlyphFast(glyphs, bank, ReadAt(mainBank, address), glyphRow, invertFlash);
                byte auxBits = wide
                    ? GlyphFast(glyphs, bank, ReadAt(auxBank, address), glyphRow, invertFlash)
                    : (foregroundBackground ? ReadAt(auxBank, address) : (byte)0);
                fetches[index] = StampRgb(new ScanFetch(mainBits, auxBits, false, mode), switches);
            }

            return;
        }

        if (hires)
        {
            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                int index = lineOffset + column;
                ushort address = (ushort)(videoBase + offsets[index]);
                byte mainByte = ReadAt(mainBank, address);
                byte auxBits = wide
                    ? ReadAt(auxBank, address)
                    : (foregroundBackground ? ReadAt(auxBank, address) : (byte)0);
                fetches[index] = StampRgb(
                    new ScanFetch((byte)(mainByte & SevenBitMask), auxBits, (mainByte & HiResDelayBit) != 0, mode),
                    switches);
            }

            return;
        }

        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            int index = lineOffset + column;
            ushort address = (ushort)(videoBase + offsets[index]);
            byte auxByte = wide ? ReadAt(auxBank, address) : (byte)0;
            fetches[index] = StampRgb(new ScanFetch(ReadAt(mainBank, address), auxByte, false, mode), switches);
        }
    }

    private static byte GlyphFast(ReadOnlySpan<byte> glyphs, int bank, byte charCode, int glyphRow, bool invertFlash)
    {
        int index = bank + (charCode * GlyphRowCount) + glyphRow;
        byte row = (uint)index < (uint)glyphs.Length ? (byte)(glyphs[index] & SevenBitMask) : (byte)0;
        return invertFlash && (charCode & FlashCodeMask) == FlashCodeValue ? (byte)(~row & SevenBitMask) : row;
    }

    private static byte ReadAt(ReadOnlySpan<byte> bank, ushort address)
    {
        int index = address - Pocket2CapturedState.BaseAddress;
        return (uint)index < (uint)bank.Length ? bank[index] : (byte)0;
    }

    private static uint NextCycle(
        ReadOnlySpan<DisplaySwitchEvent> switchLog,
        int switchIndex,
        ReadOnlySpan<VideoWriteEvent> writeLog,
        int writeIndex)
    {
        bool hasSwitch = (uint)switchIndex < (uint)switchLog.Length;
        bool hasWrite = (uint)writeIndex < (uint)writeLog.Length;
        if (!hasSwitch)
        {
            return hasWrite ? writeLog[writeIndex].CycleInFrame : uint.MaxValue;
        }

        if (!hasWrite)
        {
            return switchLog[switchIndex].CycleInFrame;
        }

        uint switchCycle = switchLog[switchIndex].CycleInFrame;
        uint writeCycle = writeLog[writeIndex].CycleInFrame;
        return switchCycle <= writeCycle ? switchCycle : writeCycle;
    }

    private static void Advance(
        uint cycle,
        ref int switchIndex,
        ref int writeIndex,
        ref DisplaySwitchState switches,
        ref bool workspaceReady,
        ReadOnlySpan<DisplaySwitchEvent> switchLog,
        ReadOnlySpan<VideoWriteEvent> writeLog,
        bool logOverflowed,
        uint firstDroppedCycle,
        DisplaySwitchState endSwitches,
        ReadOnlySpan<byte> main,
        ReadOnlySpan<byte> aux,
        Span<byte> mainWorkspace,
        Span<byte> auxWorkspace)
    {
        while (true)
        {
            bool switchReady = (uint)switchIndex < (uint)switchLog.Length && switchLog[switchIndex].CycleInFrame <= cycle;
            bool writeReady = (uint)writeIndex < (uint)writeLog.Length && writeLog[writeIndex].CycleInFrame <= cycle;
            if (!switchReady && !writeReady)
            {
                break;
            }

            bool takeSwitch = switchReady
                && (!writeReady || switchLog[switchIndex].CycleInFrame <= writeLog[writeIndex].CycleInFrame);
            if (takeSwitch)
            {
                DisplaySwitchEvent change = switchLog[switchIndex];
                switchIndex++;
                switches = switches.With(change.Switch, change.Value);
                continue;
            }

            VideoWriteEvent write = writeLog[writeIndex];
            writeIndex++;
            ApplyWrite(write, ref workspaceReady, main, aux, mainWorkspace, auxWorkspace);
        }

        if (logOverflowed && cycle >= firstDroppedCycle)
        {
            switches = endSwitches;
        }
    }

    private static void ApplyWrite(
        VideoWriteEvent write,
        ref bool workspaceReady,
        ReadOnlySpan<byte> main,
        ReadOnlySpan<byte> aux,
        Span<byte> mainWorkspace,
        Span<byte> auxWorkspace)
    {
        if (!workspaceReady)
        {
            CopyBank(main, mainWorkspace);
            CopyBank(aux, auxWorkspace);
            workspaceReady = true;
        }

        int index = (int)write.Address - Pocket2CapturedState.BaseAddress;
        if ((uint)index >= (uint)Pocket2CapturedState.MemorySize)
        {
            return;
        }

        if (write.Bank == VideoMemoryBank.Aux)
        {
            auxWorkspace[index] = write.Value;
            return;
        }

        mainWorkspace[index] = write.Value;
    }

    private static void CopyBank(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        int count = Math.Min(source.Length, destination.Length);
        if (count > 0)
        {
            source[..count].CopyTo(destination);
        }

        if (count < destination.Length)
        {
            destination[count..].Clear();
        }
    }

    private static ScanFetch ReadFetch(
        DisplaySwitchState switches,
        bool mixedTextLine,
        bool hasAux,
        bool flashOn,
        ushort address,
        int glyphRow,
        ReadOnlySpan<byte> glyphs,
        bool workspaceReady,
        ReadOnlySpan<byte> main,
        ReadOnlySpan<byte> aux,
        ReadOnlySpan<byte> mainWorkspace,
        ReadOnlySpan<byte> auxWorkspace)
    {
        bool text = switches[DisplaySwitch.Text] || mixedTextLine;
        bool wide = hasAux && switches[DisplaySwitch.Col80] && (text || switches[DisplaySwitch.DoubleHiRes]);
        bool foregroundBackground = CarryForegroundBackgroundAux(hasAux, switches);
        ScanMode mode = text
            ? (wide ? ScanMode.Text80 : ScanMode.Text40)
            : (switches[DisplaySwitch.HiRes]
                ? (wide ? ScanMode.DoubleHiRes : ScanMode.HiRes)
                : (wide ? ScanMode.DoubleLoRes : ScanMode.LoRes));
        byte mainByte = ReadCaptured(address, workspaceReady, main, mainWorkspace);
        if (text)
        {
            bool altChar = switches[DisplaySwitch.AltCharSet];
            bool noFlash = altChar ? switches[DisplaySwitch.NoFlash2] : switches[DisplaySwitch.NoFlash1];
            byte mainBits = GlyphRow(glyphs, mainByte, glyphRow, altChar, flashOn, noFlash);
            byte auxBits = wide
                ? GlyphRow(glyphs, ReadCaptured(address, workspaceReady, aux, auxWorkspace), glyphRow, altChar, flashOn, noFlash)
                : (foregroundBackground ? ReadCaptured(address, workspaceReady, aux, auxWorkspace) : (byte)0);
            return StampRgb(new ScanFetch(mainBits, auxBits, false, mode), switches);
        }

        if (switches[DisplaySwitch.HiRes])
        {
            byte auxBits = wide
                ? ReadCaptured(address, workspaceReady, aux, auxWorkspace)
                : (foregroundBackground ? ReadCaptured(address, workspaceReady, aux, auxWorkspace) : (byte)0);
            return StampRgb(
                new ScanFetch((byte)(mainByte & SevenBitMask), auxBits, (mainByte & HiResDelayBit) != 0, mode),
                switches);
        }

        byte loResAux = wide ? ReadCaptured(address, workspaceReady, aux, auxWorkspace) : (byte)0;
        return StampRgb(new ScanFetch(mainByte, loResAux, false, mode), switches);
    }

    private static bool CarryForegroundBackgroundAux(bool hasAux, DisplaySwitchState switches) =>
        hasAux && !switches[DisplaySwitch.Col80] && switches[DisplaySwitch.DoubleHiRes];

    private static ScanFetch StampRgb(ScanFetch fetch, DisplaySwitchState switches) =>
        fetch with
        {
            An3On = !switches[DisplaySwitch.DoubleHiRes],
            RgbMode0 = switches[DisplaySwitch.RgbMode0],
            RgbMode1 = switches[DisplaySwitch.RgbMode1],
        };

    private static byte GlyphRow(
        ReadOnlySpan<byte> glyphs,
        byte charCode,
        int glyphRow,
        bool altChar,
        bool flashOn,
        bool noFlash)
    {
        int index = (altChar ? CharacterDevice.CharacterSetSize : 0) + (charCode * GlyphRowCount) + glyphRow;
        byte bits = (uint)index < (uint)glyphs.Length ? glyphs[index] : (byte)0;
        byte row = (byte)(bits & SevenBitMask);
        bool flashing = (charCode & FlashCodeMask) == FlashCodeValue && !noFlash;
        return flashing && flashOn ? (byte)(~row & SevenBitMask) : row;
    }

    private static byte ReadCaptured(
        ushort address,
        bool workspaceReady,
        ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> workspace)
    {
        int index = address - Pocket2CapturedState.BaseAddress;
        if ((uint)index >= (uint)Pocket2CapturedState.MemorySize)
        {
            return 0;
        }

        ReadOnlySpan<byte> bank = workspaceReady ? workspace : source;
        return (uint)index < (uint)bank.Length ? bank[index] : (byte)0;
    }
}