// <copyright file="D64FirmwareLoadFailure.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

/// <summary>
/// Named firmware-image load and boot failures from the firmware design.
/// </summary>
public enum D64FirmwareLoadFailure
{
    /// <summary>No failure.</summary>
    None = 0,

    /// <summary>The embedded image is missing or unreadable.</summary>
    MissingImage = 1,

    /// <summary>The file is shorter than 64 bytes or the magic is not <c>PCD64FW1</c>.</summary>
    BadMagic = 2,

    /// <summary>The format version is not 1 or the header size is not 64.</summary>
    UnsupportedVersion = 3,

    /// <summary>The initial mode is not D64.</summary>
    InitialModeOtherThanD64 = 4,

    /// <summary>The load address is not <c>0x00001000</c>.</summary>
    LoadAddressOtherThan1000 = 5,

    /// <summary>The payload length does not match the file or does not fit the code range.</summary>
    PayloadLength = 6,

    /// <summary>The payload CRC-32 does not match the header.</summary>
    CrcMismatch = 7,

    /// <summary>The Reset entry is odd or lies outside the firmware code range.</summary>
    BadResetEntry = 8,

    /// <summary><c>ReportReady</c> did not succeed within the boot bound.</summary>
    NoReportReady = 9,

    /// <summary>A format-version-1 reserved header byte or flags field is nonzero.</summary>
    ReservedHeaderBytes = 10,
}