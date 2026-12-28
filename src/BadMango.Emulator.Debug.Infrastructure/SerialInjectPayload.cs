// <copyright file="SerialInjectPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Result of <c>serial inject</c>.
/// </summary>
/// <param name="Slot">The slot that received the bytes.</param>
/// <param name="Accepted">The number of bytes the receive FIFO accepted.</param>
/// <param name="Rejected">The number of bytes dropped because the FIFO was full.</param>
/// <param name="Bytes">The bytes requested for injection.</param>
public sealed record SerialInjectPayload(
    int Slot,
    int Accepted,
    int Rejected,
    IReadOnlyList<byte> Bytes);