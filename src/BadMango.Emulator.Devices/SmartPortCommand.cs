// <copyright file="SmartPortCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Standard SmartPort command codes (PRD Appendix C). Codes $00-$03 are also the
/// ProDOS block-driver commands passed in zero page $42.
/// </summary>
public static class SmartPortCommand
{
    /// <summary>
    /// Bit 6 marks an extended SmartPort command.
    /// </summary>
    public const byte ExtendedBit = 0x40;

    /// <summary>
    /// STATUS. The ProDOS driver entry also uses this code.
    /// </summary>
    public const byte Status = 0x00;

    /// <summary>
    /// READ BLOCK. The ProDOS driver entry also uses this code.
    /// </summary>
    public const byte Read = 0x01;

    /// <summary>
    /// WRITE BLOCK. The ProDOS driver entry also uses this code.
    /// </summary>
    public const byte Write = 0x02;

    /// <summary>
    /// FORMAT. The ProDOS driver entry also uses this code.
    /// </summary>
    public const byte Format = 0x03;

    /// <summary>
    /// CONTROL. SmartPort only.
    /// </summary>
    public const byte Control = 0x04;

    /// <summary>
    /// INIT. SmartPort only.
    /// </summary>
    public const byte Init = 0x05;

    /// <summary>
    /// Extended STATUS.
    /// </summary>
    public const byte ExtendedStatus = ExtendedBit | Status;

    /// <summary>
    /// Extended READ BLOCK.
    /// </summary>
    public const byte ExtendedRead = ExtendedBit | Read;

    /// <summary>
    /// Extended WRITE BLOCK.
    /// </summary>
    public const byte ExtendedWrite = ExtendedBit | Write;

    /// <summary>
    /// Extended FORMAT.
    /// </summary>
    public const byte ExtendedFormat = ExtendedBit | Format;

    /// <summary>
    /// Extended CONTROL.
    /// </summary>
    public const byte ExtendedControl = ExtendedBit | Control;

    /// <summary>
    /// Extended INIT.
    /// </summary>
    public const byte ExtendedInit = ExtendedBit | Init;
}