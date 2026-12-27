// <copyright file="VideoStreamKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Payload kind stored in a <c>BPEVSTR1</c> header.
/// </summary>
public enum VideoStreamKind : ushort
{
    /// <summary>
    /// Composite raw signal: planar dots plus line flags.
    /// </summary>
    CompositeSignal = 1,

    /// <summary>
    /// RGB raw signal: BGRA pixels plus optional packed side data.
    /// </summary>
    RgbSignal = 2,

    /// <summary>
    /// True-resolution decoded BGRA frame plus optional packed display hints.
    /// </summary>
    DecodedFrame = 3,
}