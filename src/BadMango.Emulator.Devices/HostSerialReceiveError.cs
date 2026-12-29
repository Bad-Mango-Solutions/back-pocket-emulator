// <copyright file="HostSerialReceiveError.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Host-reported receive condition for the next posted byte.
/// </summary>
/// <param name="ParityError">Whether the host reported a parity error.</param>
/// <param name="FramingError">Whether the host reported a framing error.</param>
/// <param name="BreakCondition">Whether the host reported an incoming break.</param>
public readonly record struct HostSerialReceiveError(
    bool ParityError,
    bool FramingError,
    bool BreakCondition);