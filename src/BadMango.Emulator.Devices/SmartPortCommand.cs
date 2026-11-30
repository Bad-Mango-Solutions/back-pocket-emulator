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
}