// <copyright file="PocketSerialAciaLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// 6551 control-line inputs after the jumper and SW1-7 / SW2-7 mapping.
/// </summary>
/// <param name="Cts">Whether the 6551 CTS pin is asserted.</param>
/// <param name="Dsr">Whether the 6551 DSR pin is asserted.</param>
/// <param name="Dcd">Whether the 6551 <c>/DCD</c> pin is asserted.</param>
internal readonly record struct PocketSerialAciaLines(bool Cts, bool Dsr, bool Dcd);