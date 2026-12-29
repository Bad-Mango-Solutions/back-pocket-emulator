// <copyright file="PocketSerialTraceEntry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One PocketSerial debug-trace sample: a guest register access or a line-state transition.
/// </summary>
/// <param name="Cycle">The machine cycle of the sample.</param>
/// <param name="AddressOrLine">
/// A <c>$C0nX</c> address for a register access, or a modem-side or card line name.
/// </param>
/// <param name="Direction"><c>read</c>, <c>write</c>, or <c>line</c>.</param>
/// <param name="Value">The register byte, or 1/0 for an asserted/deasserted line.</param>
public readonly record struct PocketSerialTraceEntry(
    ulong Cycle,
    string AddressOrLine,
    string Direction,
    byte Value);