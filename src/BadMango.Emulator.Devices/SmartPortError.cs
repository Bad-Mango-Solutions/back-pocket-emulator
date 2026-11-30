// <copyright file="SmartPortError.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// ProDOS and SmartPort block-device error codes returned in A with carry set.
/// </summary>
public static class SmartPortError
{
    /// <summary>
    /// No error.
    /// </summary>
    public const byte Ok = 0x00;

    /// <summary>
    /// The command is not supported.
    /// </summary>
    public const byte BadCommand = 0x01;

    /// <summary>
    /// The SmartPort parameter count is wrong for the command.
    /// </summary>
    public const byte BadParamCount = 0x04;

    /// <summary>
    /// The unit number is not valid for this device.
    /// </summary>
    public const byte BadUnit = 0x11;

    /// <summary>
    /// An I/O error occurred on the media.
    /// </summary>
    public const byte IoError = 0x27;

    /// <summary>
    /// No device is connected at the unit.
    /// </summary>
    public const byte NoDevice = 0x28;

    /// <summary>
    /// The media is write-protected.
    /// </summary>
    public const byte WriteProtected = 0x2B;

    /// <summary>
    /// The media was replaced since the last call.
    /// </summary>
    public const byte DiskSwitched = 0x2E;

    /// <summary>
    /// The unit is offline or has no media.
    /// </summary>
    public const byte Offline = 0x2F;

    /// <summary>
    /// The block number is beyond the end of the volume.
    /// </summary>
    public const byte BadBlock = 0x2D;

    /// <summary>
    /// The request uses an address this device does not support (Apple IIgs Firmware Reference, Table 7-6 device-specific range).
    /// </summary>
    public const byte UnsupportedAddress = 0x30;
}