// <copyright file="SerialReceivedByte.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One byte posted toward the cable, with optional error and break flags.
/// </summary>
/// <param name="Value">The received data byte.</param>
/// <param name="ParityError">Whether to report a parity error on this byte.</param>
/// <param name="FramingError">Whether to report a framing error on this byte.</param>
/// <param name="Break">Whether this post reports an incoming break.</param>
public readonly record struct SerialReceivedByte(
    byte Value,
    bool ParityError = false,
    bool FramingError = false,
    bool Break = false);