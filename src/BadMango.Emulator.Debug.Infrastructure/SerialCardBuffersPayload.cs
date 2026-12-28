// <copyright file="SerialCardBuffersPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// PocketSerial receive FIFO and transmit holding/shifter state for <c>serial buffers</c>.
/// </summary>
/// <param name="Slot">The slot that holds the card.</param>
/// <param name="ReceiveFifoCount">The number of bytes waiting in the receive FIFO.</param>
/// <param name="ReceiveFifo">The receive FIFO bytes in arrival order.</param>
/// <param name="TransmitHoldingFull">Whether the transmit holding register is occupied.</param>
/// <param name="TransmitHoldingByte">The transmit holding register byte.</param>
/// <param name="TransmitShifterBusy">Whether the transmit shifter currently holds a byte.</param>
/// <param name="TransmitShifterByte">The transmit shifter byte.</param>
/// <param name="OverrunCount">The number of receive overruns observed by this card.</param>
public sealed record SerialCardBuffersPayload(
    int Slot,
    int ReceiveFifoCount,
    IReadOnlyList<byte> ReceiveFifo,
    bool TransmitHoldingFull,
    byte TransmitHoldingByte,
    bool TransmitShifterBusy,
    byte TransmitShifterByte,
    int OverrunCount);